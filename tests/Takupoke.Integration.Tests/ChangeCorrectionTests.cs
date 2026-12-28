using System.Security.Cryptography;
using System.Text.Json.Nodes;
using Microsoft.Data.Sqlite;
using Takupoke.Core;
using Takupoke.Infrastructure.Materials;
using Takupoke.Infrastructure.Parsing;
using Takupoke.Infrastructure.Storage;
using Takupoke.Testing;
using Xunit;

namespace Takupoke.Integration.Tests;

public sealed class ChangeCorrectionTests : IAsyncLifetime
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "takupoke-correction-" + Guid.NewGuid());
    private readonly Protector _protector = new();
    private readonly FakeIdentity _identity = new();
    private SchoolDataStore _store = null!;
    private MaterialCoordinator _coordinator = null!;
    private string FilePath => Path.Combine(_root, "完全架空変更.xlsx");
    private string DataRoot => Path.Combine(_root, "data");
    private MaterialAnalysis _previous = null!;

    [Theory]
    [InlineData("時限", null)]
    [InlineData("校 時", "4")]
    [InlineData("月日", null)]
    [InlineData("月日", "2032/7/14")]
    public async Task WithdrawingOrReplacingACorrectionRemovesItsOldSlotEvenWhileAnotherRowIsPending(string header, string? replacement)
    {
        var date = header == "月日";
        var column = date ? 2 : 4;
        await File.WriteAllBytesAsync(FilePath, FictionalChangeWorkbook.Create(sheet =>
        {
            Remove(sheet, "3", "4");
            var ns = FictionalChangeWorkbook.Namespace;
            void Set(string cell, string value) => sheet.Descendants(ns + "c").Single(c => (string?)c.Attribute("r") == cell)
                .Descendants(ns + "t").Single().Value = value;
            Set("B2", "全"); Set("C2", "2032/7/17");
            Set("E5", date ? "1" : "2");
            if (!date) { Set("E1", header); Set("C5", "2032/7/17"); Set("D5", "土"); }
        }));
        await _coordinator.RefreshAsync(MaterialKind.Changes, 2032);
        await Save(await Open(), new() { [5] = ChangeRowEdit.None.WithValue(column, date ? "2032/7/17" : "1", header) });
        var corrected = (await Analysis())!;
        Assert.Equal(2, Assert.Single(corrected.UnresolvedChanges!).SourceRow);
        var old = Assert.Single(corrected.ScheduleChanges!);
        Assert.Equal(("2032-07-17", "1"), (old.ChangeDate, old.Period));
        await Save(await Open(), replacement is null ? [] : new() { [5] = ChangeRowEdit.None.WithValue(column, replacement, header) });
        var current = Assert.Single((await Analysis())!.ScheduleChanges!);
        Assert.Equal(date ? (replacement is null ? "2032-07-12" : "2032-07-14", "1") : ("2032-07-17", replacement ?? "2"),
            (current.ChangeDate, current.Period));
        var fingerprint = NotificationDiff.Fingerprint(old).Fingerprint;
        Assert.Contains(fingerprint, (await Analysis())!.UndoneChanges!);
        await _store.DisposeAsync();
        _store = new(DataRoot, _protector);
        _coordinator = new(_store, new(_identity));
        await Save(await Open(), new() { [5] = ChangeRowEdit.None.WithValue(column, date ? "2032/7/17" : "1", header) });
        var restored = (await Analysis())!;
        Assert.Equal(fingerprint, NotificationDiff.Fingerprint(Assert.Single(restored.ScheduleChanges!)).Fingerprint);
        Assert.DoesNotContain(fingerprint, restored.UndoneChanges ?? []);
    }

    [Fact]
    public async Task ConfirmedBlankOptionalHeadingKeepsCorrectionsOnReanalysis()
    {
        var session = await Open();
        var draft = new ChangeEditorDraft(session.Review, 2032);
        var note = draft.Table.Headers.ToList().IndexOf("備考");
        draft.SetHeader(note, "");
        draft.SetExcluded(3, true); draft.SetExcluded(4, true);
        draft.SetValue(2, 6, "架空科目B");
        await _coordinator.SaveChangeEditsAsync(session, draft.Reviewed, draft.Edits, 2032);
        var reopened = (await Open()).Review;
        Assert.Equal("", reopened.Layout.Headers[note]); Assert.Empty(reopened.Previous);
        Assert.Equal(draft.Edits, reopened.Edits);
        Assert.True((await _coordinator.ReparseAsync(MaterialKind.Changes, 2032)).Parsed);
        Assert.Equal("架空科目B", (await Analysis())!.Changes![0].AfterSubject);
        Assert.Empty((await Source()).PersonalChanges!.History);
    }

    public async Task InitializeAsync()
    {
        Directory.CreateDirectory(_root);
        _store = new(DataRoot, _protector);
        _coordinator = new(_store, new(_identity));
        await File.WriteAllBytesAsync(FilePath, FictionalChangeWorkbook.Valid());
        Assert.True((await _coordinator.SelectAsync(MaterialKind.Changes, FilePath, 2032)).Parsed);
        _previous = (await Analysis())!;
        await File.WriteAllBytesAsync(FilePath, FictionalChangeWorkbook.Create());
        Assert.False((await _coordinator.RefreshAsync(MaterialKind.Changes, 2032)).Parsed);
    }

    [Fact]
    public async Task SavedCorrectionsPersistWithTheAnalysisAndSurviveRefreshReparseAndRestart()
    {
        var session = await Open();
        Assert.Null((await Source()).PersonalChanges); Assert.Equal(_previous.OriginalId, (await Analysis())!.OriginalId);
        await Save(session, Excluding(3, 4));
        var accepted = (await Analysis())!; var source = await Source();
        Assert.Equal(["架空科目A", "架空科目C"], accepted.Changes!.Select(change => change.AfterSubject));
        Assert.Equal([3, 4], ExcludedRows(source)); Assert.Equal(source.Id, accepted.OriginalId);
        Assert.True(accepted.Personal); Assert.True(accepted.PersonalEdit); Assert.NotNull(accepted.NoticeEvidence);
        Assert.True(MaterialCoordinator.AnalysisMatches(accepted, source, MaterialKind.Changes, 2032));
        Assert.Null((await _store.ReadAsync<MaterialAttempt>(await _store.BeginAsync(), "attempt.Changes"))!.Failure);
        _identity.Value = "fake-same-content-replacement";
        Assert.True((await _coordinator.RefreshAsync(MaterialKind.Changes, 2032)).Parsed);
        Assert.Equal(_identity.Value, (await Source()).FileIdentity); Assert.True((await Analysis())!.PersonalEdit);
        Assert.True((await _coordinator.ReparseAsync(MaterialKind.Changes, 2032)).Parsed);
        Assert.False((await Analysis())!.PersonalEdit);
        await _store.DisposeAsync();
        _store = new(DataRoot, _protector);
        _coordinator = new(_store, new(_identity));
        Assert.True((await _coordinator.RefreshAsync(MaterialKind.Changes, 2032)).Parsed);
        Assert.True((await _coordinator.ReparseAsync(MaterialKind.Changes, 2032)).Parsed);
        Assert.Equal([3, 4], ExcludedRows(await Source()));
        var reopened = await Open();
        Assert.Equal([3, 4], reopened.Review.Edits.Keys.Order()); Assert.Equal((await Source()).PersonalChanges, reopened.Review.Baseline);
    }

    [Fact]
    public async Task AnUpdatedFileKeepsCorrectionsOfUnchangedRowsAndNeverRevivesAReplacedOne()
    {
        await Save(await Open(), Excluding(3, 4));
        var original = await File.ReadAllBytesAsync(FilePath);
        await File.WriteAllBytesAsync(FilePath, FictionalChangeWorkbook.Create(sheet => Subject(sheet, "架空科目C", "架空更新科目D")));
        Assert.True((await _coordinator.RefreshAsync(MaterialKind.Changes, 2032)).Parsed);
        Assert.Equal(["架空科目A", "架空更新科目D"], (await Analysis())!.Changes!.Select(change => change.AfterSubject));
        Assert.Equal([3, 4], ExcludedRows(await Source()));

        // The school rewrote an excluded row: its decision no longer applies, even after the old wording returns.
        await File.WriteAllBytesAsync(FilePath, FictionalChangeWorkbook.Create(sheet => Subject(sheet, "架空除外科目B", "架空訂正科目B")));
        Assert.False((await _coordinator.RefreshAsync(MaterialKind.Changes, 2032)).Parsed);
        var source = await Source(); Assert.Equal([4], ExcludedRows(source)); Assert.Equal(3, Assert.Single(source.PersonalChanges!.History).Row);
        Assert.Equal(["架空科目A", "架空更新科目D"], (await Analysis())!.Changes!.Select(change => change.AfterSubject));
        await File.WriteAllBytesAsync(FilePath, original);
        Assert.False((await _coordinator.RefreshAsync(MaterialKind.Changes, 2032)).Parsed);
        Assert.Equal([4], ExcludedRows(await Source()));
    }

    [Fact]
    public async Task CorrectionsBelongToOneYearAndOnePath()
    {
        await Save(await Open(), Excluding(3, 4));
        Assert.False((await _coordinator.ReparseAsync(MaterialKind.Changes, 2033)).Parsed);
        Assert.Equal([3, 4], ExcludedRows(await Source()));
        Assert.True((await _coordinator.ReparseAsync(MaterialKind.Changes, 2032)).Parsed);
        Assert.True((await _coordinator.SelectAsync(MaterialKind.Changes, FilePath, 2032)).Parsed);
        Assert.Equal([3, 4], ExcludedRows(await Source()));
        var other = Path.Combine(_root, "別の架空変更.xlsx"); File.Copy(FilePath, other);
        Assert.False((await _coordinator.SelectAsync(MaterialKind.Changes, other, 2032)).Parsed);
        Assert.Null((await Source()).PersonalChanges);
    }

    [Fact]
    public async Task ExclusionsOfEarlierVersionsBecomeCorrectionsForTheirOwnFileOnly()
    {
        var source = await Source();
        async Task Legacy(ChangeRowSkipConsent consent) => await _store.WriteAsync(await _store.BeginAsync(), "selection.Changes", source with { RowSkipConsent = consent });
        var saved = new ChangeRowSkipConsent(source.Id, source.Digest, 2032, 8, [3, 4]);
        await Legacy(saved with { Digest = "fictional-other-file" });
        Assert.False((await _coordinator.ReparseAsync(MaterialKind.Changes, 2032)).Parsed);
        Assert.Null((await Source()).RowSkipConsent); Assert.Null((await Source()).PersonalChanges);

        await Legacy(saved);
        Assert.True((await _coordinator.ReparseAsync(MaterialKind.Changes, 2032)).Parsed);
        Assert.Null((await Source()).RowSkipConsent); Assert.Equal([3, 4], ExcludedRows(await Source()));

        // The file changed before the update of the app could read it once more.
        await Legacy(saved);
        await File.WriteAllBytesAsync(FilePath, FictionalChangeWorkbook.Create(sheet => Subject(sheet, "架空科目C", "架空更新科目D")));
        Assert.True((await _coordinator.RefreshAsync(MaterialKind.Changes, 2032)).Parsed);
        Assert.Equal([3, 4], ExcludedRows(await Source()));
        Assert.Equal(["架空科目A", "架空更新科目D"], (await Analysis())!.Changes!.Select(change => change.AfterSubject));
    }

    [Fact]
    public async Task StaleOrUnsettledInputAndCancellationCannotSave()
    {
        var session = await Open();
        Assert.Equal(ChangeErrorCode.WeekdayMismatch, (await Assert.ThrowsAsync<ChangeParseException>(() => Save(session, []))).Code);
        await Stale(() => _coordinator.SaveChangeEditsAsync(session, session.Review, Excluding(3, 4), 2033));
        await Stale(() => _coordinator.SaveChangeEditsAsync(session, session.Review with { RequiresLayoutConfirmation = true }, Excluding(3, 4), 2032));
        await Stale(() => _coordinator.SaveChangeEditsAsync(session, session.Review with { Conflicts = new HashSet<int> { 3 } }, Excluding(3, 4), 2032));
        using var cancellation = new CancellationTokenSource(); cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => _coordinator.SaveChangeEditsAsync(session, session.Review, Excluding(3, 4), 2032, cancellation.Token));
        Assert.Null((await Source()).PersonalChanges); Assert.Equal(_previous.OriginalId, (await Analysis())!.OriginalId);

        // Another window's save, then a newer file, make an opened editor stale.
        await Save(await Open(), Excluding(3, 4));
        await Stale(() => Save(session, Excluding(3, 4)));
        var current = await Open();
        await File.WriteAllBytesAsync(FilePath, FictionalChangeWorkbook.Valid());
        await Stale(() => Save(current, Excluding(3)));
        File.Delete(FilePath);
        var latest = await Open();
        await Assert.ThrowsAsync<InvalidDataException>(() => Save(latest, Excluding(3)));

        static async Task Stale(Func<Task> save) => Assert.Equal(ChangeErrorCode.StaleConfirmation, (await Assert.ThrowsAsync<ChangeParseException>(save)).Code);
    }

    [Fact]
    public async Task RefreshAcceptsAnEmptyResultWhenOnlyPreviouslyExcludedRowsRemain()
    {
        await Save(await Open(), Excluding(3, 4));
        Assert.NotEmpty((await Analysis())!.Changes!);
        await File.WriteAllBytesAsync(FilePath, FictionalChangeWorkbook.Create(sheet => Remove(sheet, "2", "5")));
        Assert.True((await _coordinator.RefreshAsync(MaterialKind.Changes, 2032)).Parsed);
        var source = await Source();
        var result = (await Analysis())!;
        Assert.Equal([3, 4], ExcludedRows(source));
        Assert.Empty(result.Changes!);
        Assert.False(result.IsPartial);
        Assert.True(MaterialCoordinator.AnalysisMatches(result, source, MaterialKind.Changes, 2032));
    }

    [Fact]
    public async Task ExcludingEveryChangeStillRequiresANonemptyWorkbook()
    {
        await File.WriteAllBytesAsync(FilePath, FictionalChangeWorkbook.Create(sheet => Remove(sheet, "2", "5")));
        Assert.False((await _coordinator.RefreshAsync(MaterialKind.Changes, 2032)).Parsed);
        await Save(await Open(), Excluding(3, 4));
        var empty = (await Analysis())!; var source = await Source();
        Assert.Empty(empty.Changes!); Assert.False(empty.IsPartial); Assert.Equal([3, 4], ExcludedRows(source));
        Assert.True(MaterialCoordinator.AnalysisMatches(empty, source, MaterialKind.Changes, 2032));
        Assert.Null((await _coordinator.RefreshAsync(MaterialKind.Changes, 2032)).Error); Assert.Empty((await Analysis())!.Changes!);
        Assert.True((await _coordinator.ReparseAsync(MaterialKind.Changes, 2032)).Parsed);
        // A file without any row is still not taken for a withdrawal.
        await File.WriteAllBytesAsync(FilePath, FictionalChangeWorkbook.Create(sheet => Remove(sheet, "2", "3", "4", "5")));
        Assert.False((await _coordinator.RefreshAsync(MaterialKind.Changes, 2032)).Parsed);
        Assert.Equal(empty.OriginalId, (await Analysis())!.OriginalId);
    }

    [Fact]
    public async Task StorageFailureRollsBackCorrectionsAnalysisAndAttemptTogether()
    {
        var session = await Open(); var source = await Source(); var lease = await _store.BeginAsync();
        var beforeAttempt = await _store.ReadAsync<MaterialAttempt>(lease, "attempt.Changes");
        var unapproved = new MaterialAnalysis(source.Id, MaterialKind.Changes, XlsxChangeReader.Version,
            source.Digest, source.OriginalName, DateTimeOffset.UtcNow, 2032, Changes: _previous.Changes) { Personal = true, SourceIdentity = source.Path };
        await Assert.ThrowsAsync<InvalidDataException>(() => _store.SaveAnalysisAsync(lease, unapproved));
        await using (var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        { DataSource = Path.Combine(DataRoot, "school", "school.sqlite"), Pooling = false }.ToString()))
        {
            await connection.OpenAsync();
            using var command = connection.CreateCommand();
            command.CommandText = "CREATE TRIGGER fictional_failure BEFORE UPDATE ON entry " +
                "WHEN NEW.key='attempt.Changes' BEGIN SELECT RAISE(ABORT,'fictional write refusal'); END;";
            await command.ExecuteNonQueryAsync();
        }
        await Assert.ThrowsAsync<SqliteException>(() => Save(session, Excluding(3, 4)));
        Assert.Null((await Source()).PersonalChanges);
        Assert.Equal(_previous.OriginalId, (await Analysis())!.OriginalId);
        Assert.Equal(beforeAttempt, await _store.ReadAsync<MaterialAttempt>(lease, "attempt.Changes"));
    }

    [Fact]
    public async Task PayloadsOfEarlierVersionsRemainReadableAndCorrectionsRoundTrip()
    {
        var json = JsonNode.Parse(DataCodec.Encode(await Source()))!.AsObject();
        Assert.True(json.Remove("personalChanges")); json.Remove("rowSkipConsent");
        Assert.Null(DataCodec.Decode<SourceRecord>(System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(json)).PersonalChanges);
        json = JsonNode.Parse(DataCodec.Encode(_previous))!.AsObject();
        foreach (var name in new[] { "sourceIdentity", "personal", "personalEdit", "noticeEvidence", "undoneChanges" }) json.Remove(name);
        json["rowSkipConsent"] = new JsonObject { ["sourceId"] = "fictional" };
        Assert.False(DataCodec.Decode<MaterialAnalysis>(System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(json)).Personal);

        var session = await Open();
        await Save(session, new() { [3] = new ChangeRowEdit().WithValue(5, "架空修正科目", "科目").WithWeekday(true), [4] = new() { Excluded = true } });
        var saved = (await Source()).PersonalChanges!;
        Assert.Equal(saved, DataCodec.Decode<PersonalChangeSettings>(DataCodec.Encode(saved)));
        var change = Assert.Single((await Analysis())!.Changes!, change => change.PersonallyEdited);
        Assert.Equal(3, change.SourceRow);
    }

    private Task<ChangeEditorSession> Open() => _coordinator.OpenChangeEditorAsync(2032);
    private Task Save(ChangeEditorSession session, Dictionary<int, ChangeRowEdit> edits) => _coordinator.SaveChangeEditsAsync(session, session.Review, edits, 2032);
    private static Dictionary<int, ChangeRowEdit> Excluding(params int[] rows) => rows.ToDictionary(row => row, _ => new ChangeRowEdit { Excluded = true });
    private static IEnumerable<int> ExcludedRows(SourceRecord source) => source.PersonalChanges!.Rows!.Entries.Where(entry => entry.Edit.Excluded).Select(entry => entry.Row);
    private static void Subject(System.Xml.Linq.XDocument sheet, string from, string to) =>
        sheet.Descendants(FictionalChangeWorkbook.Namespace + "t").First(text => text.Value == from).Value = to;
    private static void Remove(System.Xml.Linq.XDocument sheet, params string[] rows) =>
        sheet.Descendants(FictionalChangeWorkbook.Namespace + "row").Where(row => rows.Contains((string?)row.Attribute("r"))).ToList().ForEach(row => row.Remove());
    private async Task<SourceRecord> Source() => (await _store.ReadAsync<SourceRecord>(
        await _store.BeginAsync(), "selection.Changes"))!;
    private async Task<MaterialAnalysis?> Analysis() => await _store.ReadAsync<MaterialAnalysis>(
        await _store.BeginAsync(), "analysis.Changes");
    public async Task DisposeAsync()
    {
        await _store.DisposeAsync(); _protector.Dispose();
        if (Directory.Exists(_root)) Directory.Delete(_root, true);
    }
    private sealed class FakeIdentity : IFileIdentityProvider
    {
        public string Value { get; set; } = "fictional-owned-file";
        public string Identity(FileStream stream) => Value;
    }
    private sealed class Protector : IKeyProtector, IDisposable
    {
        private readonly EnvelopeCipher _cipher = new(RandomNumberGenerator.GetBytes(32));
        public byte[] Protect(byte[] key) => _cipher.Encrypt(key, "fictional-key");
        public byte[] Unprotect(byte[] bytes) => _cipher.Decrypt(bytes, "fictional-key");
        public void Dispose() => _cipher.Dispose();
    }

    private static byte[] WorkbookWithExtraColumn() => FictionalChangeWorkbook.Create(sheet =>
    {
        var ns = FictionalChangeWorkbook.Namespace;
        var row = sheet.Descendants(ns + "row").Single(item => (string?)item.Attribute("r") == "2");
        var extra = new System.Xml.Linq.XElement(row.Elements(ns + "c").Last());
        extra.SetAttributeValue("r", "H2"); row.Add(extra);
    });

    [Fact]
    public async Task ProposedLayoutCannotRetireCorrectionsOrTrustAnOldReviewFlag()
    {
        await Save(await Open(), Excluding(3, 4));
        var original = await Source();
        var bytes = await File.ReadAllBytesAsync(FilePath);
        await File.WriteAllBytesAsync(FilePath, WorkbookWithExtraColumn());
        Assert.False((await _coordinator.RefreshAsync(MaterialKind.Changes, 2032)).Parsed);
        Assert.True((await Open()).Review.RequiresLayoutConfirmation);
        Assert.Equal(original.PersonalChanges, (await Source()).PersonalChanges);
        await File.WriteAllBytesAsync(FilePath, bytes);
        Assert.True((await _coordinator.RefreshAsync(MaterialKind.Changes, 2032)).Parsed);
        Assert.Equal([3, 4], ExcludedRows(await Source()));

        await File.WriteAllBytesAsync(FilePath, FictionalChangeWorkbook.Create(sheet => Subject(sheet, "時限", "校 時")));
        Assert.False((await _coordinator.RefreshAsync(MaterialKind.Changes, 2032)).Parsed);
        Assert.Equal(original.PersonalChanges, (await Source()).PersonalChanges);
        Assert.True((await Open()).Review.RequiresLayoutConfirmation);

        var duplicate = FictionalChangeWorkbook.Create(sheet =>
        {
            var ns = FictionalChangeWorkbook.Namespace;
            var copy = new System.Xml.Linq.XElement(sheet.Descendants(ns + "row").First());
            copy.SetAttributeValue("r", 4);
            foreach (var cell in copy.Elements(ns + "c")) cell.SetAttributeValue("r", ((string)cell.Attribute("r")!)[0] + "4");
            sheet.Descendants(ns + "row").Single(row => (string?)row.Attribute("r") == "4").ReplaceWith(copy);
        });
        await File.WriteAllBytesAsync(FilePath, duplicate);
        await _coordinator.RefreshAsync(MaterialKind.Changes, 2032);
        var source = await Source();
        var early = new PersonalChangeSettings(2032, XlsxChangeReader.ReadEditable(duplicate, headerRow: 4).Layout, null, [], source.Digest);
        await _store.WriteAsync(await _store.BeginAsync(), "selection.Changes", source with { PersonalChanges = early });
        Assert.True((await Open()).Review.RequiresLayoutConfirmation);
        var session = await _coordinator.OpenChangeEditorAsync(2032, headerRow: 4);
        var draft = new ChangeEditorDraft(session.Review, 2032);
        draft.ConfirmLayout();
        await _coordinator.SaveChangeEditsAsync(session, draft.Reviewed, draft.Edits, 2032);
        Assert.Equal(4, (await Open()).Review.Table.HeaderRow);
        Assert.False((await Open()).Review.RequiresLayoutConfirmation);
    }

    [Fact]
    public async Task MovingThePeriodHeadingCannotKeepAnUndonePeriod()
    {
        await File.WriteAllBytesAsync(FilePath, FictionalChangeWorkbook.Create(sheet =>
        {
            Remove(sheet, "3", "4");
            Subject(sheet, "ZZ", "全");
            Subject(sheet, "2032/7/10", "2032/7/17");
            Subject(sheet, "2032/7/12", "2032/7/17");
            Subject(sheet, "月", "土");
        }));
        await _coordinator.RefreshAsync(MaterialKind.Changes, 2032);
        await Save(await Open(), new() { [5] = ChangeRowEdit.None.WithValue(4, "1", "時限") });
        Assert.Equal("1", Assert.Single((await Analysis())!.ScheduleChanges!).Period);
        var session = await Open();
        var draft = new ChangeEditorDraft(session.Review, 2032);
        var note = draft.Table.Headers.ToList().IndexOf("備考");
        draft.SetHeader(4, "備考"); draft.SetHeader(note, "時限"); draft.Reset(5);
        draft.SetValue(2, note, "1"); draft.SetValue(5, note, "3");
        await _coordinator.SaveChangeEditsAsync(session, draft.Reviewed, draft.Edits, 2032);
        Assert.Equal("3", Assert.Single((await Analysis())!.ScheduleChanges!).Period);
    }

    [Fact]
    public async Task ReviewStateAloneInvalidatesBothSuccessAndFailure()
    {
        await Save(await Open(), Excluding(3, 4));
        var saved = await Source();
        var changed = saved with { PersonalChanges = saved.PersonalChanges! with { Rows = null } };
        Assert.False(MaterialCoordinator.AnalysisMatches(await Analysis(), changed, MaterialKind.Changes, 2032));
        var lease = await _store.BeginAsync();
        await _store.WriteAsync(lease, "selection.Changes", changed);
        Assert.False((await _coordinator.RefreshAsync(MaterialKind.Changes, 2032)).Parsed);
        var steps = new List<FileCheckStep>();
        await _coordinator.CheckAsync(MaterialKind.Changes, 2032, steps.Add);
        Assert.DoesNotContain(FileCheckStep.Parsing, steps);
        var restored = saved with { PersonalChanges = saved.PersonalChanges! with { ConfirmedLayoutDigest = null } };
        await _store.WriteAsync(lease, "selection.Changes", restored);
        Assert.True((await _coordinator.CheckAsync(MaterialKind.Changes, 2032, steps.Add)).Parsed);
        Assert.Contains(FileCheckStep.Parsing, steps);
    }

    [Fact]
    public async Task UpgradingUsesTheSavedWorkbookEvenIfTheProviderDisappeared()
    {
        await Save(await Open(), Excluding(3, 4));
        var saved = (await Analysis())!;
        await _store.WriteAsync(await _store.BeginAsync(), "analysis.Changes", saved with { ParserVersion = 1 });
        File.Delete(FilePath);
        Assert.True((await _coordinator.RefreshAsync(MaterialKind.Changes, 2032)).Parsed);
        Assert.Equal(XlsxChangeReader.Version, (await Analysis())!.ParserVersion);
        Assert.Equal([3, 4], ExcludedRows(await Source()));
    }

    [Theory]
    [InlineData(FileCheckStep.Acquiring)]
    [InlineData(FileCheckStep.CheckingDigest)]
    [InlineData(FileCheckStep.Parsing)]
    [InlineData(FileCheckStep.Saving)]
    public async Task CancelledCandidateNeverReplacesTheSelectionAfterRestart(FileCheckStep stop)
    {
        var before = await Source();
        await File.WriteAllBytesAsync(FilePath, FictionalChangeWorkbook.Valid());
        using var cancellation = new CancellationTokenSource();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => _coordinator.CheckAsync(MaterialKind.Changes, 2032,
            step => { if (step == stop) cancellation.Cancel(); }, cancellation.Token));
        await _store.DisposeAsync(); _store = new(DataRoot, _protector);
        Assert.Equal(before.Id, (await Source()).Id);
        Assert.Equal(_previous.OriginalId, (await Analysis())!.OriginalId);
        Assert.Equal(before.Digest, NotificationDiff.Digest(await _store.ReadOriginalAsync(await _store.BeginAsync(), before.Id)));
    }

    [Fact]
    public async Task FailedDigestCheckPreservesTheLastAcquisitionAndSelection()
    {
        await Save(await Open(), Excluding(3, 4));
        var before = await Source(); var lease = await _store.BeginAsync();
        var acquisition = await _store.ReadAsync<MaterialAttempt>(lease, "acquisition.Changes");
        _identity.Value = "fictional-replacement";
        await using var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        { DataSource = Path.Combine(DataRoot, "school", "school.sqlite"), Pooling = false }.ToString());
        await connection.OpenAsync();
        using var command = connection.CreateCommand();
        command.CommandText = "CREATE TRIGGER refuse_check BEFORE UPDATE ON entry " +
            "WHEN NEW.key='attempt.Changes' BEGIN SELECT RAISE(ABORT,'fictional refusal'); END;";
        await command.ExecuteNonQueryAsync();
        await Assert.ThrowsAsync<SqliteException>(() => _coordinator.RefreshAsync(MaterialKind.Changes, 2032));
        Assert.Equal(before, await Source());
        Assert.Equal(acquisition, await _store.ReadAsync<MaterialAttempt>(lease, "acquisition.Changes"));
    }

    [Fact]
    public async Task ReplacementWriteFailureRollsBackTheCandidateAndItsAttempt()
    {
        var before = await Source();
        var other = Path.Combine(_root, "架空差替.xlsx");
        await File.WriteAllBytesAsync(other, FictionalChangeWorkbook.Valid());
        await using var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        { DataSource = Path.Combine(DataRoot, "school", "school.sqlite"), Pooling = false }.ToString());
        await connection.OpenAsync();
        using var command = connection.CreateCommand();
        command.CommandText = "CREATE TRIGGER refuse_candidate BEFORE UPDATE ON entry " +
            "WHEN NEW.key='analysis.Changes' BEGIN SELECT RAISE(ABORT,'fictional refusal'); END;";
        await command.ExecuteNonQueryAsync();
        await Assert.ThrowsAsync<SqliteException>(() => _coordinator.SelectAsync(MaterialKind.Changes, other, 2032));
        Assert.Equal(before.Id, (await Source()).Id);
        Assert.Equal(_previous.OriginalId, (await Analysis())!.OriginalId);
    }

    [Fact]
    public async Task CancellationAfterCommitKeepsTheNewSelectionAndResultTogetherUntilThePeriodEnds()
    {
        var bytes = FictionalChangeWorkbook.Valid();
        var path = Path.Combine(_root, "架空更新.xlsx");
        await File.WriteAllBytesAsync(path, bytes);
        using var stop = new CancellationTokenSource();
        Assert.True((await _coordinator.SelectAsync(MaterialKind.Changes, path, 2032, stop.Token)).Parsed);
        stop.Cancel();
        var lease = await _store.BeginAsync();
        await _store.DisposeAsync(); _store = new(DataRoot, _protector);
        var selected = await Source();
        Assert.Equal(path, selected.Path); Assert.Equal(selected.Id, (await Analysis())!.OriginalId);
        Assert.Equal(bytes, await _store.ReadOriginalAsync(await _store.BeginAsync(), selected.Id));
        await _store.DisposeAsync();
        var next = new FutureClock(lease.Period.EndsAt);
        _store = new(DataRoot, _protector, next);
        Assert.Null(await Analysis());
        Assert.Null(await _store.ReadAsync<SourceRecord>(await _store.BeginAsync(), "selection.Changes"));
        Assert.Equal(bytes, await File.ReadAllBytesAsync(path));
    }

    private sealed class FutureClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now.ToUniversalTime();
    }

    [Fact]
    public async Task LocalMigrationDropsTheOldExpansionOnlyForTheNewlyPendingRow()
    {
        var bytes = FictionalChangeWorkbook.Create(sheet =>
        {
            Remove(sheet, "3", "4"); Subject(sheet, "ZZ", "全");
        });
        await File.WriteAllBytesAsync(FilePath, bytes);
        Assert.True((await _coordinator.RefreshAsync(MaterialKind.Changes, 2032)).Parsed);
        var current = (await Analysis())!;
        Assert.Equal(2, Assert.Single(current.UnresolvedChanges!).SourceRow);
        var old = current with
        {
            ParserVersion = XlsxChangeReader.Version - 1, Changes = _previous.Changes,
            UnresolvedChanges = null, RetainedChanges = null
        };
        await _store.SaveAnalysisAsync(await _store.BeginAsync(), old);
        File.Delete(FilePath);
        Assert.True((await _coordinator.RefreshAsync(MaterialKind.Changes, 2032)).Parsed);
        var migrated = (await Analysis())!;
        Assert.Equal(2, Assert.Single(migrated.UnresolvedChanges!).SourceRow);
        Assert.Equal(5, Assert.Single(migrated.ScheduleChanges!).SourceRow);
    }

    [Fact]
    public async Task LegacySkipsCannotApproveAProposedLayout()
    {
        var bytes = WorkbookWithExtraColumn();
        await File.WriteAllBytesAsync(FilePath, bytes);
        await _coordinator.RefreshAsync(MaterialKind.Changes, 2032);
        var source = await Source();
        await _store.WriteAsync(await _store.BeginAsync(), "selection.Changes", source with
        { RowSkipConsent = new(source.Id, source.Digest, 2032, 8, [3, 4]) });
        Assert.False((await _coordinator.ReparseAsync(MaterialKind.Changes, 2032)).Parsed);
        await _store.DisposeAsync(); _store = new(DataRoot, _protector); _coordinator = new(_store, new(_identity));
        Assert.True((await Open()).Review.RequiresLayoutConfirmation);
        Assert.Equal([3, 4], ExcludedRows(await Source()));
        Assert.Equal(_previous.OriginalId, (await Analysis())!.OriginalId);

        // Earlier versions wrote the digest even for an unconfirmed sheet with a single, unique heading.
        var converted = await Source();
        var early = converted.PersonalChanges! with { NeedsLayoutConfirmation = false, ReviewedDigest = converted.Digest };
        await _store.WriteAsync(await _store.BeginAsync(), "selection.Changes", converted with { PersonalChanges = early });
        Assert.True((await Open()).Review.RequiresLayoutConfirmation);
        Assert.False((await _coordinator.ReparseAsync(MaterialKind.Changes, 2032)).Parsed);
        Assert.Equal([3, 4], ExcludedRows(await Source()));
    }
}
