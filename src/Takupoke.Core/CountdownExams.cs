using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Serialization;

namespace Takupoke.Core;

/// <summary>What a progress origin belongs to: a school exam period, that period for a class selection, or one day of it.</summary>
public sealed record CountdownExamKey(CountdownEventReference? Exam = null, string? Scope = null, DateOnly? Day = null)
{
    [JsonIgnore] public bool IsPrivate => Scope is not null;
    [JsonIgnore] public bool Valid => (Scope is null || Scope.Length == 64 && Scope.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f'))
        && (Exam is null ? Scope is not null && Day is not null : Exam.Valid && Day is null);
    /// <summary>The exam period of a class exam day, or the day alone unless exactly one period contains it.</summary>
    public static (CountdownExamKey Key, DateOnly Start) ForClass(string scope, DateOnly day, IEnumerable<CountdownPublicEvent> events)
    {
        var matches = events.Where(e => e.Tag == "テスト" && e.Dates.Ranges.Any(r => r.Start <= day && day <= r.End)).Take(2).ToArray();
        return matches.Length == 1 ? (new(matches[0].Reference, scope), matches[0].Dates.Start) : (new(null, scope, day), day);
    }
}

public sealed record CountdownCustomOrigin(CountdownExamKey Key, DateOnly Date)
{
    public static bool AllValid(IReadOnlyList<CountdownCustomOrigin>? entries, bool isPrivate) => entries is not null
        && entries.All(e => e?.Key is { Valid: true } key && key.IsPrivate == isPrivate)
        && entries.Select(e => e.Key).Distinct().Count() == entries.Count;
    public static IReadOnlyList<CountdownCustomOrigin> Replacing(IReadOnlyList<CountdownCustomOrigin> entries, CountdownExamKey key, DateOnly? date)
    {
        var others = entries.Where(e => e.Key != key);
        return (date is { } day ? others.Append(new(key, day)) : others).ToArray();
    }
}

public enum CountdownCoverage { Missing, Checking, Unavailable }
public enum CountdownOriginState { Pending, Checking, Unavailable, Unset, Announcement, Custom }
public sealed record CountdownOrigin(CountdownOriginState State, DateOnly? Date = null, CountdownEventReference? Source = null)
{
    public static CountdownOrigin Custom(DateOnly date) => new(CountdownOriginState.Custom, date);

