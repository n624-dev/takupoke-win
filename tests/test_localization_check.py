"""The localization check must find missing, unused and mismatched texts and Japanese that goes around the catalogue."""
import importlib.util
from pathlib import Path
import unittest

ROOT = Path(__file__).resolve().parents[1]
SPEC = importlib.util.spec_from_file_location("check_localization", ROOT / "scripts/check-localization.py")
module = importlib.util.module_from_spec(SPEC)
SPEC.loader.exec_module(module)


def problems(code, text=None, messages=None, words=None, path="src/App.cs"):
    return module.check({"text": text or {}, "messages": messages or {}}, {path: code}, {path: words} if words else {})


class LocalizationCheckTests(unittest.TestCase):
    def test_finds_nested_and_formatted_keys(self):
        code = '''Trf($"{Tr("架空")}：{(count > 0 ? $"{count}件" : "")}は{size:N0}"); // Tr("コメント")
            Key(@"引用""符"); Tr("改\\n行"); var c = '"'; Tr("後");'''
        found = [(called, key) for _, called, key in module.literals(code)]
        self.assertEqual(found, [("Trf", "{0}：{1}は{2:N0}"), ("Tr", "架空"), ("", "{0}件"), ("", ""),
                                 ("Key", '引用"符'), ("Tr", "改\n行"), ("Tr", "後")])

    def test_accepts_translated_texts_messages_and_words(self):
        code = 'Tr("設定"); Trf($"{n}件"); throw new E("失敗しました。"); if (x == "学年") {}'
        self.assertEqual([], problems(code, {"設定": "Settings", "{0}件": "{0} {0|item|items}"}, {"失敗しました。": "Failed."}, {"学年"}))

    def test_reports_missing_and_unused_entries(self):
        self.assertIn("no English", problems('Tr("設定");')[0])
        self.assertIn("not used", problems("", {"設定": "Settings"})[0])
        self.assertIn("not used", problems("", messages={"失敗": "Failed"})[0])

    def test_reports_japanese_around_the_catalogue(self):
        self.assertIn("outside the catalogue", problems('Text("設定");')[0])
        self.assertIn("XAML", problems('<Button Content="設定" />', path="src/Page.xaml")[0])
        self.assertEqual([], problems('<!-- 設定 --><Button />', path="src/Page.xaml"))

    def test_reports_lost_values_and_japanese_left_in_english(self):
        self.assertIn("values differ", problems('Trf($"{a}と{b}");', {"{0}と{1}": "{0}"})[0])
        self.assertIn("Japanese is left", problems('Tr("設定");', {"設定": "設定"})[0])


if __name__ == "__main__":
    unittest.main()
