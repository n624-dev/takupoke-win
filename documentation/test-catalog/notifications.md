# 通知・差分・実配信

対応関係・宣言名・実行方法のSHA-256：
`c6f45f1fdb918e13fb3514ffee84d92dad1e1ff637f200624aafb1a015c73d89`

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

## [tests/Takupoke.Integration.Tests/NotificationCoordinatorTests.cs](../../tests/Takupoke.Integration.Tests/NotificationCoordinatorTests.cs)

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

## [tests/Takupoke.Platform.Tests/WindowsNotificationsTests.cs](../../tests/Takupoke.Platform.Tests/WindowsNotificationsTests.cs)

- `ADeliveredNoticeCarriesItsTargetBackWhenItIsOpened`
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

- `ANoticeThatStartsTheAppOpensItsWeekOnceTheSavedDataIsLoaded`
- `RemovingAnOptionalMaterialDeletesItsSavedDataAndNoticeButNotTheFile`
- `APastSchoolYearIsCheckedOnlyOnRequest`
