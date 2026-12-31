# 原本取得・更新・保存・監視

対応関係・宣言名・実行方法のSHA-256：
`c74f6987136fd0fe56d93b04a7c58b5c362beb05ee5ec223998919e3e89ec6cf`

環境：Linux／Windows .NET（WinUI操作はWindows限定）

```bash
dotnet test tests/Takupoke.Core.Tests --configuration Release
dotnet test tests/Takupoke.Integration.Tests --configuration Release
```

## 変更時に確認するソース

- [src/Takupoke.Infrastructure/Materials/FileSourceReader.cs](../../src/Takupoke.Infrastructure/Materials/FileSourceReader.cs)
- [src/Takupoke.Infrastructure/Materials/MaterialCoordinator.ChangeRows.cs](../../src/Takupoke.Infrastructure/Materials/MaterialCoordinator.ChangeRows.cs)
- [src/Takupoke.Infrastructure/Materials/MaterialCoordinator.cs](../../src/Takupoke.Infrastructure/Materials/MaterialCoordinator.cs)
- [src/Takupoke.Infrastructure/Materials/SourceWatcher.cs](../../src/Takupoke.Infrastructure/Materials/SourceWatcher.cs)
- [tests/Takupoke.Integration.Tests/Takupoke.Integration.Tests.csproj](../../tests/Takupoke.Integration.Tests/Takupoke.Integration.Tests.csproj)
- [src/Takupoke.Win/Platform/WindowsFileIdentity.cs](../../src/Takupoke.Win/Platform/WindowsFileIdentity.cs)
- [src/Takupoke.Win/ViewModels/AppViewModel.FileRetry.cs](../../src/Takupoke.Win/ViewModels/AppViewModel.FileRetry.cs)
- [tests/Takupoke.Integration.Tests/UiThreadAttribute.cs](../../tests/Takupoke.Integration.Tests/UiThreadAttribute.cs)

## [tests/Takupoke.Integration.Tests/FileReadResponsivenessTests.cs](../../tests/Takupoke.Integration.Tests/FileReadResponsivenessTests.cs)

- `OpeningAFileProviderCannotBlockTheCallingUiThread`

## [tests/Takupoke.Integration.Tests/MaterialCoordinatorTests.cs](../../tests/Takupoke.Integration.Tests/MaterialCoordinatorTests.cs)

- `ReturningToAcceptedYearClearsAnObsoleteParseAttemptWhenReusingTheCache`
- `OldUnknownAllFailureIsReparsedFromTheSavedWorkbookWithoutItsProvider`
- `UnconfirmedAllKeepsTheEarlierRowsOfItsPlaceUntilTheFileConfirmsThem`
- `DeletedOriginalReportsUnavailableAndKeepsAcceptedDataAndSavedCopy`
- `ChangedButInvalidXlsxRetainsPreviousAcceptedAnalysisAndBothOriginals`
- `CachedPdfFailureKeepsTheInitialExplanationAcrossRefreshAndRestart`
- `FirstSelectionAndOriginalSurviveRestartWhenPdfCannotBeParsed`
- `SamePathReplacementWithIdenticalBytesRetainsAnalysisAndRefreshesIdentity`
- `SamePathAtomicReplacementWithChangedBytesParsesAndSurvivesRestart`
- `ReplacementDuringCurrentReadIsRejectedAndKeepsPreviousSourceAndAnalysis`
- `OpeningTheEditorChangesNoSavedResult`
- `WrongExtensionAndExcelTemporaryFilesCannotReplaceSelection`
- `InvalidYearCannotReplaceAcceptedDatesAndFreshnessChecksConfiguredYear`

## [tests/Takupoke.Integration.Tests/SourceWatcherTests.cs](../../tests/Takupoke.Integration.Tests/SourceWatcherTests.cs)

- `ReplacingTheSameSourcePreservesAnAlreadyPendingRefresh`
- `UnavailableFolderDoesNotPreventOtherSelectedFilesFromReportingUpdates`
- `SameSourceIsRegisteredAgainAfterMissingFolderRecovers`
- `CancelledDebounceCannotStartANewReadAfterResume`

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

## [tests/Takupoke.Integration.Tests/WindowsSourceRefreshTests.cs](../../tests/Takupoke.Integration.Tests/WindowsSourceRefreshTests.cs)

- `AtomicReplacementUsesNewNativeFileIdAndRefreshesWithoutReselection`

## [tests/Takupoke.Integration.Tests/AppLifecycleTests.cs](../../tests/Takupoke.Integration.Tests/AppLifecycleTests.cs)

