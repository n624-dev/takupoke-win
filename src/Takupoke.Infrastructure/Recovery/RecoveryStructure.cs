using Takupoke.Infrastructure.Parsing;

namespace Takupoke.Infrastructure.Recovery;

/// <summary>Assigns the rows of a cell to roles from complete printed labels such as 「科目:」, even when a label is folded over several rows.</summary>
internal static class RecoveryStructure
{
    public sealed record Unit(string Id, IReadOnlyList<PdfGlyph> Glyphs, RecoveryBox Box) { public string Text => RecoveryText.Joined(Glyphs); }
    public sealed record Request(RecoveryBox Box, IReadOnlyList<Unit> Units, IReadOnlyList<double> Rows, IReadOnlyList<double> Columns);
    public sealed record Role(RecoveryRole Kind, IReadOnlyList<Unit> Labels, IReadOnlyList<Unit> Body, RecoveryBox Scope, RecoveryBox LabelBox);
    /// <summary>The label units of one role with the nearest measured margins around them.</summary>
    private sealed record Claim(IReadOnlyList<Unit> Labels, double Top, double Bottom, double Left);

    private static RecoveryBox Bounds(IReadOnlyCollection<PdfGlyph> glyphs)
    {
        var box = RecoveryBox.Of(glyphs);
        return box.Valid ? box : throw new RecoveryException(RecoveryCode.Ambiguous);
    }
    public static Request Create(RecoveryBox box, IReadOnlyList<PdfGlyph> glyphs)
    {
        if (!box.Valid || glyphs.Count is 0 or > 512) throw new RecoveryException(RecoveryCode.Limit);
        var units = new List<Unit>();
        foreach (var row in RecoveryGrid.Rows(glyphs))
        {
            if (row.Any(glyph => !box.Contains(Bounds([glyph])))) throw new RecoveryException(RecoveryCode.Ambiguous);
            foreach (var group in Groups(row)) units.Add(new("g" + units.Count, group, Bounds(group)));
        }
        if (units.Count > 64) throw new RecoveryException(RecoveryCode.Limit);
        return new(box, units, Gaps(units.Select(u => (u.Box.Y, u.Box.Bottom)), box.Y, box.Bottom), Gaps(units.Select(u => (u.Box.X, u.Box.Right)), box.X, box.Right));
    }
    /// <summary>Splits a printed row where the space is wider than the space between characters.</summary>
    public static IReadOnlyList<List<PdfGlyph>> Groups(IEnumerable<PdfGlyph> row)
    {
        var groups = new List<List<PdfGlyph>>();
        foreach (var glyph in row)
        {
            if (groups.Count == 0 || groups[^1][^1] is var last && glyph.X - last.X - last.Width > Math.Max(2, Math.Min(last.Height, glyph.Height) * 0.55)) groups.Add([]);
            groups[^1].Add(glyph);
        }
        return groups;
    }
    private static double[] Gaps(IEnumerable<(double First, double Last)> intervals, double first, double last)
    {
        var merged = new List<(double First, double Last)>();
        foreach (var range in intervals.OrderBy(r => r.First))
            if (merged.Count > 0 && range.First <= merged[^1].Last) merged[^1] = (merged[^1].First, Math.Max(merged[^1].Last, range.Last));
            else merged.Add(range);
        return [first, .. merged.Zip(merged.Skip(1)).Where(p => p.Second.First - p.First.Last >= 0.5).Select(p => (p.First.Last + p.Second.First) / 2), last];
    }

    /// <summary>
    /// Every unit of the label column must belong to exactly one of three separate label columns, and every other
    /// unit to exactly one label's rows. Returns the roles from top to bottom, or null when the claims do not prove that.
    /// </summary>
    private static IReadOnlyList<Role>? Verify(Request request, IReadOnlyList<Claim> claims)
    {
        var box = request.Box; var used = new HashSet<string>(); var roles = new List<(RecoveryRole Kind, Claim Claim, RecoveryBox Scope, RecoveryBox Label)>();
        foreach (var (kind, claim) in RecoveryText.Roles.Zip(claims))
        {
            if (claim.Top >= claim.Bottom || claim.Left <= box.X || claim.Left >= box.Right || claim.Labels.Any(unit => !used.Add(unit.Id))) return null;
            var label = Bounds([.. claim.Labels.SelectMany(u => u.Glyphs)]); var height = claim.Labels.Max(u => u.Box.Height);
            var scope = new RecoveryBox(claim.Left, claim.Top, box.X + box.Width - claim.Left, claim.Bottom - claim.Top);
            if (!box.Contains(scope) || claim.Labels.Any(u => u.Box.X - box.X > height || Math.Abs(u.Box.X - claim.Labels[0].Box.X) > height * 0.5)
                || label.Right > scope.X || label.Y < scope.Y || label.Bottom > scope.Bottom || roles.Any(r => r.Scope.OverlapsRows(scope))) return null;
            roles.Add((kind, claim, scope, label));
        }
        var body = request.Units.Where(unit => !used.Contains(unit.Id)).ToArray();
        if (body.Length == 0 || body.Any(unit => unit.Box.X - box.X <= unit.Box.Height)) return null;
        var assigned = roles.Select(_ => new List<Unit>()).ToArray();
        foreach (var unit in body)
        {
            var matching = Enumerable.Range(0, 3).Where(i => roles[i].Scope.Contains(unit.Box) && unit.Box.Y >= roles[i].Label.Y && unit.Box.Bottom <= roles[i].Label.Bottom).ToArray();
            if (matching.Length != 1) return null;
            assigned[matching[0]].Add(unit);
        }
        return assigned[(int)RecoveryRole.Subject].Count == 0 ? null
            : [.. roles.Select((r, i) => new Role(r.Kind, r.Claim.Labels, assigned[i], r.Scope, r.Label)).OrderBy(r => r.Scope.Y)];
    }

