# シラバス・学科・科目の照合

対応関係・宣言名・実行方法のSHA-256：
`91c357056fff92b9b5103185075ab1588f4b1c7131efd6a5757b04b864d6f239`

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
- `EqualSubjectCodesStillIdentifyTheLinkParameter`
