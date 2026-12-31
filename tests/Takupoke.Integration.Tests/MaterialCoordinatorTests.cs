using System.Security.Cryptography;
using Takupoke.Core;
using Takupoke.Infrastructure.Materials;
using Takupoke.Infrastructure.Storage;
using Xunit;

namespace Takupoke.Integration.Tests;

public sealed class MaterialCoordinatorTests
{
    private sealed class FakeIdentity : IFileIdentityProvider
    {
        public string Value { get; set; } = "fake-file-identity";
        public Func<FileStream, string>? Resolve { get; set; }
        public string Identity(FileStream stream) => Resolve?.Invoke(stream) ?? Value;
    }
    private sealed class Protector : IKeyProtector, IDisposable
    {
        private readonly EnvelopeCipher _cipher = new(RandomNumberGenerator.GetBytes(32));
        public byte[] Protect(byte[] key) => _cipher.Encrypt(key, "fake-key");
        public byte[] Unprotect(byte[] bytes) => _cipher.Decrypt(bytes, "fake-key");
        public void Dispose() => _cipher.Dispose();
    }
    [Fact]
    public async Task ReturningToAcceptedYearClearsAnObsoleteParseAttemptWhenReusingTheCache()
    {
        var root = Path.Combine(Path.GetTempPath(), "takupoke-material-year-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root); using var protector = new Protector();
        try
        {
            var path = Path.Combine(root, "fictional.xlsx"); var bytes = XlsxChangeReaderTests.Workbook();
            await File.WriteAllBytesAsync(path, bytes);
            async Task<Takupoke.Win.ViewModels.MaterialSnapshot> Snapshot(SchoolDataStore store)
            {
                var lease = await store.BeginAsync();
                return new(await store.ReadAsync<SourceRecord>(lease, "selection.Changes"),
                    await store.ReadAsync<MaterialAnalysis>(lease, "analysis.Changes"),
                    await store.ReadAsync<MaterialAttempt>(lease, "attempt.Changes"),
                    await store.ReadAsync<MaterialAttempt>(lease, "acquisition.Changes"));
            }
            await using (var store = new SchoolDataStore(Path.Combine(root, "data"), protector))
            {
                var coordinator = new MaterialCoordinator(store, new(new FakeIdentity()));
                Assert.True((await coordinator.SelectAsync(MaterialKind.Changes, path, 2032)).Parsed);
                var accepted = await Snapshot(store);
                Assert.False((await coordinator.ReparseAsync(MaterialKind.Changes, 2033)).Parsed);
                var failed = await Snapshot(store);
                Assert.Equal(2033, failed.ParseAttempt!.SchoolYear);
                Assert.True(failed.NeedsAttention(MaterialKind.Changes, 2033));
                Assert.StartsWith("解析失敗", failed.AnalysisStatus(MaterialKind.Changes, 2033));
                Assert.Equal("解析済み（再解析は失敗）", failed.AnalysisStatus(MaterialKind.Changes, 2032));
                var result = await coordinator.RefreshAsync(MaterialKind.Changes, 2032);
                Assert.True(result.Parsed); Assert.Null(result.Error); Assert.False(result.Changed);
                var restored = await Snapshot(store);
                Assert.Equal(System.Text.Json.JsonSerializer.Serialize(accepted.Analysis),
                    System.Text.Json.JsonSerializer.Serialize(restored.Analysis));
                Assert.Equal(bytes, await store.ReadOriginalAsync(await store.BeginAsync(), restored.Source!.Id));
                Assert.False(restored.NeedsAttention(MaterialKind.Changes, 2032));
                Assert.Equal("解析済み", restored.AnalysisStatus(MaterialKind.Changes, 2032));
                Assert.Null(restored.ParseAttempt!.Failure);
                Assert.Equal(2032, restored.ParseAttempt.SchoolYear);
            }
            await using var reopened = new SchoolDataStore(Path.Combine(root, "data"), protector);
            var persisted = await Snapshot(reopened);
            Assert.False(persisted.NeedsAttention(MaterialKind.Changes, 2032));
            Assert.Equal("解析済み", persisted.AnalysisStatus(MaterialKind.Changes, 2032));
            var retry = await new MaterialCoordinator(reopened, new(new FakeIdentity())).ReparseAsync(MaterialKind.Changes, 2033);
            Assert.False(retry.Parsed);
            Assert.True((await Snapshot(reopened)).NeedsAttention(MaterialKind.Changes, 2033));
        }
        finally { Directory.Delete(root, true); }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task OldUnknownAllFailureIsReparsedFromTheSavedWorkbookWithoutItsProvider(bool previousResult)
    {
        var root = Path.Combine(Path.GetTempPath(), "takupoke-all-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root); using var protector = new Protector();
        try
        {
            var path = Path.Combine(root, "fictional.xlsx");
            var bytes = XlsxChangeReaderTests.ContentWorkbook("変更", "架空備考", edit: sheet =>
            {
                System.Xml.Linq.XNamespace ns = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
                foreach (var cell in sheet.Descendants(ns + "c"))
                    if ((string?)cell.Attribute("r") is "B2" or "C2")
                        cell.Descendants(ns + "t").Single().Value = (string?)cell.Attribute("r") == "B2" ? "全" : "2026/4/6";
            });
            var now = DateTimeOffset.UtcNow;
            var source = new SourceRecord(Guid.NewGuid().ToString("N"), MaterialKind.Changes, path, "fake-file-identity",
                "fictional.xlsx", NotificationDiff.Digest(bytes), bytes.Length, now, now, now);
            var version = MaterialCoordinator.ParserVersion(MaterialKind.Changes);
            await using (var store = new SchoolDataStore(root, protector))
            {
                if (previousResult)
                {
                    await File.WriteAllBytesAsync(path, XlsxChangeReaderTests.Workbook());
                    Assert.True((await new MaterialCoordinator(store, new(new FakeIdentity())).SelectAsync(MaterialKind.Changes, path, 2032)).Parsed);
                    File.Delete(path);
                }
                var lease = await store.BeginAsync();
                await store.SaveFailureAsync(lease, source, bytes, new(now, "全", true, source.Digest, 2026,
                    ChangeErrorCode.UnknownAll, version - 1), default);
                Assert.Equal(previousResult, await store.ReadAsync<MaterialAnalysis>(lease, "analysis.Changes") is not null);
            }
            await using var reopened = new SchoolDataStore(root, protector);
            var result = await new MaterialCoordinator(reopened, new(new FakeIdentity())).RefreshAsync(MaterialKind.Changes, 2026);
            Assert.True(result.Parsed && result.Reanalyzed); Assert.False(File.Exists(path));
            var current = await reopened.BeginAsync();
            var analysis = (await reopened.ReadAsync<MaterialAnalysis>(current, "analysis.Changes"))!;
            Assert.Equal(version, analysis.ParserVersion); Assert.Equal(source.Digest, analysis.SourceDigest);
            Assert.Equal(ClassCatalog.Editions[2026].ClassesByGrade["1"].Order(), analysis.Changes!.Select(row => row.ClassName).Order());
            Assert.Null((await reopened.ReadAsync<MaterialAttempt>(current, "attempt.Changes"))!.Failure);
            Assert.Equal(bytes, await reopened.ReadOriginalAsync(current, source.Id));
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public async Task UnconfirmedAllKeepsTheEarlierRowsOfItsPlaceUntilTheFileConfirmsThem()
    {
        var root = Path.Combine(Path.GetTempPath(), "takupoke-partial-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root); using var protector = new Protector();
        try
        {
            var path = Path.Combine(root, "fictional.xlsx"); var data = Path.Combine(root, "data");
            Task Write(string cls, string note) => File.WriteAllBytesAsync(path, XlsxChangeReaderTests.ContentWorkbook("変更", note, edit: sheet =>
            {
                System.Xml.Linq.XNamespace ns = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
                sheet.Descendants(ns + "c").Single(cell => (string?)cell.Attribute("r") == "B2").Descendants(ns + "t").Single().Value = cls;
            }));
            async Task<Takupoke.Win.ViewModels.MaterialSnapshot> Refresh(SchoolDataStore store)
            {
                Assert.True((await new MaterialCoordinator(store, new(new FakeIdentity())).SelectAsync(MaterialKind.Changes, path, 2032)).Parsed);
                var lease = await store.BeginAsync();
                return new(await store.ReadAsync<SourceRecord>(lease, "selection.Changes"), await store.ReadAsync<MaterialAnalysis>(lease, "analysis.Changes"),
                    await store.ReadAsync<MaterialAttempt>(lease, "attempt.Changes"), await store.ReadAsync<MaterialAttempt>(lease, "acquisition.Changes"));
            }
            string first;
            await using (var store = new SchoolDataStore(data, protector))
            {
                await Write("CN", "架空備考A"); var accepted = await Refresh(store);
                Assert.False(accepted.Analysis!.IsPartial); first = accepted.Analysis.SourceDigest;
                await Write("全", "架空備考B"); var partial = await Refresh(store);
                Assert.Equal("一部確認待ち", partial.AnalysisStatus(MaterialKind.Changes, 2032));
                Assert.Equal("確定済みの時間割変更を使用できます。", partial.Presentation(MaterialKind.Changes, 2032).Detail);
                Assert.Empty(partial.Analysis!.Changes!); Assert.Single(partial.Analysis.UnresolvedChanges!);
            }
            await using var reopened = new SchoolDataStore(data, protector);
            var lease = await reopened.BeginAsync();
            var saved = (await reopened.ReadAsync<MaterialAnalysis>(lease, "analysis.Changes"))!;
            var kept = Assert.Single(saved.ScheduleChanges!);
            Assert.Equal((first, "架空備考A"), (kept.RetainedFrom!.SourceDigest, kept.Note));
            await Write("CN", "架空備考C"); var confirmed = await Refresh(reopened);
            Assert.Null(confirmed.Analysis!.RetainedChanges); Assert.False(confirmed.Analysis.IsPartial);
            Assert.Equal("架空備考C", Assert.Single(confirmed.Analysis.ScheduleChanges!).Note);
            Assert.Equal("解析済み", confirmed.AnalysisStatus(MaterialKind.Changes, 2032));
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public async Task DeletedOriginalReportsUnavailableAndKeepsAcceptedDataAndSavedCopy()
    {
        var root = Path.Combine(Path.GetTempPath(), "takupoke-material-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root); using var protector = new Protector();
        try
        {
            var path = Path.Combine(root, "fictional.xlsx");
            var bytes = XlsxChangeReaderTests.Workbook();
            await File.WriteAllBytesAsync(path, bytes);
            await using var store = new SchoolDataStore(Path.Combine(root, "data"), protector);
            var coordinator = new MaterialCoordinator(store, new(new FakeIdentity()));
            Assert.True((await coordinator.SelectAsync(MaterialKind.Changes, path, 2032)).Parsed);
            var lease = await store.BeginAsync();
            var accepted = await store.ReadAsync<MaterialAnalysis>(lease, "analysis.Changes");
            File.Delete(path);
            var result = await coordinator.RefreshAsync(MaterialKind.Changes, 2032);
            Assert.Equal(new SourceException(SourceFailure.Unavailable).Message, result.Error);
            Assert.False(result.Changed);
            Assert.Equal(accepted!.OriginalId, (await store.ReadAsync<MaterialAnalysis>(lease, "analysis.Changes"))!.OriginalId);
            Assert.Equal(bytes, await store.ReadOriginalAsync(lease, accepted.OriginalId));
            Assert.Equal(result.Error, (await store.ReadAsync<MaterialAttempt>(lease, "acquisition.Changes"))!.Failure);
        }
        finally { Directory.Delete(root, recursive: true); }
    }
    [Fact]
    public async Task ChangedButInvalidXlsxRetainsPreviousAcceptedAnalysisAndBothOriginals()
    {
        var root = Path.Combine(Path.GetTempPath(), "takupoke-material-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root); using var protector = new Protector();
        try
        {
            var path = Path.Combine(root, "fictional.xlsx"); await File.WriteAllBytesAsync(path, XlsxChangeReaderTests.Workbook());
            await using var store = new SchoolDataStore(Path.Combine(root, "data"), protector);
            var coordinator = new MaterialCoordinator(store, new(new FakeIdentity()));
            Assert.True((await coordinator.SelectAsync(MaterialKind.Changes, path, 2032)).Parsed);
            var lease = await store.BeginAsync(); var original = await store.ReadAsync<MaterialAnalysis>(lease, "analysis.Changes");
            Assert.False((await coordinator.RefreshAsync(MaterialKind.Changes, 2032)).Changed);
            await File.WriteAllBytesAsync(path, XlsxChangeReaderTests.Workbook(mutate: entries => entries["xl/worksheets/sheet1.xml"] = "<invalid>"));
            var failed = await coordinator.RefreshAsync(MaterialKind.Changes, 2032);
            Assert.True(failed.Changed); Assert.False(failed.Parsed);
            var selected = await store.ReadAsync<SourceRecord>(lease, "selection.Changes");
            Assert.NotEqual(original!.OriginalId, selected!.Id);
            Assert.Equal(original.SourceDigest, (await store.ReadAsync<MaterialAnalysis>(lease, "analysis.Changes"))!.SourceDigest);
            await store.CollectOriginalsAsync(lease);
            Assert.NotEmpty(await store.ReadOriginalAsync(lease, original.OriginalId)); Assert.NotEmpty(await store.ReadOriginalAsync(lease, selected.Id));
        }
        finally { Directory.Delete(root, true); }
    }
    [Fact]
    public async Task CachedPdfFailureKeepsTheInitialExplanationAcrossRefreshAndRestart()
    {
        var root = Path.Combine(Path.GetTempPath(), "takupoke-cached-pdf-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root); using var protector = new Protector();
        try
        {
            var path = Path.Combine(root, "fictional.pdf");
            await File.WriteAllBytesAsync(path, System.Text.Encoding.ASCII.GetBytes("%PDF-1.7\n% Entirely fictional malformed PDF.\n"));
            string? initial;
            MaterialAttempt? saved;
            await using (var store = new SchoolDataStore(Path.Combine(root, "data"), protector))
            {
                var coordinator = new MaterialCoordinator(store, new(new FakeIdentity()));
                var failed = await coordinator.SelectAsync(MaterialKind.Timetable, path, 2032);
                initial = failed.Error; Assert.NotNull(initial); Assert.False(failed.Parsed);
                saved = await store.ReadAsync<MaterialAttempt>(await store.BeginAsync(), "attempt.Timetable");
                Assert.Equal(initial, (await coordinator.RefreshAsync(MaterialKind.Timetable, 2032)).Error);
            }
            await using var reopened = new SchoolDataStore(Path.Combine(root, "data"), protector);
            var refresh = await new MaterialCoordinator(reopened, new(new FakeIdentity())).RefreshAsync(MaterialKind.Timetable, 2032);
            Assert.Equal(initial, refresh.Error); Assert.False(refresh.Parsed);
            Assert.Equal(saved, await reopened.ReadAsync<MaterialAttempt>(await reopened.BeginAsync(), "attempt.Timetable"));
        }
        finally { Directory.Delete(root, true); }
    }
    [Fact]
    public async Task FirstSelectionAndOriginalSurviveRestartWhenPdfCannotBeParsed()
    {
        var root = Path.Combine(Path.GetTempPath(), "takupoke-material-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root); using var protector = new Protector();
        try
        {
            var path = Path.Combine(root, "fictional.pdf");
            var bytes = System.Text.Encoding.ASCII.GetBytes("%PDF-1.7\n% Entirely fictional malformed PDF.\n");
            await File.WriteAllBytesAsync(path, bytes);
            await using (var store = new SchoolDataStore(Path.Combine(root, "data"), protector))
            {
                var result = await new MaterialCoordinator(store, new(new FakeIdentity())).SelectAsync(MaterialKind.Exam, path, 2032);
                Assert.True(result.Changed); Assert.False(result.Parsed); Assert.NotNull(result.Error);
            }
            await using var reopened = new SchoolDataStore(Path.Combine(root, "data"), protector);
            var lease = await reopened.BeginAsync();
            var source = await reopened.ReadAsync<SourceRecord>(lease, "selection.Exam");
            Assert.NotNull(source); Assert.Equal(path, source.Path);
            Assert.Equal(bytes, await reopened.ReadOriginalAsync(lease, source.Id));
            Assert.NotNull((await reopened.ReadAsync<MaterialAttempt>(lease, "attempt.Exam"))?.Failure);
        }
        finally { Directory.Delete(root, true); }
    }
    [Fact]
    public async Task SamePathReplacementWithIdenticalBytesRetainsAnalysisAndRefreshesIdentity()
    {
        var root = Path.Combine(Path.GetTempPath(), "takupoke-material-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root); using var protector = new Protector();
        try
        {
            var path = Path.Combine(root, "fictional.xlsx"); await File.WriteAllBytesAsync(path, XlsxChangeReaderTests.Workbook());
            await using var store = new SchoolDataStore(Path.Combine(root, "data"), protector);
            var identity = new FakeIdentity(); var coordinator = new MaterialCoordinator(store, new(identity));
            await coordinator.SelectAsync(MaterialKind.Changes, path, 2032);
            var lease = await store.BeginAsync(); var source = await store.ReadAsync<SourceRecord>(lease, "selection.Changes");
            var accepted = await store.ReadAsync<MaterialAnalysis>(lease, "analysis.Changes");
            identity.Value = "fake-replacement-identity";
            var result = await coordinator.RefreshAsync(MaterialKind.Changes, 2032);
            Assert.True(result.Parsed); Assert.False(result.Changed); Assert.Null(result.Error);
            var refreshed = await store.ReadAsync<SourceRecord>(lease, "selection.Changes");
            Assert.Equal(source!.Id, refreshed!.Id);
            Assert.Equal(identity.Value, refreshed.FileIdentity);
            Assert.Equal(source.Path, refreshed.Path);
            Assert.Equal(DataCodec.Encode(accepted),
                DataCodec.Encode(await store.ReadAsync<MaterialAnalysis>(lease, "analysis.Changes")));
        }
        finally { Directory.Delete(root, true); }
    }
    [Fact]
    public async Task SamePathAtomicReplacementWithChangedBytesParsesAndSurvivesRestart()
    {
        var root = Path.Combine(Path.GetTempPath(), "takupoke-material-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root); using var protector = new Protector();
        try
        {
            var path = Path.Combine(root, "fictional.xlsx");
            var original = XlsxChangeReaderTests.Workbook();
            await File.WriteAllBytesAsync(path, original);
            var identity = new FakeIdentity();
            await using (var store = new SchoolDataStore(Path.Combine(root, "data"), protector))
            {
                var coordinator = new MaterialCoordinator(store, new(identity));
                Assert.True((await coordinator.SelectAsync(MaterialKind.Changes, path, 2032)).Parsed);
                var updated = XlsxChangeReaderTests.Workbook(mutate: entries =>
                    entries["xl/worksheets/sheet1.xml"] = entries["xl/worksheets/sheet1.xml"]
                        .Replace("架空科目B", "架空更新科目D", StringComparison.Ordinal));
                var pending = Path.Combine(root, "owned-update.xlsx");
                await File.WriteAllBytesAsync(pending, updated);
                File.Move(pending, path, overwrite: true);
                identity.Value = "fake-atomic-replacement";
                var result = await coordinator.RefreshAsync(MaterialKind.Changes, 2032);
                Assert.True(result.Changed); Assert.True(result.Parsed); Assert.Null(result.Error);
                var lease = await store.BeginAsync();
                var analysis = await store.ReadAsync<MaterialAnalysis>(lease, "analysis.Changes");
                Assert.Equal("架空更新科目D", Assert.Single(analysis!.Changes!).AfterSubject);
                Assert.Equal(NotificationDiff.Digest(updated), analysis.SourceDigest);
            }
            await using var reopened = new SchoolDataStore(Path.Combine(root, "data"), protector);
            var restarted = new MaterialCoordinator(reopened, new(identity));
            var again = await restarted.RefreshAsync(MaterialKind.Changes, 2032);
            Assert.True(again.Parsed); Assert.False(again.Changed);
            var selected = await reopened.ReadAsync<SourceRecord>(await reopened.BeginAsync(), "selection.Changes");
            Assert.Equal(identity.Value, selected!.FileIdentity);
            Assert.Equal(path, selected.Path);
        }
        finally { Directory.Delete(root, true); }
    }
    [Fact]
    public async Task ReplacementDuringCurrentReadIsRejectedAndKeepsPreviousSourceAndAnalysis()
    {
        var root = Path.Combine(Path.GetTempPath(), "takupoke-material-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root); using var protector = new Protector();
        try
        {
            var path = Path.Combine(root, "fictional.xlsx");
            await File.WriteAllBytesAsync(path, XlsxChangeReaderTests.Workbook());
            await using var store = new SchoolDataStore(Path.Combine(root, "data"), protector);
            var identity = new FakeIdentity(); var coordinator = new MaterialCoordinator(store, new(identity));
            Assert.True((await coordinator.SelectAsync(MaterialKind.Changes, path, 2032)).Parsed);
            var lease = await store.BeginAsync();
            var selected = await store.ReadAsync<SourceRecord>(lease, "selection.Changes");
            var accepted = await store.ReadAsync<MaterialAnalysis>(lease, "analysis.Changes");
            var checks = 0;
            identity.Resolve = _ => ++checks == 1 ? "fake-current-handle" : "fake-replaced-during-read";
            var result = await coordinator.RefreshAsync(MaterialKind.Changes, 2032);
            Assert.Equal(new SourceException(SourceFailure.Changing).Message, result.Error);
            Assert.False(result.Changed); Assert.False(result.Parsed); Assert.Equal(2, checks);
            Assert.Equal(selected, await store.ReadAsync<SourceRecord>(lease, "selection.Changes"));
            Assert.Equal(DataCodec.Encode(accepted),
                DataCodec.Encode(await store.ReadAsync<MaterialAnalysis>(lease, "analysis.Changes")));
        }
        finally { Directory.Delete(root, true); }
    }
    [Fact]
    public async Task OpeningTheEditorChangesNoSavedResult()
    {
        var root = Path.Combine(Path.GetTempPath(), "takupoke-material-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root); using var protector = new Protector();
        try
        {
            var path = Path.Combine(root, "fictional.xlsx"); await File.WriteAllBytesAsync(path, XlsxChangeReaderTests.Workbook());
            await using var store = new SchoolDataStore(Path.Combine(root, "data"), protector);
            var coordinator = new MaterialCoordinator(store, new(new FakeIdentity()));
            await coordinator.SelectAsync(MaterialKind.Changes, path, 2032);
            var lease = await store.BeginAsync(); var good = await store.ReadAsync<MaterialAnalysis>(lease, "analysis.Changes");
            await File.WriteAllBytesAsync(path, XlsxChangeReaderTests.Workbook(formula: true, cache: "火"));
            Assert.False((await coordinator.RefreshAsync(MaterialKind.Changes, 2032)).Parsed);
            var failure = await store.ReadAsync<MaterialAttempt>(lease, "attempt.Changes");
            var session = await coordinator.OpenChangeEditorAsync(2032);
            Assert.Equal(ChangeErrorCode.WeekdayMismatch, Assert.Single(session.Review.Table.Review(session.Review.Edits, 2032)[2]).Code);
            Assert.Equal(good!.OriginalId, (await store.ReadAsync<MaterialAnalysis>(lease, "analysis.Changes"))!.OriginalId);
            Assert.Equal(failure, await store.ReadAsync<MaterialAttempt>(lease, "attempt.Changes"));
            await Assert.ThrowsAsync<ChangeParseException>(() => coordinator.OpenChangeEditorAsync(1));
            await store.RemoveMaterialAsync(lease, MaterialKind.Changes);
            await Assert.ThrowsAsync<InvalidDataException>(() => coordinator.OpenChangeEditorAsync(2032));
        }
        finally { Directory.Delete(root, true); }
    }
    [Theory]
    [InlineData("fictional.txt")]
    [InlineData("~$fictional.xlsx")]
    public async Task WrongExtensionAndExcelTemporaryFilesCannotReplaceSelection(string name)
    {
        var root = Path.Combine(Path.GetTempPath(), "takupoke-material-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root); using var protector = new Protector();
        try
        {
            var path = Path.Combine(root, name); await File.WriteAllBytesAsync(path, XlsxChangeReaderTests.Workbook());
            await using var store = new SchoolDataStore(Path.Combine(root, "data"), protector);
            Assert.False((await new MaterialCoordinator(store, new(new FakeIdentity())).SelectAsync(MaterialKind.Changes, path, 2032)).Changed);
            Assert.Null(await store.ReadAsync<SourceRecord>(await store.BeginAsync(), "selection.Changes"));
        }
        finally { Directory.Delete(root, true); }
    }


    [Fact]
    public async Task InvalidYearCannotReplaceAcceptedDatesAndFreshnessChecksConfiguredYear()
    {
        var root = Path.Combine(Path.GetTempPath(), "takupoke-year-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root); using var protector = new Protector();
        try
        {
            var path = Path.Combine(root, "fictional.xlsx");
            await File.WriteAllBytesAsync(path, XlsxChangeReaderTests.ContentWorkbook("休講", "架空備考A", edit: sheet =>
            {
                System.Xml.Linq.XNamespace ns = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
                var first = sheet.Descendants(ns + "row").Last();
                first.Descendants(ns + "t").ElementAt(2).Value = "7/10";
                var second = new System.Xml.Linq.XElement(first); second.SetAttributeValue("r", 3);
                foreach (var cell in second.Elements(ns + "c")) cell.SetAttributeValue("r", ((string)cell.Attribute("r")!)[..^1] + "3");
                second.Descendants(ns + "t").ElementAt(2).Value = "1/10";
                second.Descendants(ns + "t").ElementAt(3).Value = "2";
                second.Descendants(ns + "t").ElementAt(4).Value = "補講";
                sheet.Descendants(ns + "sheetData").Single().Add(second);
            }));
            await using (var store = new SchoolDataStore(Path.Combine(root, "data"), protector))
            {
                var coordinator = new MaterialCoordinator(store, new(new FakeIdentity()));
                Assert.True((await coordinator.SelectAsync(MaterialKind.Changes, path, 2032)).Parsed);
                var lease = await store.BeginAsync();
                var good = (await store.ReadAsync<MaterialAnalysis>(lease, "analysis.Changes"))!;
                var source = (await store.ReadAsync<SourceRecord>(lease, "selection.Changes"))!;
                Assert.Equal(new[] { "2032-07-10", "2033-01-10" }, good.Changes!.Select(c => c.ChangeDate));
                Assert.True(MaterialCoordinator.AnalysisMatches(good, source, MaterialKind.Changes, 2032));
                Assert.False(MaterialCoordinator.AnalysisMatches(good, source, MaterialKind.Changes, null));
                Assert.False(MaterialCoordinator.AnalysisMatches(good, source, MaterialKind.Changes, 2033));
                Assert.False(MaterialCoordinator.AnalysisMatches(good with { ParserVersion = 0 }, source, MaterialKind.Changes, 2032));
                foreach (var year in new[] { 203, 1899, 9999 })
                {
                    Assert.False((await coordinator.RefreshAsync(MaterialKind.Changes, year)).Parsed);
                    Assert.False((await coordinator.ReparseAsync(MaterialKind.Changes, year)).Parsed);
                    Assert.False((await coordinator.SelectAsync(MaterialKind.Changes, path, year)).Parsed);
                    Assert.Equal(DataCodec.Encode(good), DataCodec.Encode(await store.ReadAsync<MaterialAnalysis>(lease, "analysis.Changes")));
                    Assert.Equal(source, await store.ReadAsync<SourceRecord>(lease, "selection.Changes"));
                }
            }
            await using var reopened = new SchoolDataStore(Path.Combine(root, "data"), protector);
            var saved = (await reopened.ReadAsync<MaterialAnalysis>(await reopened.BeginAsync(), "analysis.Changes"))!;
            Assert.Equal(new[] { "2032-07-10", "2033-01-10" }, saved.Changes!.Select(c => c.ChangeDate));
            Assert.True(saved.Changes[0].IsCancellation); Assert.True(saved.Changes[1].IsMakeup);
            Assert.Equal("架空備考A", saved.Changes[0].Note);
        }
        finally { Directory.Delete(root, true); }
    }
}
