# シラバス・学科・科目の照合

対応関係・宣言名・実行方法のSHA-256：
`54cb03dca1b33906dc69b29fd1f66c0af96fc0a8585688460ad079b8cb8f6e63`

環境：Linux／Windows .NET（WinUI操作はWindows限定）

```bash
dotnet test tests/Takupoke.Core.Tests --configuration Release
dotnet test tests/Takupoke.Integration.Tests --configuration Release
```

## 変更時に確認するソース

- [src/Takupoke.Core/Syllabus.cs](../../src/Takupoke.Core/Syllabus.cs)
- [src/Takupoke.Win/MainWindow.Syllabus.cs](../../src/Takupoke.Win/MainWindow.Syllabus.cs)

## [tests/Takupoke.Integration.Tests/SyllabusTests.cs](../../tests/Takupoke.Integration.Tests/SyllabusTests.cs)

- `DuplicateSyllabusChoicesAddOnlyTheNecessaryDistinctions`
- `LessonsLeadToTheSamePagesAsSwift`
- `OnlyFilesSwiftAcceptsAreAccepted`
- `TeachersAreRequiredOrderedAndValidated`
- `DepartmentsLinksPagesAndGradesMatchSwift`
- `EqualSubjectCodesUseOrdinalsAndKeepBothDestinations`
