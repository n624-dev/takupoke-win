using System.Text.RegularExpressions;

namespace Takupoke.Core;

/// <summary>Builds display rules from the accepted files. The aliases in the analyses stay unchanged.</summary>
public static class SchoolNames
{
    private const int MaximumRules = 10_000;
    internal static string Compact(string text) => Regex.Replace(MappingRules.Comparable(text), @"\s", "");
    private static string Key(string value) => Regex.Replace(Compact(value).Replace("・", ""), "[A-Za-z]+",
        m => m.Value switch { "I" => "1", "II" => "2", "III" => "3", "IV" => "4", "V" => "5", _ => m.Value });
    private static string Person(string value) => string.Concat(Compact(value).Where(c => c is not ('.' or '・')).Select(c => c switch
    {
        '﨑' or '嵜' => '崎', '髙' => '高', '德' => '徳', '濵' or '濱' => '浜', '邊' or '邉' => '辺',
        '齋' => '斎', '齊' => '斉', '澤' => '沢', _ => c
    }));
    internal static string[] Parts(string value)
    {
        var parts = new List<string>();
        int start = 0, depth = 0;
        for (var i = 0; i < value.Length; i++)
        {
            if (value[i] is '(' or '（') depth++;
            if (value[i] is ')' or '）') depth = Math.Max(0, depth - 1);
            if (depth == 0 && "・･/／,，、".Contains(value[i])) { parts.Add(value[start..i]); start = i + 1; }
        }
        parts.Add(value[start..]);
        return parts.Select(p => p.Trim()).Where(p => p.Length > 0).ToArray();
    }
    private static readonly string[] Departments = ["CN", "ES", "IT"];
    /// <summary>The departments a class can belong to. The first year gets every department of its entry year, in the order CN, ES, IT.</summary>
    internal static string[] DepartmentIds(string cls, int grade, int year)
    {
        var entry = year - grade + 1;
        if (cls.StartsWith("AI_", StringComparison.Ordinal)) return [entry >= 2024 ? "38" : "27"];
        string[] group = entry >= 2026 ? ["49", "50", "51"] : entry >= 2019 ? ["35", "36", "37"] : ["17", "18", "19"];
        var index = Array.IndexOf(Departments, cls[2..]);
        return grade == 1 ? group : index < 0 ? [] : [group[index]];
    }
    private static string? Only(IEnumerable<string> values, Func<string, string> key)
    {
        var groups = values.GroupBy(key).Take(2).ToArray();
        return groups.Length == 1 ? groups[0].Min(StringComparer.Ordinal) : null;
    }
    private static bool Subsequence(string alias, string full)
    {
        var i = 0;
        foreach (var c in full) if (c == alias[i] && ++i == alias.Length) return true;
        return false;
    }
    private sealed record Subject(string Name)
    {
        public string Text { get; } = Key(Name);
    }
    private static string? MatchSubject(string source, string cls, Subject[] subjects, bool strict = false)
    {
        var alias = Key(source);
        if (alias.StartsWith('留')) alias = alias[1..];
        if (alias.Length == 0) return null;
        var exact = subjects.Where(s => s.Text == alias).ToArray();
        if (exact.Length == 0 && ArtElective.Applies(cls) && alias.Length > 2 && Departments.Contains(alias[^2..]))
        {
            alias = alias[..^2];
            exact = subjects.Where(s => s.Text == alias).ToArray();
        }
        if (exact.Length > 0) return Only(exact.Select(s => s.Name), Key);
        if (alias.Length < 2) return null;
        var found = subjects.Where(s => s.Text.Any(char.IsNumber) == char.IsNumber(alias[^1])
            && (!strict || s.Text.StartsWith(alias[0])) && Subsequence(alias, s.Text)).ToArray();
        if (!strict && found.Length == 0 && alias == "工学セミナー")
            found = subjects.Where(s => s.Text.EndsWith("セミナー", StringComparison.Ordinal)).ToArray();
        return Only(found.Select(s => s.Name), Key);
    }
    private sealed record Teacher(string Name)
    {
        public string Surname { get; } = MappingRules.Comparable(Name).Split('(')[0].Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "";
        public string[] Nicknames { get; } = MappingRules.Comparable(Name).Split('(').Skip(1).Select(s => Person(s.Split(')')[0])).ToArray();
    }
    private static string? MatchTeacher(string source, IEnumerable<Teacher> teachers)
    {
        var key = Person(source);
        if (key.Length == 0) return null;
        var found = teachers.Where(t => Person(t.Surname) == key).ToArray();
        if (found.Length == 0) found = teachers.Where(t => t.Nicknames.Contains(key)).ToArray();
        if (found.Length == 0) found = teachers.Where(t => Person(t.Name).StartsWith(key, StringComparison.Ordinal)).ToArray();
        return Only(found.Select(t => t.Name), Person);
    }

