#!/usr/bin/env python3
"""Checks that every text of the app has an English entry, and that no Japanese text reaches the screen around the catalogue.

  python3 -B scripts/check-localization.py

Tr("…"), Trf($"…") and Key("…") name an entry of src/Takupoke.Core/en.json. Any other Japanese literal must be a finished
message listed there (translated when it is shown) or a word listed in WORDS below, or in localization-words.json, which is only read, compared or saved.
"""
from pathlib import Path
import json
import re
import sys

ROOT = Path(__file__).resolve().parent.parent
JAPANESE = re.compile(r"[\u3000-\u30ff\u3400-\u9fff\uff00-\uffef]")
HOLE = re.compile(r"\{(\d+)[^{}|]*\}")
PLURAL = re.compile(r"\{(\d+)\|[^|{}]*\|[^|{}]*\}")
# Kept in English text: words quoted from the school's documents and links.
NAMES = ("高専Webシラバス", "“全”", "“全.”", "“時間割変更”", "学 年, 学科, クラス, 月日")
# Files that are only about the Japanese form of dates and search words. The words of other files are in localization-words.json.
WORDS = {"src/Takupoke.Core/DateText.cs": None, "src/Takupoke.Core/SchoolDate.cs": None, "src/Takupoke.Core/LinkSearch.cs": None}


def literals(text):
    """Yields (line, called function or "", key, holes) for each string literal; "{0}" stands for a value in the key."""
    index, line, size = 0, 1, len(text)

    def interpolated(start, verbatim, raw_quotes, dollars):
        """Reads an interpolated literal after its opening quote; returns the end, the key and the nested code."""
        position, parts, nested, holes = start, [], [], 0
        while True:
            if raw_quotes and text.startswith('"' * raw_quotes, position):
                return position + raw_quotes, "".join(parts), nested
            character = text[position]
            if not raw_quotes and character == '"':
                if verbatim and text.startswith('""', position):
                    parts.append('"'); position += 2; continue
                return position + 1, "".join(parts), nested
            if character == "\\" and not verbatim and not raw_quotes:
                parts.append(escape(text[position:position + 2])); position += 2; continue
            if dollars and text.startswith("{" * dollars, position):
                if not raw_quotes and text.startswith("{{", position):
                    parts.append("{{"); position += 2; continue
                end = code_end(position + dollars)
                code = text[position + dollars:end]
                form = re.search(r":[A-Za-z0-9.#]+$", code) if "?" not in code else None
                parts.append("{" + str(holes) + (form[0] if form else "") + "}"); holes += 1
                nested.append((position + dollars, end)); position = end + dollars; continue
            if dollars and character == "}" and text.startswith("}}", position):
                parts.append("}}"); position += 2; continue
            parts.append(character); position += 1

    def code_end(position):
        depth = 0
        while True:
            character = text[position]
            opening = re.compile(r'[$@]*"').match(text, position)
            if opening:
                position = literal_end(position)
                continue
            if character == "'":
                position = re.compile(r"'(\\.|[^\\'])[^']*'").match(text, position).end(); continue
            if character in "{([":
                depth += 1
            elif character in ")]}":
                if depth == 0:
                    return position
                depth -= 1
            position += 1

    def literal(position):
        opening = re.compile(r'([$@]*)("+)').match(text, position)
        prefix, quotes = opening[1], 1 if "@" in opening[1] else len(opening[2])
        if quotes == 2:
            return opening.end(), "", []
        raw = quotes if quotes >= 3 else 0
        return interpolated(opening.end() if raw else opening.start(2) + 1, "@" in prefix, raw, prefix.count("$"))

    def literal_end(position):
        return literal(position)[0]

    def scan(start, end):
        position = start
        while position < end:
            if text.startswith("//", position):
                position = text.find("\n", position) if "\n" in text[position:] else end
                continue
            if text.startswith("/*", position):
                position = text.index("*/", position) + 2
                continue
            if text[position] == "'":
                found = re.compile(r"'(\\.|[^\\'])[^']*'").match(text, position)
                if found:
                    if JAPANESE.search(found[0]):
                        yield position, "", found[0][1:-1]
                    position = found.end(); continue
            if re.compile(r'[$@]*"').match(text, position):
                stop, key, nested = literal(position)
                called = re.search(r"(?<![\w.])(Trf?|Key)\(\s*$", text[max(0, position - 12):position])
                yield position, called[1] if called else "", key
                for inner_start, inner_end in nested:
                    yield from scan(inner_start, inner_end)
                position = stop
                continue
            position += 1

    for position, called, key in scan(index, size):
        yield text.count("\n", 0, position) + line, called, key


