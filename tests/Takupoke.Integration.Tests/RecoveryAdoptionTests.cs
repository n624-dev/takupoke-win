using System.Security.Cryptography;
using System.Text.Json.Nodes;
using Microsoft.Data.Sqlite;
using Takupoke.Core;
using Takupoke.Infrastructure.Materials;
using Takupoke.Infrastructure.Parsing;
using Takupoke.Infrastructure.Recovery;
using Takupoke.Infrastructure.Storage;
using Xunit;

namespace Takupoke.Integration.Tests;

/// <summary>From a fictional PDF file the ordinary parser refuses to a result the user adopted.</summary>
public sealed class RecoveryAdoptionTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "takupoke-recovery-" + Guid.NewGuid().ToString("N"));
    private readonly Protector _protector = new();
    private readonly Clock _clock = new();
    private readonly string _file;
    private sealed class Protector : IKeyProtector, IDisposable
    {
        private readonly EnvelopeCipher _cipher = new(RandomNumberGenerator.GetBytes(32));
        public byte[] Protect(byte[] key) => _cipher.Encrypt(key, "fictional-key");
        public byte[] Unprotect(byte[] bytes) => _cipher.Decrypt(bytes, "fictional-key");
        public void Dispose() => _cipher.Dispose();
    }
    private sealed class FakeIdentity : IFileIdentityProvider { public string Identity(FileStream stream) => "fictional-identity"; }
    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now = DateTimeOffset.Parse("2026-04-06T08:00:00+09:00");
        public override DateTimeOffset GetUtcNow() => Now;
    }
    public RecoveryAdoptionTests() { Directory.CreateDirectory(_root); _file = Path.Combine(_root, "fictional.pdf"); }
    public void Dispose() { _protector.Dispose(); Directory.Delete(_root, true); }

    private static string Fixtures => Path.Combine(AppContext.BaseDirectory, "fixtures");
    private static PdfPageLayout[] Pages(string id, string set = "recovery") => FictionalPdfPages.Load(Fixtures, id, set);
    /// <summary>A return schedule with its year written as 2026年度, which the ordinary parser refuses at P03.</summary>
    internal static byte[] RefusedPdf(string id = "return-western") => FictionalTimetablePdf.MakeSpecial(Fixtures, Pages(id));
    private SchoolDataStore Store() => new(_root, _protector, _clock);
    private MaterialCoordinator Coordinator(SchoolDataStore store) => new(store, new(new FakeIdentity()), _clock);
    private const MaterialKind Kind = MaterialKind.ExamReturn;
    private static async Task<T?> Read<T>(SchoolDataStore store, string key) where T : class => await store.ReadAsync<T>(await store.BeginAsync(), key + "." + Kind);
    private async Task<MaterialCoordinator> Refused(SchoolDataStore store)
    {
        await File.WriteAllBytesAsync(_file, RefusedPdf()); var coordinator = Coordinator(store);
        Assert.False((await coordinator.SelectAsync(Kind, _file, 2026)).Parsed); return coordinator;
    }
    private static async Task<RecoveryCode> Refusal(Func<Task> action) => (await Assert.ThrowsAsync<RecoveryException>(action)).Code;
    private void Sql(string command)
    {
        using var db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = Path.Combine(_root, "school", "school.sqlite"), Pooling = false }.ToString());
        db.Open(); using var run = db.CreateCommand(); run.CommandText = command; run.ExecuteNonQuery();
    }

    [Theory]
    [InlineData("2026-04-06", 2026, "2026-04-01")]
    [InlineData("2026-12-24", 2026, "2026-10-01")]
    [InlineData("2027-02-01", 2026, "2026-10-01")]
    [InlineData("2027-05-01", 2027, "2027-04-01")]
    public async Task PagesDatedInTheCurrentHalfAreRecoveredAndOthersAreNot(string today, int year, string first)
    {
        _clock.Now = DateTimeOffset.Parse(today + "T12:00:00+09:00"); var period = SchoolDataPeriod.FromInstant(_clock.Now);
        await using var store = Store(); var coordinator = Coordinator(store);
        await File.WriteAllBytesAsync(_file, FictionalTimetablePdf.MakeSpecial(Fixtures, FictionalPdfPages.RefusedReturn(Fixtures, period)));
        Assert.False((await coordinator.SelectAsync(Kind, _file, year)).Parsed);
        Assert.Equal(first, (await coordinator.RecoverAsync(Kind, () => true)).Document.Days[0]);

        var other = SchoolDataPeriod.FromInstant(_clock.Now.AddMonths(6));
        await File.WriteAllBytesAsync(_file, FictionalTimetablePdf.MakeSpecial(Fixtures, FictionalPdfPages.RefusedReturn(Fixtures, other)));
        Assert.False((await coordinator.SelectAsync(Kind, _file, year)).Parsed);
        Assert.Equal(RecoveryCode.DifferentPeriod, await Refusal(() => coordinator.RecoverAsync(Kind, () => true)));
    }

    // Hand-transcribed schema from 5dc8e418 (RecoveryModels, DataCodec,
    // RecoveryValidator.Accept). One class, five eight-period cells. Hash
    // the compact camel-case JSON, including nulls and uppercase Unicode escapes.
    [Fact]
    public void PublishedRecoveryFingerprintsSurviveDecoding()
    {
        var saved = DataCodec.Decode<RecoveryAdopted>(File.ReadAllBytes(Path.Combine(Fixtures, "fictional-recovery-v2.json")));
        Assert.Equal(saved.Acceptance.ScopeHash, RecoveryValidator.Fingerprint(saved.Document));
        Assert.Equal(saved.Acceptance.ResultHash, RecoveryValidator.Fingerprint(saved.Result));
        Assert.Equal(new RecoveryMetadata("rule", "rules", "3", "3", "1", 2, 9, "2"), saved.Result.Metadata);
        Assert.Equal(saved.Result.Metadata, saved.Acceptance.Metadata);
        Assert.Equal(["versions"], RecoveryValidator.Validate(saved.Document, saved.Result));
        Assert.False(RecoveryValidator.CanReuse(saved, saved.Document.PdfHash));
        var lessons = RecoveryConversion.Timetable(saved.Document, saved.Result).Lessons;
        Assert.Equal(Enumerable.Range(1, 8), lessons.Select(l => l.Period));
        Assert.All(lessons, lesson => Assert.Equal("架空甲", lesson.Names.Subject));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task InterruptedOrUnsavedMigrationRetriesTheLocalCopyAfterRestart(bool cancel)
    {
        await using (var store = Store())
        {
            var coordinator = await Refused(store);
            await coordinator.AdoptAsync(await coordinator.RecoverAsync(Kind, () => true), () => true);
            var saved = (await Read<MaterialAnalysis>(store, "analysis"))!;
            var old = saved with { ParserVersion = saved.ParserVersion - 1 };
            await store.WriteAsync(await store.BeginAsync(), "analysis." + Kind, old);
            File.Delete(_file);
            if (cancel)
            {
                using var stopped = new CancellationTokenSource();
                await Assert.ThrowsAnyAsync<OperationCanceledException>(() => coordinator.CheckAsync(Kind, 2026,
                    step => { if (step == FileCheckStep.Saving) stopped.Cancel(); }, stopped.Token));
            }
            else
            {
                Sql("CREATE TRIGGER reject_save BEFORE INSERT ON entry WHEN NEW.key='analysis.ExamReturn' BEGIN SELECT RAISE(ABORT,'fictional'); END;");
                var failed = await coordinator.RefreshAsync(Kind, 2026);
                Assert.True(failed.SaveFailed);
                Assert.Equal("解析結果を保存できません。", failed.Error);
                Sql("DROP TRIGGER reject_save");
            }
            Assert.Equal(DataCodec.Encode(old), DataCodec.Encode((await Read<MaterialAnalysis>(store, "analysis"))!));
            Assert.Null((await Read<MaterialAttempt>(store, "attempt"))!.Failure);
            Assert.Null((await Read<MaterialAttempt>(store, "acquisition"))?.Failure);
        }
        await using var reopened = Store();
        Assert.True((await Coordinator(reopened).RefreshAsync(Kind, 2026)).Reanalyzed);
        Assert.Equal(PdfScheduleParser.SpecialVersion, (await Read<MaterialAnalysis>(reopened, "analysis"))!.ParserVersion);
    }

    [Fact]
    public async Task RecoveryOnlyUpgradeReadsTheLocalCopyBeforeContactingTheProvider()
    {
        await using (var store = Store())
        {
            var coordinator = await Refused(store);
            var preview = await coordinator.RecoverAsync(Kind, () => true);
            var source = (await Read<SourceRecord>(store, "selection"))!;
            var result = preview.Result with { Metadata = preview.Result.Metadata with { ValidatorVersion = 10 } };
            var saved = RecoveryConversion.Analysis(source, new(preview.Document, result, RecoveryValidator.Accept(preview.Document, result, _clock.Now)));
            await store.SaveAnalysisAsync(await store.BeginAsync(), saved);
        }
        File.Delete(_file);
        await using var reopened = Store();
        var next = Coordinator(reopened);
        var sourceAfter = (await Read<SourceRecord>(reopened, "selection"))!;
        var previous = (await Read<MaterialAnalysis>(reopened, "analysis"))!;
        Assert.True(MaterialCoordinator.NeedsMigration(sourceAfter, previous, await Read<MaterialAttempt>(reopened, "attempt"), 2026));
        Assert.False((await next.RefreshAsync(Kind, 2026)).Parsed);
        var attempt = (await Read<MaterialAttempt>(reopened, "attempt"))!;
        Assert.Equal("P03", attempt.Failure);
        Assert.False(MaterialCoordinator.NeedsMigration(sourceAfter, previous, attempt, 2026));
        Assert.Equal(DataCodec.Encode(previous), DataCodec.Encode((await Read<MaterialAnalysis>(reopened, "analysis"))!));
        Assert.Equal(RecoveryMetadata.Rules, (await next.RecoverAsync(Kind, () => true)).Result.Metadata);
    }

    [Fact]
    public async Task AdoptedResultIsUsedAndKeptWhileTheSameFileIsSelected()
    {
        await using (var store = Store())
        {
            var coordinator = await Refused(store);
            Assert.Equal("P03", (await Read<MaterialAttempt>(store, "attempt"))!.Failure);
            Assert.True(MaterialCoordinator.Recoverable(await Read<SourceRecord>(store, "selection"), await Read<MaterialAttempt>(store, "attempt")));

            var preview = await coordinator.RecoverAsync(Kind, () => true);
            Assert.Null(await Read<MaterialAnalysis>(store, "analysis")); // Nothing is used before the user's confirmation.
            Assert.Equal("P03", (await Read<MaterialAttempt>(store, "attempt"))!.Failure);
            await coordinator.AdoptAsync(preview, () => true);

            var adopted = (await Read<MaterialAnalysis>(store, "analysis"))!; var source = (await Read<SourceRecord>(store, "selection"))!;
            Assert.Equal((source.Id, source.Digest, 2026, _clock.Now), (adopted.OriginalId, adopted.SourceDigest, adopted.SchoolYear, adopted.ParsedAt));
            Assert.Equal("架空科目D", adopted.Special!.Lessons[0].Names.Subject); Assert.Equal(17, adopted.Special.CoveredClasses.Count);
            Assert.Null(adopted.Special.Legend);
            Assert.Null((await Read<MaterialAttempt>(store, "attempt"))!.Failure); Assert.True(MaterialCoordinator.AnalysisMatches(adopted, source, Kind, 2026));

            _clock.Now = _clock.Now.AddDays(1);
            foreach (var again in new[] { await coordinator.RefreshAsync(Kind, 2026), await coordinator.ReparseAsync(Kind, 2026) }) Assert.True(again.Parsed, again.Error);
            Assert.Equal(DataCodec.Encode(adopted), DataCodec.Encode((await Read<MaterialAnalysis>(store, "analysis"))!));
            // A later parser version takes the confirmed table over instead of refusing the file again.
            await store.WriteAsync(await store.BeginAsync(), "analysis." + Kind, adopted with { ParserVersion = adopted.ParserVersion - 1 });
        }
        await using var reopened = Store(); var next = Coordinator(reopened);
        Assert.True((await next.RefreshAsync(Kind, 2026)).Parsed);
        var renewed = (await Read<MaterialAnalysis>(reopened, "analysis"))!;
        Assert.Equal(MaterialCoordinator.ParserVersion(Kind), renewed.ParserVersion); Assert.NotNull(renewed.Recovery);
        // The same place selected again is the same file, but a new file is read from the beginning.
        await File.WriteAllBytesAsync(_file, RefusedPdf("return-other-grade"));
        Assert.False((await next.RefreshAsync(Kind, 2026)).Parsed);
        Assert.Equal("P15", (await Read<MaterialAttempt>(reopened, "attempt"))!.Failure);
        Assert.Equal(renewed.SourceDigest, (await Read<MaterialAnalysis>(reopened, "analysis"))!.SourceDigest);
    }

    [Theory]
    [InlineData(false, 13)]
    [InlineData(true, 13)]
    [InlineData(false, 14)]
    [InlineData(true, 14)]
    [InlineData(false, 15)]
    [InlineData(true, 15)]
    [InlineData(false, 16)]
    [InlineData(true, 16)]
    public async Task EarlierGridRulesRequireFreshConfirmationAfterRestart(bool manual, int parserVersion)
    {
        Assert.Equal(18, PdfScheduleParser.TimetableVersion);
        Assert.Equal(18, PdfScheduleParser.SpecialVersion);
        var oldRules = parserVersion == 13 ? new RecoveryMetadata("rule", "rules", "3", "3", "1", 2, 9, "2")
            : parserVersion == 14 ? new RecoveryMetadata("rule", "rules", "4", "4", "1", 3, 10, "3")
            : new RecoveryMetadata("rule", "rules", "4", "4", "1", 3, parserVersion == 15 ? 11 : 12, "4");
        await using (var store = Store())
        {
            var coordinator = await Refused(store);
            var preview = await coordinator.RecoverAsync(Kind, () => true);
            var oldResult = preview.Result with { Metadata = oldRules };
            var acceptance = RecoveryValidator.Accept(preview.Document, oldResult, _clock.Now);
            var source = (await Read<SourceRecord>(store, "selection"))!;
            var saved = RecoveryConversion.Analysis(source, new(preview.Document, oldResult, acceptance)) with { ParserVersion = parserVersion };
            await store.SaveAnalysisAsync(await store.BeginAsync(), saved);
        }
        await using var reopened = Store();
        var next = Coordinator(reopened);
        var previous = (await Read<MaterialAnalysis>(reopened, "analysis"))!;
        Assert.Equal(oldRules, previous.Recovery!.Result.Metadata);
        Assert.False(RecoveryValidator.CanReuse(previous.Recovery, previous.SourceDigest));
        var check = manual ? await next.ReparseAsync(Kind, 2026) : await next.RefreshAsync(Kind, 2026);
        Assert.False(check.Parsed);
        Assert.Equal("P03", (await Read<MaterialAttempt>(reopened, "attempt"))!.Failure);
        var fresh = await next.RecoverAsync(Kind, () => true);
        Assert.NotEqual(oldRules, fresh.Result.Metadata);
        using var stopped = new CancellationTokenSource();
        stopped.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => next.AdoptAsync(fresh, () => true, stopped.Token));
        Sql("CREATE TRIGGER fictional_reject BEFORE INSERT ON entry WHEN NEW.key='analysis.ExamReturn' BEGIN SELECT RAISE(ABORT,'fictional'); END;");
        Assert.Equal(RecoveryCode.NotSaved, await Refusal(() => next.AdoptAsync(fresh, () => true)));
        Sql("DROP TRIGGER fictional_reject");
        Assert.Equal(DataCodec.Encode(previous), DataCodec.Encode((await Read<MaterialAnalysis>(reopened, "analysis"))!));
        await next.AdoptAsync(fresh, () => true);
        var current = (await Read<MaterialAnalysis>(reopened, "analysis"))!;
        Assert.Equal(PdfScheduleParser.SpecialVersion, current.ParserVersion);
        Assert.True(RecoveryValidator.CanReuse(current.Recovery!, current.SourceDigest));
        _clock.Now = _clock.Now.AddMonths(manual ? 12 : 6);
        Assert.Equal(RecoveryCode.NeedsAnalysis, await Refusal(() => next.AdoptAsync(fresh, () => true)));
        Assert.Null(await Read<MaterialAnalysis>(reopened, "analysis"));
    }

    [Theory]
    [InlineData("lesson")]
    [InlineData("result")]
    [InlineData("table")]
    [InlineData("acceptance")]
    [InlineData("version")]
    public async Task AlteredAdoptionIsNotUsedAgain(string change)
    {
        await using var store = Store(); var coordinator = await Refused(store);
        await coordinator.AdoptAsync(await coordinator.RecoverAsync(Kind, () => true), () => true);
        var saved = (await Read<MaterialAnalysis>(store, "analysis"))!; var adopted = saved.Recovery!;
        saved = change switch
        {
            "lesson" => saved with { Special = saved.Special! with { Lessons = [.. saved.Special.Lessons.Skip(1)] } },
            "result" => saved with { Recovery = adopted with { Result = adopted.Result with { Cells = [.. adopted.Result.Cells.Reverse()] } } },
            "table" => saved with { Recovery = adopted with { Document = adopted.Document with { Sources = [.. adopted.Document.Sources.Skip(1)] } } },
            "acceptance" => saved with { Recovery = adopted with { Acceptance = adopted.Acceptance with { ResultHash = new('0', 64) } } },
            _ => saved with { Recovery = adopted with { Result = adopted.Result with { Metadata = adopted.Result.Metadata with { ValidatorVersion = 8 } } } }
        };
        await store.WriteAsync(await store.BeginAsync(), "analysis." + Kind, saved);
        Assert.False((await coordinator.RefreshAsync(Kind, 2026)).Parsed);
        var attempt = (await Read<MaterialAttempt>(store, "attempt"))!; Assert.Equal("P03", attempt.Failure);
        Assert.True(MaterialCoordinator.Recoverable(await Read<SourceRecord>(store, "selection"), attempt)); // It can be recovered again.
    }

    [Fact]
    public async Task RefusesWithoutConsentOutsideThePeriodOrAfterAnyChange()
    {
        await using var store = Store(); var coordinator = await Refused(store);
        Assert.Equal(RecoveryCode.Disabled, await Refusal(() => coordinator.RecoverAsync(Kind, () => false)));
        Assert.Equal(RecoveryCode.NeedsAnalysis, await Refusal(() => coordinator.RecoverAsync(MaterialKind.Exam, () => true)));
        var preview = await coordinator.RecoverAsync(Kind, () => true);

        var allowed = true; bool Once() { var now = allowed; allowed = false; return now; }
        Assert.Equal(RecoveryCode.Disabled, await Refusal(() => coordinator.AdoptAsync(preview, Once))); // Turned off while saving.
        var changed = preview.Result.Cells.ToArray(); changed[0] = changed[0] with { State = RecoveryValueState.Missing };
        Assert.Equal(RecoveryCode.Unverified, await Refusal(() => coordinator.AdoptAsync(preview with { Result = preview.Result with { Cells = changed } }, () => true)));
        Assert.Equal(RecoveryCode.SourceChanged, await Refusal(() => coordinator.AdoptAsync(preview with { SourceDigest = new('0', 64) }, () => true)));
        using (var stopped = new CancellationTokenSource())
        { await stopped.CancelAsync(); await Assert.ThrowsAnyAsync<OperationCanceledException>(() => coordinator.AdoptAsync(preview, () => true, stopped.Token)); }

        Sql("CREATE TRIGGER fictional_failure BEFORE INSERT ON entry WHEN NEW.key='analysis.ExamReturn' BEGIN SELECT RAISE(ABORT,'fictional'); END;");
        Assert.Equal(RecoveryCode.NotSaved, await Refusal(() => coordinator.AdoptAsync(preview, () => true)));
        Sql("DROP TRIGGER fictional_failure");
        Assert.Null(await Read<MaterialAnalysis>(store, "analysis")); Assert.Equal("P03", (await Read<MaterialAttempt>(store, "attempt"))!.Failure);

        // The same content selected again is another original.
        Assert.False((await coordinator.SelectAsync(Kind, _file, 2026)).Parsed);
        Assert.Equal(RecoveryCode.SourceChanged, await Refusal(() => coordinator.AdoptAsync(preview, () => true)));
        SavedDataRecoveryTests.Tamper(_root, "", "original", "content");
        Assert.Equal(RecoveryCode.OriginalChanged, await Refusal(() => coordinator.RecoverAsync(Kind, () => true)));
    }

    [Fact]
    public async Task ADocumentOfAnotherHalfYearIsNotOffered()
    {
        _clock.Now = DateTimeOffset.Parse("2026-10-05T08:00:00+09:00");
        await using var store = Store(); var coordinator = await Refused(store);
        Assert.Equal(RecoveryCode.DifferentPeriod, await Refusal(() => coordinator.RecoverAsync(Kind, () => true)));
        Assert.Null(await Read<MaterialAnalysis>(store, "analysis"));
    }

    [Fact]
    public async Task FailedOrUnconfirmedRecoveryKeepsTheEarlierResult()
    {
        await File.WriteAllBytesAsync(_file, FictionalTimetablePdf.MakeSpecial(Fixtures, Pages("return-edges")));
        await using var store = Store(); var coordinator = Coordinator(store);
        var first = await coordinator.SelectAsync(Kind, _file, 2026); Assert.True(first.Parsed, first.Error);
        var earlier = DataCodec.Encode((await Read<MaterialAnalysis>(store, "analysis"))!);
        await File.WriteAllBytesAsync(_file, RefusedPdf()); Assert.False((await coordinator.RefreshAsync(Kind, 2026)).Parsed);
        await coordinator.RecoverAsync(Kind, () => true);
        Assert.Equal(earlier, DataCodec.Encode((await Read<MaterialAnalysis>(store, "analysis"))!));
    }

    [Fact]
    public void OnlyThePresentFailureOfTheSelectedPdfIsRecoverable()
    {
        var now = _clock.Now; var version = MaterialCoordinator.ParserVersion(Kind);
        var source = new SourceRecord("fictional", Kind, "fictional.pdf", "id", "fictional.pdf", "digest", 1, now, now, null);
        MaterialAttempt Attempt(string? failure) => new(now, failure, true, "digest", 2026, ParserVersion: version);
        string[] possible = ["P03", "P04", "P05", "P06", "P07", "P08", "P10", "P13", "P14", "P15", "P17", "P18", "P19", "P20", "P21"];
        foreach (var stage in Enumerable.Range(1, 24).Select(n => $"P{n:00}")) Assert.Equal(possible.Contains(stage), MaterialCoordinator.Recoverable(source, Attempt(stage)));
        foreach (var other in new[] { null, "limit", "資料を解析できませんでした。正常な解析結果は保持しています。" }) Assert.False(MaterialCoordinator.Recoverable(source, Attempt(other)));
        Assert.False(MaterialCoordinator.Recoverable(source, Attempt("P17") with { SourceDigest = "other" }));
        Assert.False(MaterialCoordinator.Recoverable(source, Attempt("P17") with { ParserVersion = version - 1 }));
        Assert.False(MaterialCoordinator.Recoverable(source with { Kind = MaterialKind.Changes }, Attempt("P17")));
        Assert.False(MaterialCoordinator.Recoverable(null, Attempt("P17"))); Assert.False(MaterialCoordinator.Recoverable(source, null));
    }

    [Theory]
    [InlineData("week-parallel")]
    [InlineData("week-merged")]
    [InlineData("exam-merged")]
    [InlineData("return-western")]
    public void PreviewShowsEveryCellThatWouldBeAdopted(string id)
    {
        var kind = id.StartsWith("week", StringComparison.Ordinal) ? RecoveryKind.Timetable : id.StartsWith("exam", StringComparison.Ordinal) ? RecoveryKind.Exam : RecoveryKind.Return;
        var (document, result) = RecoveryRules.Recover(Pages(id), kind, new('a', 64));
        var rows = document.Classes.SelectMany(name => RecoveryPreviewRow.Of(document, result, name)).ToArray();
        Assert.Equal(document.Cells.Count, rows.Length); Assert.Equal(document.RequiredSlots.Count, rows.Sum(r => r.Last - r.First + 1));
        Assert.Equal(result.Cells.Sum(c => c.Lessons.Count), rows.Sum(r => r.Lessons.Count));
        Assert.All(rows, r => Assert.Equal(kind != RecoveryKind.Timetable, r.Time is not null));
        if (id == "exam-merged") Assert.Contains(rows, r => (r.First, r.Last, r.Time) == (1, 2, new TimeRange("08:00", "09:20")));
    }
    [Fact]
    public void PreviewNamesTheDepartmentClassALessonIsSavedTo()
    {
        var (document, result) = RecoveryRules.Recover(Pages("week-classes"), RecoveryKind.Timetable, new('a', 64));
        Assert.Contains(RecoveryPreviewRow.Of(document, result, "1_1").SelectMany(r => r.Lessons), l => l.SavedClass == "1_CN");
        Assert.All(RecoveryPreviewRow.Of(document, result, "2_CN").SelectMany(r => r.Lessons), l => Assert.Null(l.SavedClass));
    }
}
