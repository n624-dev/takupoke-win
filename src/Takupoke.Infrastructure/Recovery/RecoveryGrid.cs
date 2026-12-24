using Takupoke.Infrastructure.Parsing;

namespace Takupoke.Infrastructure.Recovery;

/// <summary>The ruled table of one page. Unlike the strict grid it can also place a row whose neighbours are missing.</summary>
internal sealed class RecoveryGrid(PdfPageLayout page, CancellationToken token)
{
    private int _visits;
    private int[]? _byHeight;
    private readonly Dictionary<PdfBox, double[]> _valid = [];
    private readonly HashSet<PdfBox> _invalid = [];
    private void Visit(int amount = 1)
    {
        var old = _visits; _visits += amount;
        if (_visits > 64_000_000) throw new RecoveryException(RecoveryCode.Limit, "P08");
        if (old / 128 != _visits / 128) token.ThrowIfCancellationRequested();
    }
    public PdfBox Box(double x, double y)
    {
        token.ThrowIfCancellationRequested(); Visit(page.Lines.Count * 2);
        double left = double.NegativeInfinity, top = double.NegativeInfinity, right = double.PositiveInfinity, bottom = double.PositiveInfinity;
        foreach (var line in page.Lines)
        {
            if (line.Vertical && line.Y1 - 0.8 <= y && y <= line.Y2 + 0.8)
            { if (line.X1 < x - 0.5) left = Math.Max(left, line.X1); if (line.X1 > x + 0.5) right = Math.Min(right, line.X1); }
            if (line.Horizontal && line.X1 - 0.8 <= x && x <= line.X2 + 0.8)
            { if (line.Y1 < y - 0.5) top = Math.Max(top, line.Y1); if (line.Y1 > y + 0.5) bottom = Math.Min(bottom, line.Y1); }
        }
        return double.IsFinite(left) && double.IsFinite(top) && double.IsFinite(right) && double.IsFinite(bottom)
            ? new(left, top, right, bottom) : throw new RecoveryException(RecoveryCode.Unsupported, "P08");
    }
    /// <summary>The glyphs whose centre lies inside the cell, in the order of the file.</summary>
    public IReadOnlyList<PdfGlyph> Glyphs(PdfBox box)
    {
        token.ThrowIfCancellationRequested();
        if (_byHeight is null) { Visit(page.Glyphs.Count); _byHeight = [.. Enumerable.Range(0, page.Glyphs.Count).OrderBy(i => page.Glyphs[i].Cy)]; }
        int low = 0, high = _byHeight.Length;
        while (low < high)
        {
            var middle = low + (high - low) / 2;
            if (page.Glyphs[_byHeight[middle]].Cy <= box.Top + 0.3) low = middle + 1; else high = middle;
        }
        var selected = new List<int>();
        for (var offset = low; offset < _byHeight.Length && page.Glyphs[_byHeight[offset]].Cy < box.Bottom - 0.3; offset++)
        {
            Visit(); var glyph = page.Glyphs[_byHeight[offset]];
            if (box.Left + 0.3 < glyph.Cx && glyph.Cx < box.Right - 0.3) selected.Add(_byHeight[offset]);
        }
        selected.Sort();
        return [.. selected.Select(i => page.Glyphs[i])];
    }
    public static IReadOnlyList<IReadOnlyList<PdfGlyph>> Rows(IReadOnlyList<PdfGlyph> glyphs)
    {
        try { return PdfGrid.ContentRows(glyphs); }
        catch (PdfParseException error) { throw RecoveryException.From(error); }
    }
    public IReadOnlyList<string> Lines(IReadOnlyList<PdfGlyph> glyphs)
    {
        token.ThrowIfCancellationRequested();
        try { return PdfGrid.TimetableText(glyphs); }
        catch (PdfParseException error) { throw RecoveryException.From(error); }
    }
    /// <summary>Every lesson cell inside the identified class rows and period columns; notes elsewhere cannot set the field positions.</summary>
    public IReadOnlyList<PdfBox> LessonBoxes(IEnumerable<PdfBox> rows, IReadOnlyList<double> columns)
    {
        var boxes = new HashSet<PdfBox>();
        foreach (var row in rows)
            foreach (var x in columns)
            {
                Visit(page.Lines.Count + 1);
                var edges = page.Lines.Where(l => l.Horizontal && l.X1 - 0.5 <= x && x <= l.X2 + 0.5 && row.Top + 1 < l.Y1 && l.Y1 < row.Bottom - 1)
                    .Select(l => l.Y1).Distinct().Order().Prepend(row.Top).Append(row.Bottom).ToArray();
                for (var i = 0; i + 1 < edges.Length; i++)
                {
                    if (edges[i + 1] - edges[i] < 2) continue;
                    var cell = Box(x, (edges[i] + edges[i + 1]) / 2);
                    if (cell.Top < row.Top - 0.8 || cell.Bottom > row.Bottom + 0.8) throw new RecoveryException(RecoveryCode.Ambiguous, "P08");
                    boxes.Add(cell);
                    if (boxes.Count > 10_000) throw new RecoveryException(RecoveryCode.Limit);
                }
            }
        return [.. boxes];
    }
    /// <summary>
    /// Subject, teacher and room of a cell. A missing row must not move the next one into its place: with fewer than
    /// three rows, only complete cells of the same height decide which role each printed position has.
    /// </summary>
    public IReadOnlyList<string> LessonFields(PdfBox box, IReadOnlyList<string> lines, IReadOnlyList<PdfBox> references)
    {
        token.ThrowIfCancellationRequested();
        if (lines.Count == 3) return lines;
        if (lines.Count is 0 or > 3) throw new RecoveryException(RecoveryCode.Ambiguous, "P17");
        var height = box.Bottom - box.Top; var found = new List<double[]>();
        foreach (var other in references)
        {
            Visit();
            if (Math.Abs(other.Bottom - other.Top - height) < 0.5 && Baselines(other) is { } centers) found.Add(centers);
        }
        var rows = PdfGrid.Rows(Glyphs(box));
        if (rows.Count != lines.Count) throw new RecoveryException(RecoveryCode.Ambiguous, "P17");
        string[]? agreed = null;
        foreach (var reference in found)
        {
            Visit();
            double first = reference[1] - reference[0], second = reference[2] - reference[1];
            if (first <= 2 || second <= 2) continue;
            var tolerance = Math.Min(0.75, Math.Min(first / 3, second / 3));
            var fields = new[] { "", "", "" }; var assigned = new HashSet<int>(); var valid = true;
            for (var i = 0; i < rows.Count && valid; i++)
            {
                var center = Center(rows[i], box);
                var matches = Enumerable.Range(0, 3).Where(role => Math.Abs(reference[role] - center) <= tolerance).ToArray();
                valid = matches.Length == 1 && assigned.Add(matches[0]);
                if (valid) fields[matches[0]] = lines[i];
            }
            if (!valid) continue;
            // Two references that disagree are conflicting evidence, not a choice.
            if (agreed is not null && !agreed.SequenceEqual(fields)) throw new RecoveryException(RecoveryCode.Ambiguous, "P17");
            agreed = fields;
        }
        return agreed is not null && agreed[0].Length > 0 ? agreed : throw new RecoveryException(RecoveryCode.Ambiguous, "P17");
    }
    private static double Center(IReadOnlyList<PdfGlyph> row, PdfBox box) => row.Sum(g => g.Cy) / row.Count - box.Top;
    private double[]? Baselines(PdfBox box)
    {
        if (_valid.TryGetValue(box, out var known)) return known;
        if (_invalid.Contains(box)) return null;
        var glyphs = Glyphs(box); IReadOnlyList<string> text = [];
        try { text = Lines(glyphs); }
        catch (RecoveryException error) when (error.Code != RecoveryCode.Limit) { }
        var rows = PdfGrid.Rows(glyphs);
        if (text.Count != 3 || rows.Count != 3 || text.Any(RecoveryText.HasLabelPrefix)) { _invalid.Add(box); return null; }
        return _valid[box] = [.. rows.Select(row => Center(row, box))];
    }
}
