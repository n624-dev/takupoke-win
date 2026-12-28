# カウントダウン・起点日・通知予約

対応関係・宣言名・実行方法のSHA-256：
`47bc7e561ca3ffdab104735dbbfc70336b88fb397c31a76c1a1e6eb65c415b87`

環境：Linux／Windows .NET（WinUI操作はWindows限定）

```bash
dotnet test tests/Takupoke.Core.Tests --configuration Release
dotnet test tests/Takupoke.Integration.Tests --configuration Release
```

## 変更時に確認するソース

- [src/Takupoke.Core/Countdown.cs](../../src/Takupoke.Core/Countdown.cs)
- [src/Takupoke.Core/CountdownDraft.cs](../../src/Takupoke.Core/CountdownDraft.cs)
- [src/Takupoke.Core/CountdownExams.cs](../../src/Takupoke.Core/CountdownExams.cs)
- [src/Takupoke.Core/CountdownLink.cs](../../src/Takupoke.Core/CountdownLink.cs)
- [src/Takupoke.Infrastructure/Notifications/CountdownReservations.cs](../../src/Takupoke.Infrastructure/Notifications/CountdownReservations.cs)
- [src/Takupoke.Infrastructure/Storage/CountdownStore.cs](../../src/Takupoke.Infrastructure/Storage/CountdownStore.cs)
- [src/Takupoke.Win/MainWindow.Countdown.cs](../../src/Takupoke.Win/MainWindow.Countdown.cs)
- [src/Takupoke.Win/MainWindow.CountdownEditor.cs](../../src/Takupoke.Win/MainWindow.CountdownEditor.cs)
- [src/Takupoke.Win/Platform/WindowsCountdownScheduler.cs](../../src/Takupoke.Win/Platform/WindowsCountdownScheduler.cs)
- [src/Takupoke.Win/ViewModels/AppViewModel.Countdown.cs](../../src/Takupoke.Win/ViewModels/AppViewModel.Countdown.cs)

## [tests/Takupoke.Core.Tests/CountdownTests.cs](../../tests/Takupoke.Core.Tests/CountdownTests.cs)

- `PhasesLookaheadAndProgressMatchSwift`
- `ReminderDaysAndTimesMatchSwift`
- `AnnouncementOriginsAndExamPeriodsMatchSwift`
- `OrderHomeRowsAndNoticesMatchSwift`
- `RegisteredEventsFollowPublishedDatesAndStateWhyTheyCannotNotify`
- `AutomaticSchoolExamsPlanEveryPeriodButLeaveFixedOnesToTheirRegistration`
- `ClassExamsUseTheAcceptedTimetableAndChangeTheirTargetWithIt`
- `DraftsKeepUnfinishedInputAndSaveOnlyValidSettings`

## [tests/Takupoke.Integration.Tests/AppLifecycleTests.Countdown.cs](../../tests/Takupoke.Integration.Tests/AppLifecycleTests.Countdown.cs)

- `PersonalCountdownSurvivesRestartAndItsNoticesFollowEditsAndDeletion`
- `RefusedOrFailedWindowsNoticesAreReportedAndRetriedWithoutLosingSettings`
- `SchoolEventNoticesNeedARecentMatchAndFollowPublishedDates`
- `ClassExamStaysReservedWhileLockedAndIsWithdrawnWithTheSchoolData`
- `ProgressOriginBelongsToOneExamAndClassOriginsStayInTheEncryptedStore`
- `UnreadableSettingsKeepTheOriginalAndNoticesUntilTheUserDecides`
- `NoticeLinksOpenTheirItemAndNeverReachAuthentication`
- `ParserUpgradeKeepsReservationsUntilTheLocalExamCopyIsTried`
- `StaleEditorsCannotRestoreDeletedItemsOrOverwriteNewSettings`
- `FailedSettingsCommitLeavesTheOldPrivateOriginAcrossRestart`

## [tests/Takupoke.Integration.Tests/AppLifecycleTests.FollowUps.cs](../../tests/Takupoke.Integration.Tests/AppLifecycleTests.FollowUps.cs)

- `AFileInUseIsReadAgainAtMostTwice`
- `AMissingFileOrAStoppedCheckIsNotReadAgain`
- `TheLastComparisonWithTheDistributedDataSurvivesARestart`
- `OnlyLessonTimesStartAuthentication`
- `PublicChecksAndFooterExpiryKeepAccountFailureUntilTheNextDownload`
- `ALongTimeWithoutAnEventCheckIsNoticedAcrossRestarts`
- `DamagedClassOriginsAreReplacedOnlyByANewChoiceAndKeptAside`
- `IndividualStopCancelsItsRetryAndAReplacementIsNotReadTwice`
