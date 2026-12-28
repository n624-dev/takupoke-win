# OIDC・実認証・取消

対応関係・宣言名・実行方法のSHA-256：
`1359d38f2641e21a24e900d650953b25ea3ad5455603fffe0d2526450cf7af16`

環境：Linux／Windows .NET（WinUI操作はWindows限定）

```bash
dotnet test tests/Takupoke.Core.Tests --configuration Release
dotnet test tests/Takupoke.Integration.Tests --configuration Release
```

## 変更時に確認するソース

- [src/Takupoke.Infrastructure/Authentication/OidcClient.cs](../../src/Takupoke.Infrastructure/Authentication/OidcClient.cs)

## [tests/Takupoke.Integration.Tests/OidcClientTests.cs](../../tests/Takupoke.Integration.Tests/OidcClientTests.cs)

- `AuthorizationUsesSeparateRandomStateNonceAndS256Verifier`
- `CallbackRequiresCorrectProtocolPathUniqueStateAndCode`
- `ValidEs256TokenIsVerifiedUsingJwksCoordinates`
- `RejectsEachInvalidSecurityClaimAndSignature`
- `LessonTimesRequireStrictSchoolAccountAuthentication`
- `TheAnswerMustGrantExactlyTheRequestedScope`
- `ErrorCallbackMustMatchRedirectAndStateAndContainNoCode`
