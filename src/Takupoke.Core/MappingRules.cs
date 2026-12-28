using System.Runtime.CompilerServices;
using System.Text;

namespace Takupoke.Core;

public sealed record MappingRule(string Alias, string FullName, IReadOnlyList<string>? Classes = null, bool? InternationalStudent = null);
public sealed record TeacherContextRule(string Alias, string FullName, string Subject, string ClassName, int SchoolYear);
public sealed record ChangePresentation(LessonNames Before, LessonNames After)
{
    /// <summary>The fields as written when no local rules are available.</summary>
    public static ChangePresentation Source(ScheduleChange change)
    {
        if (!change.IsRoomChange) return new(new(change.BeforeSubject), new(change.AfterSubject, change.Teacher, change.Room));
        // Without name data a single parenthesis is the room.
        var parsed = new MappingRules([], [], []).SeparateRoomChange(change.AfterSubject);
        return new(new(change.BeforeSubject), new(parsed.Subject, change.Teacher.Length == 0 ? parsed.Teacher : change.Teacher,
            change.Room.Length == 0 ? parsed.Room : change.Room));
    }
}
public sealed record MappingRules(IReadOnlyList<MappingRule> Subjects, IReadOnlyList<MappingRule> Teachers,
    IReadOnlyList<MappingRule> Rooms, IReadOnlyList<TeacherContextRule>? TeacherContexts = null,
    IReadOnlyList<MappingRule>? ReturnRooms = null, int? SchoolYear = null, IReadOnlyList<RoomLegend.Elective>? Electives = null)
{
    public static string Comparable(string value) => value.Normalize(NormalizationForm.FormKC).Trim();
    /// <summary>A rule with its names prepared for comparison.</summary>
    private sealed record Entry(MappingRule Rule, string Alias, string FullName);
    /// <summary>The rules of one list by every text that can select them, in list order. Built once per list.</summary>
    private sealed class RuleIndex
    {
        private readonly Dictionary<string, List<Entry>> _aliases = new(StringComparer.Ordinal), _subjects = new(StringComparer.Ordinal);
        public RuleIndex(IReadOnlyList<MappingRule> rules)
        {
            static void Add(Dictionary<string, List<Entry>> index, string key, Entry entry)
            { if (index.TryGetValue(key, out var list)) list.Add(entry); else index[key] = [entry]; }
            foreach (var rule in rules)
            {
                var entry = new Entry(rule, Comparable(rule.Alias), Comparable(rule.FullName));
                Add(_aliases, entry.Alias, entry);
                var keys = new HashSet<string>(StringComparer.Ordinal) { entry.Alias, entry.FullName };
                if (rule.InternationalStudent == true && entry.Alias.StartsWith("留 ", StringComparison.Ordinal)) keys.Add(entry.Alias[2..]);
                foreach (var key in keys) Add(_subjects, key, entry);
            }
        }
        public IReadOnlyList<Entry> ByAlias(string text) => _aliases.GetValueOrDefault(text) ?? [];
        public IReadOnlyList<Entry> ForSubject(string text) => _subjects.GetValueOrDefault(text) ?? [];
    }
    private static readonly ConditionalWeakTable<IReadOnlyList<MappingRule>, RuleIndex> Indexes = new();
    private static RuleIndex Index(IReadOnlyList<MappingRule> rules) => Indexes.GetValue(rules, static list => new(list));
    private static readonly ConditionalWeakTable<IReadOnlyList<TeacherContextRule>, ILookup<(string Alias, string Class, int Year), TeacherContextRule>> Contexts = new();
    public LessonNames Apply(LessonNames names, string className, MaterialKind? kind = null) => names with
    {
        // A self-mapping records a printed subject even when the syllabus has no match.
        SubjectFullName = Match(names.Subject, Subjects, className) is { } full && (full != names.Subject || string.IsNullOrWhiteSpace(names.SubjectFullName))
            ? full : names.SubjectFullName,
        TeacherFullName = MetadataName(names.Teacher, Teachers, alias => ContextualTeacher(alias, names.Subject, className, SchoolYear)) ?? names.TeacherFullName,
        RoomFullName = (kind == MaterialKind.ExamReturn && ReturnRooms is not null ? Match(names.Room, ReturnRooms) : null)
            ?? MetadataName(names.Room, Rooms) ?? names.RoomFullName
    };
    public LessonNames Weekly(NormalLesson lesson, string? art)
    {
        var names = Apply(lesson.Names, lesson.ClassName);
        if (!ArtElective.Applies(lesson.ClassName) || ArtElective.Options(names.Subject) is not { Length: 0 }) return names;
        var options = Electives is { Count: > 0 } ? Electives.Select(e => e.Option).ToArray() : ArtElective.Choices.ToArray();
        var teachers = SchoolNames.Parts(names.Teacher);
        var rooms = SchoolNames.Parts(names.Room);
        LessonNames Option(int i)
        {
            var single = Apply(new(ArtElective.Title([options[i]]), teachers.Length == options.Length ? teachers[i] : names.Teacher,
                rooms.Length == options.Length ? rooms[i] : names.Room), lesson.ClassName);
            return single with
            {
                SubjectFullName = null,
                TeacherFullName = teachers.Length == options.Length ? single.TeacherFullName : names.TeacherFullName,
                RoomFullName = rooms.Length != options.Length ? names.RoomFullName
                    : Electives is { Count: > 0 } ? Electives[i].Room : single.RoomFullName
            };
        }
        var index = Array.IndexOf(options, art);
        if (index >= 0) return Option(index);
        return names with
        {
            Subject = ArtElective.Title(options), SubjectFullName = null,
            TeacherFullName = teachers.Length == options.Length
                ? string.Join("・", options.Select((_, i) => Option(i).DetailTeacher)) : names.TeacherFullName
        };
    }
    private MappingRule[] SubjectCandidates(string source, string className)
    {
        var text = Comparable(source);
        if (text.Length == 0) return [];
        var candidates = Index(Subjects).ForSubject(text).Where(entry => entry.Rule.Classes is null || entry.Rule.Classes.Contains(className)).ToArray();
        var specific = candidates.Where(entry => entry.Rule.Classes is not null).ToArray();
        var scoped = specific.Length == 0 ? candidates : specific;
        var chosen = scoped.Where(entry => entry.Rule.Alias == source || entry.Rule.FullName == source).ToArray();
        if (chosen.Length == 0) chosen = scoped.Where(entry => entry.Alias == text || entry.FullName == text).ToArray();
        return (chosen.Length == 0 ? scoped : chosen).Select(entry => entry.Rule).ToArray();
    }
    public string? CanonicalSubject(string source, string className) =>
        Unique(SubjectCandidates(source, className).Select(rule => Comparable(rule.FullName)));
    public bool IsInternational(string source, string className)
    {
        var candidates = SubjectCandidates(source, className);
        return candidates.Length > 0 && candidates.All(rule => rule.InternationalStudent == true);
    }
    private static string? Match(string source, IReadOnlyList<MappingRule> rules, string? className = null)
    {
        if (source.Length == 0) return null;
        var matches = Index(rules).ByAlias(Comparable(source)).Select(entry => entry.Rule)
            .Where(r => r.Classes is null || className is not null && r.Classes.Contains(className)).ToArray();
        var specific = matches.Where(r => r.Classes is not null).ToArray();
        var preferred = specific.Length > 0 ? specific : matches;
        var exact = preferred.Where(r => r.Alias == source).ToArray();
        return Unique((exact.Length > 0 ? exact : preferred).Select(r => r.FullName));
    }
    private static string? Unique(IEnumerable<string> values)
    {
        var names = values.Distinct(StringComparer.Ordinal).ToArray();
        return names.Length == 1 ? names[0] : null;
    }
    private static IReadOnlyList<(string Value, string Separator)> MetadataFields(string source)
    {
        var fields = new List<(string, string)>();
        var depth = 0;
        var start = 0;
        for (var i = 0; i < source.Length; i++)
        {
            if (source[i] is '(' or '（') depth++;
            else if (source[i] is ')' or '）') depth = Math.Max(0, depth - 1);
            else if (depth == 0 && source[i] is ',' or '，' or '、')
            { fields.Add((source[start..i], source[i].ToString())); start = i + 1; }
        }
        fields.Add((source[start..], ""));
        return fields;
    }
    private static string? MetadataName(string source, IReadOnlyList<MappingRule> rules, Func<string, string?>? context = null)
    {
        string? Resolve(string value) => context?.Invoke(value.Trim()) ?? Match(value, rules);
        if (Resolve(source) is { } name) return name;
        var fields = MetadataFields(source);
        if (fields.Count < 2) return null;
        var resolved = false;
        var result = string.Concat(fields.Select(field =>
        {
            var full = Resolve(field.Value);
            if (full is null) return field.Value + field.Separator;
            resolved = true;
            return new string(field.Value.TakeWhile(char.IsWhiteSpace).ToArray()) + full
                + new string(field.Value.Reverse().TakeWhile(char.IsWhiteSpace).Reverse().ToArray()) + field.Separator;
        }));
        return resolved ? result : null;
    }
    private static bool Confirms(string source, IReadOnlyList<MappingRule> rules, Func<string, string?>? context = null)
    {
        bool Confirmed(string value) => context?.Invoke(value.Trim()) is not null || Match(value, rules) is not null;
        if (Confirmed(source)) return true;
        var fields = MetadataFields(source);
        return fields.Count > 1 && fields.All(f => Confirmed(f.Value));
    }
    private string? ContextualTeacher(string alias, string subject, string className, int? year)
    {
        if (year is null || TeacherContexts is not { Count: > 0 } contexts || CanonicalSubject(subject, className) is not { } canonical) return null;
        var candidates = Contexts.GetValue(contexts, static rules => rules.ToLookup(r => (Comparable(r.Alias), r.ClassName, r.SchoolYear)))[(Comparable(alias), className, year.Value)]
            .Where(r => Comparable(r.Subject) == canonical).ToArray();
        var exact = candidates.Where(r => r.Alias == alias).ToArray();
        return Unique((exact.Length > 0 ? exact : candidates).Select(r => r.FullName));
    }
    /// <summary>The last parenthesis of a field, full- or half-width: 「架空科目A（架空教員A）」 → (架空科目A, 架空教員A).</summary>
    internal static (string Subject, string Token)? Suffix(string value)
    {
        if (value.Length == 0 || value[^1] is not (')' or '）')) return null;
        var closing = value[^1]; var opening = closing == ')' ? '(' : '（'; var depth = 0;
        for (var i = value.Length - 1; i >= 0; i--)
        {
            if (value[i] == closing) depth++;
            else if (value[i] == opening && --depth == 0) return (value[..i].Trim(), value[(i + 1)..^1].Trim());
        }
        return null;
    }
    /// <summary>
    /// A 教室変更 row writes the new room in the lesson field: 「架空科目A：架空教室B」, or 「架空科目A（架空教員A）（架空教室B）」,
    /// where the last parenthesis is the room. With a single parenthesis the name data decides; a token that is
    /// not a known teacher is the room.
    /// </summary>
    public LessonNames SeparateRoomChange(string source, string? className = null, int? year = null)
    {
        var value = source.Trim();
        var colon = value.IndexOfAny(['：', ':']);
        if (colon >= 0) return SeparateChangeField(value[..colon], className, year) with { Room = value[(colon + 1)..].Trim() };
        if (Suffix(value) is not { } last) return new(value);
        if (Suffix(last.Subject) is { } previous) return new(previous.Subject, previous.Token, last.Token);
        var isTeacher = Confirms(last.Token, Teachers, alias => className is null ? null : ContextualTeacher(alias, last.Subject, className, year));
        return isTeacher && !Confirms(last.Token, Rooms) ? new(last.Subject, last.Token) : new(last.Subject, "", last.Token);
    }
    public LessonNames SeparateChangeField(string source, string? className = null, int? year = null)
    {
        string ContextualSubject(string subject)
        {
            if (className is null || CanonicalSubject(subject, className) is not null || Suffix(subject) is not { } tail
                || !Confirms(tail.Token, Rooms) || Confirms(tail.Token, Teachers, alias => ContextualTeacher(alias, tail.Subject, className, year))
                || CanonicalSubject(tail.Subject, className) is null) return subject;
            return tail.Subject;
        }
        var remaining = source.Trim(); var teacher = ""; var room = "";
        while (Suffix(remaining) is { } tail)
        {
            var token = tail.Token; var subject = tail.Subject;
            var isTeacher = Confirms(token, Teachers, alias => className is null ? null : ContextualTeacher(alias, ContextualSubject(subject), className, year));
            var isRoom = Confirms(token, Rooms);
            if (isTeacher == isRoom) break;
            if (isTeacher) { if (teacher.Length > 0) break; teacher = token; }
            else { if (room.Length > 0) break; room = token; }
            remaining = subject;
        }
        return new(remaining, teacher, room);
    }
    public bool IsInternationalChangeField(string source, string className, int? year) =>
        IsInternational((source.IndexOfAny(['：', ':']) >= 0 ? SeparateRoomChange(source, className, year)
            : SeparateChangeField(source, className, year)).Subject, className);
    private LessonNames SeparateAfter(ScheduleChange change, int? year) => change.IsRoomChange
        ? SeparateRoomChange(change.AfterSubject, change.DisplayClassName, year)
        : SeparateChangeField(change.AfterSubject, change.DisplayClassName, year);
    public ChangePresentation Present(ScheduleChange change)
    {
        var cls = change.DisplayClassName;
        int? year = SchoolDate.TryParse(change.ChangeDate, out var day) ? day.SchoolYear() : null;
        var before = SeparateChangeField(change.BeforeSubject, cls, year);
        var after = SeparateAfter(change, year);
        var conflict = change.Teacher.Length > 0 && after.Teacher.Length > 0 && change.Teacher != after.Teacher
            || change.Room.Length > 0 && after.Room.Length > 0 && change.Room != after.Room;
        after = conflict ? new(change.AfterSubject, change.Teacher, change.Room) : after with
        { Teacher = change.Teacher.Length > 0 ? change.Teacher : after.Teacher, Room = change.Room.Length > 0 ? change.Room : after.Room };
        LessonNames PresentNames(LessonNames names)
        {
            var standard = Apply(names, cls);
            return standard with { TeacherFullName = MetadataName(names.Teacher, Teachers, alias => ContextualTeacher(alias, names.Subject, cls, year)) ?? standard.TeacherFullName };
        }
        return new(PresentNames(before), PresentNames(after));
    }
    public string? ShortSubject(ScheduleChange change, IReadOnlyList<NormalLesson> lessons)
    {
        int? year = SchoolDate.TryParse(change.ChangeDate, out var day) ? day.SchoolYear() : null;
        var subject = SeparateAfter(change, year).Subject;
        var canonical = CanonicalSubject(subject, change.DisplayClassName);
        if (canonical is null) return null;
        return Unique(lessons.Where(l => l.ClassName == change.DisplayClassName && CanonicalSubject(l.Names.Subject, l.ClassName) == canonical)
            .Select(l => l.Names.Subject.Trim()));
    }
}
