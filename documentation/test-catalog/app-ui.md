# WinUIの表示と操作・リンクの列とTab順・設定とステータス・使い方とアプリ情報・ファイルとPDFの復旧・時間割の右ペインと変更のプレビュー・行選択・再起動

対応関係・宣言名・実行方法のSHA-256：
`505efb3b4bb837f26c0ddc7b91f8fcc43abd7b31d342c9f2e2255bed66d7f31a`

環境：Windows WinUI x64。Linuxクロスビルドは操作成功に数えない

```bash
./tests/Takupoke.Win.UITests/startup-smoke.ps1
```

## 変更時に確認するソース

- [scripts/ui-typecheck/Takupoke.Win.TypeCheck.csproj](../../scripts/ui-typecheck/Takupoke.Win.TypeCheck.csproj)
- [scripts/ui-typecheck/generate-partials.py](../../scripts/ui-typecheck/generate-partials.py)
- [src/Takupoke.Win/App.xaml](../../src/Takupoke.Win/App.xaml)
- [src/Takupoke.Win/App.xaml.cs](../../src/Takupoke.Win/App.xaml.cs)
- [src/Takupoke.Win/Assets/FluentIcons.xaml](../../src/Takupoke.Win/Assets/FluentIcons.xaml)
- [src/Takupoke.Win/Assets/FluentIcons/SOURCE.json](../../src/Takupoke.Win/Assets/FluentIcons/SOURCE.json)
- [src/Takupoke.Win/MainWindow.Analysis.cs](../../src/Takupoke.Win/MainWindow.Analysis.cs)
- [src/Takupoke.Win/MainWindow.ChangeEditor.cs](../../src/Takupoke.Win/MainWindow.ChangeEditor.cs)
- [src/Takupoke.Win/MainWindow.Changes.cs](../../src/Takupoke.Win/MainWindow.Changes.cs)
- [src/Takupoke.Win/MainWindow.Contrast.cs](../../src/Takupoke.Win/MainWindow.Contrast.cs)
- [src/Takupoke.Win/MainWindow.Data.cs](../../src/Takupoke.Win/MainWindow.Data.cs)
- [src/Takupoke.Win/MainWindow.Documents.cs](../../src/Takupoke.Win/MainWindow.Documents.cs)
- [src/Takupoke.Win/MainWindow.Home.cs](../../src/Takupoke.Win/MainWindow.Home.cs)
- [src/Takupoke.Win/MainWindow.Links.cs](../../src/Takupoke.Win/MainWindow.Links.cs)
- [src/Takupoke.Win/MainWindow.PopupRendering.cs](../../src/Takupoke.Win/MainWindow.PopupRendering.cs)
- [src/Takupoke.Win/MainWindow.PreferenceSelection.cs](../../src/Takupoke.Win/MainWindow.PreferenceSelection.cs)
- [src/Takupoke.Win/MainWindow.Presentation.cs](../../src/Takupoke.Win/MainWindow.Presentation.cs)
- [src/Takupoke.Win/MainWindow.PublicStatus.cs](../../src/Takupoke.Win/MainWindow.PublicStatus.cs)
- [src/Takupoke.Win/MainWindow.Settings.cs](../../src/Takupoke.Win/MainWindow.Settings.cs)
- [src/Takupoke.Win/MainWindow.Timetable.cs](../../src/Takupoke.Win/MainWindow.Timetable.cs)
- [src/Takupoke.Win/MainWindow.WeekPane.cs](../../src/Takupoke.Win/MainWindow.WeekPane.cs)
- [src/Takupoke.Win/MainWindow.xaml](../../src/Takupoke.Win/MainWindow.xaml)
- [src/Takupoke.Win/MainWindow.xaml.cs](../../src/Takupoke.Win/MainWindow.xaml.cs)
- [src/Takupoke.Win/Platform/BrowserAuthenticator.cs](../../src/Takupoke.Win/Platform/BrowserAuthenticator.cs)
- [src/Takupoke.Win/Platform/DesktopIntegration.cs](../../src/Takupoke.Win/Platform/DesktopIntegration.cs)
- [src/Takupoke.Win/Platform/InstallerCloseRequest.cs](../../src/Takupoke.Win/Platform/InstallerCloseRequest.cs)
- [src/Takupoke.Win/Platform/OfflineTestNetwork.cs](../../src/Takupoke.Win/Platform/OfflineTestNetwork.cs)
- [src/Takupoke.Win/Platform/ProbeFile.cs](../../src/Takupoke.Win/Platform/ProbeFile.cs)
- [src/Takupoke.Win/Program.cs](../../src/Takupoke.Win/Program.cs)
- [src/Takupoke.Win/ProtocolActivation.cs](../../src/Takupoke.Win/ProtocolActivation.cs)
- [src/Takupoke.Win/Takupoke.Win.csproj](../../src/Takupoke.Win/Takupoke.Win.csproj)
- [src/Takupoke.Win/ViewModels/AppViewModel.EventSource.cs](../../src/Takupoke.Win/ViewModels/AppViewModel.EventSource.cs)
- [src/Takupoke.Win/ViewModels/AppViewModel.cs](../../src/Takupoke.Win/ViewModels/AppViewModel.cs)
- [tests/Takupoke.Integration.Tests/AppPlatformFakes.cs](../../tests/Takupoke.Integration.Tests/AppPlatformFakes.cs)
- [tests/Takupoke.Integration.Tests/CSharpMethodProbe.cs](../../tests/Takupoke.Integration.Tests/CSharpMethodProbe.cs)
- [tests/Takupoke.Win.UITests/Program.Controls.cs](../../tests/Takupoke.Win.UITests/Program.Controls.cs)
- [tests/Takupoke.Win.UITests/Program.Fixture.cs](../../tests/Takupoke.Win.UITests/Program.Fixture.cs)
- [tests/Takupoke.Win.UITests/Program.WeekPointer.cs](../../tests/Takupoke.Win.UITests/Program.WeekPointer.cs)
- [tests/Takupoke.Win.UITests/Program.cs](../../tests/Takupoke.Win.UITests/Program.cs)
- [tests/Takupoke.Win.UITests/Takupoke.Win.UITests.csproj](../../tests/Takupoke.Win.UITests/Takupoke.Win.UITests.csproj)
- [tests/Takupoke.Win.UITests/startup-smoke.ps1](../../tests/Takupoke.Win.UITests/startup-smoke.ps1)
- [src/Takupoke.Win/MainWindow.Recovery.cs](../../src/Takupoke.Win/MainWindow.Recovery.cs)

