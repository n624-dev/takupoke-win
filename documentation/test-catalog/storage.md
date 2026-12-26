# 暗号化DB・原子保存・設定・年度期限

対応関係・宣言名・実行方法のSHA-256：
`d4c2e5e26312d5f36e68613566ca47a70cb78accc284c3050df0efd75347ef03`

環境：Linux／Windows .NET（WinUI操作はWindows限定）

```bash
dotnet test tests/Takupoke.Core.Tests --configuration Release
dotnet test tests/Takupoke.Integration.Tests --configuration Release
```

## 変更時に確認するソース

- [src/Takupoke.Core/SchoolDataPeriod.cs](../../src/Takupoke.Core/SchoolDataPeriod.cs)
- [src/Takupoke.Infrastructure/Storage/DataCodec.cs](../../src/Takupoke.Infrastructure/Storage/DataCodec.cs)
- [src/Takupoke.Infrastructure/Storage/DataDirectory.cs](../../src/Takupoke.Infrastructure/Storage/DataDirectory.cs)
- [src/Takupoke.Infrastructure/Storage/EnvelopeCipher.cs](../../src/Takupoke.Infrastructure/Storage/EnvelopeCipher.cs)
- [src/Takupoke.Infrastructure/Storage/PreferencesStore.cs](../../src/Takupoke.Infrastructure/Storage/PreferencesStore.cs)
- [src/Takupoke.Infrastructure/Storage/PublicEventsStore.cs](../../src/Takupoke.Infrastructure/Storage/PublicEventsStore.cs)
- [src/Takupoke.Infrastructure/Storage/SchoolDataStore.cs](../../src/Takupoke.Infrastructure/Storage/SchoolDataStore.cs)
- [src/Takupoke.Infrastructure/Storage/StorageModels.cs](../../src/Takupoke.Infrastructure/Storage/StorageModels.cs)
- [src/Takupoke.Infrastructure/Storage/WindowsDpapiProtector.cs](../../src/Takupoke.Infrastructure/Storage/WindowsDpapiProtector.cs)
- [src/Takupoke.Win/ViewModels/AppViewModel.Recovery.cs](../../src/Takupoke.Win/ViewModels/AppViewModel.Recovery.cs)

## [tests/Takupoke.Core.Tests/SchoolDataPeriodTests.cs](../../tests/Takupoke.Core.Tests/SchoolDataPeriodTests.cs)

- `RetentionUsesJapanTimeAndSchoolYear`
- `MidnightAtOctoberBoundaryInvalidatesPreviousPeriod`
- `JanuaryDoesNotInvalidateOctoberPeriod`

## [tests/Takupoke.Integration.Tests/DataDirectoryTests.cs](../../tests/Takupoke.Integration.Tests/DataDirectoryTests.cs)

- `MigrationPreservesKeysEncryptedDataOriginalsAndPreferences`
- `ExistingDirectoriesAreNeverMergedOrOverwritten`
- `FailedMoveKeepsExistingDataUsableAndDoesNotOverwriteDestination`
- `EmptyLegacyDirectoryDoesNotHideCurrentData`

## [tests/Takupoke.Integration.Tests/PreferencesStoreTests.cs](../../tests/Takupoke.Integration.Tests/PreferencesStoreTests.cs)

- `DefaultRemovesSavedColorAndPreservesOtherPersonalSettings`
- `TheDisplayLanguageIsSavedOnlyWhenChosenAndReadBeforeTheFirstScreen`

## [tests/Takupoke.Integration.Tests/SchoolDataStoreTests.cs](../../tests/Takupoke.Integration.Tests/SchoolDataStoreTests.cs)

- `SchoolPayloadIsEncryptedAndSurvivesRestart`
- `PeriodRolloverClearsSchoolDataPreservesPreferencesAndRejectsOldLease`
- `LockPreventsReadsAndOldOperationsCannotResumeAfterUnlock`
- `ParseFailureKeepsNewSelectionAndLastSuccessfulAnalysisWithItsOwnOriginal`
- `CorruptDatabaseDoesNotGetReinitializedWithinCurrentPeriod`
- `MissingDatabaseDoesNotReinitializeOrDeleteRemainingKey`
- `CipherRejectsTamperingAndDifferentRecordPurpose`

## [tests/Takupoke.Integration.Tests/ChangeCorrectionTests.cs](../../tests/Takupoke.Integration.Tests/ChangeCorrectionTests.cs)

