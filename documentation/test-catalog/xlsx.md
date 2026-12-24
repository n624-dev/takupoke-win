# 時間割変更・曜日・行除外・原文保持

対応関係・宣言名・実行方法のSHA-256：
`0e25116f39c1c9ddd8d838dd36e897b76fbafa9140f9f73209240b7500eb7d53`

環境：Linux／Windows .NET（WinUI操作はWindows限定）

```bash
dotnet test tests/Takupoke.Core.Tests --configuration Release
dotnet test tests/Takupoke.Integration.Tests --configuration Release
```

## 変更時に確認するソース

- [src/Takupoke.Core/ChangeNormalizer.cs](../../src/Takupoke.Core/ChangeNormalizer.cs)
- [src/Takupoke.Core/ChangeTargets.cs](../../src/Takupoke.Core/ChangeTargets.cs)
- [src/Takupoke.Core/ChangeTimestamp.cs](../../src/Takupoke.Core/ChangeTimestamp.cs)
- [src/Takupoke.Core/ClassCatalog.cs](../../src/Takupoke.Core/ClassCatalog.cs)
- [src/Takupoke.Infrastructure/Parsing/XlsxChangeReader.Cells.cs](../../src/Takupoke.Infrastructure/Parsing/XlsxChangeReader.Cells.cs)
- [src/Takupoke.Infrastructure/Parsing/XlsxChangeReader.Editing.cs](../../src/Takupoke.Infrastructure/Parsing/XlsxChangeReader.Editing.cs)
- [src/Takupoke.Infrastructure/Parsing/XlsxChangeReader.cs](../../src/Takupoke.Infrastructure/Parsing/XlsxChangeReader.cs)
- [src/Takupoke.Infrastructure/Storage/ChangeRowSkipConsent.cs](../../src/Takupoke.Infrastructure/Storage/ChangeRowSkipConsent.cs)
- [tests/Takupoke.Core.Tests/fixtures/grade-targets.json](../../tests/Takupoke.Core.Tests/fixtures/grade-targets.json)
- [tests/Takupoke.Core.Tests/fixtures/normalization.json](../../tests/Takupoke.Core.Tests/fixtures/normalization.json)
- [tests/shared/FictionalChangeWorkbook.cs](../../tests/shared/FictionalChangeWorkbook.cs)
- [src/Takupoke.Core/ChangeEdits.cs](../../src/Takupoke.Core/ChangeEdits.cs)
- [src/Takupoke.Core/ChangeEditTable.Review.cs](../../src/Takupoke.Core/ChangeEditTable.Review.cs)
- [src/Takupoke.Core/ChangeEditorDraft.cs](../../src/Takupoke.Core/ChangeEditorDraft.cs)
- [src/Takupoke.Core/ChangeWorkbookReview.cs](../../src/Takupoke.Core/ChangeWorkbookReview.cs)

## [tests/Takupoke.Core.Tests/ChangeNormalizerTests.cs](../../tests/Takupoke.Core.Tests/ChangeNormalizerTests.cs)

- `MatchesSharedIosAndReferenceFixtures`
- `MissingYearsUseSchoolYear`
- `RejectsUnconfirmedDates`
- `AliasColumnsUseTheFilledColumnAndRejectDisagreement`
- `AllTargetsMatchTheFixtureSharedWithIos`
- `AllNeverUsesClassesOfOtherRowsAndKeepsConfirmedRows`
- `OneRowForSeveralClassesKeepsItsRowAndTargets`
- `ReasonAndUpdateAreSeparatedWithoutLosingTheNote`
- `UpdateTimesUseJapanTime`
- `ExcelSerialsAroundTheNonexistentLeapDay`

## [tests/Takupoke.Core.Tests/ChangeTargetsTests.cs](../../tests/Takupoke.Core.Tests/ChangeTargetsTests.cs)