def escape(pair):
    return {"\\n": "\n", "\\t": "\t", '\\"': '"', "\\\\": "\\", "\\r": "\r", "\\0": "\0"}.get(pair, pair)


def holes(text):
    return {int(value) for value in HOLE.findall(PLURAL.sub(lambda match: "{" + match[1] + "}", text))}


def check(catalog, sources, words):
    """Returns the problems; `sources` maps a path to its C# or XAML text and `words` a path to its allowed vocabulary."""
    problems, used = [], set()
    text, messages = catalog["text"], catalog["messages"]
    for key in text.keys() & messages.keys():
        problems.append(f"en.json: listed twice: {key!r}")
    for key, value in {**text, **messages}.items():
        if holes(key) != holes(value) or value == "" and key.strip() != "":
            problems.append(f"en.json: the values differ: {key!r} -> {value!r}")
        rest = value
        for name in NAMES:
            rest = rest.replace(name, "")
        if JAPANESE.search(rest):
            problems.append(f"en.json: Japanese is left: {value!r}")
    for path, source in sources.items():
        if path.endswith(".xaml"):
            if JAPANESE.search(re.sub(r"<!--.*?-->", "", source, flags=re.S)):
                problems.append(f"{path}: Japanese text in XAML; set it from code with Tr")
            continue
        allowed = words.get(path, ())
        for line, called, key in literals(source):
            if called:
                used.add(key)
                if key not in text and key not in messages:
                    problems.append(f"{path}:{line}: no English for {key!r}")
            elif JAPANESE.search(key) and allowed is not None and key not in allowed:
                used.add(key)
                if key not in messages and key not in text:
                    problems.append(f"{path}:{line}: Japanese outside the catalogue: {key!r}")
    # A message with values can be put together from several literals, so only the fixed ones are compared.
    for key in (text.keys() | {key for key in messages if "{" not in key}) - used:
        problems.append(f"en.json: not used by the code: {key!r}")
    return problems


def main():
    raw = json.loads((ROOT / "src/Takupoke.Core/en.json").read_text(encoding="utf-8"), object_pairs_hook=lambda items: items)  # keeps duplicates visible
    problems = []
    for name, items in raw:
        keys = [key for key, _ in items]
        problems += [f"en.json: duplicate in {name}: {key!r}" for key in {key for key in keys if keys.count(key) > 1}]
    catalog = {name: dict(items) for name, items in raw}
    sources = {str(path.relative_to(ROOT)).replace("\\", "/"): path.read_text(encoding="utf-8-sig")
               for pattern in ("*.cs", "*.xaml") for path in sorted((ROOT / "src").rglob(pattern))
               if not {"bin", "obj"} & set(path.relative_to(ROOT).parts)}
    words = dict(WORDS)
    vocabulary = ROOT / "scripts/localization-words.json"
    for path, values in json.loads(vocabulary.read_text(encoding="utf-8")).items():
        words[path] = set(values)
    found = check(catalog, sources, words)
    problems += found
    for problem in problems:
        print(problem)
    print(f"{len(catalog['text'])} texts, {len(catalog['messages'])} messages, {len(problems)} problems")
    return 1 if problems else 0


if __name__ == "__main__":
    sys.exit(main())
