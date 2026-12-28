# 時間割・授業名・時刻・日付

対応関係・宣言名・実行方法のSHA-256：
`92760c156a4c14dfb5d045c8a4e2f94392f874448067820b4f17abded8791f08`

環境：Linux／Windows .NET（WinUI操作はWindows限定）

```bash
dotnet test tests/Takupoke.Core.Tests --configuration Release
dotnet test tests/Takupoke.Integration.Tests --configuration Release
```

## 変更時に確認するソース

- [src/Takupoke.Core/ChangeComparison.cs](../../src/Takupoke.Core/ChangeComparison.cs)
- [src/Takupoke.Core/ClassSelection.cs](../../src/Takupoke.Core/ClassSelection.cs)
- [src/Takupoke.Core/HomeActivityClock.cs](../../src/Takupoke.Core/HomeActivityClock.cs)
- [src/Takupoke.Core/ScheduleModels.cs](../../src/Takupoke.Core/ScheduleModels.cs)
- [src/Takupoke.Core/SchedulePresentation.cs](../../src/Takupoke.Core/SchedulePresentation.cs)
- [src/Takupoke.Core/LessonVisibility.cs](../../src/Takupoke.Core/LessonVisibility.cs)
- [src/Takupoke.Core/ScheduleTimes.cs](../../src/Takupoke.Core/ScheduleTimes.cs)
- [src/Takupoke.Core/SchoolDate.cs](../../src/Takupoke.Core/SchoolDate.cs)
- [src/Takupoke.Core/TimetableEngine.cs](../../src/Takupoke.Core/TimetableEngine.cs)
- [src/Takupoke.Core/TimetablePeriods.cs](../../src/Takupoke.Core/TimetablePeriods.cs)
- [src/Takupoke.Core/TimetableEngine.Cards.cs](../../src/Takupoke.Core/TimetableEngine.Cards.cs)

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

## [tests/Takupoke.Core.Tests/ClockEvidenceTests.cs](../../tests/Takupoke.Core.Tests/ClockEvidenceTests.cs)

- `WholeReplacementKeepsRecordedContinuousClockWhilePartialChangesUsePeriodClocks`
- `WholeReplacementRequiresEveryApplicableDocumentToProvideTheSameRange`
- `NormalVisualMergesKeepBreaksAndLunchWithDefaultAndDateSpecificClocks`

## [tests/Takupoke.Core.Tests/HomeActivityClockTests.cs](../../tests/Takupoke.Core.Tests/HomeActivityClockTests.cs)

- `OnlyCardSetChangesTriggerRedrawIncludingSimultaneousEdges`
- `JapaneseMidnightAndNewlyConfiguredDayScheduleDoNotUseOldIntervals`
- `ClockRollbackForwardJumpReconfigureAndClearReevaluateActualActivity`
- `SameCardKeepsItsNormalBreakAndLunchInActivityRanges`

## [tests/Takupoke.Core.Tests/SchedulePresentationTests.cs](../../tests/Takupoke.Core.Tests/SchedulePresentationTests.cs)

- `ContextualInternationalChangesUseClassAndSchoolYearBeforeReplacingOrdinaryLessons`
- `DisjointChangeAppliesToItsOwnPeriodsAndFindsTheirOriginals`
- `HomeAlwaysIncludesChangesWhenWeekViewIsSetToNormal`
- `EmptyBeforeSubjectUsesOnlyNormalSourceNamesAndNeverSpecialsOrFullNames`
- `SpecialNamesUseMappingOnlyOnHomeWhileWeekAndDetailRetainPdfSpelling`
- `InternationalChangesAreFilteredFromListAsWellAsGrid`
- `HomeWeekContainsTodayOnWeekendWhileInitialWeekCanAdvance`
- `GridTransformsNeverChangeHomeTextOrPersistedSource`
- `ChangeCardKeepsLastUnambiguousShortSpellingWhenNoneFits`

## [tests/Takupoke.Core.Tests/LessonVisibilityTests.cs](../../tests/Takupoke.Core.Tests/LessonVisibilityTests.cs)

- `OnlyDefiniteOtherOptionsOfOnesOwnFirstYearClassesAreHidden`
- `HiddenChangesLeaveTheOriginalInBothViewsAndOtherClassesInTheList`
- `ExamsReturnsAndCountdownUseTheSameChoice`
- `UnconfirmedChangesCannotCarryOldElectiveVisibilityIntoAnotherChoice`
- `ChoosingAnotherOptionDoesNotAnnounceAFileChange`

## [tests/Takupoke.Core.Tests/TimetableEngineTests.cs](../../tests/Takupoke.Core.Tests/TimetableEngineTests.cs)

- `MergedSourceNamesEachPeriodOnlyWhenItsNotesDiffer`
- `PersonalGridUsesLocalClocksBeforeBorrowingAndKeepsNeighbouringLessons`
- `ProjectionMemoIsScopedToItsEngineAndEvictionRetainsExactResults`
- `ChangeAndMakeupMergesRespectBreaksAndLunch`
- `IndependentSpecialCellsKeepTheirGapWhenVisuallyMerged`
- `HiddenSpecialDoesNotRemoveTheVisibleCommonClock`
- `ChangeClockIsUnknownWhenOneRequiredSpecialKindIsMissing`
- `OverlappingSpecialCardsKeepIndividualTimesAndProgressWhileCommonAndChangeRemainAmbiguous`
- `AChangeTakesNoTimeFromOneOfTwoMaterialsThatDisagree`
- `MergedSpecialCardsUseOnlyTheirOwnSourceAndNeverBorrowMissingTimes`
- `AdjacentIdenticalLessonsMergeWithoutChangingInput`
- `ParallelLessonsRemainInSeparateLanes`
- `LastMakeupWinsAndAllOriginalsRemainInDetails`
- `ReadablePeriodsUpToTwelveApplyToTheirSlots`
- `LaterPeriodsExtendTheGridWithoutInventingAClock`
- `ChangesAreListedByDateThenPeriodNumber`
- `DisjointChangeFormsOneCardPerRangeWithSeparateClocks`
- `ApiNoClassSuppressesNormalLessonsButKeepsMakeup`
- `MissingExamNeverBorrowsNormalLessonOrClock`
- `ExamAndReturnOverlapWithoutLosingEitherLesson`
- `NormalModeStillUsesSpecialsButIgnoresChanges`
- `InternationalStudentFilterUsesPrefix`
- `HiddenInternationalChangesKeepOrdinaryAndSpecialLessonsIncludingSaturday`
- `InProgressIncludesStartAndExcludesEnd`
- `CancellationIsNeverInProgress`
- `UnknownTermAndOutOfTermNeverLeakNormalLessons`
- `ReturnUsesDedicatedClockOnlyOnFirstDate`
- `FixedClassSelectionAllowsOnlyFirstYearPairing`
- `SemesterBoundsAllowTheWeekOverlappingOctoberFirst`
- `ReplacedMergedSpecialUsesVerifiedClocksForRemainingFragments`
- `ConflictingOverridesWarnAndUseRealWeekdayWithoutLosingOtherTags`
- `LegacyReturnRangeRemainsVerbatimButUnknownColumnDateCannotSupplyPeriodClocks`
- `EmptySupplementaryDayNeedsBothSourcesAndDiffersFromConfirmedTimeOff`
