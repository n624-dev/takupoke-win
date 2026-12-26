# 固定iOS参照・独立期待値

対応関係・宣言名・実行方法のSHA-256：
`3ca200b36096372ea414e4dd882a5e1bb33fff892305b91f2a73df90530ed8eb`

環境：Linux／Windows .NET（WinUI操作はWindows限定）

```bash
dotnet test tests/Takupoke.Core.Tests --configuration Release
dotnet test tests/Takupoke.Integration.Tests --configuration Release
```

## 変更時に確認するソース

- [scripts/check-ios-parity.py](../../scripts/check-ios-parity.py)
- [tests/Takupoke.Core.Tests/fixtures/ios-parity.json](../../tests/Takupoke.Core.Tests/fixtures/ios-parity.json)
- [tests/reference/ExportChanges.swift](../../tests/reference/ExportChanges.swift)
- [tests/reference/ExportCountdown.swift](../../tests/reference/ExportCountdown.swift)
- [tests/reference/ExportEventSource.swift](../../tests/reference/ExportEventSource.swift)
- [tests/reference/ExportParity.swift](../../tests/reference/ExportParity.swift)
- [tests/reference/ExportPdfParity.swift](../../tests/reference/ExportPdfParity.swift)
- [tests/reference/ExportStatus.swift](../../tests/reference/ExportStatus.swift)
- [tests/reference/ExportPersonalEvents.swift](../../tests/reference/ExportPersonalEvents.swift)
- [tests/reference/ExportSyllabus.swift](../../tests/reference/ExportSyllabus.swift)
- [tests/reference/ParitySupport.swift](../../tests/reference/ParitySupport.swift)
- [tests/reference/ios-source.json](../../tests/reference/ios-source.json)
- [tests/reference/linux/Crypto.swift](../../tests/reference/linux/Crypto.swift)
- [tests/reference/ExportSpecialPdf.swift](../../tests/reference/ExportSpecialPdf.swift)
- [tests/reference/ExportCards.swift](../../tests/reference/ExportCards.swift)
- [tests/reference/ExportChangeEditor.swift](../../tests/reference/ExportChangeEditor.swift)
- [tests/reference/linux/ZIPFoundation.swift](../../tests/reference/linux/ZIPFoundation.swift)
- [tests/reference/ExportRecovery.swift](../../tests/reference/ExportRecovery.swift)

## [tests/Takupoke.Core.Tests/CountdownTests.cs](../../tests/Takupoke.Core.Tests/CountdownTests.cs)

- `PhasesLookaheadAndProgressMatchSwift`
- `ReminderDaysAndTimesMatchSwift`
- `AnnouncementOriginsAndExamPeriodsMatchSwift`
- `OrderHomeRowsAndNoticesMatchSwift`
- `RegisteredEventsFollowPublishedDatesAndStateWhyTheyCannotNotify`
- `AutomaticSchoolExamsPlanEveryPeriodButLeaveFixedOnesToTheirRegistration`
- `ClassExamsUseTheAcceptedTimetableAndChangeTheirTargetWithIt`
- `DraftsKeepUnfinishedInputAndSaveOnlyValidSettings`

## [tests/Takupoke.Core.Tests/IosParityTests.cs](../../tests/Takupoke.Core.Tests/IosParityTests.cs)

- `ScheduleMatchesOriginalSwift`
- `XlsxNormalizationMatchesOriginalSwift`
- `ChangeRulesAndListRowsMatchOriginalSwift`
- `CardsOfFirstYearClassesMatchOriginalSwift`
- `TextSearchClassesAndColorsMatchOriginalSwift`

## [tests/Takupoke.Integration.Tests/IosPdfParityTests.cs](../../tests/Takupoke.Integration.Tests/IosPdfParityTests.cs)

- `IdenticalDrawingGeometryMatchesTheOriginalSwiftParser`
- `ExamAndReturnPagesMatchTheOriginalSwiftParserAndClocks`

## [tests/Takupoke.Integration.Tests/SpecialPdfParityTests.cs](../../tests/Takupoke.Integration.Tests/SpecialPdfParityTests.cs)

- `SegmentedCellTopBordersDefineTheCompleteExamBody`
- `BlankRuledEdgeRowsCannotDisappearFromExamScope`
- `DeclaredExamPageCountMustMatchTheSelectedDocument`
- `ExamUsesActualHeadersAndKeepsPageBoundScopeAfterSerialization`
- `ExamRejectsDuplicateScopeMissingClassAndUnassignedDateBody`
- `FiveExamPagesAndReorderedSixPagesKeepAllLessons`
- `SpecialPeriodHeadingsDoNotTruncateNumericTokens`
- `SpecialConsecutiveHeadingsDoNotAdoptNumericSuffix`
- `MissingContinuousHeadingKeepsVerifiedSinglePeriodFallback`
- `SpecialWholeNumericTokensRetainAdjacentAndWidthNormalizedHeadings`
- `ExamMatchesIosCoveredClassesDatesTimesAndMergedLessons`
- `ExamSeparatesSubjectTeacherAndRoom`
- `ReturnMatchesIosSplitCellsAndDifferentTimesOnSubsequentDays`
- `FirstReturnClassIncludesTheWholeCellBelowHeadings`
- `FirstReturnClassExcludesTheSecondHeadingBand`
- `FirstReturnClassWithUnboundedTextIsRefused`
- `FirstReturnClassAllowsPeriodNumbersCenteredAboveTheRule`
- `FirstReturnClassIgnoresNotesBeyondTheLastColumn`
- `BlankPartOfADividedClassCellBelongsToTheSameClass`
- `BlankClassCellWithoutACompleteBorderIsRefused`
- `MissingSpecialTimeCannotBeReplacedByOrdinaryTime`
- `ReturnDedicatedClockFollowsOriginalColumnAfterSortedDatePersistence`
- `DedicatedReturnDateSurvivesEncryptedSqliteStoreRestart`

## [tests/Takupoke.Integration.Tests/EventEvidenceParityTests.cs](../../tests/Takupoke.Integration.Tests/EventEvidenceParityTests.cs)

- `TheDevicesOwnCheckReadsLikeSwift`
- `TheWeekdayInstructionIsUsedAndRefusedLikeSwift`
- `ThePublishersEvidenceIsKeptAndCombinedLikeSwift`

## [tests/Takupoke.Integration.Tests/ChangeEditorParityTests.cs](../../tests/Takupoke.Integration.Tests/ChangeEditorParityTests.cs)

- `CorrectionsCarryOverLikeTheOriginalSwiftEditor`

## [tests/Takupoke.Integration.Tests/RecoveryParityTests.cs](../../tests/Takupoke.Integration.Tests/RecoveryParityTests.cs)

- `ReadsOrRefusesAPageLikeTheOriginal`
- `RejectsEveryDamagedFactForTheSameReasons`
