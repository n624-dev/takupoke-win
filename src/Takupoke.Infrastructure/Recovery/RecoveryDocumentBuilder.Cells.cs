using Takupoke.Infrastructure.Parsing;

namespace Takupoke.Infrastructure.Recovery;

public sealed partial class RecoveryDocumentBuilder
{
    /// <summary>A lesson cell while its rows are assigned.</summary>
    private sealed class Draft(string id)
    {
        public string Id { get; } = id;
        public List<string> SourceIds { get; } = [];
        public List<RecoveryRole> Blank { get; } = [];
        public List<RecoveryLessonBinding> Bindings { get; } = [];
        public List<RecoveryRoleScope> Scopes { get; } = [];
        public Dictionary<RecoveryRole, string> Separators { get; } = [];
        public RecoveryBindingMode Mode { get; set; }
        public RecoveryRowProof? Proof { get; set; }
    }
    private sealed record LabelledRow(RecoveryRole Role, IReadOnlyList<PdfGlyph> Label, IReadOnlyList<PdfGlyph> Body);

    private void ReadCells(Sheet sheet)
    {
        var grid = sheet.Grid.Geometry;
        var rows = sheet.Vertical.Select(v => v.Row!.Value).ToArray();
        var timetable = _kind == RecoveryKind.Timetable && !_ruled;
        var boxes = timetable
            ? new PdfTimetableGrid(grid, sheet.Periods).Cells(rows, sheet.HeaderBottom, sheet.Vertical[0].Position)
            : new IReadOnlyList<PdfBox>[rows.Length, sheet.Periods.Count];
        var owners = new Dictionary<PdfBox, HashSet<int>>();
        for (var r = 0; r < rows.Length; r++)
            for (var c = 0; c < sheet.Periods.Count; c++)
            {
                var row = sheet.ReturnRows?[r, c] ?? rows[r];
                if (r == 0 && sheet.ExamStarts is { } starts) row = row with { Top = starts[c] };
                boxes[r, c] ??= sheet.ReturnRows is null ? grid.Slices(row, sheet.Periods[c].Cx)
                    : PdfScheduleParser.ReturnSlices(grid, row, sheet.Periods[c].Cx);
                foreach (var part in boxes[r, c])
                {
                    _work.Charge();
                    if (!timetable && (part.Top < row.Top - 0.8 || part.Bottom > row.Bottom + 0.8)) throw Ambiguous("P08");
                    if (!owners.TryGetValue(part, out var members)) owners[part] = members = [];
                    members.Add(r);
                    if (owners.Count > 10_000) throw new RecoveryException(RecoveryCode.Limit);
                }
            }
        PdfBox[] references = [.. owners.Keys];
        var seen = new HashSet<PdfBox>();
        for (var r = 0; r < rows.Length; r++)
            for (var column = 0; column < sheet.Periods.Count; column++)
            {
                var parts = boxes[r, column];
                // Keep the established combined record for an ordinary divided
                // cell. A shared part or changing span needs its own evidence.
                var separate = timetable && parts.Any(part => owners[part].Count > 1
                    || part.Left != parts[0].Left || part.Right != parts[0].Right);
                foreach (var main in parts)
                {
                    _work.Token.ThrowIfCancellationRequested();
                    if (!seen.Add(main)) continue;
                    var group = column / _count;
                    var horizontal = sheet.Horizontal[group]; var centers = Columns(sheet, group);
                    int[] covered = [.. Enumerable.Range(1, _count).Where(p => main.Left + 0.5 < centers[p - 1] && centers[p - 1] < main.Right - 0.5)];
                    if (covered.Length == 0 || group > 0 && main.Left < sheet.Periods[group * _count - 1].Cx
                        || group + 1 < sheet.Horizontal.Count && main.Right > sheet.Periods[(group + 1) * _count].Cx) throw Ambiguous("P08");
                    int[] heads = [.. covered.Select(p => group * _count + p - 1)];
                    var exam = _kind == RecoveryKind.Exam;
                    var (cls, day) = exam ? (horizontal, sheet.Vertical[r]) : (sheet.Vertical[r], horizontal);
                    IReadOnlyList<PdfBox> read = separate ? [main] : parts;
                    var bounds = new PdfBox(main.Left, read[0].Top, main.Right, read[^1].Bottom);
                    var draft = new Draft($"cell-{sheet.Number}-{_cells.Count}");
                    foreach (var part in read)
                    {
                        if (part.Left != main.Left || part.Right != main.Right || heads.Any(c => !boxes[r, c].Contains(part))) throw Ambiguous("P08");
                        seen.Add(part);
                        ReadPart(sheet, draft, part, references, whole: covered.Length == 1 && read.Count == 1, single: read.Count == 1);
                    }
                    RecoveryClassPart[]? classes = null;
                    if (separate)
                    {
                        classes = [.. owners[main].Order().Select(index =>
                        {
                            var axis = sheet.Vertical[index]; var slot = boxes[index, column];
                            if (heads.Any(c => !boxes[index, c].Contains(main))) throw Ambiguous("P08");
                            return new RecoveryClassPart(axis.Value, axis.Ids, axis.Region, slot[0].Top, slot[^1].Bottom);
                        })];
                    }
                    string[] names = classes is null ? [cls.Value] : [.. classes.Select(c => c.ClassName)];
                    _cells.Add(new(draft.Id, sheet.Number, RecoveryBox.Of(bounds), [.. names.SelectMany(name => covered.Select(p => new RecoverySlot(name, day.Value, p)))])
                    {
                        ClassParts = classes, SourceIds = draft.SourceIds, BlankFields = draft.Blank, ConfirmedEmpty = draft.SourceIds.Count == 0,
                        ParallelCount = Math.Max(1, draft.Mode == RecoveryBindingMode.Fixed ? draft.Bindings.Count : draft.Scopes.Count / 3),
                        ClassHeaderIds = cls.Ids, DayHeaderIds = day.Ids, ClassRegion = cls.Region, DayRegion = day.Region,
                        PeriodHeaderIds = [.. heads.Select(i => sheet.PeriodIds[i])],
                        PeriodRegions = covered.Zip(heads).ToDictionary(p => p.First, p => Above(sheet, RecoveryBox.Of([sheet.Periods[p.Second]]))),
                        LessonBindings = draft.Bindings, BindingMode = draft.Mode, RoleScopes = draft.Scopes, ParallelSeparators = draft.Separators, OrderedRows = draft.Proof
                    });
                }
            }
    }

