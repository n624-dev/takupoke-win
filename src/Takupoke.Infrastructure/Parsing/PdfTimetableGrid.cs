namespace Takupoke.Infrastructure.Parsing;

/// <summary>Physical cells for each class and period. The reader and recovery use the same assignment.</summary>
internal sealed class PdfTimetableGrid(PdfGrid grid, IReadOnlyList<PdfGlyph> periods)
{
    // Neighbouring rows can end on the two sides of one thick or double rule.
    private const double RuleWidth = 2.1;
    private static PdfParseException Ambiguous() => new("P08", 1);

    internal static PdfBox ClassColumn(PdfGrid grid, PdfBox first)
    {
        // The first class may be much shorter than the old fixed probe
        // distance, or start below a separate heading. Follow its sides.
        var side = grid.Vertical.Where(l => l.X1 < first.Left - 2.5 && l.Y2 > first.Bottom)
            .OrderBy(l => Math.Max(l.Y1, first.Bottom)).ThenByDescending(l => l.X1).FirstOrDefault() ?? throw Ambiguous();
        var (left, right) = grid.Column(first.Left - 2, Math.Max(side.Y1, first.Bottom) + 1);
        var bottom = grid.Vertical.Where(l => Math.Abs(l.X1 - right) < 0.3).Max(l => l.Y2);
        return new(left, first.Bottom, right, bottom);
    }

    public IReadOnlyList<PdfBox>[,] Cells(IReadOnlyList<PdfBox> rows, double headerBottom, double labelY)
    {
        if (rows.Count == 0 || rows.Zip(rows.Skip(1)).Any(p => Math.Abs(p.First.Bottom - p.Second.Top) > RuleWidth))
            throw Ambiguous();
        var tops = FirstEdges(rows[0], headerBottom, labelY);
        // A ruled strip across the whole table below a common grade,
        // class and period border is a footer. Individual periods can
        // still extend past the class label, including merged lower cells.
        var bottom = rows[^1].Bottom;
        var ends = periods.Select((p, i) => LastEdge(p.Cx, Math.Max(tops[i], rows[^1].Top), bottom)).ToArray();
        var footer = grid.AtHeight(bottom, 0.8).Any(l => l.X1 < rows[^1].Left - 0.8 && l.X2 >= rows[^1].Right - 0.8)
            ? grid.AtHeight(bottom, 3).Where(l => l.Y1 > rows[^1].Top + 0.6 && l.X1 <= periods[0].Cx && l.X2 >= periods[^1].Cx)
                .OrderBy(l => Math.Abs(l.Y1 - bottom)).FirstOrDefault()
            : null;
        if (footer is not null && ends.Min() <= footer.Y1 + 0.6) footer = null;
        var result = new IReadOnlyList<PdfBox>[rows.Count, periods.Count];
        for (var column = 0; column < periods.Count; column++)
        {
            var x = periods[column].Cx;
            var end = footer?.Y1 ?? ends[column];
            for (var index = 0; index < rows.Count; index++)
            {
                var row = rows[index];
                if (index == 0) row = row with { Top = tops[column] };
                if (index == rows.Count - 1) row = row with { Bottom = end };
                var parts = grid.Slices(row, x);
                var owned = parts.Where(cell => Belongs(cell, row, parts, column)).ToArray();
                if (owned.Length == 0 || index == 0 && owned[0].Top < row.Top - 0.8) throw Ambiguous();
                if (index > 0 && result[index - 1, column][^1].Bottom < owned[0].Top - RuleWidth) throw Ambiguous();
                result[index, column] = owned;
            }
        }
        return result;
    }

    // A common split above the label is not evidence of a heading. Look at
    // the first physical strip, including rules less than a point apart.
    private double[] FirstEdges(PdfBox row, double header, double labelY)
    {
        var start = Math.Max(header, row.Top);
        var cuts = periods.Select(p => grid.Edges(p.Cx).Where(y => y > header + 0.3 && y < labelY - 0.5).ToArray()).ToArray();
        var separate = row.Top > header + 0.8;
        // Without a physical lower edge in every period, keep the entire
        // first row. Text in another column cannot establish a missing rule.
        double[] whole = [.. periods.Select(_ => start)];
        if (cuts.Any(edges => edges.Length == 0)) return separate ? throw Ambiguous() : whole;
        var first = cuts.Min(edges => edges[0]);
        if (!separate && cuts.Any(edges => edges[0] > first + 3)) return whole;
        var (left, _) = grid.Column(periods[0].Cx, labelY);
        var (_, right) = grid.Column(periods[^1].Cx, labelY);
        var band = grid.Glyphs(new(left, header, right, first));
        var heading = PdfScheduleParser.HeadingStrip(band);
        if (separate)
        {
            var tolerance = heading ? 3 : 0.8;
            if (cuts.Any(edges => !edges.Any(y => Math.Abs(y - row.Top) <= tolerance))) throw Ambiguous();
            return [.. cuts.Select(edges => edges.MinBy(y => Math.Abs(y - row.Top)))];
        }
        if (!heading && band.Any(g => !string.IsNullOrWhiteSpace(g.Text))) return whole;
        // A displaced edge must not remove text below the shortest strip.
        // Read only the portion bounded by that particular column.
        var last = cuts.Max(edges => edges[0]);
        if (last > first + 0.3)
        {
            var extra = grid.Glyphs(new(left, first, right, last)).Where(g =>
            {
                var index = Enumerable.Range(0, periods.Count).MinBy(i => Math.Abs(periods[i].Cx - g.Cx));
                return g.Cy < cuts[index][0] - 0.3 && !string.IsNullOrWhiteSpace(g.Text);
            }).ToArray();
            if (extra.Length > 0) throw Ambiguous();
        }
        // Conflicting divisions below a heading cannot both be the first
        // lesson boundary. A uniform split alone is entirely unambiguous.
        if (heading && cuts.All(edges => edges.Length > 1) && cuts.Max(edges => edges[1]) - cuts.Min(edges => edges[1]) > 0.8)
            throw Ambiguous();
        return [.. cuts.Select(edges => edges[0])];
    }

