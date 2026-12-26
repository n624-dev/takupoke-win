# Strict PDF・文字・罫線・試験・返却

対応関係・宣言名・実行方法のSHA-256：
`a4015b19707cd57683244a178a3bf42a0927524c06d901f0ed93b53b67a44835`

環境：Linux／Windows .NET（WinUI操作はWindows限定）

```bash
dotnet test tests/Takupoke.Core.Tests --configuration Release
dotnet test tests/Takupoke.Integration.Tests --configuration Release
```

## 変更時に確認するソース

- [src/Takupoke.Infrastructure/Parsing/BoundedXml.cs](../../src/Takupoke.Infrastructure/Parsing/BoundedXml.cs)
- [src/Takupoke.Infrastructure/Parsing/BoundedZip.cs](../../src/Takupoke.Infrastructure/Parsing/BoundedZip.cs)
- [src/Takupoke.Infrastructure/Parsing/PdfLayout.cs](../../src/Takupoke.Infrastructure/Parsing/PdfLayout.cs)
- [src/Takupoke.Infrastructure/Parsing/PdfTimetableGrid.cs](../../src/Takupoke.Infrastructure/Parsing/PdfTimetableGrid.cs)
- [src/Takupoke.Infrastructure/Parsing/PdfPathEngine.cs](../../src/Takupoke.Infrastructure/Parsing/PdfPathEngine.cs)
- [src/Takupoke.Infrastructure/Parsing/PdfPigLayoutReader.cs](../../src/Takupoke.Infrastructure/Parsing/PdfPigLayoutReader.cs)
- [src/Takupoke.Infrastructure/Parsing/PdfScheduleParser.Special.cs](../../src/Takupoke.Infrastructure/Parsing/PdfScheduleParser.Special.cs)
- [src/Takupoke.Infrastructure/Parsing/PdfScheduleParser.cs](../../src/Takupoke.Infrastructure/Parsing/PdfScheduleParser.cs)
- [src/Takupoke.Infrastructure/Parsing/PdfTextEngine.cs](../../src/Takupoke.Infrastructure/Parsing/PdfTextEngine.cs)
- [src/Takupoke.Infrastructure/Parsing/PdfUnicodeMap.cs](../../src/Takupoke.Infrastructure/Parsing/PdfUnicodeMap.cs)
- [src/Takupoke.Infrastructure/Parsing/PdfPaintVisibility.cs](../../src/Takupoke.Infrastructure/Parsing/PdfPaintVisibility.cs)
- [tests/shared/FictionalTimetablePdf.cs](../../tests/shared/FictionalTimetablePdf.cs)
- [tests/Takupoke.Integration.Tests/fixtures/fictional-noto.json](../../tests/Takupoke.Integration.Tests/fixtures/fictional-noto.json)
- [tests/Takupoke.Integration.Tests/fixtures/fictional-noto-special.json](../../tests/Takupoke.Integration.Tests/fixtures/fictional-noto-special.json)
- [tests/shared/FictionalPdfPages.cs](../../tests/shared/FictionalPdfPages.cs)

## [tests/Takupoke.Integration.Tests/PdfParsingTests.cs](../../tests/Takupoke.Integration.Tests/PdfParsingTests.cs)

- `StrictDrawingGeometryUsesMetricsSpacingAndVerifiedText`
- `RejectsMissingUnicodeInvisibleTextUnfinishedTextAndMismatch`
- `CompositeFontsUseDefaultWidthWhenIndividualWidthsAreMissing`
- `CmapDecodesBfcharAndSequentialRanges`
- `CmapPreservesSurrogatesAndSequentialAndArrayRanges`
- `CmapInnerWorkHonorsCallerCancellation`
- `CmapMaximumDomainPreservesMappings`
- `CmapRejectsOverlappingSpacesAndOutOfDomainCodes`
- `CmapRejectsUnsupportedOrAmbiguousMappings`
- `ContentOrderSurvivesOverlappingCharacterBounds`
- `DisjointFragmentsMergeButContainedOrBackwardsFragmentsAreRejected`
- `MixedHeightTimetableLinesKeepEstablishedVerticalOrder`
- `LaterClassKeepsTheUpperLessonsAcrossColumnsWhenPeriodOneIsSplit`
- `SplitFirstPeriodKeepsUpperLessonsAndSkipsOnlyTheSupplementaryHeading`
- `AmbiguousFirstRowBoundariesRejectThePage`
- `MissingBoundaryBelowTheHeadingDoesNotTurnItIntoALesson`
- `TimetablePreservesParallelLessonsAndEmptyRoom`
- `TimetableRejectsAmbiguousParallelPairing`
- `CollapsesOnlyRepeatedVoicingMarksFollowingHalfwidthKana`
- `PaintedThinRectanglesProvideRulesWithoutBroadHighlightEdges`
- `SavedPdfTextIsReadOnlyForTheRequestedPageEvenWithoutATimetableGrid`
- `ReaderVerifiesACompleteSyntheticPdfWithExplicitUnicodeAndFontMetrics`
- `ReaderRejectsMissingMappingAndFormObjects`

## [tests/Takupoke.Integration.Tests/PdfBoundaryTests.cs](../../tests/Takupoke.Integration.Tests/PdfBoundaryTests.cs)

