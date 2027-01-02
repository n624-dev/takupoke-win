# シラバス・学科・科目の照合

対応関係・宣言名・実行方法のSHA-256：
`260be8dbcab4f2d36c5b8c3afb6f3ce58e0c9c573a3349234b3bde6763d23c57`

環境：Linux／Windows .NET（WinUI操作はWindows限定）

```bash
dotnet test tests/Takupoke.Core.Tests --configuration Release
dotnet test tests/Takupoke.Integration.Tests --configuration Release
```

## 変更時に確認するソース

- [src/Takupoke.Core/Syllabus.cs](../../src/Takupoke.Core/Syllabus.cs)
- [src/Takupoke.Core/SyllabusScope.cs](../../src/Takupoke.Core/SyllabusScope.cs)
- [src/Takupoke.Core/DepartmentSyllabus.cs](../../src/Takupoke.Core/DepartmentSyllabus.cs)
- [src/Takupoke.Infrastructure/Api/DepartmentSyllabusUpdater.cs](../../src/Takupoke.Infrastructure/Api/DepartmentSyllabusUpdater.cs)
- [src/Takupoke.Win/ViewModels/AppViewModel.Syllabus.cs](../../src/Takupoke.Win/ViewModels/AppViewModel.Syllabus.cs)
- [src/Takupoke.Win/MainWindow.Learning.cs](../../src/Takupoke.Win/MainWindow.Learning.cs)
- [src/Takupoke.Win/MainWindow.Syllabus.cs](../../src/Takupoke.Win/MainWindow.Syllabus.cs)

## [tests/Takupoke.Core.Tests/DepartmentSyllabusTests.cs](../../tests/Takupoke.Core.Tests/DepartmentSyllabusTests.cs)

- `TheClassAndSchoolYearTellTheDepartmentAndGrade`
- `TheFirstYearNeedsTheAdditionalClassOrTheSetting`
- `TheSettingComesFirstAndNeverDecidesTheGrade`
- `NothingIsOfferedWithoutASyllabus`
- `TheShownGradeIsTheClassesUnlessTheUserSwitches`
- `TheAdvancedCourseCountsItsOwnYears`
- `AClassOfTheOtherCourseIsNotComparedByItsNumber`
- `ALessonLeadsToItsSubjectItsElectivesOrTheList`
- `SubjectsAreGroupedAndSearchedInTheOrderOfThePublicList`
- `MalformedDataIsRefused`
- `BlankItemsAreNotOfferedUnlessTheirTextWasLeftOut`
- `ThePlanKeepsThePageOrderByTermAndQuarter`
- `CreditsAreShownAsWritten`

## [tests/Takupoke.Integration.Tests/DepartmentSyllabusUpdaterTests.cs](../../tests/Takupoke.Integration.Tests/DepartmentSyllabusUpdaterTests.cs)

- `TheTextIsObtainedOnlyWhenTheRevisionOfThisYearDiffers`
- `AnotherSchoolYearIsNeverUsed`
- `FailuresAndNothingDistributedKeepTheSavedData`
- `AChangedDepartmentIsCheckedAtOnceAndReplacesTheSavedOne`
- `AChangedDepartmentDoesNotWaitForTheRequestBefore`
- `WithoutADepartmentOnlyTheRevisionIsAsked`
- `UnreadableSavedDataIsReplacedWithoutTouchingTheRest`
- `TheSavedSyllabusEndsWithEachHalfYear`
- `ALockedOrClearedStoreForgetsTheDataInMemory`

## [tests/Takupoke.Integration.Tests/AppLifecycleTests.Syllabus.cs](../../tests/Takupoke.Integration.Tests/AppLifecycleTests.Syllabus.cs)

- `TheSyllabusFollowsTheClassAndTheSettingWithoutWritingTheSetting`
- `ASyllabusFailureIsPartOfTheExistingSyllabusRow`
- `TheSyllabusIsForgottenWhileLockedAndDamageIsRepairedByTheNextCheck`

## [tests/Takupoke.Integration.Tests/SyllabusTests.cs](../../tests/Takupoke.Integration.Tests/SyllabusTests.cs)

- `DuplicateSyllabusChoicesAddOnlyTheNecessaryDistinctions`
- `LessonsLeadToTheSamePagesAsSwift`
- `OnlyFilesSwiftAcceptsAreAccepted`
- `TeachersAreRequiredOrderedAndValidated`
- `DepartmentsLinksPagesAndGradesMatchSwift`
- `EqualSubjectCodesUseOrdinalsAndKeepBothDestinations`

## [tests/Takupoke.Win.UITests/Program.Syllabus.cs](../../tests/Takupoke.Win.UITests/Program.Syllabus.cs)

- `CheckLearningWithoutSyllabus`
- `CheckSyllabusPages`
- `CheckClassEntrance`
