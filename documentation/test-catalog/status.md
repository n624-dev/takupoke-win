# 状況画面・更新の一括確認・サービス稼働状況

対応関係・宣言名・実行方法のSHA-256：
`b86e6de408dedc38c113a1d683a8eccb92c22ff9ca876566db217dfb3eaafc8b`

環境：Linux／Windows .NET（WinUI操作はWindows限定）

```bash
dotnet test tests/Takupoke.Core.Tests --configuration Release
dotnet test tests/Takupoke.Integration.Tests --configuration Release
```

## 変更時に確認するソース

- [src/Takupoke.Core/FileCheckRun.cs](../../src/Takupoke.Core/FileCheckRun.cs)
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
