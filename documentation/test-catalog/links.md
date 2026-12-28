# リンク・検索・名称対応

対応関係・宣言名・実行方法のSHA-256：
`4fd9e071d3d744011a197ea0b68634260b4719a68063f02a7f5e3eeff84070f8`

環境：Linux／Windows .NET（WinUI操作はWindows限定）

```bash
dotnet test tests/Takupoke.Core.Tests --configuration Release
dotnet test tests/Takupoke.Integration.Tests --configuration Release
```

## 変更時に確認するソース

- [src/Takupoke.Core/DisplayText.cs](../../src/Takupoke.Core/DisplayText.cs)
- [src/Takupoke.Core/LinkModels.cs](../../src/Takupoke.Core/LinkModels.cs)
- [src/Takupoke.Core/LinkSearch.cs](../../src/Takupoke.Core/LinkSearch.cs)
- [src/Takupoke.Core/SchoolNames.cs](../../src/Takupoke.Core/SchoolNames.cs)
- [src/Takupoke.Core/MappingRules.cs](../../src/Takupoke.Core/MappingRules.cs)

## [tests/Takupoke.Core.Tests/LinkSearchTests.cs](../../tests/Takupoke.Core.Tests/LinkSearchTests.cs)

- `SetupUsesTheExactFileListLabelFromThePublicFeed`
- `LateSearchTermsRetainMatchesAndMatchKindPriority`
- `LongVowelVariantsKeepTheirVowel`
- `LongUVowelNeverBecomesO`
- `NormalizesKanaLatinAndPunctuation`
- `MatchesRomajiQueries`
- `AcceptsOnlySupportedLinkTargets`

## [tests/Takupoke.Core.Tests/MappingRulesTests.cs](../../tests/Takupoke.Core.Tests/MappingRulesTests.cs)

- `PreparedLookupsChooseTheSameRulesAsReadingTheWholeList`
- `ManyRulesDoNotSlowDownEveryName`
- `ExactSubjectSpellingTakesPriorityWithinThePreferredClass`
- `AnExplicitOrdinarySubjectIsNotHiddenByOmittedInternationalPrefix`
- `ConditionalTeacherUsesExactThenUniqueWidthMatchInItsOwnContext`
- `OmittedInternationalShortSubjectStillResolvesItsConditionalTeacher`
- `ClassSpecificRulesTakePriorityAndMetadataKeepsSeparators`
- `ContextualTeacherRequiresMatchingYearClassAndCanonicalSubject`
- `SeparatesOnlyConfirmedMetadata`
- `ConflictingExplicitMetadataPreservesOriginalSubject`
- `AmbiguousNormalizedAliasesAreNotGuessed`
- `ScopedInternationalRuleWinsOverGenericAliasRegardlessOfOrder`
- `ContextualTeacherAndConfirmedRoomSeparateInEitherOrder`

## [tests/Takupoke.Core.Tests/SchoolNamesTests.cs](../../tests/Takupoke.Core.Tests/SchoolNamesTests.cs)

- `IdentityRuleKeepsTheSavedLessonNameUntilASyllabusMatchIsFound`
- `OnlyTheMatchingYearGradeDepartmentAndSubjectsTeachersCanExpandNames`
- `ChangeOnlyAbbreviationsUseConfirmedSuffixesAndKeepUnknownParentheses`
- `ReturnNotesWinOnlyForReturnsAndConflictingRoomsStayUnchanged`
- `FirstYearUsesAllDepartmentsAndThePrintedElectiveOrder`

## [tests/Takupoke.Core.Tests/LinkColorTests.cs](../../tests/Takupoke.Core.Tests/LinkColorTests.cs)

- `ListWithAnUnknownColorIsAcceptedAndShowsThatLinkInGray`
- `MergedListsPreferPublicIdsAndPreserveTieOrder`
- `OtherDefectsStillRejectTheWholeList`
- `UnknownPersonalColorIsKeptButNeverNewlyAccepted`