- `OnlyThePeriodsStillWaitingForClassesKeepEarlierRows`
- `NewerEvidenceWinsAndNothingIsKeptAfterEveryTargetIsConfirmed`
- `ARowTheUserExcludedFromTheSameFileDoesNotComeBack`
- `AnUnreadablePeriodKeepsTheWholeGradeOfTheDayPending`
- `PendingDaysAreShownAndReachableOnlyWhileChangesAreIncluded`
- `AConfirmedChangeWinsOverAnEarlierResultInTheSamePeriod`

## [tests/Takupoke.Integration.Tests/ChangeCorrectionTests.cs](../../tests/Takupoke.Integration.Tests/ChangeCorrectionTests.cs)

- `SavedCorrectionsPersistWithTheAnalysisAndSurviveRefreshReparseAndRestart`
- `AnUpdatedFileKeepsCorrectionsOfUnchangedRowsAndNeverRevivesAReplacedOne`
- `CorrectionsBelongToOneYearAndOnePath`
- `ExclusionsOfEarlierVersionsBecomeCorrectionsForTheirOwnFileOnly`
- `StaleOrUnsettledInputAndCancellationCannotSave`
- `ExcludingEveryChangeIsAConfirmedEmptyResultUntilTheFileChanges`
- `StorageFailureRollsBackCorrectionsAnalysisAndAttemptTogether`
- `PayloadsOfEarlierVersionsRemainReadableAndCorrectionsRoundTrip`

## [tests/Takupoke.Integration.Tests/ChangeRowReaderTests.cs](../../tests/Takupoke.Integration.Tests/ChangeRowReaderTests.cs)

- `IdenticalWeekdayTailIsOneGroupAndEveryRowNeedsItsOwnDecision`
- `RowRangesListEachRowOnce`
- `CorrectedValuesReplaceTheWrittenOnesOnlyInTheResult`
- `ThePreviewLeavesOutRowsThatStillHaveAQuestion`
- `AnOlderCheckNeverSettlesNewerInput`
- `WeekdayOnlyFormulaIsInspectedWithoutEvaluationOrAutomaticSkipping`
- `AnUnreadableRowIsNamedAndCanBeExcluded`
- `ProblemsOfOneCellAreReportedThereInsteadOfRejectingTheFile`
- `AnotherSheetOrHeaderRowIsOnlyUsedAfterConfirmation`
- `AllRowIsNeverFilledFromTheClassesOfOtherRows`

## [tests/Takupoke.Integration.Tests/XlsxChangeReaderTests.cs](../../tests/Takupoke.Integration.Tests/XlsxChangeReaderTests.cs)

- `LeadingZeroGradesFromWorkbookRemainSelectableAndLeaveAllUnconfirmed`
- `TypedIsoDateCellsKeepTheirWrittenCalendarDay`
- `InvalidTypedDatesRemainRejected`
- `Utf8BomAtTheStartOfXmlDoesNotChangeLessons`
- `CachedStringWeekdaysDecodeSpreadsheetEscapesOnce`
- `PlainStringCellsDecodeEscapesWithoutRecursingOrRepairingSurrogates`
- `ReadsRealOoxmlStructureAndKeepsSourceText`
- `ValidWeekdayFormulaUsesSavedValueWithoutEvaluation`
- `FormulaWarningsAreAvailableForPreviewButCannotBeAccepted`
- `RejectsFormulaInSubjectColumn`
- `ValuesFilledByAnotherCellsFormulaAreNotAcceptedAsWritten`
- `AFormulaRangeThatCannotBeConfirmedRejectsTheWorkbook`
- `ACalculatedUpdateTimeIsLeftUnreadWithoutRejectingTheChange`
- `RejectsUnsupportedOrAmbiguousStructures`
- `DayNumbersFollowTheDateSystemOfTheWorkbook`
- `CancellationStopsReading`
- `ZipBoundsApplyBeforeReadingDocumentParts`
- `WorkbookKindIsIndependentOfRemarksAndEscapesDecodeOnlyOnce`
- `WorkbookMakeupWithRemarksKeepsPriorityOverFollowingCancellation`