    /// <summary>The only assignment the printed labels allow; null when there is none, and an exception when there are two.</summary>
    public static IReadOnlyList<Role>? Resolve(Request request, RecoveryWork work)
    {
        if (request.Units.Count is 0 or > 64 || request.Rows.Count + request.Columns.Count > 132) throw new RecoveryException(RecoveryCode.Limit);
        var required = request.Units.Where(u => u.Box.X - request.Box.X <= u.Box.Height).Select(u => u.Id).ToHashSet();
        if (required.Count > 9) return null;
        if (request.Units.Sum(u => u.Glyphs.Count) > 512) throw new RecoveryException(RecoveryCode.Limit);
        var ordered = request.Units.OrderBy(u => u.Box.Y).ThenBy(u => u.Box.X).ToArray();
        var texts = new string[ordered.Length];
        for (var i = 0; i < ordered.Length; i++) { work.Charge(ordered[i].Glyphs.Sum(g => (long)RecoveryText.Bytes(g.Text) + 2) + 1); texts[i] = RecoveryText.Key(ordered[i].Text); }

        Claim? Measure(IReadOnlyList<int> indices)
        {
            work.Charge(indices.Count + request.Rows.Count + request.Columns.Count + 1);
            Unit[] units = [.. indices.Select(i => ordered[i])]; var label = Bounds([.. units.SelectMany(u => u.Glyphs)]);
            var top = request.Rows.Where(y => y <= label.Y).DefaultIfEmpty(double.NaN).Max();
            var bottom = request.Rows.Where(y => y >= label.Bottom).DefaultIfEmpty(double.NaN).Min();
            var left = request.Columns.Where(x => x >= label.Right && x > request.Box.X && x < request.Box.Right).DefaultIfEmpty(double.NaN).Min();
            return double.IsNaN(top + bottom + left) ? null : new(units, top, bottom, left);
        }
        var candidates = new List<List<Claim>>();
        foreach (var role in RecoveryText.Roles)
        {
            var targets = RecoveryText.LabelsOf(role).Select(label => RecoveryText.Key(label + ":")).ToArray(); var claims = new List<Claim>();
            void Search(int start, int[] chain, string prefix)
            {
                if (chain.Length == 3) return;
                for (var index = start; index < ordered.Length; index++)
                {
                    work.Charge(RecoveryText.Bytes(texts[index]) + RecoveryText.Bytes(prefix) + 1);
                    var text = prefix + texts[index]; int[] next = [.. chain, index];
                    if (!targets.Any(target => target.StartsWith(text, StringComparison.Ordinal))) continue;
                    if (targets.Contains(text) && Measure(next) is { } claim) claims.Add(claim);
                    Search(index + 1, next, text);
                }
            }
            Search(0, [], "");
            if (claims.Count == 0) return null;
            candidates.Add(claims);
        }
        IReadOnlyList<Role>? accepted = null; string? signature = null;
        foreach (var subject in candidates[0])
            foreach (var teacher in candidates[1])
            {
                work.Charge(subject.Labels.Count + teacher.Labels.Count + 7);
                if (subject.Labels.Intersect(teacher.Labels).Any()) continue;
                foreach (var room in candidates[2])
                {
                    work.Charge(request.Units.Count * 4 + request.Rows.Count + request.Columns.Count + room.Labels.Count + 4);
                    var labels = subject.Labels.Concat(teacher.Labels).Concat(room.Labels).Select(u => u.Id).ToArray();
                    if (labels.Distinct().Count() != labels.Length || !required.IsSubsetOf(labels) || Verify(request, [subject, teacher, room]) is not { } roles) continue;
                    var partition = string.Join("|", roles.OrderBy(r => r.Kind).Select(r => string.Join(",", r.Labels.Select(u => u.Id)) + "/" + string.Join(",", r.Body.Select(u => u.Id))));
                    if (signature is not null && signature != partition) throw new RecoveryException(RecoveryCode.Ambiguous, "P17");
                    accepted ??= roles; signature = partition;
                }
            }
        return accepted;
    }
}