- `HalfYearTickUpdatesOnlyUnreachableWeeks`
- `RetentionPauseRechecksWithoutActivationAndRespectsUserStop`
- `HomeBoundaryNotificationsDoNotReplaceTheTimetablePeriodicClock`
- `ProjectionOwnersReuseAcceptedInputsAndDiscardPrivateReferencesOnLock`
- `ArtChangesDiscardOnlyTheAffectedTimetableProjection`
- `LinkNavigationCoalescesAndCachedChecksAvoidBusyAndRedrawWithoutHidingErrorsOrRetention`
- `InstalledLinkRevisionChangeInvalidatesNavigationCache`
- `EventMetadataDoesNotOwnBusyAndConcurrentCallersShareOneActualRequest`
- `DelayedMetadataForOldEventBytesCannotOverrideNewSnapshot`
- `UnrelatedEventFetchKeepsWarningsGeneratedByRealApiAndSourceChecks`
- `IncompatibleLinksCacheStillDisplaysIndependentSavedLessons`
- `EventDirectoryEnumerationFailureDoesNotHideLessonsAndCanBeRetried`
- `ActualNotificationToggleKeepsTheLastEditDuringAnEarlierSave`
- `CompletingAnEarlierYearSaveKeepsANewerUnsubmittedDraft`
- `StartupRegistrationRollsBackIfThePreferenceFileCannotBeSaved`
- `StartupFailureRestoresTheOldStateOrRetainsAnExplicitWarning`
- `FailedYearSaveKeepsItsDraftAndSuccessfulUnchangedSaveClearsIt`
- `UnlockDuringUnfinishedReadReloadsAfterCancellationWithEitherTraySetting`
- `FinishingBeforeUnlockAndRemainingLockedNeverApplyTheCancelledSnapshot`
- `UserStopSurvivesUnlockUntilTheAppReturns`
- `UserStopSurvivesSleepUntilAnExplicitActionResumesChecks`
- `ExplicitStopDiscardsTheQueuedUnlockRefreshUntilExplicitResume`
- `QueuedUnlockUsesTheNewRetentionLeaseAndKeepsTheOriginalFile`
- `SamePeriodStartupReconcilesPendingWithoutClearingAcceptedOsHistory`
- `RegistrationFailureKeepsExamBaselineAndRecoveryNotifiesOnce`
- `EnablingExamNotificationsRecoversRegistrationWithoutReplayingDisabledUpdates`
- `RemovingExamDuringRegistrationFailureDropsBaselineAndPendingNotice`
- `ClosingWithRegistrationPendingStopsRetries`
- `AcceptedNoticeWithFailedPendingSaveIsAcknowledgedOnRestartWithoutResending`
- `ActualRetentionChangeClearsOsHistoryAndOldPending`
- `UnansweredNotificationRemovalDoesNotBlockTheNewTerm`
- `RetentionClearStillRunsWhenTheOldOperationIsCancelledBeforeReload`
- `ActualSelectionHandlerPreservesRoundTripsDuringNotificationWaitAndRestart`
- `SelectionSaveFailureKeepsPreferencesAndCanBeRetriedAfterRebuildingTheControl`
- `CorruptRetentionSuspendsPrivateViewsWithoutClearingOsHistoryUntilConfirmedRecovery`
- `SelectedSpecialWithoutFirstAnalysisRequiresAttentionOnBothScheduleViews`
- `PastEventYearsStayOutOfAutomaticChecks`
- `SchoolYearSaveUsesTheParserRulesBeforeChangingPreferences`
- `OfflineNotificationsRespectRegistrationPermissionAndWindowsTagLength`

## [tests/Takupoke.Integration.Tests/AppLifecycleTests.Notice.cs](../../tests/Takupoke.Integration.Tests/AppLifecycleTests.Notice.cs)

- `SpecialNoticeSkipsHiddenWeeks`
- `ANoticeThatStartsTheAppOpensItsWeekOnceTheSavedDataIsLoaded`
- `RemovingAnOptionalMaterialDeletesItsSavedDataAndNoticeButNotTheFile`
- `APastSchoolYearIsCheckedOnlyOnRequest`

## [tests/Takupoke.Integration.Tests/SavedDataRecoveryTests.cs](../../tests/Takupoke.Integration.Tests/SavedDataRecoveryTests.cs)

- `FirstSetupIsResumableBeforeAnyOtherPreferenceIsChanged`
- `SetupRestoresEveryStepAndClearsOnlyProgressOnFinish`
- `DamagedStoreIsReplacedOnlyOnRequestAndItsFilesAreKeptUntilThePeriodEnds`
- `DataOfANewerVersionIsNotOfferedForAReset`
- `DamagedSelectionIsReportedKeepsEveryOriginalAndIsReplacedBySelectingAgain`
- `DamagedResultIsAnalyzedAgainAndADamagedOriginalIsReported`
- `NullRowInCachedAnalysisIsRebuiltFromTheWorkbook`
- `UnexpectedParserFailureBelongsToThatFileOnly`
- `DamagedNotificationBaselineIsRebuiltSilentlyAndNotifiesTheNextChange`
- `OneFailingKindStaysPendingWithoutStoppingOrRepeatingTheOthers`
- `AcceptedLinksCanBeReadAgainEvenWhenTheirSavedFormExceedsTheResponseLimit`
- `LargestAcceptedEventListCanBeSavedAndReadAgain`
- `DamagedSettingsAreKeptBesideTheNewOnesAndUnreadableOnesAreNeverReset`
- `SignInDistinguishesAnUnreachableServerFromARejectedAccount`
- `SignInEndsAtItsDeadlineWhileTheAnswerTricklesAndAUserCancelStaysACancel`
- `BrowserAnswerAccessDeniedIsACancelAndForgedAnswersAreIgnored`

## [tests/Takupoke.Integration.Tests/AppLifecycleTests.FollowUps.cs](../../tests/Takupoke.Integration.Tests/AppLifecycleTests.FollowUps.cs)

- `AFileInUseIsReadAgainAtMostTwice`
- `AMissingFileOrAStoppedCheckIsNotReadAgain`
- `TheLastComparisonWithTheDistributedDataSurvivesARestart`
- `OnlyLessonTimesStartAuthentication`
- `PublicChecksAndFooterExpiryKeepAccountFailureUntilTheNextDownload`
- `ALongTimeWithoutAnEventCheckIsNoticedAcrossRestarts`
- `DamagedClassOriginsAreReplacedOnlyByANewChoiceAndKeptAside`
- `IndividualStopCancelsItsRetryAndAReplacementIsNotReadTwice`