    private sealed class Rooms
    {
        private readonly Dictionary<string, HashSet<string>> _names = [];
        private readonly IReadOnlyList<RoomLegend.Elective> _options;
        public Rooms(params RoomLegend?[] sources)
        {
            _options = sources.FirstOrDefault(l => l?.Electives.Count > 0)?.Electives ?? [];
            foreach (var legend in sources.OfType<RoomLegend>())
            {
                var earlier = _names.Keys.ToHashSet();
                foreach (var room in legend.Rooms)
                {
                    var keys = new[] { room.Alias, room.Name }.OfType<string>().Select(Compact).Where(k => k.Length > 0).ToArray();
                    if (keys.Any(earlier.Contains)) continue;
                    foreach (var key in keys)
                    {
                        if (!_names.TryGetValue(key, out var names)) _names[key] = names = [];
                        names.Add(room.FullName);
                    }
                }
            }
        }
        public Dictionary<string, string> Entries() => _names.Where(p => p.Value.Count == 1).ToDictionary(p => p.Key, p => p.Value.Single());
        private string? Single(string text)
        {
            var key = Compact(text);
            if (_names.TryGetValue(key, out var names)) return names.Count == 1 ? names.Single() : null;
            if (key.Length < 2 || char.IsNumber(key[^1])) return null;
            return Only(_names.Where(p => p.Key.StartsWith(key, StringComparison.Ordinal)).SelectMany(p => p.Value), s => s);
        }
        public string? Full(string text)
        {
            if (Single(text) is { } full) return full;
            var parts = Parts(text);
            if (parts.Length == 0 || parts.Length == 1 && parts[0] == text.Trim()) return null;
            var names = parts.Select(Single).ToArray();
            if (parts.Length > 1 && parts.Length == _options.Count)
                for (var i = 0; i < parts.Length; i++)
                    if (!_names.ContainsKey(Compact(parts[i])) && (_options[i].Option.StartsWith(parts[i], StringComparison.Ordinal)
                        || _options[i].Room.StartsWith(parts[i], StringComparison.Ordinal))) names[i] = _options[i].Room;
            return names.All(n => n is null) ? null : string.Join("・", names.Select((n, i) => n ?? DisplayText.FullWidthKana(parts[i])));
        }
    }