    /// <summary>The latest 「試験発表」 from one month before the exam until the day before it.
    /// A year that is not confirmed could hold a later one, so the origin stays open until it is.</summary>
    public static CountdownOrigin Announcement(DateOnly exam, IEnumerable<CountdownPublicEvent> events,
        IReadOnlySet<int> completeYears, Func<int, CountdownCoverage>? unconfirmedYear = null)
    {
        var lower = exam.AddMonths(-1);
        var nearest = events.Where(e => e.Dates.Title.Trim() == "試験発表" && lower <= e.Dates.Start && e.Dates.Start < exam)
            .OrderByDescending(e => e.Dates.Start).ThenBy(e => e.Reference.Year).ThenBy(e => e.Reference.EventId, StringComparer.Ordinal)
            .FirstOrDefault();
        var first = (nearest?.Dates.Start ?? lower).SchoolYear();
        var last = exam.AddDays(-1).SchoolYear();
        var unresolved = Enumerable.Range(first, last - first + 1).Where(year => !completeYears.Contains(year))
            .Select(year => unconfirmedYear?.Invoke(year) ?? CountdownCoverage.Missing).ToArray();
        if (unresolved.Contains(CountdownCoverage.Checking)) return new(CountdownOriginState.Checking);
        if (unresolved.Contains(CountdownCoverage.Unavailable)) return new(CountdownOriginState.Unavailable);
        if (unresolved.Length > 0) return new(CountdownOriginState.Pending);
        return nearest is null ? new(CountdownOriginState.Unset) : new(CountdownOriginState.Announcement, nearest.Dates.Start, nearest.Reference);
    }
}
public sealed record CountdownExamProgress(CountdownExamKey Key, DateOnly Goal, CountdownOrigin Origin);

public enum CountdownAvailability
{
    Available, Loading, MissingYear, MissingEvent, SourcePending, SourceChecking, SourceCheckFailed, SourceDifference,
    NoClass, NoExam, NoDocument, NotAnalysed, AnalysisFailed, PreviousResult, ChangesUnavailable, ChangesUnconfirmed
}
public static class CountdownAvailabilities
{
    public static string? Label(this CountdownAvailability value) => value switch
    {
        CountdownAvailability.Available => null,
        CountdownAvailability.Loading => Tr("資料を確認中"),
        CountdownAvailability.MissingYear => Tr("行事ID付きの学校行事を取得してください。"),
        CountdownAvailability.MissingEvent => Tr("元の行事を確認できません。対象を選び直してください。"),
        CountdownAvailability.SourcePending => Tr("保存済みの版は元PDFとの一致が未確認です。保存済みの日程を使っています。"),
        CountdownAvailability.SourceChecking => Tr("元PDFとの一致を確認中です。保存済みの日程を使っています。"),
        CountdownAvailability.SourceCheckFailed => Tr("元PDFとの一致を確認できませんでした。保存済みの日程を使っています。"),
        CountdownAvailability.SourceDifference => Tr("保存済みの版と元PDFに差異があります。日程が変わった可能性があります。"),
        CountdownAvailability.NoClass => Tr("時間割でクラスを選択してください。"),
        CountdownAvailability.NoExam => Tr("保存済みの資料に該当する試験がありません。"),
        CountdownAvailability.NoDocument => Tr("試験時間割は未取得です。"),
        CountdownAvailability.NotAnalysed => Tr("試験時間割は未解析です。"),
        CountdownAvailability.AnalysisFailed => Tr("試験時間割を解析できませんでした。"),
        CountdownAvailability.PreviousResult => Tr("試験時間割は前回の正常な解析結果です。"),
        CountdownAvailability.ChangesUnavailable => Tr("時間割変更を読み込めません。試験時間割の日程を使っています。"),
        _ => Tr("時間割変更の最新の内容は未確認です。保存済みの日程を使っています。")
    };
    public static bool KeepsReservations(this CountdownAvailability value) => value is CountdownAvailability.Loading
        or CountdownAvailability.MissingYear or CountdownAvailability.NotAnalysed or CountdownAvailability.AnalysisFailed
        or CountdownAvailability.ChangesUnavailable or CountdownAvailability.ChangesUnconfirmed;
    public static bool UsesSavedDates(this CountdownAvailability value) => value is CountdownAvailability.Available
        or CountdownAvailability.SourcePending or CountdownAvailability.SourceChecking or CountdownAvailability.SourceCheckFailed
        or CountdownAvailability.MissingYear or CountdownAvailability.ChangesUnavailable
        or CountdownAvailability.SourceDifference or CountdownAvailability.PreviousResult or CountdownAvailability.ChangesUnconfirmed;
}

/// <summary>One resolved countdown. <paramref name="Expiry"/> marks items made from private school data.</summary>
/// <param name="FreshUntil">When the confirmation that the published event matches the original PDF expires.</param>
public sealed record CountdownCard(Guid Id, string Title, CountdownDates? Dates, CountdownPreferences Preferences,
    CountdownAvailability Availability, CountdownEventReference? Reference = null, DateTimeOffset? Expiry = null,
    IReadOnlyList<string>? ClassSubjects = null, string Evidence = "", string? ClassScope = null,
    CountdownExamProgress? ExamProgress = null, DateTimeOffset? FreshUntil = null, bool SourceReplaced = false)
{
    public bool IsAutomatic => Id == CountdownAutomatic.Identity;
    public bool IsPrivate => Expiry is not null;
    public string TargetKey => Reference?.Key ?? (IsPrivate ? Evidence : Id.ToString("D"));
    public CountdownProgress Progress(DateOnly day) => !Preferences.ShowsProgress || Dates is null ? CountdownProgress.Hidden
        : Dates.Progress(IsAutomatic ? ExamProgress?.Origin.Date : Preferences.ProgressStart, day);
    public bool IsFinished(DateOnly today) => Availability.UsesSavedDates() && Dates?.Phase(today).Stage == CountdownStage.Finished;

    /// <summary>Ongoing items first, then by start and end; items without dates last.</summary>
    public static IReadOnlyList<CountdownCard> Sorted(IEnumerable<CountdownCard> cards, DateOnly today) => cards
        .OrderBy(c => c.Dates is null).ThenByDescending(c => c.Dates?.Phase(today).Active == true)
        .ThenBy(c => c.Dates?.Start).ThenBy(c => c.Dates?.End)
        .ThenBy(c => c.Dates is null ? "" : c.TargetKey, StringComparer.Ordinal)
        .ThenBy(c => c.Id.ToString("D"), StringComparer.Ordinal).ToArray();
    public static IReadOnlyList<CountdownCard> Home(IEnumerable<CountdownCard> cards, DateOnly today) => Sorted(cards.Where(c =>
        c.Preferences.ShowsOnHome && c.Availability.UsesSavedDates() && c.Dates is { } dates
        && c.Preferences.Lookahead.Includes(dates.Phase(today))), today).Take(3).ToArray();
}

public sealed record CountdownClassSelection(IReadOnlyList<string> Classes, bool International, string ArtRevision = "")
{
    /// <summary>Identifies the selection without storing the class names.</summary>
    public string? Scope => Classes.Count == 0 ? null : CountdownText.Digest(
        [(International ? "true" : "false") + ArtRevision, .. Classes.Order(StringComparer.Ordinal)]);
}
internal static class CountdownText
{
    internal static string Digest(IEnumerable<string> parts) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join('\0', parts))));
}

