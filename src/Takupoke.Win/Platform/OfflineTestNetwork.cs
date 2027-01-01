using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using Takupoke.Core;
using Takupoke.Infrastructure.Api;
using Takupoke.Infrastructure.Authentication;
using Takupoke.Infrastructure.Storage;

namespace Takupoke.Win.Platform;

// CI-only in-memory transport. It never delegates any request to a network handler.
// The same built/installed executable exercises callback routing and OIDC validation.
internal sealed class OfflineTestNetwork : HttpMessageHandler
{
    private readonly string _root;
    private readonly ECDsa _key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    private string? _nonce, _scope;
    private int _tokenRequests;
    private int _privateRequests;
    internal OfflineTestNetwork(string root)
    {
        if (Environment.GetEnvironmentVariable("TAKUPOKE_OFFLINE_TEST_MODE") != "1") throw new InvalidOperationException("An isolated offline test is required.");
        _root = root;
    }
    private string Mode => File.Exists(Path.Combine(_root, "offline-auth-mode.txt")) ? ReadProbe(Path.Combine(_root, "offline-auth-mode.txt")).Trim() : "disabled";
    private string Revision => File.Exists(Path.Combine(_root, "offline-auth-revision.txt")) ? ReadProbe(Path.Combine(_root, "offline-auth-revision.txt")).Trim() : new string('B', 43);
    internal void OpenBrowser(Uri authorization)
    {
        if (Mode == "disabled") throw new InvalidOperationException("CI does not launch a real browser or authenticate.");
        var query = authorization.Query.TrimStart('?').Split('&').Select(part => part.Split('=', 2))
            .ToDictionary(pair => Uri.UnescapeDataString(pair[0]), pair => Uri.UnescapeDataString(pair[1]));
        _nonce = query["nonce"]; _scope = query["scope"];
        // Only this synthetic state's file is used to send a fake OS callback.
        WriteProbe("offline-auth-state.txt", query["state"]);
    }
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
    {
        if (Mode == "disabled") throw new InvalidOperationException("CI does not perform network requests.");
        var uri = request.RequestUri!;
        if (uri.Host != "takupoke-api.n624.jp" && uri.Host != "takuma-gakunin.n624.jp") throw new InvalidOperationException("Unexpected offline request.");
        if (uri.AbsolutePath.StartsWith("/v2/", StringComparison.Ordinal))
        {
            if (request.Headers.Authorization is not null) throw new InvalidOperationException("Unexpected credentials.");
            if (Mode == "fail" && uri.AbsolutePath.StartsWith("/v2/links/", StringComparison.Ordinal)) return new(HttpStatusCode.ServiceUnavailable);
        }
        if (uri.AbsolutePath.StartsWith("/v3/syllabus/", StringComparison.Ordinal))
        {
            if (request.Headers.Authorization is not null) throw new InvalidOperationException("Unexpected credentials.");
            // A syllabus for reading inside the app is distributed only when the test names its school year.
            var yearFile = Path.Combine(_root, "offline-syllabus-year.txt");
            if (!File.Exists(yearFile)) return new(HttpStatusCode.NotFound);
            var year = ReadProbe(yearFile).Trim(); var metadata = uri.AbsolutePath.EndsWith("/revision", StringComparison.Ordinal);
            var table = new SyllabusTable([], []);
            var response = metadata ? Response([]) : Response(DataCodec.Encode(new DepartmentSyllabus(3, 39, uri.AbsolutePath.Split('/')[3], int.Parse(year, System.Globalization.CultureInfo.InvariantCulture),
                [new("fake-1", "subject_code", 2030, "架空科目A", "専門", "必修", [1], ["Fictional Instructor A"], "", "", "", "", "", "", "", "", "", [], table, table)])), "application/json");
            if (metadata) response.Headers.ETag = new('"' + Revision + '"'); else response.Headers.Add("X-Syllabus-Revision", Revision);
            response.Headers.Add("X-Syllabus-Year", year);
            return response;
        }
        if (uri.AbsolutePath.EndsWith("-revision", StringComparison.Ordinal) || uri.AbsolutePath.EndsWith("/revision", StringComparison.Ordinal))
        {
            var response = Response([]); response.Headers.ETag = new('"' + Revision + '"'); return response;
        }
        if (uri.AbsolutePath == "/oauth/token")
        {
            WriteProbe("offline-token-requests.txt", (++_tokenRequests).ToString());
            while (Mode == "hold") await Task.Delay(50, token);
            if (Mode == "fail") return new(HttpStatusCode.BadRequest) { Content = new StringContent("{}") };
            var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            var header = new { alg = "ES256", typ = "JWT", kid = "fake-offline-key" };
            var claims = new { iss = OidcClient.Issuer, aud = OidcClient.ClientId, nonce = _nonce, sub = "fake-offline-subject",
                acr = "urn:takunin:assurance:strict", amr = new[] { "microsoft" }, iat = now, exp = now + 300 };
            var signing = OidcClient.Base64Url(DataCodec.Encode(header)) + "." + OidcClient.Base64Url(DataCodec.Encode(claims));
            var jwt = signing + "." + OidcClient.Base64Url(_key.SignData(Encoding.ASCII.GetBytes(signing), HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation));
            return Response(DataCodec.Encode(new { token_type = "Bearer", expires_in = 300, scope = _scope, access_token = "fake-offline-access", id_token = jwt }), "application/json");
        }
        if (uri.AbsolutePath == "/oauth/jwks")
        {
            var key = _key.ExportParameters(false);
            return Response(DataCodec.Encode(new { keys = new[] { new { kid = "fake-offline-key", kty = "EC", crv = "P-256", alg = "ES256", use = "sig",
                x = OidcClient.Base64Url(key.Q.X!), y = OidcClient.Base64Url(key.Q.Y!) } } }), "application/json");
        }
        if (!uri.AbsolutePath.StartsWith("/v2/", StringComparison.Ordinal))
        {
            if (request.Headers.Authorization?.Parameter != "fake-offline-access") throw new InvalidOperationException("A validated fake token is required.");
            WriteProbe("offline-private-requests.txt", (++_privateRequests).ToString());
        }
        if (uri.AbsolutePath is "/v2/links/public" or "/v2/links/campus")
        {
            var link = new LinkItem("fake-study", "fake-category", "架空学習リンク", "https://example.invalid/", "blue", true, 1, true, 1, [], "架空学習リンク|かくうがくしゅうりんく|kakuugakushuurinku");
            var payload = new LinksPayload("v2", "sha256-" + new string('a', 64), [new("fake-category", "架空カテゴリ", 1,
                [link, link with { Id = "fake-second", Label = "架空の別リンク", SortOrder = 0, SearchTerms = "別リンク" }])], "public");
            if (uri.AbsolutePath == "/v2/links/campus") payload = payload with { Access = "campus", Categories = [] };
            var response = Response(DataCodec.Encode(payload), "application/json"); response.Headers.Add("X-Links-Revision", Revision); return response;
        }
        if (uri.AbsolutePath == "/timetable-times")
        { var response = Response(DataCodec.Encode(new { schemaVersion = 1, days = Array.Empty<object>() }), "application/json"); response.Headers.Add("X-Timetable-Times-Revision", Revision); return response; }
        if (uri.AbsolutePath == "/v2/syllabus")
        {
            var data = new SyllabusData(2, 39, [new("37", 2032, [new("fake-1", "subject_code", "架空科目A", "専門", "必修", [3], ["1Q"], 2030, ["Fictional Instructor A"])])]);
            var response = Response(DataCodec.Encode(data), "application/json"); response.Headers.Add("X-Syllabus-Revision", Revision); return response;
        }
        throw new InvalidOperationException("Unexpected offline request.");
    }
    private static HttpResponseMessage Response(byte[] bytes, string? type = null)
    {
        var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) };
        response.Headers.ETag = new("\"fake-offline-etag\"");
        if (type is not null) response.Content.Headers.ContentType = new MediaTypeHeaderValue(type);
        return response;
    }
    private static string ReadProbe(string path) => ProbeFile.Read(path);
    private void WriteProbe(string name, string value) => ProbeFile.Write(Path.Combine(_root, name), value);
    protected override void Dispose(bool disposing) { if (disposing) _key.Dispose(); base.Dispose(disposing); }
}
