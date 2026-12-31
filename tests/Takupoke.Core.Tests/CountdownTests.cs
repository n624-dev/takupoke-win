using System.Globalization;
using System.Text.Json.Nodes;
using Takupoke.Core;
using Xunit;

namespace Takupoke.Core.Tests;

public sealed class CountdownTests
{
    private static readonly JsonNode Reference = JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "fixtures", "ios-parity.json")))!["countdown"]!;
    private static IEnumerable<JsonNode> Rows(string key) { var rows = Reference[key]!.AsArray(); Assert.NotEmpty(rows); return rows.Select(row => row!); }
    private static DateOnly Day(string text) => SchoolDate.TryParse(text, out var day) ? day : throw new FormatException(text);
    private static DateOnly Day(JsonNode? node) => Day(node!.GetValue<string>());
    private static CountdownDates Dates(JsonNode node) => new(node["title"]!.GetValue<string>(),
        node["ranges"]!.AsArray().Select(range => new CountdownRange(Day(range![0]), Day(range[1]))).ToArray());
    private static CountdownPublicEvent Event(int year, string id, string title, string tag, params string[] days) =>
        new(new(year, id), CountdownDates.Single(title, Day(days[0]), Day(days[^1])), tag);

    [Fact]
    public void PhasesLookaheadAndProgressMatchSwift()
    {
        foreach (var row in Rows("phases"))
        {
            var dates = Dates(row["dates"]!); var day = Day(row["day"]); var phase = dates.Phase(day);
            Assert.Equal(row["phase"]!["stage"]!.GetValue<string>(), phase.Stage.ToString());
            Assert.Equal(row["phase"]!["days"]!.GetValue<int>(), phase.Days); Assert.Equal(row["phase"]!["active"]!.GetValue<bool>(), phase.Active);
            Assert.Equal(row["lookahead"]!.AsArray().Select(v => v!.GetValue<bool>()), Enum.GetValues<CountdownLookahead>().Order().Select(value => value.Includes(phase)));
            foreach (var progress in row["progress"]!.AsArray())
            {
                var actual = dates.Progress(Day(progress!["origin"]), day);
                if (actual.State != CountdownProgressState.Value) Assert.Equal(progress["value"]!.GetValue<string>(), actual.State.ToString());
                else Assert.Equal(progress["value"]!.GetValue<double>(), actual.Fraction, 12);
            }
        }
    }

    [Fact]
    public void ReminderDaysAndTimesMatchSwift()
    {
        foreach (var row in Rows("days"))
            Assert.Equal(row["days"]?.GetValue<int>(), CountdownReminder.ParseDays(row["text"]!.GetValue<string>(), CultureInfo.GetCultureInfo("ja-JP")));
        foreach (var row in Rows("fires"))
            Assert.Equal(row["at"]?.GetValue<long>(), new CountdownReminder(row["daysBefore"]!.GetValue<int>(), row["hour"]!.GetValue<int>(), row["minute"]!.GetValue<int>())
                .FireAt(Day(row["start"]))?.ToUnixTimeSeconds());
    }

    [Fact]
    public void AnnouncementOriginsAndExamPeriodsMatchSwift()
    {
        var events = Rows("events").Select(row => new CountdownPublicEvent(new(row["year"]!.GetValue<int>(), row["id"]!.GetValue<string>()), Dates(row["dates"]!), row["tag"]!.GetValue<string>())).ToArray();
        foreach (var row in Rows("origins"))
        {
            var actual = CountdownOrigin.Announcement(Day(row["exam"]), events, row["complete"]!.AsArray().Select(v => v!.GetValue<int>()).ToHashSet(),
                _ => Enum.Parse<CountdownCoverage>(row["coverage"]!.GetValue<string>()));
            Assert.Equal((row["state"]!.GetValue<string>(), row["date"]?.GetValue<string>(), row["source"]?.GetValue<string>()),
                (actual.State.ToString(), actual.Date?.Iso(), actual.Source?.Key));
        }
        var scope = new string('a', 64);
        foreach (var row in Rows("periods"))
        {
            var day = Day(row["day"]); var (key, start) = CountdownExamKey.ForClass(scope, day, events);
            Assert.True(key.Valid && key.IsPrivate); Assert.Equal(Day(row["start"]), start);
            Assert.Equal(row["exam"]?.GetValue<string>(), key.Exam?.Key); Assert.Equal(key.Exam is null ? day : null, key.Day);
        }
    }

    [Fact]
    public void OrderHomeRowsAndNoticesMatchSwift()
    {
        foreach (var row in Rows("lists"))
        {
            var today = Day(row["today"]); var now = DateTimeOffset.FromUnixTimeSeconds(row["now"]!.GetValue<long>());
            var cards = row["cards"]!.AsArray().Select((card, index) => new CountdownCard(Guid.Parse(card!["id"]!.GetValue<string>()), "架空予定" + index,
                card["dates"] is { } dates ? Dates(dates) : null, new()
                {
                    ShowsOnHome = card["home"]!.GetValue<bool>(), Lookahead = (CountdownLookahead)card["lookahead"]!.GetValue<int>(), Notifications = card["notifications"]!.GetValue<bool>(),
                    Reminders = card["reminders"]!.AsArray().Select(r => new CountdownReminder(r![0]!.GetValue<int>(), r[1]!.GetValue<int>(), r[2]!.GetValue<int>())).ToArray()
                }, Enum.Parse<CountdownAvailability>(card["state"]!.GetValue<string>()), card["event"]?.GetValue<string>() is { } id ? new(2032, id) : null)).ToArray();
            string[] Expected(string key) => row[key]!.AsArray().Select(v => v!.GetValue<string>()).ToArray();
            string[] Ids(IEnumerable<CountdownCard> items) => items.Select(card => card.Id.ToString("D").ToUpperInvariant()).ToArray();
            Assert.Equal(Expected("sorted"), Ids(CountdownCard.Sorted(cards, today))); Assert.Equal(Expected("home"), Ids(CountdownCard.Home(cards, today)));
            Assert.Equal(Expected("finished"), Ids(cards.Where(card => card.IsFinished(today))));
            Assert.Equal(Expected("notices"), CountdownNotice.Planned(cards, now).Select(n => n.Id.ToString("D").ToUpperInvariant() + " " + n.FireAt.ToUnixTimeSeconds() + " " + (n.Caveat is { } caveat ? System.Text.Json.JsonNamingPolicy.CamelCase.ConvertName(caveat.ToString()) : "-")).Order(StringComparer.Ordinal));
        }
    }

    private static readonly CountdownPublicEvent Exam = Event(2032, "exam-1", "架空前期中間試験", "テスト", "2032-06-07", "2032-06-10");
    private static readonly CountdownPublicEvent Later = Event(2032, "exam-2", "架空前期末試験", "テスト", "2032-07-20", "2032-07-23");
    private static readonly CountdownPublicEvent Notice = Event(2032, "notice-1", "試験発表", "行事メモ", "2032-05-24");
    private static CountdownInputs Inputs(IEnumerable<CountdownPublicEvent>? events = null, CountdownExamSource? exams = null, string[]? classes = null,
        IReadOnlyList<CountdownCustomOrigin>? origins = null, CountdownAvailability evidence = CountdownAvailability.Available) =>
        new(new(events ?? [Later, Exam, Notice], [2032]), _ => (evidence, evidence == CountdownAvailability.Available ? DateTimeOffset.MaxValue : null),
            _ => CountdownCoverage.Missing, new(classes ?? [], false), exams ?? new(CountdownAvailability.NoDocument, DateTimeOffset.MaxValue), origins);
    private static CountdownPreferences Noticed => new() { Notifications = true, ShowsProgress = true };

    [Fact]
    public void RegisteredEventsFollowPublishedDatesAndReportTheirSourceState()
    {
        var item = new CountdownRegistration(Guid.NewGuid(), Exam.Dates, Noticed, Exam.Reference, "架空の自分用名称");
        var library = new CountdownLibrary { Registrations = [item] }; Assert.True(library.Valid);
        CountdownCard Card(CountdownInputs inputs) => Assert.Single(CountdownEvaluator.Evaluate(library, inputs, Day("2032-06-01")).Cards);
        Assert.Equal(("架空の自分用名称", CountdownAvailability.Available), (Card(Inputs()).Title, Card(Inputs()).Availability));
        Assert.Equal(CountdownAvailability.MissingEvent, Card(Inputs([Later])).Availability);
        Assert.Equal(CountdownAvailability.MissingYear, Card(Inputs() with { Events = CountdownEventIndex.Empty }).Availability);
        var different = Card(Inputs(evidence: CountdownAvailability.SourceDifference));
        Assert.Equal(CountdownAvailability.SourceDifference, different.Availability);
        var now = Day("2032-05-30").AtJapanTime();
        var warnings = CountdownNotice.Planned([different], now);
        Assert.Equal(2, warnings.Count);
        Assert.All(warnings, n => Assert.Equal(CountdownCaveat.DateMayHaveChanged, n.Caveat));
        foreach (var state in new[] { CountdownAvailability.SourceChecking, CountdownAvailability.SourcePending,
            CountdownAvailability.SourceCheckFailed, CountdownAvailability.MissingYear })
        {
            var planned = CountdownNotice.Planned([Card(Inputs(evidence: state))], now);
            Assert.Equal(warnings.Select(n => n.FireAt), planned.Select(n => n.FireAt));
            Assert.All(planned, n => Assert.Null(n.Caveat));
            Assert.NotEqual(warnings[0].Tag, planned[0].Tag);
        }
        Assert.Empty(CountdownNotice.Planned([Card(Inputs([Later]))], now));

        var moved = Exam with { Dates = CountdownDates.Single("架空中間試験（変更）", Day("2032-06-08"), Day("2032-06-11")) };
        Assert.Equal(CountdownAvailability.SourcePending, Card(Inputs([moved])).Availability);
        library = library.Following(new([moved], [2032]));
        var followed = Card(Inputs([moved])); Assert.Equal(CountdownAvailability.Available, followed.Availability);
        Assert.Equal((moved.Dates, "架空の自分用名称"), (followed.Dates, followed.Title));
        Assert.Same(library, library.Following(new([moved], [2032])));
    }

    [Fact]
    public void AutomaticSchoolExamsPlanEveryPeriodButLeaveFixedOnesToTheirRegistration()
    {
        var automatic = new CountdownAutomatic { Enabled = true, Preferences = Noticed };
        var library = new CountdownLibrary { Automatic = automatic };
        var result = CountdownEvaluator.Evaluate(library, Inputs(), Day("2032-06-01"));
        var card = Assert.Single(result.Cards); Assert.Equal(Exam.Reference, card.Reference); Assert.Equal(2, result.NotificationCards.Count);
        Assert.Equal(Later.Reference, Assert.Single(result.OtherExams).Reference);
        Assert.Equal((CountdownOriginState.Announcement, Day("2032-05-24")), (card.ExamProgress!.Origin.State, card.ExamProgress.Origin.Date));
        Assert.Equal(8.0 / 14, card.Progress(Day("2032-06-01")).Fraction, 12);

        var custom = automatic with { CustomOrigins = CountdownCustomOrigin.Replacing([], new(Exam.Reference), Day("2032-05-28")) };
        Assert.Equal(CountdownOrigin.Custom(Day("2032-05-28")), CountdownEvaluator.Preview(library, custom, Inputs(), Day("2032-06-01"))!.ExamProgress!.Origin);

        var fixedLibrary = library with { Registrations = [new(Guid.NewGuid(), Exam.Dates, Noticed, Exam.Reference)] };
        var combined = CountdownEvaluator.Evaluate(fixedLibrary, Inputs(), Day("2032-06-01"));
        Assert.False(Assert.Single(combined.Cards).IsAutomatic);
        Assert.Equal([Exam.Reference, Later.Reference], combined.NotificationCards.Select(c => c.Reference!));
        // Both notices of the automatic display keep their own target, and so their own link.
        var links = result.NotificationCards.Select(c => CountdownLink.For(c.Id, c.TargetKey)).ToArray();
        Assert.True(CountdownLink.TryRead(links[1], out var id, out var target));
        Assert.Equal(Later.Reference, Assert.Single(result.NotificationCards, c => c.Opens(id, target)).Reference);
        foreach (var bad in new[] { "jp.n624.takupoke.win://callback?code=x", links[0] + "?x=1", links[0] + "/", "https://countdown/" + id, "jp.n624.takupoke.win://countdown/" + id })
            Assert.False(CountdownLink.TryRead(new(bad), out _, out _), bad);
    }

    [Fact]
    public void ClassExamsUseTheAcceptedTimetableAndChangeTheirTargetWithIt()
    {
        var times = new Dictionary<int, TimeRange> { [1] = new("09:00", "09:45") };
        SpecialAnalysis Special(string subject) => new(MaterialKind.Exam, 2032, ["2032-06-07", "2032-06-08"], ["3_IT", "3_ES"], times,
            [new("2032-06-08", "3_IT", 1, 1, 1, times[1], [subject], 1), new("2032-06-07", "3_ES", 1, 1, 1, times[1], ["架空科目X"], 1)]);
        CountdownExamSource Source(string subject, CountdownAvailability state = CountdownAvailability.Available) => new(state, Day("2032-10-01").AtJapanTime(),
            ["2032-06-07", "2032-06-08"], new(new(null, [], [Special(subject)], [], null), true), new string('a', 64));
        var library = new CountdownLibrary { Automatic = new() { Enabled = true, Mode = CountdownExamMode.SelectedClass, Preferences = Noticed } };
        CountdownCard Card(CountdownInputs inputs, string today = "2032-06-01") => Assert.Single(CountdownEvaluator.Evaluate(library, inputs, Day(today)).Cards);

        var card = Card(Inputs(exams: Source("架空科目A"), classes: ["3_IT"], origins: []));
        Assert.True(card.IsPrivate); Assert.Equal(Day("2032-06-08"), card.Dates!.Start); Assert.Contains("架空科目A", Assert.Single(card.ClassSubjects!));
        Assert.Equal((new CountdownExamKey(Exam.Reference, card.ClassScope), Day("2032-06-08")), (card.ExamProgress!.Key, card.ExamProgress.Goal));
        Assert.DoesNotContain("架空科目A", card.Title); Assert.DoesNotContain("IT", card.Title);
        Assert.NotEqual(card.TargetKey, Card(Inputs(exams: Source("架空科目B"), classes: ["3_IT"], origins: [])).TargetKey);

        Assert.Equal(CountdownAvailability.NoClass, Card(Inputs(exams: Source("架空科目A"))).Availability);
        Assert.Equal(CountdownAvailability.NoExam, Card(Inputs(exams: Source("架空科目A"), classes: ["3_IT"]), "2032-06-09").Availability);
        Assert.Equal(CountdownAvailability.NoDocument, Card(Inputs(classes: ["3_IT"])).Availability);
        var unconfirmed = Card(Inputs(exams: Source("架空科目A", CountdownAvailability.ChangesUnconfirmed), classes: ["3_IT"]));
        var unavailable = Card(Inputs(exams: Source("架空科目A", CountdownAvailability.ChangesUnavailable), classes: ["3_IT"]));
        var now = Day("2032-06-01").AtJapanTime();
        foreach (var saved in new[] { unconfirmed, unavailable })
        {
            Assert.Equal(card.Dates, saved.Dates);
            var reminders = CountdownNotice.All(saved, now);
            Assert.Equal(2, reminders.Count);
            Assert.All(reminders, notice => Assert.Equal(CountdownCaveat.ChangesUnconfirmed, notice.Caveat));
            var replaced = CountdownNotice.All(saved with { SourceReplaced = true }, now);
            Assert.All(replaced, notice => Assert.Equal(CountdownCaveat.DateMayHaveChanged, notice.Caveat));
            Assert.NotEqual(reminders[0].Tag, replaced[0].Tag);
        }
        // A date saved before the period was published still applies to that day.
        var single = new CountdownCustomOrigin(new(null, card.ClassScope, Day("2032-06-08")), Day("2032-06-01"));
        Assert.Equal(CountdownOrigin.Custom(Day("2032-06-01")), Card(Inputs(exams: Source("架空科目A"), classes: ["3_IT"], origins: [single])).ExamProgress!.Origin);
    }

    [Fact]
    public void DraftsKeepUnfinishedInputAndSaveOnlyValidSettings()
    {
        var today = Day("2032-06-01"); var draft = new CountdownDraft(today); Assert.False(draft.CanSave);
        draft.Title = " 架空予定 "; draft.HasEnd = true; draft.End = today.AddDays(-1);
        Assert.True(draft.EndsBeforeStart); Assert.False(draft.CanSave);
        draft.End = today.AddDays(2); draft.ShowProgress(true, today); Assert.True(draft.OriginNotBeforeGoal); Assert.True(draft.CanSave);
        draft.Preferences = draft.Preferences with { Notifications = true };
        draft.Reminders[0].Enter("7日"); Assert.Equal(("7日", 7), (draft.Reminders[0].Text, draft.Reminders[0].Value.DaysBefore));
        Assert.True(draft.RemindersInvalid); Assert.False(draft.CanSave);
        draft.Reminders.RemoveAt(0); draft.AddReminder(); Assert.Equal([1, 0], draft.Reminders.Select(r => r.Value.DaysBefore)); Assert.True(draft.CanSave);
        draft.Reminders[1].Enter("１"); Assert.True(draft.RemindersInvalid);
        draft.Reminders[1].SetTime(7, 5); Assert.False(draft.RemindersInvalid);
        var saved = draft.Registration(); Assert.True(saved.Valid); Assert.Equal(("架空予定", today.AddDays(2)), (saved.Title, saved.Dates.End));
        Assert.Equal("1日前 07:05（日本時間）", saved.Preferences.Reminders[1].Label);

        var picked = new CountdownDraft(Exam, saved); Assert.Equal((saved.Id, ""), (picked.Id, picked.Title));
        Assert.Equal((Exam.Reference, saved.Preferences), (picked.Registration().Reference, picked.Registration().Preferences));
        picked.Title = "架空の名称"; Assert.Equal("架空の名称", new CountdownDraft(Later, picked.Registration()).Title);
        var automatic = new CountdownDraft(new CountdownAutomatic()); automatic.ShowProgress(true, today);
        Assert.Null(automatic.Preferences.ProgressStart); Assert.True(automatic.CanSave);
        Assert.False(new CountdownRegistration(saved.Id, Exam.Dates, new(), Exam.Reference, " ").Valid);
        Assert.False(new CountdownLibrary { Registrations = [picked.Registration(), picked.Registration() with { Id = Guid.NewGuid() }] }.Valid);
    }
}
