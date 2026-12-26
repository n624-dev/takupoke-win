# シラバス・学科・科目の照合

対応関係・宣言名・実行方法のSHA-256：
`f043e924db46f6e13f9e3120a8d7e477b4b48bebcbf0b999bde3b87cbb2f380f`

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
- `DepartmentsLinksPagesAndGradesMatchSwift`
