# 状況画面・更新の一括確認・サービス稼働状況

対応関係・宣言名・実行方法のSHA-256：
`bfa8083688856dec6ee69be3475aa4f92511ab2c7babb74c7d51ba3d2883c700`

環境：Linux／Windows .NET（WinUI操作はWindows限定）

```bash
dotnet test tests/Takupoke.Core.Tests --configuration Release
dotnet test tests/Takupoke.Integration.Tests --configuration Release
```

## 変更時に確認するソース

- [src/Takupoke.Core/FileCheckRun.cs](../../src/Takupoke.Core/FileCheckRun.cs)
- [src/Takupoke.Core/EventSourceLink.cs](../../src/Takupoke.Core/EventSourceLink.cs)
- [src/Takupoke.Core/StatusPresentation.cs](../../src/Takupoke.Core/StatusPresentation.cs)
- [src/Takupoke.Infrastructure/Api/EventPublisherStatus.cs](../../src/Takupoke.Infrastructure/Api/EventPublisherStatus.cs)
- [src/Takupoke.Win/Platform/WindowsNetwork.cs](../../src/Takupoke.Win/Platform/WindowsNetwork.cs)
- [src/Takupoke.Win/ViewModels/AppViewModel.Status.cs](../../src/Takupoke.Win/ViewModels/AppViewModel.Status.cs)

## [tests/Takupoke.Core.Tests/StatusPresentationTests.cs](../../tests/Takupoke.Core.Tests/StatusPresentationTests.cs)

- `DataSummariesMatchSwift`
- `DistributedDataStatesMatchSwift`
- `SchoolEventStatesMatchSwift`
- `MonitoringWordingMatchesSwift`
- `FileCheckProgressAndResultsMatchSwift`
- `AFinishedFileCheckKeepsItsAnswer`

## [tests/Takupoke.Integration.Tests/AppLifecycleTests.Status.cs](../../tests/Takupoke.Integration.Tests/AppLifecycleTests.Status.cs)

- `OneStatusCheckCoversFilesDistributedDataEventsAndServicesWithoutSigningIn`
- `StatusCheckWithoutSavedDataNeverStartsAFirstDownload`
- `StatusCheckNamesWhatNeedsAttentionAndKeepsTheSavedData`
- `StoppingAStatusCheckKeepsDataAndAutomaticChecks`
- `StoppingAQueuedStatusCheckLeavesTheEarlierOperationAlone`
- `LockingDuringAStatusCheckEndsItWithoutShowingPrivateData`
- `FileChecksReportWhatActuallyHappenedAndStaySeparateFromTheStatusPage`
- `AFileChosenAgainBeforeItsCheckStartsIsReportedAsReplaced`
- `ServiceInformationIsSharedExpiresAndNeverClaimsMoreThanItKnows`
- `ThePublishersReviewIsRememberedAfterItExpiresAndAcrossRestarts`
- `SyllabusDataAndDepartmentSurviveRestartsAndDamagedDataIsOfferedAgain`
- `LaterRevisionFailureDoesNotChangeAnEarlierStatusAnswer`
- `QueuedStatusCancellationAndAnotherSelectionFinishBeforeTheProviderReturns`
- `FileTimeoutLeavesTheProviderBusyButCannotPublishItsLateResult`
- `WaitingCheckUsesTheExactReplacementResultEvenOnTheSamePath`
- `CancellingACheckDiscardsOnlyEarlierPendingRefreshes`
- `CancelDoesNotPoisonTheNextEditorSession`
- `PickerResultCannotCrossThePeriodEvenBeforeTheTimerTicks`
- `HomeSettingsAndStatusAgreeBeforeTheFirstDownloadAndAfterFailure`
- `ReplacementWaitingForAReadCannotEnterTheNewPeriod`
- `StoppingTheFirstRefreshDiscardsTheQueuedStartupReadAcrossClockRollback`
- `WaitingCheckReportsAReplacementWriteFailureAndKeepsThePreviousSelection`