- `CombinedRuledTablesMatchEveryPrintedLesson`
- `OffsetHeadingEdgesRetainTheWholeUpperLesson`
- `SharedPartSurvivesShortRowsAndNeighbouringDividers`
- `LastPeriodHeightDeterminesWhetherTheThirdIsShared`
- `BottomFrameCannotAppendNotesToTheLastFullWidthLesson`
- `RecoveryKeepsFirstPeriodUpperPartAndBottomExtension`
- `SharedRecoveryTextIsClaimedOnceAndShownToBothClasses`
- `ShortBreaksPreserveExamAndReturnPeriodsInBothReaders`
- `ExamSpacerMustBeEmptyInBothReaders`
- `DistantReturnDatesCanShareTheirRowWithAClassHeading`
- `SegmentedKomaBandStopsBeforeTheSharedLessonDivider`
- `PartialSingleDayKomaBorderIsNotALesson`
- `ReturnCannotDropAnUnlabelledLessonBetweenBorders`
- `ThinStrokeUsesItsPrintedWidthAndStillRejectsCoveringInk`
- `DenseBottomRulesAreBoundedAndGridLookupsCanBeCancelled`
- `AdjacentThirdsTakePrecedenceOverADisplacedLine`
- `RecoveryBindsAMergedLowerPartToBothPeriodsOnly`
- `TimeAndNotesAboveTheFirstReturnClassAreOutsideTheLessons`
- `LongClassColumnDoesNotTurnTheFollowingFrameIntoLessons`
- `ShortBreakInTheSavedPdfSurvivesExtractionAndRecovery`
- `OffsetHalvesOfABrokenSideStillCloseTheMergedBottom`
- `RecoveryDoesNotClassifyAnEntireUpperTierAsNotes`

## [tests/Takupoke.Integration.Tests/PdfVisibilityTests.cs](../../tests/Takupoke.Integration.Tests/PdfVisibilityTests.cs)

- `SpecialTextShowOrderIncludesEmptyStringsQuotesAndWholeTJ`
- `RealFontSpecialControlsKeepFullExamAndReturnTimetables`
- `SpecialPaintMustProveActualTextVisibility`
- `IndependentCompoundFillControlsKeepTheSpecialTimetable`
- `HiddenSpecialReplacementKeepsPreviousGoodAfterEncryptedStoreRestart`
- `RealFontSpecialReaderAcceptsOnlyClipsContainingEveryGlyphAndRule`
- `SpecialStrokePaintRequiresItsOutlineUnlessTheCompleteSameInkFillRemains`
- `SameInkModeTwoRequiresTheEntireOpaqueFilledGlyphInsideTheClip`
- `SpecialClipBoundsMiterJoinsAndRefusesUnboundedDeviceHairlines`
- `SpecialClipContainsStrokeInkIncludingTransformAndTextMode`
- `RectangularSpecialClipsPreserveOnlyUncutInkAndRestoreOnQ`
- `IntersectingFilledRulesAndPartialEarlierBackgroundKeepContrastChecks`
- `OrdinaryTimetablesKeepTheirCompleteBackgroundRequirement`
- `FilledRuleCentresCannotBeCoveredHalfwayAlongTheirLength`
- `ScopedReturnSubsetCannotReplaceTheFullReturnAfterRestart`
- `FivePageExamScopeSurvivesEncryptedRestartAndMalformedReplacement`
- `RuleContrastUsesTheActualOpaqueBackgroundAndRejectsLaterCover`
- `MergedAndVisibleSplitRuleControlsUseTheirActualPeriodSpan`
- `InvisibleStrokeOrFilledBoundaryCannotChangeTheAcceptedMergedSpan`
- `ATableOfThinFillsDrawnAfterTheTextKeepsItsLesson`
- `ARefusalByAnEarlierReaderIsReadAgainFromTheSameFile`
- `ALaterLineMayOnlyEnterTheEmptyEdgeOfALetter`
- `CrossingThinFillsMustHaveTheSameColour`
- `EntirelyWhiteRulesCannotProveAWhitePageTable`
- `CroppedOutAndAnnotationObscuredTimetablesRejectTheWholeInput`
- `FullCropAndNoAnnotationControlsKeepTheSameLesson`
- `RealFontControlUsesItsActualCidMappingAndProducesOneFictionalLesson`
- `DeviceColourSpaceWhiteInkStillRejectsTheWholeInput`
- `DeviceColourSpacesTrackRestorationImplicitSelectionAndInitialBlack`
- `UnverifiedSpacesAndIncorrectComponentCountsAreRejected`
- `StandardDeviceColourSpaceOperatorsProduceTheSameVerifiedBlackLesson`
- `VisibleBlackDeviceColoursAndRestoredStatesKeepTheLesson`
- `WhiteTextOnTheWhitePageRejectsTheWholeInput`
- `OpaqueColouredBackgroundsAreComparedRatherThanDroppingWhiteLetters`
- `StrokeAndFillModesRequireVerifiedVisibleInk`
- `UnprovedTransparencyAndBlendModesRejectInsteadOfPretendingOpaque`
- `LaterPaintAndMixedInvisibleCellsCannotBecomePartialSuccess`
- `PartialBackgroundsAndOverlappingFillSubpathsRemainUnverified`
- `ColourValidationPreservesCancellationAndRejectsUnverifiedColourSpaces`
- `InvisibleReplacementKeepsThePreviousAnalysisAndBothOriginalsAcrossRestart`
