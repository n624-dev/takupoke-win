# 日本語・英語の表示・日時の表記・訳の不足

対応関係・宣言名・実行方法のSHA-256：
`fd6c6b1f22efeb75c05bfd0bc2fef6dc7680fc47a37c8c08969fed27558d28ca`

環境：Linux／Windows .NET・Python（画面の表示はWindows限定）

```bash
python3 -B scripts/check-localization.py
python3 -B tests/test_localization_check.py
dotnet test tests/Takupoke.Core.Tests --configuration Release
dotnet test tests/Takupoke.Integration.Tests --configuration Release
```

## 変更時に確認するソース

- [scripts/check-localization.py](../../scripts/check-localization.py)
- [scripts/localization-words.json](../../scripts/localization-words.json)
- [src/Takupoke.Core/DateText.cs](../../src/Takupoke.Core/DateText.cs)
- [src/Takupoke.Core/Localization.cs](../../src/Takupoke.Core/Localization.cs)
- [src/Takupoke.Core/en.json](../../src/Takupoke.Core/en.json)
- [src/Takupoke.Win/Platform/DisplayLanguage.cs](../../src/Takupoke.Win/Platform/DisplayLanguage.cs)

## [tests/Takupoke.Core.Tests/LocalizationTests.cs](../../tests/Takupoke.Core.Tests/LocalizationTests.cs)

- `TheSettingWinsAndOtherLanguagesFallBackToJapanese`
- `JapaneseIsShownAsWritten`
- `EnglishFillsValuesAndCounts`
- `SavedMessagesAreTranslatedWhenShown`
- `ALanguageUsedInOneCallDoesNotReachOthers`
- `DatesFollowTheLanguageInJapanTime`
- `ComparedAndSavedValuesDoNotDependOnTheLanguage`

## [tests/Takupoke.Integration.Tests/AppLifecycleTests.Language.cs](../../tests/Takupoke.Integration.Tests/AppLifecycleTests.Language.cs)

- `TheLanguageIsAppliedAtTheStartAndOnlyWhenItChanges`
- `MessagesKeptOnAPageFollowTheLanguage`
- `ALanguageChangeReplacesTheReservedNotices`
- `FailuresOfFilesAndDownloadsHaveEnglish`

## [tests/test_localization_check.py](../../tests/test_localization_check.py)

- `test_finds_nested_and_formatted_keys`
- `test_accepts_translated_texts_messages_and_words`
- `test_reports_missing_and_unused_entries`
- `test_reports_japanese_around_the_catalogue`
- `test_reports_lost_values_and_japanese_left_in_english`