/// <summary>The accepted exam timetable of the current retention period, or the reason it cannot be used.</summary>
/// <param name="Issue">Set when the exam timetable or the changes are not usable as they are.</param>
public sealed record CountdownExamSource(CountdownAvailability Issue, DateTimeOffset Expiry, IReadOnlyList<string>? CoveredDates = null,
    TimetableEngine? Engine = null, string ExamDigest = "", string ChangeDigest = "", string MappingRevision = "", bool SourceReplaced = false);

public sealed record CountdownInputs(CountdownEventIndex Events, Func<int, (CountdownAvailability State, DateTimeOffset? FreshUntil)> Evidence,
    Func<int, CountdownCoverage> Coverage, CountdownClassSelection Selection, CountdownExamSource Exams,
    IReadOnlyList<CountdownCustomOrigin>? ClassOrigins);

/// <summary>Every target of the notifications, and the cards shown to the user.</summary>
public sealed record CountdownResult(IReadOnlyList<CountdownCard> Cards, IReadOnlyList<CountdownCard> NotificationCards,
    IReadOnlyList<CountdownPublicEvent> OtherExams)
{
    public static CountdownResult Empty { get; } = new([], [], []);
}

/// <summary>Resolves the saved items against the current events, exam timetable and changes.</summary>
public static class CountdownEvaluator
{
    public static CountdownResult Evaluate(CountdownLibrary library, CountdownInputs inputs, DateOnly today)
    {
        var registered = library.Registrations.Select(item => Resolve(item, inputs)).ToArray();
        var (displayed, targets, others) = Automatic(library, library.Automatic, inputs, today);
        return new(CountdownCard.Sorted(displayed is null ? registered : [.. registered, displayed], today), [.. registered, .. targets], others);
    }
    /// <summary>What the automatic display would show with unsaved settings.</summary>
    public static CountdownCard? Preview(CountdownLibrary library, CountdownAutomatic draft, CountdownInputs inputs, DateOnly today) =>
        Automatic(library, draft, inputs, today).Displayed;

    private static CountdownCard Resolve(CountdownRegistration item, CountdownInputs inputs)
    {
        if (item.Reference is not { } reference) return new(item.Id, item.Title, item.Dates, item.Preferences, CountdownAvailability.Available);
        var (state, freshUntil) = !inputs.Events.ByReference.TryGetValue(reference, out var current)
            ? (inputs.Events.CompleteYears.Contains(reference.Year) ? CountdownAvailability.MissingEvent : CountdownAvailability.MissingYear, null)
            : current.Dates.Equals(item.Dates) ? inputs.Evidence(reference.Year) : (CountdownAvailability.SourcePending, null);
        return new(item.Id, item.Title, item.Dates, item.Preferences, state, reference, FreshUntil: freshUntil);
    }

