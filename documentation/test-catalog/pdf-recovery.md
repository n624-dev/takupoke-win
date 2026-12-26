# PDFの復旧・原文検証・採用

対応関係・宣言名・実行方法のSHA-256：
`1a1146c5f093e1306cfc1a8a6387998482deb5b93f7d6b059f1fbc2a2308d81f`

環境：Linux／Windows .NET（WinUI操作はWindows限定）

```bash
dotnet test tests/Takupoke.Core.Tests --configuration Release
dotnet test tests/Takupoke.Integration.Tests --configuration Release
```

## 変更時に確認するソース

- [src/Takupoke.Infrastructure/Materials/MaterialCoordinator.Recovery.cs](../../src/Takupoke.Infrastructure/Materials/MaterialCoordinator.Recovery.cs)
- [tests/Takupoke.Integration.Tests/fixtures/fictional-recovery-v2.json](../../tests/Takupoke.Integration.Tests/fixtures/fictional-recovery-v2.json)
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
- `PublishedRecoveryFingerprintsSurviveDecoding`
- `RecoveryOnlyUpgradeReadsTheLocalCopyBeforeContactingTheProvider`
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
- `MissingFirstPeriodRuleKeepsTheUpperLessonInBothReaders`
- `OffsetRulesCannotSilentlyDiscardAnAnnotationShapedLesson`
- `DayTotalsBelowTheCommonBottomStayOutsideBothTimetables`
- `MajorityThirdsKeepTheSharedLessonInBothReaders`
- `ReturnDatesUseThePrintedDayDividers`
- `PaddedDateHeadingsAgreeInBothReaders`
- `ReturnNotesDistinguishDecemberFromNumberedOrPaddedFebruary`
- `ReturnNoteCoversEveryOrdinaryColumn`
- `ReturnClocksFollowTheFirstPrintedColumnAfterRecovery`
- `SteppedKomaRulesUseEachPeriodsOwnTop`
- `WideDayGapsStillBoundADividedReturnClass`
- `MissingReturnSeparatorIsAllowedOnlyAcrossEmptyCells`
- `BoxedReturnNoteNeedsItsOwnClassColumnLabel`
- `SteppedExamHeadingKeepsTheFirstDateInBothReaders`
- `SpecialCellTextDoesNotAllocateAPageSizedSortPerCell`

## [tests/Takupoke.Integration.Tests/RecoveryParityTests.cs](../../tests/Takupoke.Integration.Tests/RecoveryParityTests.cs)

- `ReadsOrRefusesAPageLikeTheOriginal`
- `RejectsEveryDamagedFactForTheSameReasons`
