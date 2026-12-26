# 個人予定・カレンダーの読み取り・重ね表示

対応関係・宣言名・実行方法のSHA-256：
`11f7657d2962f4e071252ebd1ea9da141685519976b034b09ab355917ad6262e`

環境：Linux／Windows .NET（WinUI操作はWindows限定）

```bash
dotnet test tests/Takupoke.Core.Tests --configuration Release
dotnet test tests/Takupoke.Integration.Tests --configuration Release
```

## 変更時に確認するソース

- [src/Takupoke.Core/CalendarFile.cs](../../src/Takupoke.Core/CalendarFile.cs)
- [src/Takupoke.Core/CalendarRecurrence.cs](../../src/Takupoke.Core/CalendarRecurrence.cs)
- [src/Takupoke.Core/CalendarZone.cs](../../src/Takupoke.Core/CalendarZone.cs)
- [src/Takupoke.Core/PersonalCalendars.cs](../../src/Takupoke.Core/PersonalCalendars.cs)
- [src/Takupoke.Core/PersonalEvents.cs](../../src/Takupoke.Core/PersonalEvents.cs)
- [src/Takupoke.Infrastructure/Api/CalendarFeedClient.cs](../../src/Takupoke.Infrastructure/Api/CalendarFeedClient.cs)
- [src/Takupoke.Infrastructure/Storage/PersonalCalendarStore.cs](../../src/Takupoke.Infrastructure/Storage/PersonalCalendarStore.cs)
- [src/Takupoke.Win/MainWindow.PersonalEvents.cs](../../src/Takupoke.Win/MainWindow.PersonalEvents.cs)
- [src/Takupoke.Win/ViewModels/AppViewModel.PersonalEvents.cs](../../src/Takupoke.Win/ViewModels/AppViewModel.PersonalEvents.cs)
- [tests/Takupoke.Core.Tests/fixtures/calendar-recurrence.json](../../tests/Takupoke.Core.Tests/fixtures/calendar-recurrence.json)
- [tests/reference/export-calendar-recurrence.py](../../tests/reference/export-calendar-recurrence.py)

## [tests/Takupoke.Core.Tests/CalendarFileTests.cs](../../tests/Takupoke.Core.Tests/CalendarFileTests.cs)

- `RepetitionsMatchAnIndependentLibrary`
- `ZonesExceptionsAndMovedEventsMatchAnIndependentLibrary`
- `TextIsUnfoldedUnescapedAndCleaned`
- `DatesAndLengths`
- `AnUnreadableEventIsCountedAndTheOthersStay`
- `AnUnreadableRepetitionKeepsOnlyTheCertainStart`
- `TheStartBelongsToTheEventAndDaysCanNameAnExceptionOfATimedEvent`
- `TheNewestVersionAndMovedEventsReplaceOlderOnes`
- `AnEventThatStartedBeforeTheShownDaysStays`
- `OtherOrCutOffContentIsRejected`
- `OtherEncodingsAndLargeFilesAreRejected`
- `TooManyOrEndlessEventsAreReportedAsIncomplete`

## [tests/Takupoke.Core.Tests/PersonalEventsTests.cs](../../tests/Takupoke.Core.Tests/PersonalEventsTests.cs)

- `ThePartOfADayMatchesOriginalSwift`
- `BoxesMatchOriginalSwift`
- `TimesUseTheClockOfTheTimetable`

## [tests/Takupoke.Integration.Tests/AppLifecycleTests.PersonalEvents.cs](../../tests/Takupoke.Integration.Tests/AppLifecycleTests.PersonalEvents.cs)

- `DisablingCalendarsPublishesEmptyWeekBeforeDeletingFiles`
- `PersonalEventsStartOffAndAreStoredEncryptedAcrossRestarts`
- `UpdatesAreConditionalAndNotRepeatedTooSoon`
- `ACalendarThatCannotBeReadIsNotRegistered`
- `RedirectsStayOnHttpsAndEnd`
- `ALocalFileIsReadAgainAndKeepsTheLastContentWhenItIsGone`
- `HidingRemovingAndTurningOffTakeTheEventsAway`
- `ARemovedCalendarDoesNotReturnWhenItsUpdateEnds`
- `LockingWindowsTakesEverythingOutOfMemoryUntilItIsUnlocked`
- `PersonalEventsOutliveTheSchoolData`
- `SettingsThatCannotBeReadAreKeptUntilTheUserResetsThem`
- `RegistrationIsLimitedAndColorsFollowTheCalendar`
