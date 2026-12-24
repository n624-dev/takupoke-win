using System.Text.RegularExpressions;
using Takupoke.Core;
using Takupoke.Infrastructure.Api;
using Takupoke.Infrastructure.Materials;
using Takupoke.Infrastructure.Parsing;
using Takupoke.Win.Platform;
using Xunit;

namespace Takupoke.Integration.Tests;

public sealed partial class AppLifecycleTests
{
    private static readonly Regex JapaneseText = new(@"[\u3000-\u30ff\u3400-\u9fff\uff00-\uffef]");

    [Fact]
    public async Task TheLanguageIsAppliedAtTheStartAndOnlyWhenItChanges()
    {
        await using var fixture = new Fixture(); await fixture.SeedExam(accepted: false);
        await new Takupoke.Infrastructure.Storage.PreferencesStore(fixture.Root).SaveAsync(new() { Language = "en" });
        var applied = DisplayLanguage.Record();
        var model = fixture.Create(); Assert.Equal(["en"], applied);
        await model.InitializeAsync(); Assert.Equal(["en", "en"], applied);
        await model.SavePreferencesAsync(current => current with { MainColor = "blue" }); Assert.Equal(2, applied.Count);
        await model.SavePreferencesAsync(current => current with { Language = "ja" }); Assert.Equal(["en", "en", "ja"], applied);
        await Assert.ThrowsAnyAsync<Exception>(async () => { if (!await model.SavePreferencesWithResultAsync(current => current with { Language = "fr" })) throw new InvalidOperationException(); });
        Assert.Equal("ja", model.Preferences.Language); Assert.Equal(3, applied.Count);
    }

    [Fact]
    public async Task MessagesKeptOnAPageFollowTheLanguage()
    {
        await using var fixture = new Fixture(); await File.WriteAllTextAsync(Path.Combine(fixture.Root, "preferences.json"), "{fictional damage");
        var model = fixture.Create(); await model.InitializeAsync();
        Assert.Contains("破損", model.PreferencesMessage);
        using (Localization.Use(AppLanguage.English)) Assert.Equal("The saved personal settings are damaged and cannot be used. The original file was not changed.", model.PreferencesMessage);
        Assert.Contains("破損", model.PreferencesMessage);
    }

    [Fact]
    public async Task ALanguageChangeReplacesTheReservedNotices()
    {
        await using var fixture = new CountdownFixture(); await fixture.Start();
        Assert.True(await fixture.Model.SaveCountdownAsync(Personal())); await fixture.Settle();
        var before = fixture.Fires(isPrivate: false); Assert.NotEmpty(before); var reserved = WindowsCountdownScheduler.Reserved.Keys.ToArray();
        using (Localization.Use(AppLanguage.English)) { await fixture.Model.SavePreferencesAsync(current => current with { Language = "en" }); await fixture.Settle(); }
        // The times stay, and every notice written in the old language is replaced.
        Assert.Equal(before, fixture.Fires(isPrivate: false));
        Assert.Equal(reserved.Length, WindowsCountdownScheduler.Reserved.Count); Assert.Empty(reserved.Intersect(WindowsCountdownScheduler.Reserved.Keys));
    }

    [Fact]
    public void FailuresOfFilesAndDownloadsHaveEnglish()
    {
        using var _ = Localization.Use(AppLanguage.English);
        foreach (var failure in Enum.GetValues<ApiFailure>()) Assert.DoesNotMatch(JapaneseText, Localization.Tr(new ApiException(failure).Message));
        foreach (var stage in Enumerable.Range(1, 22).Select(number => $"P{number:00}"))
            foreach (var error in new[] { new PdfParseException(stage), new(stage, 3), new(stage, 3, new(1, 2, 3)), new(stage, 3, new(1, 2, 3, 4)), new(stage, null, new(1, 2, 3)), new(stage, null, new(1, 2, 3, 4)) })
            {
                var text = Localization.Tr(error.Message);
                Assert.DoesNotMatch(JapaneseText, text); Assert.Contains("(" + stage, text);
                if (error.Page is not null) Assert.Contains("page 3", text);
                if (error.Cell is not null) Assert.Contains("class position 1, weekday 2, period 3", text);
            }
    }
}