    private static (CountdownCard? Displayed, IReadOnlyList<CountdownCard> Targets, IReadOnlyList<CountdownPublicEvent> Others) Automatic(
        CountdownLibrary library, CountdownAutomatic automatic, CountdownInputs inputs, DateOnly today)
    {
        if (!automatic.Enabled) return (null, [], []);
        var ordered = automatic.Mode == CountdownExamMode.School ? SchoolExams(automatic, inputs, today) : ClassExams(automatic, inputs, today);
        // An exam the user also registered is shown once, with the settings of the registration.
        var registered = library.Registrations.Select(r => r.Reference).OfType<CountdownEventReference>().ToHashSet();
        var targets = ordered.Where(card => card.Reference is null || !registered.Contains(card.Reference)).ToArray();
        var displayed = targets.Contains(ordered[0]) ? ordered[0] : null;
        var others = ordered.Skip(1).Where(card => card.Reference is not null).Select(card => inputs.Events.ByReference[card.Reference!]).ToArray();
        return (displayed, targets, others);
    }
    private static CountdownCard Placeholder(CountdownAutomatic automatic, CountdownAvailability state) =>
        new(CountdownAutomatic.Identity, automatic.Label, null, automatic.Preferences, state);

    private static IReadOnlyList<CountdownCard> SchoolExams(CountdownAutomatic automatic, CountdownInputs inputs, DateOnly today)
    {
        var exams = inputs.Events.Events.Where(e => e.Tag == "テスト" && e.Dates.End >= today)
            .OrderByDescending(e => e.Dates.Phase(today).Active).ToArray();
        if (exams.Length == 0) return [Placeholder(automatic, inputs.Events.CompleteYears.Contains(today.SchoolYear())
            ? CountdownAvailability.NoExam : CountdownAvailability.MissingYear)];
        return exams.Select(exam =>
        {
            var (state, freshUntil) = inputs.Evidence(exam.Reference.Year);
            return new CountdownCard(CountdownAutomatic.Identity, exam.Dates.Title, exam.Dates, automatic.Preferences, state, exam.Reference,
                ExamProgress: Progress(new(exam.Reference), exam.Dates.Start, exam.Dates.Start, automatic.CustomOrigins, null, inputs), FreshUntil: freshUntil);
        }).ToArray();
    }

    private static IReadOnlyList<CountdownCard> ClassExams(CountdownAutomatic automatic, CountdownInputs inputs, DateOnly today)
    {
        var selection = inputs.Selection; var source = inputs.Exams;
        if (selection.Scope is not { } scope) return [Placeholder(automatic, CountdownAvailability.NoClass)];
        if (!source.Issue.UsesSavedDates() || source.Engine is null || source.CoveredDates is null)
            return [Placeholder(automatic, source.Issue) with { ClassScope = scope }];
        var results = new List<CountdownCard>();
        foreach (var text in source.CoveredDates.Distinct().Order(StringComparer.Ordinal))
        {
            if (!SchoolDate.TryParse(text, out var day) || day < today || day.AtJapanTime() >= source.Expiry) continue;
            var subjects = source.Engine.ExamSubjects(day, selection.Classes);
            if (subjects.Count == 0) continue;
            var (key, start) = CountdownExamKey.ForClass(scope, day, inputs.Events.Events);
            results.Add(new(CountdownAutomatic.Identity, automatic.Label, CountdownDates.Single(automatic.Label, day), automatic.Preferences,
                source.Issue, null, source.Expiry, subjects,
                // Any accepted input that could move the exam makes a new target, so old reservations never stay behind.
                CountdownText.Digest([text, source.ExamDigest, source.ChangeDigest, source.MappingRevision,
                    (selection.International ? "true" : "false") + selection.ArtRevision, .. selection.Classes, .. subjects]), scope,
                Progress(key, start, day, inputs.ClassOrigins ?? [], new(null, scope, day), inputs), SourceReplaced: source.SourceReplaced));
        }
        return results.Count > 0 ? results
            : [Placeholder(automatic, source.Issue.KeepsReservations() ? source.Issue : CountdownAvailability.NoExam) with { ClassScope = scope }];
    }
    private static CountdownExamProgress Progress(CountdownExamKey key, DateOnly examStart, DateOnly goal,
        IReadOnlyList<CountdownCustomOrigin> custom, CountdownExamKey? fallback, CountdownInputs inputs)
    {
        var saved = custom.FirstOrDefault(e => e.Key == key) ?? (fallback is null ? null : custom.FirstOrDefault(e => e.Key == fallback));
        return new(key, goal, saved is not null ? CountdownOrigin.Custom(saved.Date)
            : CountdownOrigin.Announcement(examStart, inputs.Events.Events, inputs.Events.CompleteYears, inputs.Coverage));
    }
}

