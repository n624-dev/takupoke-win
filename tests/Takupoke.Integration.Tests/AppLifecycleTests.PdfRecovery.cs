using Microsoft.Data.Sqlite;
using Takupoke.Core;
using Takupoke.Infrastructure.Recovery;
using Takupoke.Infrastructure.Storage;
using Takupoke.Win.ViewModels;
using Xunit;

namespace Takupoke.Integration.Tests;

public sealed partial class AppLifecycleTests
{
    private static async Task<(AppViewModel Model, HomeClockProvider Clock)> RefusedReturn(Fixture fixture, string now = "2026-04-01T08:00:00+09:00")
    {
        await fixture.Preferences();
        var clock = new HomeClockProvider { Now = DateTimeOffset.Parse(now) }; var model = fixture.Create(clock: clock);
        await model.InitializeLocalAsync();
        var file = Path.Combine(fixture.Root, "fictional.pdf"); await File.WriteAllBytesAsync(file, RecoveryAdoptionTests.RefusedPdf());
        await model.SelectAsync(MaterialKind.ExamReturn, file); return (model, clock);
    }

    [Fact]
    public async Task AutomaticRefreshReportsAnUnsavedPdfAndRetriesTheSameReplacement()
    {
        await using var fixture = new Fixture();
        var (model, _) = await RefusedReturn(fixture);
        const MaterialKind kind = MaterialKind.ExamReturn;
        await model.SavePreferencesAsync(p => p with { RecoverPdfs = true });
        await model.RecoverPdfAsync(kind);
        Assert.True(await model.AdoptPdfRecoveryAsync(model.PdfRecovery(kind)!));
        var previous = model.Materials[kind].Analysis!.SourceDigest;
        var fixtures = Path.Combine(AppContext.BaseDirectory, "fixtures");
        var bytes = FictionalTimetablePdf.MakeSpecial(fixtures, FictionalPdfPages.Load(fixtures, "return-merged"));
        await File.WriteAllBytesAsync(Path.Combine(fixture.Root, "fictional.pdf"), bytes);
        void Sql(string sql)
        {
            using var db = new SqliteConnection(new SqliteConnectionStringBuilder
                { DataSource = Path.Combine(fixture.Root, "school", "school.sqlite"), Pooling = false }.ToString());
            db.Open(); using var command = db.CreateCommand(); command.CommandText = sql; command.ExecuteNonQuery();
        }
        Sql("CREATE TRIGGER reject_analysis BEFORE INSERT ON entry WHEN NEW.key='analysis.ExamReturn' BEGIN SELECT RAISE(ABORT,'fictional'); END;");
        await model.RefreshAutomaticallyAsync(force: true);
        Assert.Equal("解析結果を保存できません。", model.Status);
        Assert.Equal(previous, model.Materials[kind].Analysis!.SourceDigest);
        Assert.Null(model.Materials[kind].AcquisitionAttempt?.Failure);
        Sql("DROP TRIGGER reject_analysis");
        await model.RefreshAutomaticallyAsync(force: true);
        Assert.Equal(NotificationDiff.Digest(bytes), model.Materials[kind].Analysis!.SourceDigest);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task PreviousRecoveryMustStillProveItsPrintedClocksOnStartup(bool valid)
    {
        await using var fixture = new Fixture();
        var (model, clock) = await RefusedReturn(fixture);
        const MaterialKind kind = MaterialKind.ExamReturn;
        await model.SavePreferencesAsync(p => p with { RecoverPdfs = true });
        await model.RecoverPdfAsync(kind);
        var preview = model.PdfRecovery(kind)!;
        var source = model.Materials[kind].Source!;
        await fixture.Close(model);
        var result = preview.Result with { Metadata = preview.Result.Metadata with { ValidatorVersion = 11 } };
        if (!valid) preview.Document.Times["2026-04-01:1"] = "07:05〜07:40";
        var previous = RecoveryConversion.Analysis(source, new(preview.Document, result,
            RecoveryValidator.Accept(preview.Document, result, clock.Now)));
        await using (var store = new SchoolDataStore(fixture.Root, fixture.Protector, clock))
            await store.SaveAnalysisAsync(await store.BeginAsync(), previous);
        var reopened = fixture.Create(clock: clock);
        await reopened.InitializeLocalAsync();
        Assert.Equal(valid, reopened.Data.Specials?.Any(s => s.Kind == kind) == true);
        Assert.False(reopened.UsesRecoveredPdf(kind));
        Assert.Equal(!valid, reopened.Materials[kind].Damaged);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SlowRecoveryCanContinueOrStopBeforeAdoption(bool stop)
    {
        await using var fixture = new Fixture();
        var (model, _) = await RefusedReturn(fixture);
        const MaterialKind kind = MaterialKind.ExamReturn;
        await model.SavePreferencesAsync(p => p with { RecoverPdfs = true });
        model.RecoveryWait = TimeSpan.Zero;
        var offered = false;
        model.SnapshotChanged += () =>
        {
            if (offered || model.SlowRecovery != kind) return;
            offered = true;
            if (stop) model.StopRecovery(kind); else model.ContinueRecovery();
        };
        await model.RecoverPdfAsync(kind);
        Assert.True(offered); Assert.Null(model.SlowRecovery);
        Assert.Equal(stop, model.PdfRecovery(kind) is null);
        Assert.Null(model.Materials[kind].Analysis);
    }

    [Fact]
    public async Task RecoveredPdfIsShownFirstAndUsedOnlyAfterItsAdoption()
    {
        await using var fixture = new Fixture(); var (model, _) = await RefusedReturn(fixture); const MaterialKind kind = MaterialKind.ExamReturn;
        Assert.True(model.CanRecoverPdf(kind)); Assert.False(model.Preferences.RecoverPdfs);
        Assert.DoesNotContain("保持しています", model.Status);
        Assert.DoesNotContain("保持しています", model.MaterialState(kind).Detail!);
        await model.RecoverPdfAsync(kind);
        Assert.Null(model.PdfRecovery(kind)); Assert.Equal("PDFの復旧はオフです。", model.PdfRecoveryFailure(kind));

        await model.SavePreferencesAsync(p => p with { RecoverPdfs = true });
        await model.RecoverPdfAsync(kind);
        Assert.Empty(model.Status);
        var preview = model.PdfRecovery(kind)!; Assert.NotNull(preview); Assert.Null(model.PdfRecoveryFailure(kind)); Assert.Null(model.PdfRecovery(MaterialKind.Exam));
        Assert.Null(model.Materials[kind].Analysis); Assert.Empty(model.Data.Specials ?? []);

        await model.SavePreferencesAsync(p => p with { RecoverPdfs = false }); Assert.Null(model.PdfRecovery(kind));
        Assert.False(await model.AdoptPdfRecoveryAsync(preview)); Assert.Null(model.Materials[kind].Analysis);
        await model.SavePreferencesAsync(p => p with { RecoverPdfs = true });
        await model.RecoverPdfAsync(kind); Assert.True(await model.AdoptPdfRecoveryAsync(model.PdfRecovery(kind)!));
        Assert.Equal("復旧結果を採用しました。", model.Status); Assert.Null(model.PdfRecovery(kind)); Assert.True(model.UsesRecoveredPdf(kind)); Assert.False(model.CanRecoverPdf(kind));
        Assert.Contains(model.Data.Specials!, s => s.Kind == kind && s.Lessons.Any(l => l.Names.Subject == "架空科目D"));
        await model.ReparseAsync(kind); Assert.True(model.UsesRecoveredPdf(kind));
    }

    [Fact]
    public async Task RecoveryPreviewEndsWithTheLockOrAnotherFile()
    {
        await using var fixture = new Fixture(); var (model, _) = await RefusedReturn(fixture); const MaterialKind kind = MaterialKind.ExamReturn;
        await model.SavePreferencesAsync(p => p with { RecoverPdfs = true });
        await model.RecoverPdfAsync(kind); Assert.NotNull(model.PdfRecovery(kind));
        await model.SetLockedAsync(true); Assert.Null(model.PdfRecovery(kind));
        await model.SetLockedAsync(false); await model.RefreshAsync(); Assert.Null(model.PdfRecovery(kind)); Assert.True(model.CanRecoverPdf(kind));

        await model.RecoverPdfAsync(kind); var preview = model.PdfRecovery(kind)!;
        await model.SelectAsync(kind, Path.Combine(fixture.Root, "fictional.pdf")); Assert.Null(model.PdfRecovery(kind));
        Assert.False(await model.AdoptPdfRecoveryAsync(preview)); Assert.Null(model.Materials[kind].Analysis);
        Assert.Equal("資料の選択や保存状態が変わりました。元のPDFから復旧をやり直してください。", model.PdfRecoveryFailure(kind));
    }

    [Fact]
    public async Task RecoveryOfAnotherHalfYearExplainsTheMismatchInEitherLanguage()
    {
        await using var fixture = new Fixture(); var (model, _) = await RefusedReturn(fixture, "2026-10-05T08:00:00+09:00"); const MaterialKind kind = MaterialKind.ExamReturn;
        await model.SavePreferencesAsync(p => p with { RecoverPdfs = true });
        await model.RecoverPdfAsync(kind); Assert.Null(model.PdfRecovery(kind));
        Assert.Equal("PDFの年度・学期とアプリの対象期間が一致しません。対象期間の資料を確認してください。", model.PdfRecoveryFailure(kind));
        using var _ = Localization.Use(AppLanguage.English);
        Assert.StartsWith("The school year or term in the PDF does not match", model.PdfRecoveryFailure(kind));
        Assert.All(Enum.GetValues<RecoveryCode>(), code => Assert.DoesNotMatch(JapaneseText, Localization.Tr(new RecoveryException(code).Message)));
        Assert.All(new[] { RecoveryCode.Unsupported, RecoveryCode.Ambiguous }, code => Assert.All(Enumerable.Range(1, 24), n => Assert.DoesNotMatch(JapaneseText, Localization.Tr(new RecoveryException(code, $"P{n:00}").Message))));
    }
}
