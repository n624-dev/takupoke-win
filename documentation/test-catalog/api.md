# API・年度別行事・更新失敗

対応関係・宣言名・実行方法のSHA-256：
`49899447efc970ef1826884b065d7e0e07f47be28f6ce57e0e43080b3cb0a2fd`

環境：Linux／Windows .NET（WinUI操作はWindows限定）

```bash
dotnet test tests/Takupoke.Core.Tests --configuration Release
dotnet test tests/Takupoke.Integration.Tests --configuration Release
```

## 変更時に確認するソース

- [src/Takupoke.Infrastructure/Api/ApiClient.cs](../../src/Takupoke.Infrastructure/Api/ApiClient.cs)
- [src/Takupoke.Infrastructure/Api/ApiModels.cs](../../src/Takupoke.Infrastructure/Api/ApiModels.cs)
- [src/Takupoke.Infrastructure/Api/ApiPayloads.cs](../../src/Takupoke.Infrastructure/Api/ApiPayloads.cs)
- [src/Takupoke.Infrastructure/Api/EventSourceChecker.cs](../../src/Takupoke.Infrastructure/Api/EventSourceChecker.cs)
- [src/Takupoke.Infrastructure/Api/PublicStatusClient.cs](../../src/Takupoke.Infrastructure/Api/PublicStatusClient.cs)
- [src/Takupoke.Infrastructure/Api/SharedDataUpdater.cs](../../src/Takupoke.Infrastructure/Api/SharedDataUpdater.cs)

## [tests/Takupoke.Integration.Tests/ApiClientTests.cs](../../tests/Takupoke.Integration.Tests/ApiClientTests.cs)

- `RequestDeadlineIncludesTheBodyAndKeepsUserCancellationDistinct`
- `HttpTimeoutIsReportedAsCommunicationFailure`
- `CallerCanCancelAnActiveRequestWithoutReportingCommunicationFailure`
- `PublicRevisionNeverSendsAuthenticationAndUsesInstalledRevision`
- `RejectsRevisionBodyOrMalformedIdentifier`
- `ChangedDuringDownloadDoesNotProduceNewPayload`
- `ValidLinksAreDecodedOnlyAfterHeadersAndContentTypeMatch`
- `LinkNotesSurviveSavingWithOrWithoutTheField`
- `MatchingWeakEventsEtagReusesSavedPayload`
- `EventChecksPreserveKnownAndUnknownChangeDatesUntilTheVersionChanges`
- `EventsFirstDownloadThenRepeatedWeakEtagChecksReachTheServer`
- `SavedEventsWithoutIdsAreReplacedOnlyByACompleteIdentifiedResponse`
- `WeakEventsChecksRejectMismatchedValidatorsAndNonempty304Bodies`
- `StreamingLimitAppliesWithoutContentLength`
- `MappingRejectsUnverifiedOrAmbiguousPackages`
- `MappingAcceptsVerifiedV2ContextWithoutExposingSourceCsv`
- `ApiTimesRejectUnknownFieldsRatherThanIgnoringThem`
- `VerifiedPackagePreservesScopedInternationalRuleBesideGenericAlias`
- `UnknownLengthStopsAtTheFirstExcessByte`

## [tests/Takupoke.Integration.Tests/EventSourceCheckerTests.cs](../../tests/Takupoke.Integration.Tests/EventSourceCheckerTests.cs)

- `MetadataChecksOnlyApiAndDistinguishesResultsWithoutUsingPdfEtag`
- `SourceDifferenceRemainsWaitingWhenTheNextCheckFails`
- `AnEndedComparisonStopsTheWaitAndOffersNoLinkUntilItStartsAgain`
- `OnlyTheSchoolsOwnAddressIsOpened`
- `VersionHashAndYearMustMatchBeforeAnObservationCanApply`
- `TwelveHourPersistentCacheCoalescesWaitersForceBypassesAndFailureKeepsPreviousSuccess`
- `CheckingUsesSixtySecondsAndUnavailableOldEdgesPreserveNewestSuccessfulResult`
- `InvalidMetadataAndCorruptAdvisoryCacheCannotDestroyAnnualEvents`
- `MissingCheckingOrStaleCannotBecomeAnApparentlyFreshMatch`
- `CallerCancellationDoesNotReplaceAHealthyObservation`

