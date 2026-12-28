# 個人予定・カレンダーの読み取り・重ね表示

対応関係・宣言名・実行方法のSHA-256：
`c0e47157b6ea7298413332d4e204b741d5c170ee9a4d91ce0e10e7b0e05f9be5`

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
- `AllLinksOnTheRegisteredHostShowOnlyItsName`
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
- `JapaneseSubscriptionSpellingsAreHiddenThroughoutTheCalendar`
- `ChildDocumentsShowOnlyTheRegisteredHost`
- `ForwardingLinksShowTheirHostForAnyNestedRegisteredPath`
- `AdjacentMeetingLinksKeepTheirEmailAndJapanesePath`
- `CalendarAddressesEndAtPunctuationUnlessItBelongsToTheRegistration`
- `CalendarIdentifiersAreHiddenEvenWhenShownOutsideALink`
- `LongMeetingLinksSurviveInBothFieldsToFourThousandCharacters`
- `OriginalTitlesAndLocationsOrderEventsBeforeDisplayLimits`

## [tests/Takupoke.Core.Tests/PersonalEventsTests.cs](../../tests/Takupoke.Core.Tests/PersonalEventsTests.cs)

- `ThePartOfADayMatchesOriginalSwift`
- `BoxesMatchOriginalSwift`
- `TimesUseTheClockOfTheTimetable`

## [tests/Takupoke.Integration.Tests/AppLifecycleTests.PersonalEvents.cs](../../tests/Takupoke.Integration.Tests/AppLifecycleTests.PersonalEvents.cs)

- `DisablingCalendarsPublishesEmptyWeekBeforeDeletingFiles`
- `PersonalEventsStartOffAndAreStoredEncryptedAcrossRestarts`
- `EncodedNamesAreFilteredBeforeValidationSaveAndOfflineReload`
- `OptionalCalendarSourcesSurviveSavingAndLoading`
- `OfflineCalendarKeepsOnlyUsedFieldsAndDistinctRecurringIds`
- `ForwardedSubscriptionStaysHiddenAfterOfflineRestart`
- `MixedJapaneseSubscriptionStaysHiddenAfterOfflineRestart`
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