    // Follow closed cells, not the end of the class-name column. At a merge
    // the sides can move outwards, but both still have to meet the two rules.
    private double LastEdge(double x, double top, double nominal)
    {
        var edges = grid.Edges(x);
        if (edges.Length > 10_000) throw new PdfParseException("limit");
        var last = double.NaN;
        for (var i = 1; i < edges.Length; i++)
        {
            var from = edges[i - 1]; var to = edges[i];
            if (to <= top + 0.3 || to - from <= 0.6) continue;
            double left, right;
            try { (left, right) = grid.Column(x, (from + to) / 2); }
            catch (PdfParseException error) when (error.Stage == "P08" && double.IsFinite(last)) { break; }
            if (double.IsFinite(last) && left < periods[0].Cx && right > periods[^1].Cx) break;
            if (!Closed(left, right, from, to))
            {
                if (!double.IsFinite(last)) throw Ambiguous();
                break;
            }
            last = to;
            // A full-width bottom cell has no internal columns to continue.
            if (left < periods[0].Cx && right > periods[^1].Cx && to >= nominal - 0.8) break;
        }
        return double.IsFinite(last) ? last : throw Ambiguous();
    }

    private bool Closed(double left, double right, double top, double bottom)
    {
        grid.Charge(2L * grid.Vertical.Count);
        bool Side(double x) => grid.Vertical.Any(l => Math.Abs(l.X1 - x) <= 0.8 && l.Y1 <= top + 0.8 && l.Y2 >= bottom - 0.8);
        bool Edge(double y)
        {
            var reached = left;
            // Filled rules are up to 2.1 points thick. An edge may
            // terminate at the inside face instead of the centre line.
            const double inset = RuleWidth / 2;
            foreach (var line in grid.AtHeight(y, 0.8).OrderBy(l => l.X1))
            {
                if (line.X1 <= reached + inset) reached = Math.Max(reached, line.X2);
                if (reached >= right - inset) return true;
            }
            return false;
        }
        return Side(left) && Side(right) && Edge(top) && Edge(bottom);
    }

    private bool Belongs(PdfBox cell, PdfBox row, IReadOnlyList<PdfBox> parts, int column)
    {
        var above = cell.Top < row.Top - 0.8;
        var below = cell.Bottom > row.Bottom + 0.8;
        if (!above && !below) return true;
        var overlap = Math.Min(cell.Bottom, row.Bottom) - Math.Max(cell.Top, row.Top);
        var height = row.Bottom - row.Top;
        if (overlap <= 0.3) return false;
        if (overlap >= height * 0.3) return true;
        // Rounding an equal subdivision can leave the shared third
        // slightly short, even across several adjacent periods.
        if (overlap + 1 >= height * 0.3 && parts.Count > 2
            && parts.All(other => other == cell || Math.Abs(other.Bottom - other.Top - overlap) <= 1)) return true;
        var boundary = above ? row.Top : row.Bottom;
        var cut = above ? cell.Bottom : cell.Top;
        // A neighbouring period with both rules establishes a real division,
        // even when the shared part occupies less than three tenths.
        var displaced = false;
        foreach (var other in new[] { column - 1, column + 1 })
        {
            if (other < 0 || other >= periods.Count) continue;
            var edges = grid.Edges(periods[other].Cx); grid.Charge(edges.Length * 2L);
            if (edges.Any(y => Math.Abs(y - boundary) <= 0.8))
            {
                if (edges.Any(y => Math.Abs(y - cut) <= 1 && Math.Abs(y - boundary) > 0.8)) return true;
            }
            else if (grid.AtHeight(cut, 0.8).Any(line => line.X1 <= Math.Min(periods[column].Cx, periods[other].Cx)
                && line.X2 >= Math.Max(periods[column].Cx, periods[other].Cx))) displaced = true;
        }
        return !displaced && overlap + 1 >= height * 0.3;
    }
}
