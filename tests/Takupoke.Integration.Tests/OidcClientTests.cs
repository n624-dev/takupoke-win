using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Takupoke.Infrastructure.Api;
using Takupoke.Infrastructure.Authentication;
using Takupoke.Infrastructure.Storage;
using Xunit;

namespace Takupoke.Integration.Tests;

public sealed class OidcClientTests
{
    private static readonly DateTimeOffset Now = new(2032, 4, 5, 0, 0, 0, TimeSpan.Zero);
    [Fact]
    public void AuthorizationUsesSeparateRandomStateNonceAndS256Verifier()
    {
        var first = OidcClient.CreateAttempt(); var second = OidcClient.CreateAttempt();
        Assert.NotEqual(first.State, first.Nonce); Assert.NotEqual(first.State, second.State);
        Assert.Equal(43, first.Verifier.Length);
        Assert.Contains("code_challenge_method=S256", first.AuthorizationUri.Query);
        Assert.Contains("code_challenge=" + OidcClient.Base64Url(SHA256.HashData(Encoding.ASCII.GetBytes(first.Verifier))), first.AuthorizationUri.Query);
    }
    [Fact]
    public void CallbackRequiresCorrectProtocolPathUniqueStateAndCode()
    {
        var attempt = OidcClient.CreateAttempt();
        Assert.Equal("fake-code", OidcClient.ValidateCallback(new(OidcClient.RedirectUri + "?code=fake-code&state=" + attempt.State), attempt));
        foreach (var callback in new[]
        {
            OidcClient.RedirectUri + "?code=fake-code&state=wrong",
            OidcClient.RedirectUri + "?code=fake-code&state=" + attempt.State + "&state=" + attempt.State,
            OidcClient.RedirectUri + "?code=fake-code&state=" + attempt.State + "&error=fake",
            "https://example.invalid/oauth/callback?code=fake-code&state=" + attempt.State,
            "jp.n624.takupoke.win://example.invalid/oauth/callback?code=fake-code&state=" + attempt.State
        }) Assert.Throws<ApiException>(() => OidcClient.ValidateCallback(new(callback), attempt));
    }
    [Fact]
    public void ValidEs256TokenIsVerifiedUsingJwksCoordinates()
    {
        var token = Token();
        OidcClient.ValidateIdToken(token.Jwt, token.Jwks, "fake-nonce", Now);
    }
    [Theory]
    [InlineData("issuer")]
    [InlineData("audience")]
    [InlineData("nonce")]
    [InlineData("expired")]
    [InlineData("issuedFuture")]
    [InlineData("tooLong")]
    [InlineData("assurance")]
    [InlineData("method")]
    [InlineData("algorithm")]
    [InlineData("signature")]
    [InlineData("duplicateKey")]
    public void RejectsEachInvalidSecurityClaimAndSignature(string mutation)
    {
        var token = Token(mutation);
        Assert.Equal(ApiFailure.Authentication, Assert.Throws<ApiException>(() => OidcClient.ValidateIdToken(token.Jwt, token.Jwks, "fake-nonce", Now)).Failure);
    }
    private static (string Jwt, byte[] Jwks) Token(string? mutation = null, string nonce = "fake-nonce")
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var publicKey = key.ExportParameters(false);
        var header = new { alg = mutation == "algorithm" ? "none" : "ES256", typ = "JWT", kid = "fake-key" };
        var claims = new JsonObject
        {
            ["iss"] = mutation == "issuer" ? "https://example.invalid/" : OidcClient.Issuer,
            ["aud"] = mutation == "audience" ? "takupoke-ios" : OidcClient.ClientId,
            ["nonce"] = mutation == "nonce" ? "wrong" : nonce, ["sub"] = "fake-subject",
            ["acr"] = mutation == "assurance" ? "fake-assurance" : mutation is "schoolNetwork" or "networkAssurance" ? "urn:takunin:assurance:standard" : "urn:takunin:assurance:strict",
            ["amr"] = new JsonArray(mutation == "method" ? "fake-method" : mutation is "schoolNetwork" or "networkMethod" ? "school_network" : "microsoft"),
            ["iat"] = Now.ToUnixTimeSeconds() + (mutation == "issuedFuture" ? 31 : 0),
            ["exp"] = Now.ToUnixTimeSeconds() + (mutation == "expired" ? 0 : mutation == "tooLong" ? 601 : 300)
        };
        var signing = OidcClient.Base64Url(DataCodec.Encode(header)) + "." + OidcClient.Base64Url(Encoding.UTF8.GetBytes(claims.ToJsonString()));
        var signature = key.SignData(Encoding.ASCII.GetBytes(signing), HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
        if (mutation == "signature") signature[0] ^= 1;
        var jwk = new { kid = "fake-key", kty = "EC", crv = "P-256", alg = "ES256", use = "sig", x = OidcClient.Base64Url(publicKey.Q.X!), y = OidcClient.Base64Url(publicKey.Q.Y!) };
        return (signing + "." + OidcClient.Base64Url(signature), DataCodec.Encode(new { keys = mutation == "duplicateKey" ? new[] { jwk, jwk } : [jwk] }));
    }
    [Fact]
    public void OnlyLinksAndTheSyllabusMayUseTheSchoolNetwork()
    {
        const string standard = "acr_values=urn%3Atakunin%3Aassurance%3Astandard";
        foreach (var (kinds, scope, network) in new (DataSet[], string, bool)[]
        {
            ([DataSet.Links], "openid links.read", true), ([DataSet.Syllabus], "openid links.read", true), ([DataSet.Links, DataSet.Syllabus], "openid links.read", true),
            ([DataSet.Mapping], "openid mapping.read", false), ([DataSet.Links, DataSet.Times], "openid mapping.read links.read", false), (Enum.GetValues<DataSet>(), "openid mapping.read links.read", false)
        })
        {
            var attempt = OidcClient.CreateAttempt(kinds); Assert.Equal((scope, network), (attempt.Scope, attempt.SchoolNetwork));
            Assert.Contains("scope=" + Uri.EscapeDataString(scope) + "&", attempt.AuthorizationUri.Query); Assert.Equal(network, attempt.AuthorizationUri.Query.Contains(standard));
        }
        Assert.Throws<ArgumentException>(() => OidcClient.CreateAttempt([]));
        var token = Token("schoolNetwork"); OidcClient.ValidateIdToken(token.Jwt, token.Jwks, "fake-nonce", Now, schoolNetwork: true);
        Assert.Throws<ApiException>(() => OidcClient.ValidateIdToken(token.Jwt, token.Jwks, "fake-nonce", Now));
        token = Token(); OidcClient.ValidateIdToken(token.Jwt, token.Jwks, "fake-nonce", Now, schoolNetwork: true);
        foreach (var mixed in new[] { "networkAssurance", "networkMethod", "assurance", "method", "signature" })
        { token = Token(mixed); Assert.Throws<ApiException>(() => OidcClient.ValidateIdToken(token.Jwt, token.Jwks, "fake-nonce", Now, schoolNetwork: true)); }
    }
    [Theory]
    [InlineData("openid links.read", true)]
    [InlineData("links.read openid", true)]
    [InlineData("openid mapping.read links.read", false)]
    [InlineData("openid", false)]
    public async Task TheAnswerMustGrantExactlyTheRequestedScope(string granted, bool accepted)
    {
        var attempt = OidcClient.CreateAttempt([DataSet.Links]); var token = Token("schoolNetwork", attempt.Nonce);
        using var http = new HttpClient(new Answers(token.Jwks, new { token_type = "Bearer", expires_in = 300, scope = granted, access_token = "fake-access", id_token = token.Jwt }));
        var exchange = new OidcClient(http, new Clock()).ExchangeAsync(new(OidcClient.RedirectUri + "?code=fake-code&state=" + attempt.State), attempt);
        if (accepted) Assert.Equal("fake-access", await exchange);
        else Assert.Equal(ApiFailure.Authentication, (await Assert.ThrowsAsync<ApiException>(() => exchange)).Failure);
    }
    private sealed class Clock : TimeProvider { public override DateTimeOffset GetUtcNow() => Now; }
    private sealed class Answers(byte[] jwks, object token) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellation) => Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK)
            { Content = new ByteArrayContent(request.RequestUri!.AbsolutePath == "/oauth/jwks" ? jwks : DataCodec.Encode(token)) });
    }
    [Fact]
    public void ErrorCallbackMustMatchRedirectAndStateAndContainNoCode()
    {
        var attempt = OidcClient.CreateAttempt();
        Assert.True(OidcClient.IsAuthenticatedErrorCallback(new(OidcClient.RedirectUri + "?error=access_denied&state=" + attempt.State), attempt));
        Assert.False(OidcClient.IsAuthenticatedErrorCallback(new(OidcClient.RedirectUri + "?error=access_denied&state=forged"), attempt));
        Assert.False(OidcClient.IsAuthenticatedErrorCallback(new(OidcClient.RedirectUri + "?error=access_denied&state=" + attempt.State + "&code=fake"), attempt));
        Assert.False(OidcClient.IsAuthenticatedErrorCallback(new("https://example.invalid/oauth/callback?error=access_denied&state=" + attempt.State), attempt));
    }

}
