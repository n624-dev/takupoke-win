using System.Net;
using Takupoke.Core;
using Takupoke.Infrastructure.Api;
using Takupoke.Infrastructure.Storage;
using Xunit;

namespace Takupoke.Integration.Tests;

public sealed partial class AppLifecycleTests
{
    private static async Task<StatusFixture> SyllabusFixture()
    {
        var f = new StatusFixture(); f.Server.Departments = new();
        f.Server.Departments.Publish("51", 'A', 2032); f.Server.Departments.Publish("37", 'A', 2032, "架空科目B");
        await f.Start(); return f;
    }

    [Fact]
    public async Task TheSyllabusFollowsTheClassAndTheSettingWithoutWritingTheSetting()
    {
        await using var f = await SyllabusFixture(); var server = f.Server.Departments!;
        Assert.Null(f.Model.CurrentSyllabus); Assert.Equal(LearningEntrance.LinksOnly, f.Model.LearningEntrance);
        await f.Model.CheckLinkRevisionAsync(); Assert.Empty(server.Take());
        await f.Model.CheckLinkRevisionAsync(includeSyllabus: true); Assert.Equal(["51/revision", "51"], server.Take());
        Assert.Equal("51", f.Model.CurrentSyllabus!.Saved.Data.DepartmentId); Assert.Equal(LearningEntrance.Syllabus, f.Model.LearningEntrance);
        Assert.Equal("", f.Model.Preferences.SyllabusDepartment); Assert.Equal("取得済み", f.Model.SharedStatus(DataSet.Syllabus).Title);
        Assert.IsType<LessonSyllabus.Subject>(f.Model.FindLessonSyllabus("架空科目A", "3_IT", f.Model.Today));
        Assert.Null(f.Model.FindLessonSyllabus("架空科目A", "3_IT", f.Model.Today.AddYears(1)));
        await f.Model.CheckLinkRevisionAsync(includeSyllabus: true); Assert.Empty(server.Take());

        // A changed setting or class is checked at once; another setting is not.
        await f.Model.SavePreferencesAsync(p => p with { SyllabusDepartment = "37" });
        await Until(() => f.Model.CurrentSyllabus?.Entries[0].Subject.Name == "架空科目B"); Assert.Equal(["37/revision", "37"], server.Take());
        await f.Model.SavePreferencesAsync(p => p with { FavoriteIds = ["fictional-favorite"] }); Assert.Empty(server.Take());
        server.Publish("49", 'A', 2032); await f.Model.SavePreferencesAsync(p => p with { SyllabusDepartment = "", SelectedClasses = ["1_2"] });
        Assert.Null(f.Model.CurrentSyllabus); await f.Model.RefreshSyllabusAsync();
        Assert.Equal(LearningEntrance.Classes, f.Model.LearningEntrance); Assert.True(f.Model.CurrentSyllabusScope.NeedsAdditionalClass);
        Assert.DoesNotContain("49", server.Take());
    }

    [Fact]
    public async Task ASyllabusFailureIsPartOfTheExistingSyllabusRow()
    {
        await using var f = await SyllabusFixture(); var server = f.Server.Departments!;
        await f.Model.CheckLinkRevisionAsync(includeSyllabus: true); server.Failure = HttpStatusCode.ServiceUnavailable;
        await f.Model.RefreshSyllabusAsync();
        Assert.Equal([DataSet.Syllabus], f.Model.RevisionFailures.Keys); Assert.True(f.Model.SharedCheckFailed);
        Assert.Equal(("要確認", "前回取得したデータは保持しています。"), (f.Model.SharedStatus(DataSet.Syllabus).Title, f.Model.SharedStatus(DataSet.Syllabus).Detail));
        Assert.NotNull(f.Model.CurrentSyllabus); Assert.NotNull(f.Model.SyllabusRecord);
        // The failure stands after a restart, and only for the department it was about.
        await f.Start(); Assert.Equal([DataSet.Syllabus], f.Model.RevisionFailures.Keys); Assert.NotNull(f.Model.CurrentSyllabus);
        server.Failure = null; await f.Model.SavePreferencesAsync(p => p with { SyllabusDepartment = "27" }); await Until(() => server.Requests.Contains("27/revision"));
        Assert.Empty(f.Model.RevisionFailures);
        // Without a department the check is not the user's concern.
        server.Failure = HttpStatusCode.ServiceUnavailable; await f.Model.SavePreferencesAsync(p => p with { SyllabusDepartment = "", SelectedClasses = ["1_2"] });
        await f.Model.RefreshSyllabusAsync(); Assert.Empty(f.Model.RevisionFailures); Assert.Equal(LearningEntrance.LinksOnly, f.Model.LearningEntrance);
    }

    [Fact]
    public async Task TheSyllabusIsForgottenWhileLockedAndDamageIsRepairedByTheNextCheck()
    {
        await using var f = await SyllabusFixture(); await f.Model.CheckLinkRevisionAsync(includeSyllabus: true);
        await f.Model.SetLockedAsync(true); Assert.Null(f.Model.CurrentSyllabus); await f.Model.SetLockedAsync(false); Assert.NotNull(f.Model.CurrentSyllabus);
        await using (var store = new SchoolDataStore(f.App.Root, f.App.Protector, f.Clock))
            await store.WriteAsync(await store.BeginAsync(), DepartmentSyllabusUpdater.DataKey, "fictional incompatible syllabus");
        await f.Start(); Assert.Equal([DataSet.Syllabus], f.Model.DamagedData); Assert.Null(f.Model.CurrentSyllabus); Assert.NotNull(f.Model.SyllabusRecord); Assert.NotNull(f.Model.LinksRecord);
        await f.Model.RefreshSyllabusAsync(); Assert.Empty(f.Model.DamagedData); Assert.NotNull(f.Model.CurrentSyllabus);
    }
}
