# PDFの復旧・原文検証・採用

対応関係・宣言名・実行方法のSHA-256：
`e1977bf46efdae29bf2fb9614efb6b40b95fa3eb5468a6523227adaf1db3637a`

環境：Linux／Windows .NET（WinUI操作はWindows限定）

```bash
dotnet test tests/Takupoke.Core.Tests --configuration Release
dotnet test tests/Takupoke.Integration.Tests --configuration Release
```

## 変更時に確認するソース

- [src/Takupoke.Infrastructure/Materials/MaterialCoordinator.Recovery.cs](../../src/Takupoke.Infrastructure/Materials/MaterialCoordinator.Recovery.cs)
- [src/Takupoke.Infrastructure/Recovery/RecoveryConversion.cs](../../src/Takupoke.Infrastructure/Recovery/RecoveryConversion.cs)
- [src/Takupoke.Infrastructure/Recovery/RecoveryDocumentBuilder.Cells.cs](../../src/Takupoke.Infrastructure/Recovery/RecoveryDocumentBuilder.Cells.cs)
- [src/Takupoke.Infrastructure/Recovery/RecoveryDocumentBuilder.Clocks.cs](../../src/Takupoke.Infrastructure/Recovery/RecoveryDocumentBuilder.Clocks.cs)
- [src/Takupoke.Infrastructure/Recovery/RecoveryDocumentBuilder.cs](../../src/Takupoke.Infrastructure/Recovery/RecoveryDocumentBuilder.cs)
- [src/Takupoke.Infrastructure/Recovery/RecoveryGrid.cs](../../src/Takupoke.Infrastructure/Recovery/RecoveryGrid.cs)
- [src/Takupoke.Infrastructure/Recovery/RecoveryModels.cs](../../src/Takupoke.Infrastructure/Recovery/RecoveryModels.cs)
- [src/Takupoke.Infrastructure/Recovery/RecoveryPreviewRow.cs](../../src/Takupoke.Infrastructure/Recovery/RecoveryPreviewRow.cs)
- [src/Takupoke.Infrastructure/Recovery/RecoveryRules.cs](../../src/Takupoke.Infrastructure/Recovery/RecoveryRules.cs)
- [src/Takupoke.Infrastructure/Recovery/RecoverySourceIndex.cs](../../src/Takupoke.Infrastructure/Recovery/RecoverySourceIndex.cs)
- [src/Takupoke.Infrastructure/Recovery/RecoveryStructure.cs](../../src/Takupoke.Infrastructure/Recovery/RecoveryStructure.cs)
- [src/Takupoke.Infrastructure/Recovery/RecoveryText.cs](../../src/Takupoke.Infrastructure/Recovery/RecoveryText.cs)
- [src/Takupoke.Infrastructure/Recovery/RecoveryValidator.cs](../../src/Takupoke.Infrastructure/Recovery/RecoveryValidator.cs)
- [src/Takupoke.Win/MainWindow.PdfRecovery.cs](../../src/Takupoke.Win/MainWindow.PdfRecovery.cs)
- [src/Takupoke.Win/ViewModels/AppViewModel.PdfRecovery.cs](../../src/Takupoke.Win/ViewModels/AppViewModel.PdfRecovery.cs)

## [tests/Takupoke.Integration.Tests/AppLifecycleTests.PdfRecovery.cs](../../tests/Takupoke.Integration.Tests/AppLifecycleTests.PdfRecovery.cs)

- `RecoveredPdfIsShownFirstAndUsedOnlyAfterItsAdoption`
- `RecoveryPreviewEndsWithTheLockOrAnotherFile`
- `RecoveryOfAnotherHalfYearExplainsTheMismatchInEitherLanguage`

## [tests/Takupoke.Integration.Tests/RecoveryAdoptionTests.cs](../../tests/Takupoke.Integration.Tests/RecoveryAdoptionTests.cs)

- `PagesDatedInTheCurrentHalfAreRecoveredAndOthersAreNot`
- `AdoptedResultIsUsedAndKeptWhileTheSameFileIsSelected`
- `EarlierGridRulesRequireFreshConfirmationAfterRestart`
- `AlteredAdoptionIsNotUsedAgain`
- `RefusesWithoutConsentOutsideThePeriodOrAfterAnyChange`
- `ADocumentOfAnotherHalfYearIsNotOffered`
- `FailedOrUnconfirmedRecoveryKeepsTheEarlierResult`
- `OnlyThePresentFailureOfTheSelectedPdfIsRecoverable`
- `PreviewShowsEveryCellThatWouldBeAdopted`
- `PreviewNamesTheDepartmentClassALessonIsSavedTo`

## [tests/Takupoke.Integration.Tests/PdfBoundaryTests.cs](../../tests/Takupoke.Integration.Tests/PdfBoundaryTests.cs)

- `CombinedRuledTablesMatchEveryPrintedLesson`
- `OffsetHeadingEdgesRetainTheWholeUpperLesson`
- `SharedPartSurvivesShortRowsAndNeighbouringDividers`
- `LastPeriodHeightDeterminesWhetherTheThirdIsShared`
- `BottomFrameCannotAppendNotesToTheLastFullWidthLesson`
- `RecoveryKeepsFirstPeriodUpperPartAndBottomExtension`
- `SharedRecoveryTextIsClaimedOnceAndShownToBothClasses`
- `ShortBreaksPreserveExamAndReturnPeriodsInBothReaders`
- `ExamSpacerMustBeEmptyInBothReaders`
- `DistantReturnDatesCanShareTheirRowWithAClassHeading`
- `SegmentedKomaBandStopsBeforeTheSharedLessonDivider`
- `PartialSingleDayKomaBorderIsNotALesson`
- `ReturnCannotDropAnUnlabelledLessonBetweenBorders`
- `ThinStrokeUsesItsPrintedWidthAndStillRejectsCoveringInk`
- `DenseBottomRulesAreBoundedAndGridLookupsCanBeCancelled`
- `AdjacentThirdsTakePrecedenceOverADisplacedLine`
- `RecoveryBindsAMergedLowerPartToBothPeriodsOnly`
- `TimeAndNotesAboveTheFirstReturnClassAreOutsideTheLessons`
- `LongClassColumnDoesNotTurnTheFollowingFrameIntoLessons`
- `ShortBreakInTheSavedPdfSurvivesExtractionAndRecovery`
- `OffsetHalvesOfABrokenSideStillCloseTheMergedBottom`
- `RecoveryDoesNotClassifyAnEntireUpperTierAsNotes`

## [tests/Takupoke.Integration.Tests/RecoveryParityTests.cs](../../tests/Takupoke.Integration.Tests/RecoveryParityTests.cs)

- `ReadsOrRefusesAPageLikeTheOriginal`
- `RejectsEveryDamagedFactForTheSameReasons`
