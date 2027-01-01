# 通知の件名と本文・差分・実配信

対応関係・宣言名・実行方法のSHA-256：
`90f6fbbf2042b729ef234affbf046eb89b03bca17491f1f2ab325c47dc9cf361`

環境：Linux／Windows .NET（WinUI操作はWindows限定）

```bash
dotnet test tests/Takupoke.Core.Tests --configuration Release
dotnet test tests/Takupoke.Integration.Tests --configuration Release
dotnet test tests/Takupoke.Platform.Tests --configuration Release
```

## 変更時に確認するソース

- [src/Takupoke.Core/NotificationDiff.cs](../../src/Takupoke.Core/NotificationDiff.cs)
- [src/Takupoke.Infrastructure/Notifications/NotificationCoordinator.cs](../../src/Takupoke.Infrastructure/Notifications/NotificationCoordinator.cs)
- [tests/Takupoke.Platform.Tests/Takupoke.Platform.Tests.csproj](../../tests/Takupoke.Platform.Tests/Takupoke.Platform.Tests.csproj)
- [tests/Takupoke.Platform.Tests/NotificationApiFakes.cs](../../tests/Takupoke.Platform.Tests/NotificationApiFakes.cs)
- [src/Takupoke.Win/Platform/WindowsNotifications.cs](../../src/Takupoke.Win/Platform/WindowsNotifications.cs)
- [src/Takupoke.Core/ScheduleNotice.cs](../../src/Takupoke.Core/ScheduleNotice.cs)
- [src/Takupoke.Win/ViewModels/AppViewModel.Notice.cs](../../src/Takupoke.Win/ViewModels/AppViewModel.Notice.cs)
- [src/Takupoke.Core/ChangeNoticeEvidence.cs](../../src/Takupoke.Core/ChangeNoticeEvidence.cs)

## [tests/Takupoke.Core.Tests/NotificationDiffTests.cs](../../tests/Takupoke.Core.Tests/NotificationDiffTests.cs)

- `InitialImportSavesBaselineWithoutNotification`
- `SavingACorrectionIsNoNewsAndDropsOnlyTheUnsentNoticeAboutTheReplacedRow`
- `ANewFileAnnouncesOnlyWhatTheSchoolChanged`
- `ARowTheUserTookBackIsNotAnnouncedAsRemoved`
- `ChangesHiddenFromTheTimetableAreNotAnnouncedAndSettingsAloneNeverAnnounceThem`
- `NewNameRulesNeitherAnnounceUnchangedRowsNorTrustVisibilityJudgedByTheOldOnes`
- `AnUnsentNoticeIsJudgedAgainByWhatIsShownNow`
- `ABaselineSavedBeforeVisibilityWasRecordedStillAnnouncesWithdrawals`
- `AWholeSemesterOfConnectedRowsIsCountedQuickly`
- `ReorderingDuplicatesAndClassSelectionAloneDoNotNotify`
- `ChangedSameSlotCountsOnceAndIgnoresPastOrOtherClasses`
- `OnlySuccessfulSpecialAnalysisDigestsAreComparedAndDisabledKindsClearPending`
- `PendingChangesAreFilteredByCurrentClassesAndDateWithoutChangingTheStableOsTag`
- `LegacyChangeNoticeIsDiscardedButComparisonBaselineRemainsUsable`
- `UnsentSlotsAccumulateWithoutCountingRepeatedUpdatesToTheSameSlotTwice`
- `PartialStartupPreservesPersistedPendingButConfirmedAbsenceInvalidatesIt`
- `OneWorkbookRowForSeveralClassesCountsAsOneChange`
- `UnconfirmedPlacesAndRowsKeptFromAnEarlierFileDoNotNotify`
- `AnAppUpdateThatReadsTheSameFileDifferentlyDoesNotNotify`
- `SameSlotWithdrawalsKeepTheirTargetsAndRetryTagInEitherOrder`

## [tests/Takupoke.Integration.Tests/NotificationCoordinatorTests.cs](../../tests/Takupoke.Integration.Tests/NotificationCoordinatorTests.cs)