## [tests/Takupoke.Win.UITests/ScreenReview.cs](../../tests/Takupoke.Win.UITests/ScreenReview.cs)

- `CheckTimetableColumns`
- `CheckLinkGlyph`
- `CheckLinkColumns`
- `CheckWeekPane`

## [tests/Takupoke.Win.UITests/Program.ApplicationChecks.cs](../../tests/Takupoke.Win.UITests/Program.ApplicationChecks.cs)

- `CheckApplication`

## [tests/Takupoke.Win.UITests/Program.AuthenticationChecks.cs](../../tests/Takupoke.Win.UITests/Program.AuthenticationChecks.cs)

- `CheckAuthentication`

## [tests/Takupoke.Win.UITests/Program.ChangeRows.cs](../../tests/Takupoke.Win.UITests/Program.ChangeRows.cs)

- `CheckChangeCorrections`

## [tests/Takupoke.Win.UITests/Program.InstallerChecks.cs](../../tests/Takupoke.Win.UITests/Program.InstallerChecks.cs)

- `CheckInstallerDisplay`

## [tests/Takupoke.Win.UITests/Program.TimetableChecks.cs](../../tests/Takupoke.Win.UITests/Program.TimetableChecks.cs)

- `CheckSinglePeriodCancellationClock`
- `CheckLessonFocusAcrossClock`
- `CheckTimetableMenuAcrossClock`

## [tests/Takupoke.Win.UITests/ShortcutReview.cs](../../tests/Takupoke.Win.UITests/ShortcutReview.cs)

- `CheckShortcut`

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

## [tests/Takupoke.Win.UITests/Program.RetentionRecovery.cs](../../tests/Takupoke.Win.UITests/Program.RetentionRecovery.cs)

- `CheckPrivateLinkSearch`
- `CheckRetentionRecovery`

## [tests/Takupoke.Integration.Tests/ProbeFileTests.cs](../../tests/Takupoke.Integration.Tests/ProbeFileTests.cs)

- `ReplacesAFileThatTheOtherProcessIsReading`

## [tests/Takupoke.Integration.Tests/StartupVisibilityTests.cs](../../tests/Takupoke.Integration.Tests/StartupVisibilityTests.cs)

- `ActualInitializationAndLoadedMethodsPrepareBackgroundVisibilityBeforeWaitingForNetwork`

## [tests/Takupoke.Integration.Tests/BrowserLifecycleTests.cs](../../tests/Takupoke.Integration.Tests/BrowserLifecycleTests.cs)

- `ActualBrowserMethodsOnlyCloseTheirOwnWindowAcrossInitializationRaces`

## [tests/Takupoke.Integration.Tests/PdfDialogLifecycleTests.cs](../../tests/Takupoke.Integration.Tests/PdfDialogLifecycleTests.cs)

- `ActualPdfDialogAndButtonMethodsKeepModalOwnershipDuringReadsAndFailures`

## [tests/Takupoke.Integration.Tests/AppLifecycleTests.EventSource.cs](../../tests/Takupoke.Integration.Tests/AppLifecycleTests.EventSource.cs)

- `CheckingAutomaticallyBecomesMatchedWithoutReplacingOrFetchingEvents`
- `CheckingStopsAfterThreeAdditionalRequestsAndKeepsSuccessfulEvidence`
- `ForegroundResumeKeepsTheRemainingRequestBudgetAfterShortOrLongPauses`
- `AFailedFollowUpStopsWithoutReplacingEventsOrLastSuccessfulResult`
- `BackgroundingCancelsAnInFlightAutomaticRequestWithoutPublishingIt`
- `ManualCheckReplacesThePendingTimerWithoutAddingAnAutomaticRequest`
- `NewEventBytesCancelTheOldTimerAndMismatchedMetadataCannotScheduleOne`

## [tests/Takupoke.Win.UITests/Program.NewScreens.cs](../../tests/Takupoke.Win.UITests/Program.NewScreens.cs)

- `CheckNewScreens`
- `CheckDisplayOrder`
- `CheckCountdown`
- `CheckNavigationDuringWrites`
- `CheckPersonalCalendar`
- `CheckSyllabusAndAutomaticData`
- `CheckSyllabusChoices`
- `CheckStatusDetails`
- `CheckWeekEvents`
- `CheckPersonalEventColumns`
- `CheckScrollingAcrossRedraws`
- `CheckEnglish`
- `CheckPdfRecovery`
- `CheckSavedPdf`

## [tests/Takupoke.Win.UITests/Program.Syllabus.cs](../../tests/Takupoke.Win.UITests/Program.Syllabus.cs)

- `CheckLearningWithoutSyllabus`
- `CheckSyllabusPages`
- `CheckClassEntrance`
