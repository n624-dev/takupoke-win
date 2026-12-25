"""Deterministic, source-only test inventory; never executes or reads school data."""
import ast
import hashlib
import json
from pathlib import Path
import re
import subprocess

CODE_SUFFIXES = {".swift", ".py", ".sh", ".cs", ".xaml", ".ps1", ".yml", ".yaml",
                 ".csproj", ".props", ".sln", ".slnx", ".pbxproj", ".plist", ".xcprivacy", ".json",
                 ".m", ".mm", ".h", ".c", ".cpp", ".xcconfig", ".entitlements", ".xcworkspacedata"}


def git(root, *args):
    return subprocess.check_output(["git", *args], cwd=root, stderr=subprocess.PIPE)


def paths(root):
    return sorted(set(filter(None, git(root, "ls-files", "-co", "--exclude-standard", "-z")
                             .decode().split("\0"))))


def cases(path):
    text = path.read_text(encoding="utf-8")
    if path.suffix == ".py":
        return [(node.name, node.lineno) for node in ast.walk(ast.parse(text))
                if isinstance(node, (ast.FunctionDef, ast.AsyncFunctionDef))
                and node.name.startswith("test_")]
    if path.suffix == ".swift":
        pattern = r"\bfunc\s+(test\w+)\s*\("
        if path.name in {"MaterialLibraryChecks.swift", "WebPDFChecks.swift"}:
            pattern = r"\bstatic\s+func\s+(main|run)\s*\("
    elif path.suffix == ".cs":
        pattern = (r"\[(?:Fact|Theory)(?:\([^]]*\))?\][\s\S]*?\bpublic\s+"
                   r"(?:async\s+)?(?:void|Task)\s+(\w+)\s*\(")
        if "UITests" in str(path):
            pattern = r"\bprivate\s+static\s+(?:void|int)\s+(Check\w+)\s*\("
    else:
        return []
    return [(match.group(1), text.count("\n", 0, match.start()) + 1)
            for match in re.finditer(pattern, text)]


def load(root, configuration):
    config = json.loads((root / configuration).read_text(encoding="utf-8"))
    found = paths(root)
    groups = config["groups"]
    if len({group["id"] for group in groups}) != len(groups):
        raise ValueError("Duplicate group id")
    owners = {}
    checks = set()
    source_owners = set()
    for group in groups:
        if not re.fullmatch(r"[a-z][a-z0-9-]*", group["id"]):
            raise ValueError("Invalid group id")
        if not group["checks"]:
            raise ValueError("Missing tests: " + group["id"])
        for path in group["sources"]:
            if path in source_owners or path in checks:
                raise ValueError("Duplicate source ownership: " + path)
            source_owners.add(path)
        for path in group["sources"] + group["checks"]:
            if path not in found or not (root / path).is_file():
                raise ValueError("Missing registered file: " + path)
            owners[path] = group
        for path in group["checks"]:
            if path in source_owners:
                raise ValueError("A source cannot also qualify as its own test: " + path)
            if not (path.startswith("tests/") or "/test_" in path) or not cases(root / path):
                raise ValueError("No test declarations: " + path)
            checks.add(path)
    code = {path for path in found if (root / path).is_file() and Path(path).suffix in CODE_SUFFIXES
            and any(path == prefix or path.startswith(prefix + "/") for prefix in config["code_roots"])}
    missing = code - owners.keys()
    if missing:
        raise ValueError("Unregistered code; search and register its tests: " + ", ".join(sorted(missing)))
    detected = {path for path in code if (path.startswith("tests/") or "/test_" in path)
                and cases(root / path)}
    if detected - checks:
        raise ValueError("Unregistered test declarations: " + ", ".join(sorted(detected - checks)))
    return config, owners


def documents(root, config):
    folder = config["document_folder"]
    index = ["# テスト一覧", "", "変更する前に、対応するテストを探すための一覧です。ソースから自動で作るため、手で編集しません。", "",
             "```bash", f"python3 {config['script']} search 曜日                   # ファイル名・機能・テスト名で探す",
             f"python3 {config['script']} write                         # 一覧を作り直す",
             f"python3 {config['script']} check --base <元のコミット>  # 変更に対応するテストを確かめる", "```", "",
             "ファイルやテストを追加・改名したら、`tests/test-catalog.json` に登録して作り直します。登録漏れや古い一覧があると、CIが失敗します。", "",
             "宣言数はテストの宣言の数です。1つの宣言が複数の入力を持つことや、複数の分類に入ることがあるため、実行件数とは一致しません。", "",
             "| 対象 | 宣言数 | 検証する環境 |", "|---|---:|---|"]
    output = {}
    for group in config["groups"]:
        declarations = {path: cases(root / path) for path in group["checks"]}
        count = sum(len(items) for items in declarations.values())
        index.append(f"| [{group['title']}](test-catalog/{group['id']}.md) | {count} | {group['environment']} |")
        # Hash the searchable structure, not source/test bodies or declaration
        # line numbers. Existing sufficient tests need no mechanical edit.
        structure = {**group, "declarations": {
            path: [name for name, _ in items] for path, items in declarations.items()}}
        digest = hashlib.sha256(json.dumps(structure, ensure_ascii=False, sort_keys=True).encode()).hexdigest()
        lines = ["# " + group["title"], "", "対応関係・宣言名・実行方法のSHA-256：", "`" + digest + "`", "",
                 "環境：" + group["environment"], "", "```bash", *group["commands"], "```", "",
                 "## 変更時に確認するソース", ""]
        lines.extend(f"- [{path}](../../{path})" for path in group["sources"])
        for path, items in declarations.items():
            lines += ["", f"## [{path}](../../{path})", ""]
            lines.extend(f"- `{name}`" for name, _ in items)
        output[f"{folder}/{group['id']}.md"] = "\n".join(lines) + "\n"
    output[config["index"]] = "\n".join(index) + "\n"
    return output
