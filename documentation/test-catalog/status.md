# 状況画面・更新の一括確認・サービス稼働状況

対応関係・宣言名・実行方法のSHA-256：
`54ca0db5061cd052b55566aa774964c90b72446c0ea82c162d0c83bdaf2a95a2`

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
