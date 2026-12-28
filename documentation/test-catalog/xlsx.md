# 時間割変更・曜日・行除外・原文保持

対応関係・宣言名・実行方法のSHA-256：
`af86f6632694d520da98fd766211cfbcc804267adfd5a488ce24a26bb340eeb8`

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

- `ReinstatedCorrectionCanBeRetainedAgainWhileAnotherRowIsPending`
- `OnlyThePeriodsStillWaitingForClassesKeepEarlierRows`
- `NewerEvidenceWinsAndNothingIsKeptAfterEveryTargetIsConfirmed`
- `ARowTheUserExcludedFromTheSameFileDoesNotComeBack`
- `AnUnreadablePeriodKeepsTheWholeGradeOfTheDayPending`
- `PendingDaysAreShownAndReachableOnlyWhileChangesAreIncluded`
- `AConfirmedChangeWinsOverAnEarlierResultInTheSamePeriod`
- `PendingRowCannotInheritAnOlderInterpretationOfTheSameFile`
- `WithdrawalsCompareCellsEvenWhenOriginalTextCollides`

## [tests/Takupoke.Integration.Tests/ChangeCorrectionTests.cs](../../tests/Takupoke.Integration.Tests/ChangeCorrectionTests.cs)

- `WithdrawingOrReplacingACorrectionRemovesItsOldSlotEvenWhileAnotherRowIsPending`
- `ConfirmedBlankOptionalHeadingKeepsCorrectionsOnReanalysis`
- `SavedCorrectionsPersistWithTheAnalysisAndSurviveRefreshReparseAndRestart`
- `AnUpdatedFileKeepsCorrectionsOfUnchangedRowsAndNeverRevivesAReplacedOne`
- `CorrectionsBelongToOneYearAndOnePath`
- `ExclusionsOfEarlierVersionsBecomeCorrectionsForTheirOwnFileOnly`
- `StaleOrUnsettledInputAndCancellationCannotSave`
- `RefreshAcceptsAnEmptyResultWhenOnlyPreviouslyExcludedRowsRemain`
- `ExcludingEveryChangeStillRequiresANonemptyWorkbook`
- `StorageFailureRollsBackCorrectionsAnalysisAndAttemptTogether`
- `PayloadsOfEarlierVersionsRemainReadableAndCorrectionsRoundTrip`
- `ProposedLayoutCannotRetireCorrectionsOrTrustAnOldReviewFlag`
- `MovingThePeriodHeadingCannotKeepAnUndonePeriod`
- `ReviewStateAloneInvalidatesBothSuccessAndFailure`
- `UpgradingUsesTheSavedWorkbookEvenIfTheProviderDisappeared`
- `CancelledCandidateNeverReplacesTheSelectionAfterRestart`
- `FailedDigestCheckPreservesTheLastAcquisitionAndSelection`
- `ReplacementWriteFailureRollsBackTheCandidateAndItsAttempt`
- `CancellationAfterCommitKeepsTheNewSelectionAndResultTogetherUntilThePeriodEnds`
- `LocalMigrationDropsTheOldExpansionOnlyForTheNewlyPendingRow`
- `LegacySkipsCannotApproveAProposedLayout`

## [tests/Takupoke.Integration.Tests/ChangeRowReaderTests.cs](../../tests/Takupoke.Integration.Tests/ChangeRowReaderTests.cs)

- `BulkEditWaitsForCurrentCheckAndPreservesNewerCorrections`
- `IdenticalWeekdayTailIsOneGroupAndEveryRowNeedsItsOwnDecision`
- `RowRangesListEachRowOnce`
- `CorrectedValuesReplaceTheWrittenOnesOnlyInTheResult`
- `ThePreviewLeavesOutRowsThatStillHaveAQuestion`
- `AnOlderCheckNeverSettlesNewerInput`
- `WeekdayOnlyFormulaIsInspectedWithoutEvaluationOrAutomaticSkipping`
- `AnUnreadableRowIsNamedAndCanBeExcluded`
- `ProblemsOfOneCellAreReportedThereInsteadOfRejectingTheFile`
- `AnotherSheetOrHeaderRowIsOnlyUsedAfterConfirmation`
- `ConfirmedDuplicateHeadingRestoresTheChosenRowAndItsEditsOnlyForTheSameFile`
- `AllRowIsNeverFilledFromTheClassesOfOtherRows`
- `UnreadableUpdateCellsDoNotCompeteOrHideWeekdayOnlyRows`
- `LateSheetAndHeaderReadsCannotReplaceTypingOrANewerRequest`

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
- `OnlyTheExactDateHeadingUsesThe1904Epoch`
- `CancellationStopsReading`
- `ZipBoundsApplyBeforeReadingDocumentParts`
- `WorkbookKindIsIndependentOfRemarksAndEscapesDecodeOnlyOnce`
- `WorkbookMakeupWithRemarksKeepsPriorityOverFollowingCancellation`