## [tests/Takupoke.Integration.Tests/PublicEventsStoreTests.cs](../../tests/Takupoke.Integration.Tests/PublicEventsStoreTests.cs)

- `AcceptedUtf8PayloadSurvivesAnEscapedSavedEnvelope`
- `DamagedYearDoesNotBlockHealthyYearsAndCanBeReplaced`
- `CancellationIsNotReportedAsDamagedData`

## [tests/Takupoke.Integration.Tests/PublicStatusTests.cs](../../tests/Takupoke.Integration.Tests/PublicStatusTests.cs)

- `FunctionalStatusKeepsPdfEvidenceAndReadinessSeparate`
- `PublicHistoryIgnoresUnrelatedOutageAndDuplicateDates`

## [tests/Takupoke.Integration.Tests/SharedDataUpdaterTests.cs](../../tests/Takupoke.Integration.Tests/SharedDataUpdaterTests.cs)

- `LinksThatFailDecryptionAreReportedAsDamagedAndNotAsNeverDownloaded`
- `InvalidLinksCacheDoesNotBlockUnauthenticatedReplacement`
- `CorruptTimeCacheCanBeReplacedAfterAuthentication`
- `FailedTimeRequestPreservesCorruptCacheAndDatabaseFailuresStillStop`
- `SingleAuthenticationAndFailureOfOneDatasetDoesNotRollBackOthers`
- `AuthenticationCancellationLeavesPreviouslySavedDataUntouched`
- `OutsideCampusRetriesAfterOneMinuteWithoutRefetchingCurrentPublicData`
- `LegacyLinksRemainUntilCampusSucceedsAndOnlyV1SyllabusIsRetired`
- `CurrentRevisionsRequireNeitherAuthenticationNorDownloads`
- `PublicFailureIsReportedIndependentlyAndRetryClearsOnlyItsFailure`
- `PublicCheckCancellationPropagatesWithoutReplacingKnownState`
- `CorruptMappingCanBeAuthenticatedAndReplacedWithoutPrematureDeletion`
- `NullTeacherContextClassInCacheDoesNotBlockAuthenticatedRepair`

## [tests/Takupoke.Integration.Tests/SavedDataRecoveryTests.cs](../../tests/Takupoke.Integration.Tests/SavedDataRecoveryTests.cs)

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

## [tests/Takupoke.Integration.Tests/AppLifecycleTests.Notice.cs](../../tests/Takupoke.Integration.Tests/AppLifecycleTests.Notice.cs)

- `SpecialNoticeSkipsHiddenWeeks`
- `ANoticeThatStartsTheAppOpensItsWeekOnceTheSavedDataIsLoaded`
- `RemovingAnOptionalMaterialDeletesItsSavedDataAndNoticeButNotTheFile`
- `APastSchoolYearIsCheckedOnlyOnRequest`

## [tests/Takupoke.Integration.Tests/AppLifecycleTests.FollowUps.cs](../../tests/Takupoke.Integration.Tests/AppLifecycleTests.FollowUps.cs)

- `AFileInUseIsReadAgainAtMostTwice`
- `AMissingFileOrAStoppedCheckIsNotReadAgain`
- `TheLastComparisonWithTheDistributedDataSurvivesARestart`
- `OnlyLessonTimesStartAuthentication`
- `ALongTimeWithoutAnEventCheckIsNoticedAcrossRestarts`
- `DamagedClassOriginsAreReplacedOnlyByANewChoiceAndKeptAside`
- `IndividualStopCancelsItsRetryAndAReplacementIsNotReadTwice`
