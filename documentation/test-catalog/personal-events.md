# 個人予定・カレンダーの読み取り・重ね表示

対応関係・宣言名・実行方法のSHA-256：
`740485301bea73df3cca1a6014071747125876f6c6576e5328e2d278204a2dd1`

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
- `AnUnreadableRepetitionOmitsTheStartAndExtraDates`
- `TheStartBelongsToTheEventAndDaysCanNameAnExceptionOfATimedEvent`
- `TheNewestVersionAndMovedEventsReplaceOlderOnes`
- `OnlyUrlsForTheSameDestinationAreHidden`
- `AllDayExceptionsAndUntilUseTheParentZone`
- `CancellationsNeedOnlyTheUidAndOccurrence`
- `CancellingASeriesSuppressesOnlyOlderOrEqualMoves`
- `CancelMethodIsScopedToItsCalendarAndMatchesAcrossCalendars`
- `FutureCancellationCoversRulesExtrasAndMovedOccurrences`
- `AnUnsupportedRangeEditDoesNotRecreateTheOriginalDates`
- `RestoringTheFirstCancelledOccurrenceDoesNotRestoreTheSeries`
- `ExtraPeriodUsesItsOwnEndWhenItOverlapsALaterWeek`
- `AnEventThatStartedBeforeTheShownDaysStays`
- `OtherOrCutOffContentIsRejected`
- `OtherEncodingsAndLargeFilesAreRejected`
- `LiveLimitAndListedSubsetIgnoreOrderAndCalendarBoundaries`
- `ListingLimitIsStableForReversedEvents`
- `TooManyOrEndlessEventsAreReportedAsIncomplete`
- `SubscriptionIsHiddenBeforeTruncationWithoutChangingParameterizedUid`
- `ForwardingLinksHideOnlyCompleteNestedSubscriptions`

## [tests/Takupoke.Core.Tests/PersonalEventsTests.cs](../../tests/Takupoke.Core.Tests/PersonalEventsTests.cs)

- `ThePartOfADayMatchesOriginalSwift`
- `BoxesMatchOriginalSwift`
- `TimesUseTheClockOfTheTimetable`

## [tests/Takupoke.Integration.Tests/AppLifecycleTests.PersonalEvents.cs](../../tests/Takupoke.Integration.Tests/AppLifecycleTests.PersonalEvents.cs)

- `DisablingCalendarsPublishesEmptyWeekBeforeDeletingFiles`
- `PersonalEventsStartOffAndAreStoredEncryptedAcrossRestarts`
- `ForwardedSubscriptionStaysHiddenAfterOfflineRestart`
- `SharedAddressIsHiddenBeforeShorteningAndOnLegacyReload`
- `UnreadableUpdatesKeepTheSavedEventsAndValidators`
- `EmptyAndCancelledCalendarsReplaceTheSavedEvents`
- `AValidLocalEventSurvivesUnsupportedRepetitionAndFutureCancellation`
- `InterruptedSecondWriteDoesNotRegisterOrLeaveContent`
- `LockedContentIsRetriedAfterRemovalAndPeriodChange`
- `RestartRetriesDeletionOnlyAfterSettingsAreReadable`
- `FailedResetStillDeletesContentAndRetriesSettingsOnStartup`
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
- `HidingACalendarWhileReadingDiscardsThatRequestEvenAfterShowingItAgain`
- `CalendarCleanupLeavesUnrelatedNamesAndBackupsAlone`
- `IncompleteCalendarSettingsDoNotAuthorizeDeletingTheSavedFeed`