    public static MappingRules Build(ScheduleData data, SyllabusData? syllabus, int fallbackYear, CancellationToken token = default)
    {
        var year = data.Timetable?.SchoolYear ?? data.Specials?.Select(s => (int?)s.SchoolYear).Max() ?? fallbackYear;
        var specials = (data.Specials ?? []).Where(s => s.SchoolYear == year).ToArray();
        var weekly = data.Timetable?.Legend;
        var exam = specials.FirstOrDefault(s => s.Kind == MaterialKind.Exam)?.Legend;
        var returned = specials.FirstOrDefault(s => s.Kind == MaterialKind.ExamReturn)?.Legend;
        var rooms = new Rooms(weekly, returned, exam);
        var returnRooms = new Rooms(returned, weekly, exam);
        var regular = rooms.Entries();
        var overrides = new Dictionary<string, string>();
        var changes = (data.Changes ?? []).Where(c => !SchoolDate.TryParse(c.ChangeDate, out var date) || date.SchoolYear() == year).ToArray();
        var lessons = (data.Timetable?.Lessons ?? []).Select(l => (Class: l.ClassName, l.Names))
            .Concat(specials.SelectMany(s => s.Lessons.Select(l => (Class: l.ClassName, l.Names)))).Distinct().ToArray();
        var departments = (syllabus?.Departments ?? []).Where(d => d.OpeningYear == year).ToArray();
        var subjects = new Dictionary<string, Subject[]>();
        var teachers = new Dictionary<(string Class, string Subject), Teacher[]>();
        var known = new HashSet<string>();
        foreach (var name in departments.SelectMany(d => d.Subjects).SelectMany(s => s.Teachers).Distinct())
        {
            known.Add(name); known.Add(new Teacher(name).Surname);
        }
        foreach (var cls in lessons.Select(l => l.Class).Concat(changes.Select(c => c.DisplayClassName)).Distinct())
        {
            token.ThrowIfCancellationRequested();
            if (SyllabusLookup.Grade(cls) is not { } grade) continue;
            var ids = DepartmentIds(cls, grade, year);
            var list = departments.Where(d => ids.Contains(d.DepartmentId)).SelectMany(d => d.Subjects).Where(s => s.Grades.Contains(grade)).ToArray();
            subjects[cls] = list.Select(s => new Subject(s.Name)).Distinct().ToArray();
            foreach (var group in list.GroupBy(s => MappingRules.Comparable(s.Name)))
                teachers[(cls, group.Key)] = group.SelectMany(s => s.Teachers).Distinct().Select(n => new Teacher(n)).ToArray();
        }
        Teacher[] Pool(string cls, string subject) => teachers.GetValueOrDefault((cls, MappingRules.Comparable(subject))) ?? [];
        var aliases = new Dictionary<(string Class, string Alias), string>();
        var contexts = new Dictionary<(string Class, string Subject, string Alias), TeacherContextRule>();
        void AddTeacher(string cls, string subject, string alias, string? resolved = null)
        {
            var name = resolved ?? MatchTeacher(alias, Pool(cls, subject));
            if (name is not null) contexts[(cls, subject, alias)] = new(alias, name, MappingRules.Comparable(subject), cls, year);
        }
        foreach (var (key, pool) in teachers)
            foreach (var teacher in pool) AddTeacher(key.Class, key.Subject, teacher.Surname);
        void Observe(string cls, LessonNames names)
        {
            var parts = Parts(names.Teacher);
            known.Add(names.Teacher);
            if (!aliases.TryGetValue((cls, names.Subject), out var subject)) return;
            AddTeacher(cls, subject, names.Teacher);
            foreach (var part in parts) AddTeacher(cls, subject, part);
            if (ArtElective.Options(names.Subject) is { Length: 0 })
            {
                var options = weekly is { Electives.Count: > 0 } ? weekly.Electives.Select(e => e.Option).ToArray() : ArtElective.Choices;
                if (parts.Length == options.Count)
                    for (var i = 0; i < parts.Length; i++) AddTeacher(cls, ArtElective.Title([options[i]]), parts[i]);
            }
            else if (parts.Length > 1)
            {
                var matches = parts.Select(p => MatchTeacher(p, Pool(cls, subject))).ToArray();
                if (matches.Any(n => n is not null))
                    AddTeacher(cls, subject, names.Teacher, string.Join("・", matches.Select((n, i) => n ?? parts[i])));
            }
        }
        foreach (var (cls, names) in lessons)
        {
            token.ThrowIfCancellationRequested();
            if (!aliases.ContainsKey((cls, names.Subject)))
                aliases[(cls, names.Subject)] = MatchSubject(names.Subject, cls, subjects.GetValueOrDefault(cls) ?? []) ?? names.Subject;
            known.UnionWith(Parts(names.Teacher));
            Observe(cls, names);
        }
        foreach (var change in changes) { known.Add(change.Teacher); known.UnionWith(Parts(change.Teacher)); }
        foreach (var room in (data.Timetable?.Lessons ?? []).Select(l => l.Names.Room)
            .Concat(specials.Where(s => s.Kind == MaterialKind.Exam).SelectMany(s => s.Lessons).Select(l => l.Names.Room))
            .Concat(changes.Select(c => c.Room)).Where(r => r.Length > 0).Distinct())
            regular[room] = rooms.Full(room) ?? room;
        foreach (var room in specials.Where(s => s.Kind == MaterialKind.ExamReturn).SelectMany(s => s.Lessons).Select(l => l.Names.Room).Distinct())
        {
            if (room.Length == 0) continue;
            var full = returnRooms.Full(room) ?? room;
            if (!regular.TryAdd(room, full) && regular[room] != full) overrides[room] = full;
        }

        MappingRules Make()
        {
            var rules = new List<MappingRule>();
            var abroad = new HashSet<(string, string)>(); var ordinary = new HashSet<(string, string)>();
            foreach (var (key, full) in aliases)
            {
                var international = DisplayText.IsInternational(key.Alias);
                (international ? abroad : ordinary).Add((key.Class, full));
                rules.Add(new(key.Alias, full, [key.Class], international ? true : null));
            }
            foreach (var (cls, list) in subjects)
                foreach (var subject in list)
                    if (!aliases.ContainsKey((cls, subject.Name)) && (!abroad.Contains((cls, subject.Name)) || ordinary.Contains((cls, subject.Name))))
                        rules.Add(new(subject.Name, subject.Name, [cls]));
            if (rules.Count + known.Count(s => s.Length > 0) + regular.Count + overrides.Count + contexts.Count > MaximumRules)
                throw new InvalidDataException("Too many name rules.");
            static MappingRule[] ListRules(Dictionary<string, string> names) =>
                names.OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => new MappingRule(p.Key, p.Value)).ToArray();
            return new(rules.OrderBy(r => r.Classes![0], StringComparer.Ordinal).ThenBy(r => r.Alias, StringComparer.Ordinal).ToArray(),
                known.Where(s => s.Length > 0).Order(StringComparer.Ordinal).Select(s => new MappingRule(s, s)).ToArray(),
                ListRules(regular), contexts.Values.OrderBy(c => c.ClassName, StringComparer.Ordinal).ThenBy(c => c.Subject, StringComparer.Ordinal)
                    .ThenBy(c => c.Alias, StringComparer.Ordinal).ToArray(), ListRules(overrides), year, weekly?.Electives);
        }
        var initial = Make();
        if (changes.Length == 0) return initial;
        // Split both columns using only the original evidence before adding new aliases.
        var fields = new HashSet<(string Class, LessonNames Names)>();
        foreach (var change in changes)
        {
            token.ThrowIfCancellationRequested();
            var cls = change.DisplayClassName;
            var list = subjects.GetValueOrDefault(cls) ?? [];
            foreach (var (text, roomChange) in new[] { (change.BeforeSubject, false), (change.AfterSubject, change.IsRoomChange) })
            {
                var names = roomChange ? initial.SeparateRoomChange(text, cls, year) : initial.SeparateChangeField(text, cls, year);
                if (!roomChange && names.Teacher.Length == 0 && MappingRules.Suffix(names.Subject) is { } tail
                    && MatchSubject(tail.Subject, cls, list, true) is { } full && MatchSubject(names.Subject, cls, list, true) is null
                    && MatchTeacher(tail.Token, Pool(cls, full)) is not null)
                    names = new(tail.Subject, tail.Token, names.Room);
                if (names.Subject.Length > 0) fields.Add((cls, names));
            }
        }
        var observed = aliases.ToLookup(p => (p.Key.Class, Key(p.Key.Alias)), p => p.Value);
        foreach (var (cls, names) in fields)
        {
            token.ThrowIfCancellationRequested();
            if (!aliases.ContainsKey((cls, names.Subject)))
            {
                var full = Only(observed[(cls, Key(names.Subject))], s => s)
                    ?? MatchSubject(names.Subject, cls, subjects.GetValueOrDefault(cls) ?? [], true);
                if (full is not null) aliases[(cls, names.Subject)] = full;
            }
            if (names.Room.Length > 0 && !regular.ContainsKey(names.Room) && rooms.Full(names.Room) is { } room) regular[names.Room] = room;
            Observe(cls, names);
        }
        return Make();
    }
}