- `WithdrawingOrReplacingACorrectionRemovesItsOldSlotEvenWhileAnotherRowIsPending`
- `ConfirmedBlankOptionalHeadingKeepsCorrectionsOnReanalysis`
- `SavedCorrectionsPersistWithTheAnalysisAndSurviveRefreshReparseAndRestart`
- `AnUpdatedFileKeepsCorrectionsOfUnchangedRowsAndNeverRevivesAReplacedOne`
- `CorrectionsBelongToOneYearAndOnePath`
- `ExclusionsOfEarlierVersionsBecomeCorrectionsForTheirOwnFileOnly`
- `StaleOrUnsettledInputAndCancellationCannotSave`
- `ExcludingEveryChangeIsAConfirmedEmptyResultUntilTheFileChanges`
- `StorageFailureRollsBackCorrectionsAnalysisAndAttemptTogether`
- `PayloadsOfEarlierVersionsRemainReadableAndCorrectionsRoundTrip`

## [tests/Takupoke.Integration.Tests/AppLifecycleTests.cs](../../tests/Takupoke.Integration.Tests/AppLifecycleTests.cs)

- `HalfYearTickUpdatesOnlyUnreachableWeeks`
- `RetentionPauseRechecksWithoutActivationAndRespectsUserStop`
- `HomeBoundaryNotificationsDoNotReplaceTheTimetablePeriodicClock`
- `ProjectionOwnersReuseAcceptedInputsAndDiscardPrivateReferencesOnLock`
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
- `AcceptedNoticeWithFailedPendingSaveIsAcknowledgedOnRestartWithoutResending`
- `ActualRetentionChangeClearsOsHistoryAndOldPending`
- `RetentionClearStillRunsWhenTheOldOperationIsCancelledBeforeReload`
- `ActualSelectionHandlerPreservesRoundTripsDuringNotificationWaitAndRestart`
- `SelectionSaveFailureKeepsPreferencesAndCanBeRetriedAfterRebuildingTheControl`
- `CorruptRetentionSuspendsPrivateViewsWithoutClearingOsHistoryUntilConfirmedRecovery`
- `SelectedSpecialWithoutFirstAnalysisRequiresAttentionOnBothScheduleViews`

## [tests/Takupoke.Integration.Tests/RetentionRecoveryTests.cs](../../tests/Takupoke.Integration.Tests/RetentionRecoveryTests.cs)

- `CorruptMarkersBlockExistingLeasesAndExplicitRecoveryPreservesPublicAndPersonalFiles`
- `FailedResetKeepsQuarantinedMarkerAndCanResumeAfterRestart`
- `NormalMarkersLockedStateAndUnreadableMarkersCannotUseTheResetPath`

## [tests/Takupoke.Integration.Tests/SavedDataRecoveryTests.cs](../../tests/Takupoke.Integration.Tests/SavedDataRecoveryTests.cs)

- `DamagedStoreIsReplacedOnlyOnRequestAndItsFilesAreKeptUntilThePeriodEnds`
- `DataOfANewerVersionIsNotOfferedForAReset`
- `DamagedSelectionIsReportedKeepsEveryOriginalAndIsReplacedBySelectingAgain`
- `DamagedResultIsAnalyzedAgainAndADamagedOriginalIsReported`
- `UnexpectedParserFailureBelongsToThatFileOnly`
- `DamagedNotificationBaselineIsRebuiltSilentlyAndNotifiesTheNextChange`
- `OneFailingKindStaysPendingWithoutStoppingOrRepeatingTheOthers`
- `AcceptedLinksCanBeReadAgainEvenWhenTheirSavedFormExceedsTheResponseLimit`
- `LargestAcceptedEventListCanBeSavedAndReadAgain`
- `DamagedSettingsAreKeptBesideTheNewOnesAndUnreadableOnesAreNeverReset`
- `SignInDistinguishesAnUnreachableServerFromARejectedAccount`
- `SignInEndsAtItsDeadlineWhileTheAnswerTricklesAndAUserCancelStaysACancel`
- `BrowserAnswerAccessDeniedIsACancelAndForgedAnswersAreIgnored`

## [tests/Takupoke.Integration.Tests/AppLifecycleTests.Recovery.cs](../../tests/Takupoke.Integration.Tests/AppLifecycleTests.Recovery.cs)

- `EventsAndCountdownsWorkWhileTheSchoolDataIsDamagedAndRecoveryNeedsARequest`
- `OneDamagedEntryLeavesTheOtherMaterialsAndDataUsable`
- `FailedNotificationCheckAndCollectionDoNotHideLoadedData`
- `DamagedSettingsLeaveTheDataReadableAndAreResetOnlyOnRequest`
- `SettingsThatCannotBeReadNowAreNotOfferedForAReset`
