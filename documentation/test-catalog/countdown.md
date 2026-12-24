# カウントダウン・起点日・通知予約

対応関係・宣言名・実行方法のSHA-256：
`5887154e2309b6c7ed6a2932c3f14f6ee3015bcce893f00f38f83b8a7be86c23`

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

## [tests/Takupoke.Integration.Tests/AppLifecycleTests.FollowUps.cs](../../tests/Takupoke.Integration.Tests/AppLifecycleTests.FollowUps.cs)

- `AFileInUseIsReadAgainAtMostTwice`
- `AMissingFileOrAStoppedCheckIsNotReadAgain`
- `TheLastComparisonWithTheDistributedDataSurvivesARestart`
- `OnlyTheSelectedDataIsDownloaded`
- `ALongTimeWithoutAnEventCheckIsNoticedAcrossRestarts`
- `DamagedClassOriginsAreReplacedOnlyByANewChoiceAndKeptAside`