public enum CountdownCaveat { DateMayHaveChanged, ChangesUnconfirmed }

/// <summary>One notification to reserve. The tag covers everything the user would see, so any change replaces it.</summary>
public sealed record CountdownNotice(Guid Id, string TargetKey, bool IsPrivate, string Title, DateTimeOffset FireAt, string ReminderKey,
    string? ClassScope = null, CountdownCaveat? Caveat = null)
{
    public string Body => Caveat switch
    {
        CountdownCaveat.DateMayHaveChanged => Tr("日程が変わった可能性があります。アプリで確認してください。"),
        CountdownCaveat.ChangesUnconfirmed => Tr("時間割変更は未確認です。アプリで確認してください。"),
        _ => Tr("カウントダウンを確認してください。")
    };
    // Automatic reminders can be matched even when the timetable cannot be opened.
    public static string AutomaticPrefix(string? scope, string reminder) =>
        "r" + CountdownText.Digest([scope ?? "", reminder])[..15];
    private string ContentTag => CountdownText.Digest([Id.ToString("D"), TargetKey, ReminderKey, Title, ClassScope ?? "",
        FireAt.ToUnixTimeSeconds().ToString(System.Globalization.CultureInfo.InvariantCulture),
        .. Caveat is { } warning ? [warning.ToString()] : Array.Empty<string>(),
        .. IsEnglish ? ["en"] : Array.Empty<string>()])[..32];
    public string Tag => Id == CountdownAutomatic.Identity ? AutomaticPrefix(ClassScope, ReminderKey) + ContentTag[..16] : ContentTag;
    public bool CanReserve(DateTimeOffset now) => FireAt > now;

    /// <summary>Notices of a card whose evidence allows them now, including times that have already passed.</summary>
    public static IReadOnlyList<CountdownNotice> All(CountdownCard card, DateTimeOffset now)
    {
        if (!card.Preferences.Notifications || !card.Availability.UsesSavedDates() || card.Dates is not { } dates
            || now >= card.Expiry) return [];
        return card.Preferences.Reminders.Select(reminder => (reminder, At: reminder.FireAt(dates.Start)))
            .Where(item => item.At is { } at && (card.Expiry is null || at < card.Expiry))
            .Select(item => new CountdownNotice(card.Id, card.TargetKey, card.IsPrivate, card.Title, item.At!.Value, item.reminder.Key,
                card.ClassScope, card.SourceReplaced || card.Availability == CountdownAvailability.SourceDifference
                    ? CountdownCaveat.DateMayHaveChanged
                    : card.Availability is CountdownAvailability.ChangesUnavailable or CountdownAvailability.ChangesUnconfirmed
                        ? CountdownCaveat.ChangesUnconfirmed : null)).ToArray();
    }
    public static IReadOnlyList<CountdownNotice> Planned(IEnumerable<CountdownCard> cards, DateTimeOffset now) => cards
        .Where(card => card.Dates?.Phase(SchoolDate.InJapan(now)).Stage != CountdownStage.Finished)
        .SelectMany(card => All(card, now)).Where(notice => notice.CanReserve(now))
        .OrderBy(notice => notice.FireAt).ThenBy(notice => notice.Tag, StringComparer.Ordinal).ToArray();
}