    private string Own(Sheet sheet, Draft draft, IReadOnlyList<PdfGlyph> glyphs)
    { var id = Add(sheet, glyphs, draft.Id); draft.SourceIds.Add(id); return id; }

    private void ReadPart(Sheet sheet, Draft draft, PdfBox part, IReadOnlyList<PdfBox> references, bool whole, bool single)
    {
        var glyphs = sheet.Grid.Glyphs(part);
        if (glyphs.Count == 0) return;
        var rows = RecoveryGrid.Rows(glyphs); var lines = sheet.Grid.Lines(glyphs);
        string[] texts = [.. rows.Select(RecoveryText.Joined)];
        LabelledRow[] labelled = [.. rows.Select(Labelled).OfType<LabelledRow>()];
        var allLabelled = labelled.Length == 3 && labelled.Select(l => l.Role).Distinct().Count() == 3;
        if (_ruled && !(rows.Count == 3 && allLabelled && labelled.Any(l => l.Role == RecoveryRole.Subject && l.Body.Count > 0)) && !(whole && Ordered(rows, texts, lines))) throw Ambiguous("P17");
        if (allLabelled)
        {
            RequireOneLesson(labelled.Select(l => RecoveryText.Joined(l.Body)));
            if (draft.Bindings.Count > 0) throw Ambiguous();
            AddLabelledRows(sheet, draft, part, [.. labelled.OrderBy(l => l.Label[0].Y)]);
            return;
        }
        IReadOnlyList<string>? fields = null;
        try { fields = sheet.Grid.LessonFields(part, lines, references); }
        catch (RecoveryException error) when (error.Code != RecoveryCode.Limit) { }
        if (fields is null || texts.Any(RecoveryText.HasLabelPrefix))
        {
            if (draft.Bindings.Count > 0) throw Ambiguous("P17");
            var request = RecoveryStructure.Create(RecoveryBox.Of(part), glyphs);
            if (RecoveryStructure.Resolve(request, _work) is { } roles) { AddResolvedRoles(sheet, draft, roles); return; }
            _requests++; _unresolved.Add(draft.Id);
            foreach (var unit in request.Units) Own(sheet, draft, unit.Glyphs);
            return;
        }
        if (draft.Mode != RecoveryBindingMode.Fixed) throw Ambiguous("P17");
        int[] counts = [.. fields.Select(f => RecoveryText.Parts(f).Length)]; var parallel = counts.All(c => c == 2);
        if (counts.Count(c => c > 1) >= 2 && !parallel) throw Ambiguous("P18");
        if (parallel) { AddParallel(sheet, draft, rows, single); return; }
        if (rows.Count != lines.Count) throw Ambiguous("P21");
        var ids = new[] { "", "", "" }; var offset = 0;
        for (var i = 0; i < 3; i++)
        {
            if (fields[i].Length == 0) continue;
            if (offset >= rows.Count || texts[offset] != fields[i]) throw Ambiguous();
            ids[i] = Own(sheet, draft, rows[offset++]);
        }
        static string[] Ids(string id) => id.Length == 0 ? [] : [id];
        draft.Bindings.Add(new(Ids(ids[0]), Ids(ids[1]), Ids(ids[2])));
        if (_ruled)
        {
            if (ids.Any(id => id.Length == 0) || draft.Bindings.Count != 1) throw Ambiguous("P17");
            draft.Proof = new(1, ids, [.. rows.Select(row => (IReadOnlyList<RecoveryRowPiece>)[.. row.Select(RecoveryRowPiece.Of)])]);
        }
        if (ids[1].Length == 0) draft.Blank.Add(RecoveryRole.Teacher);
        if (ids[2].Length == 0) draft.Blank.Add(RecoveryRole.Room);
    }
    private static LabelledRow? Labelled(IReadOnlyList<PdfGlyph> row)
    {
        if (row.Any(g => !RecoveryText.Single(g.Text))) return null;
        var text = RecoveryText.Joined(row);
        foreach (var role in RecoveryText.Roles)
            foreach (var label in RecoveryText.LabelsOf(role))
                if (text.StartsWith(label + ":", StringComparison.Ordinal) || text.StartsWith(label + "：", StringComparison.Ordinal))
                    return new(role, [.. row.Take(label.Length + 1)], [.. row.Skip(label.Length + 1)]);
        return null;
    }
    /// <summary>The established subject, teacher and room rows, for an undivided cell of one period only.</summary>
    private static bool Ordered(IReadOnlyList<IReadOnlyList<PdfGlyph>> rows, string[] texts, IReadOnlyList<string> lines)
    {
        RecoveryBox[] boxes = [.. rows.Select(RecoveryBox.Of)];
        return rows.Count == 3 && lines.SequenceEqual(texts) && rows.All(row => Labelled(row) is null && RecoveryRowProof.SingleRow([.. row.Select(RecoveryRowPiece.Of)]))
            && texts.All(t => !string.IsNullOrWhiteSpace(t) && !RecoveryText.HasLabelPrefix(t) && t.IndexOfAny(['・', '･', '/', '／']) < 0)
            && boxes.Zip(boxes.Skip(1)).All(p => p.First.Bottom < p.Second.Y);
    }
    /// <summary>One label per role cannot say which of two printed subjects belongs to which teacher.</summary>
    private static void RequireOneLesson(IEnumerable<string> values)
    { if (values.Count(v => RecoveryText.Parts(v).Length > 1) >= 2) throw Ambiguous("P18"); }