- `UpdatesWhileUnregisteredAreAnnouncedOnlyForKindsThatStayedEnabled`
- `DisablingNotificationsDuringRegistrationFailureDropsOnlyDisabledPendingKinds`
- `UnreadablePermissionPreservesHistoryAndPendingUntilTheNextCheck`
- `FailedUpdatesRetryOncePerFileAcrossRestartAndSkipMutedFiles`
- `EarlierNotificationRecordsDoNotAnnounceTheSameFile`
- `UpgradeDoesNotAnnounceAFailedSelectionAlreadyOnDisk`
- `PendingRowsFollowTheDayAndClassAndSurviveOtherReadableFiles`
- `DifferentWithdrawalsAndReissuedPdfsGetFreshWindowsTags`
- `NewDeliveryTagsSurviveAnInterruptionBeforeAcknowledgement`
- `UnrelatedUpdatesRetainPendingTargetsAndTheSameOsTagAcrossRestart`
- `FirstImportAndClassSwitchDoNotNotifyButChangedSelectedSlotDoes`
- `FailedSendSurvivesStoreRestartAndIsSentOnlyOnce`
- `PreviouslyAcceptedOsNoticeIsAcknowledgedWithoutResending`
- `OsPermissionDisabledUpdatesBaselineAndClearsPendingAndDelivered`
- `CancellationAfterOsAcceptsDoesNotLeaveNoticePending`
- `FailedChangeSendIsDiscardedAfterClassSwitchOrTheTargetDayPasses`
- `AVisibleChangeIsSentWithItsDaysAndAHiddenOneIsNot`
- `RemovingASpecialMaterialWithdrawsItsDeliveredNotice`
- `RetryRecountsOnlyRemainingSelectedSlotsAndUsesTheOriginalOsTag`
- `LegacyChangeNoticeWithoutTargetsIsDiscardedAndDoesNotBreakNewNotifications`
- `FailedSpecialPdfNoticeRemainsEligibleAfterClassAndDayChanges`
- `PersistedThreeKindPendingSurvivesEveryPartialLoadOrderWithoutStaleDelivery`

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

## [tests/Takupoke.Platform.Tests/WindowsNotificationsTests.cs](../../tests/Takupoke.Platform.Tests/WindowsNotificationsTests.cs)

- `FailedRegistrationRecoversOnceAfterCooldownAndStopsAtDisposal`
- `ADeliveredNoticeCarriesItsTargetBackWhenItIsOpened`
- `NotificationTitleAndBodyIdentifyTheUpdate`
- `RealDeliverySuccessRemainsInStatusWhileTheOsSettingIsReadAgain`
- `DeliveryRejectionOrExceptionIsDisplayedAndSuccessReplacesIt`
- `UnsupportedAndFailedRegistrationStayVisibleAndCannotDeliver`
- `SettingReadFailureAndCancellationKeepTheirOwnFailureBehavior`

## [tests/Takupoke.Core.Tests/ScheduleNoticeTests.cs](../../tests/Takupoke.Core.Tests/ScheduleNoticeTests.cs)

- `TheAnnouncedDayIsUsedOnlyForTheSameFileAndSettings`
- `SelectionDependsOnEverySettingButNotOnTheOrderOfClasses`
- `ArgumentsReturnUnchangedAndStayWellInsideTheWindowsLimit`
- `OldAndDamagedArgumentsNeverInventATarget`

## [tests/Takupoke.Integration.Tests/AppLifecycleTests.Notice.cs](../../tests/Takupoke.Integration.Tests/AppLifecycleTests.Notice.cs)

- `SpecialNoticeSkipsHiddenWeeks`
- `ANoticeThatStartsTheAppOpensItsWeekOnceTheSavedDataIsLoaded`
- `RemovingAnOptionalMaterialDeletesItsSavedDataAndNoticeButNotTheFile`
- `APastSchoolYearIsCheckedOnlyOnRequest`