    private void AddLabelledRows(Sheet sheet, Draft draft, PdfBox part, IReadOnlyList<LabelledRow> rows)
    {
        draft.Mode = RecoveryBindingMode.RoleProposal; var lesson = draft.Scopes.Count / 3;
        RecoveryBox[] labels = [.. rows.Select(r => RecoveryBox.Of(r.Label))], whole = [.. rows.Select(r => RecoveryBox.Of([.. r.Label, .. r.Body]))];
        for (var i = 0; i < 3; i++)
        {
            var (row, label) = (rows[i], labels[i]); var labelId = Own(sheet, draft, row.Label);
            var top = i == 0 ? part.Top : _ruled ? (whole[i - 1].Bottom + whole[i].Y) / 2 : (labels[i - 1].Y + label.Y) / 2;
            var bottom = i == 2 ? part.Bottom : _ruled ? (whole[i].Bottom + whole[i + 1].Y) / 2 : (label.Y + labels[i + 1].Y) / 2;
            if (_ruled && (whole[i].Y < top || whole[i].Bottom > bottom || row.Body.Count == 0 && row.Role == RecoveryRole.Subject)) throw Ambiguous("P17");
            if (row.Body.Count > 0) Own(sheet, draft, row.Body); else draft.Blank.Add(row.Role);
            draft.Scopes.Add(new(lesson, row.Role, sheet.Number, new(label.Right, top, part.Right - label.X - label.Width, bottom - top), [labelId], Left(sheet, label), row.Body.Count == 0));
        }
    }
    private void AddResolvedRoles(Sheet sheet, Draft draft, IReadOnlyList<RecoveryStructure.Role> roles)
    {
        RequireOneLesson(roles.Select(r => string.Concat(r.Body.Select(u => u.Text))));
        draft.Mode = RecoveryBindingMode.RoleProposal; var lesson = draft.Scopes.Count / 3;
        foreach (var role in roles)
        {
            string[] labels = [.. role.Labels.Select(u => Own(sheet, draft, u.Glyphs))];
            foreach (var unit in role.Body) Own(sheet, draft, unit.Glyphs);
            if (role.Body.Count == 0) draft.Blank.Add(role.Kind);
            draft.Scopes.Add(new(lesson, role.Kind, sheet.Number, role.Scope, labels, Left(sheet, role.LabelBox), role.Body.Count == 0));
        }
    }
    /// <summary>「科目A・科目B」 with matching teachers and rooms: exactly two lessons, divided at the printed marks.</summary>
    private void AddParallel(Sheet sheet, Draft draft, IReadOnlyList<IReadOnlyList<PdfGlyph>> rows, bool single)
    {
        static bool Mark(PdfGlyph glyph) => glyph.Text is "・" or "･";
        if (rows.Count != 3 || !single || rows.Any(row => row.Count(Mark) != 1)) throw Ambiguous("P18");
        var ids = new string[2, 3][];
        foreach (var (row, role) in rows.Zip(RecoveryText.Roles))
        {
            var at = row.TakeWhile(g => !Mark(g)).Count();
            draft.Separators[role] = Own(sheet, draft, [row[at]]);
            for (var variant = 0; variant < 2; variant++)
            {
                PdfGlyph[] part = [.. variant == 0 ? row.Take(at) : row.Skip(at + 1)];
                if (part.Length == 0 && role == RecoveryRole.Subject) throw Ambiguous("P19");
                if (part.Length == 0) draft.Blank.Add(role);
                ids[variant, (int)role] = part.Length == 0 ? [] : [Own(sheet, draft, part)];
            }
        }
        for (var variant = 0; variant < 2; variant++) draft.Bindings.Add(new(ids[variant, 0], ids[variant, 1], ids[variant, 2]));
    }
}
