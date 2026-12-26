using System.Text;
using System.Text.RegularExpressions;

namespace Takupoke.Infrastructure.Parsing;

public sealed record PdfFailurePosition(int ClassRow, int Weekday, int Period, int? DetectedLines = null);
public sealed class PdfParseException(string stage, int? page = null, PdfFailurePosition? cell = null)
    : Exception($"PDFの{StageLabel(stage)}を確認できませんでした（{stage}" + (page is null ? "" : $"、{page}ページ")
        + (cell is null ? "" : $"、クラス位置{cell.ClassRow}・曜日{cell.Weekday}・{cell.Period}限" + (cell.DetectedLines is null ? "" : $"・{cell.DetectedLines}行"))
        + "）。正常な解析結果は保持しています。")
{
    public string Stage { get; } = stage;
    public int? Page { get; } = page;
    public PdfFailurePosition? Cell { get; } = cell;
    public static string StageLabel(string stage) => stage switch
    { "P01" => "文字と位置の対応", "P02" => "ページの向き", "P03" => "年度の見出し", "P04" => "資料名・学期・ページ数",
        "P05" => "時限の見出し", "P06" => "表の列の罫線", "P07" => "日付の行の罫線", "P08" => "表のセルの罫線",
        "P10" => "日付の列", "P12" => "埋め込み描画", "P13" => "文字の行と読み順", "P14" => "クラス欄",
        "P15" => "学年欄", "P16" => "クラス行の重複", "P17" => "授業欄の行分け", "P18" => "並記された授業の対応",
        "P19" => "並記された科目の空欄", "P20" => "文字断片の重なり", "P21" => "文字断片の位置", "P24" => "表示範囲内の文字と罫線", _ => "構造または入力上限" };
}
public sealed record PdfGlyph(string Text, double X, double Y, double Width, double Height, int? SourceLine = null, int? SourceOrder = null)
{ public double Cx => X + Width / 2; public double Cy => Y + Height / 2; }
public sealed record PdfRule(double X1, double Y1, double X2, double Y2)
{ public bool Vertical => Math.Abs(X1 - X2) < 0.2; public bool Horizontal => Math.Abs(Y1 - Y2) < 0.2; }
public readonly record struct PdfBox(double Left, double Top, double Right, double Bottom);
public sealed record PdfPageLayout(double Width, double Height, IReadOnlyList<PdfGlyph> Glyphs, IReadOnlyList<PdfRule> Lines)
{
    public void Validate(int page)
    {
        if (!double.IsFinite(Width) || !double.IsFinite(Height) || Width is <= 0 or > 5000 || Height is <= 0 or > 5000
            || Glyphs.Count is < 1 or > 100000 || Lines.Count is < 1 or > 100000
            || Glyphs.Any(g => !new[] { g.X, g.Y, g.Width, g.Height }.All(double.IsFinite) || g.Width < 0 || g.Height < 0 || Encoding.UTF8.GetByteCount(g.Text) > 64)
            || Lines.Any(l => !new[] { l.X1, l.Y1, l.X2, l.Y2 }.All(double.IsFinite))) throw new PdfParseException("limit", page);
    }
}
public sealed class PdfGrid(PdfPageLayout page, CancellationToken token = default)
{
    public static string Key(string text) => Regex.Replace(text.Normalize(NormalizationForm.FormKC), @"\s", "");
    private long _remaining = 64_000_000;
    private PdfRule[]? _vertical, _horizontal;
    private readonly Dictionary<(double X, double Tolerance), double[]> _edges = [];
    internal void Charge(long count)
    {
        token.ThrowIfCancellationRequested();
        if ((_remaining -= count) < 0) throw new PdfParseException("limit");
    }

    // Bridge only gaps with printed segments on both sides. Extending the end
    // of a line would manufacture a separator in a neighbouring merged cell.
    private PdfRule[] Join(bool vertical)
    {
        Charge(page.Lines.Count);
        var output = new List<PdfRule>();
        var ordered = page.Lines.Where(l => vertical ? l.Vertical : l.Horizontal)
            .OrderBy(l => vertical ? l.X1 : l.Y1).ThenBy(l => vertical ? l.Y1 : l.X1).ToArray();
        // Two halves of the same vertical can land just to either side
        // of the printed axis. Sweep from top to bottom within each band.
        if (vertical)
        {
            var byTop = Comparer<PdfRule>.Create((a, b) => a.Y1.CompareTo(b.Y1));
            for (var start = 0; start < ordered.Length;)
            {
                token.ThrowIfCancellationRequested();
                var end = start + 1;
                while (end < ordered.Length && ordered[end].X1 - ordered[start].X1 <= 0.8) end++;
                if (end - start > 1) Array.Sort(ordered, start, end - start, byTop);
                start = end;
            }
        }
        var visits = 0;
        foreach (var line in ordered)
        {
            if ((visits++ & 127) == 0) token.ThrowIfCancellationRequested();
            if (output.Count > 0)
            {
                var last = output[^1];
                if (vertical && line.Y1 <= last.Y2 + 3 && (line.X1 == last.X1
                    || Math.Abs(line.X1 - last.X1) <= 0.8 && line.Y1 >= last.Y2 - 0.8))
                { output[^1] = last with { Y2 = Math.Max(last.Y2, line.Y2) }; continue; }
                if (!vertical && line.Y1 == last.Y1 && line.X1 <= last.X2 + 3)
                { output[^1] = last with { X2 = Math.Max(last.X2, line.X2) }; continue; }
            }
            output.Add(line);
        }
        if (vertical) output.Sort((a, b) => a.X1.CompareTo(b.X1));
        return [.. output];
    }
    internal IReadOnlyList<PdfRule> Vertical => _vertical ??= Join(true);
    internal IReadOnlyList<PdfRule> Horizontal => _horizontal ??= Join(false);
    // Horizontal rules are sorted by height. Limit the work at each corner
    // to the nearby rules even when the page contains thousands of lines.
    internal IEnumerable<PdfRule> AtHeight(double y, double tolerance)
    {
        var rules = Horizontal;
        int low = 0, high = rules.Count;
        while (low < high)
        {
            int mid = low + (high - low) / 2;
            if (rules[mid].Y1 < y - tolerance) low = mid + 1; else high = mid;
        }
        for (var i = low; i < rules.Count && rules[i].Y1 <= y + tolerance; i++)
        {
            Charge(1);
            yield return rules[i];
        }
    }
    internal double[] Edges(double x, double tolerance = 0.8)
    {
        if (_edges.TryGetValue((x, tolerance), out var known)) return known;
        Charge(Horizontal.Count);
        return _edges[(x, tolerance)] = [.. Horizontal.Where(l => l.X1 - tolerance <= x && x <= l.X2 + tolerance).Select(l => l.Y1).Distinct()];
    }
    internal (double Left, double Right) Column(double x, double y)
    {
        Charge(Vertical.Count);
        var left = double.NegativeInfinity;
        foreach (var line in Vertical)
        {
            if (line.Y1 - 0.8 > y || line.Y2 + 0.8 < y) continue;
            if (line.X1 < x - 0.5) left = line.X1;
            if (line.X1 > x + 0.5 && double.IsFinite(left)) return (left, line.X1);
        }
        throw new PdfParseException("P08");
    }
    public PdfBox Box(double x, double y)
    {
        var (left, right) = Column(x, y);
        var edges = Edges(x); Charge(edges.Length);
        var top = edges.LastOrDefault(edge => edge < y - 0.5, double.NaN);
        var bottom = edges.FirstOrDefault(edge => edge > y + 0.5, double.NaN);
        if (!double.IsFinite(top) || !double.IsFinite(bottom)) throw new PdfParseException("P08");
        return new(left, top, right, bottom);
    }
    public IReadOnlyList<PdfGlyph> Glyphs(PdfBox box)
    {
        Charge(page.Glyphs.Count);
        return [.. page.Glyphs.Where(g => box.Left + 0.3 < g.Cx && g.Cx < box.Right - 0.3 && box.Top + 0.3 < g.Cy && g.Cy < box.Bottom - 0.3)];
    }
    public static IReadOnlyList<IReadOnlyList<PdfGlyph>> Rows(IEnumerable<PdfGlyph> glyphs)
    {
        var rows = new List<List<PdfGlyph>>();
        foreach (var glyph in glyphs.OrderBy(g => g.Cy))
        {
            if (rows.Count == 0 || Math.Abs(rows[^1][0].Cy - glyph.Cy) > 2) rows.Add([]);
            rows[^1].Add(glyph);
        }
        return rows.Select(r => (IReadOnlyList<PdfGlyph>)r.OrderBy(g => g.Cx).ToArray()).ToArray();
    }
    public static IReadOnlyList<IReadOnlyList<PdfGlyph>> ContentRows(IReadOnlyList<PdfGlyph> glyphs)
    {
        if (!glyphs.Any(g => g.SourceLine is not null || g.SourceOrder is not null)) return Rows(glyphs);
        if (glyphs.Any(g => g.SourceLine is null or < 0 || g.SourceOrder is null or < 0) || glyphs.Select(g => g.SourceOrder).Distinct().Count() != glyphs.Count)
            throw new PdfParseException("P13");
        return glyphs.GroupBy(g => g.SourceLine).Select(group => (IReadOnlyList<PdfGlyph>)group.OrderBy(g => g.SourceOrder).ToArray())
            .OrderBy(row => row.Select(g => g.Cy).Order().ElementAt(row.Count / 2)).ThenBy(row => row[0].SourceOrder).ToArray();
    }
    public IReadOnlyList<string> Text(PdfBox box) => ContentRows(Glyphs(box)).Select(r => string.Concat(r.Select(g => g.Text))).ToArray();
    private sealed record Fragment(IReadOnlyList<PdfGlyph> Glyphs)
    {
        public double Left => Glyphs.Min(g => g.X); public double Right => Glyphs.Max(g => g.X + g.Width);
        public double Top => Glyphs.Min(g => g.Y); public double Bottom => Glyphs.Max(g => g.Y + g.Height);
        public bool Precedes(Fragment next)
        {
            if (Right <= next.Left + 0.1) return true;
            var end = Glyphs[^1]; var start = next.Glyphs[0];
            return Left < next.Left && Right < next.Right && end.SourceOrder < start.SourceOrder && end.X < start.X && end.X + end.Width < start.X + start.Width;
        }
    }
    public IReadOnlyList<string> TimetableText(PdfBox box) => TimetableText(Glyphs(box));
    internal static IReadOnlyList<string> TimetableText(IReadOnlyList<PdfGlyph> input)
    {
        if (input.Sum(g => Encoding.UTF8.GetByteCount(g.Text)) > 4096) throw new PdfParseException("limit");
        var rows = ContentRows(input);
        if (!input.Any(g => g.SourceLine is not null)) return rows.Select(r => string.Concat(r.Select(g => g.Text))).ToArray();
        // ContentRows established the vertical order; font bounds can cross
        // that order. Only fragments within a matching band are sorted by X.
        var fragments = rows.Select(r => new Fragment(r));
        var bands = new List<List<Fragment>>();
        foreach (var fragment in fragments)
        {
            var aligned = bands.Where(band => band.All(f => Math.Abs(f.Top - fragment.Top) <= 0.35 && Math.Abs(f.Bottom - fragment.Bottom) <= 0.35)).ToArray();
            if (aligned.Length > 1) throw new PdfParseException("P21");
            if (aligned.Length == 1)
            {
                if (aligned[0].Any(f => !(f.Left < fragment.Left ? f.Precedes(fragment) : fragment.Precedes(f)))) throw new PdfParseException("P20");
                aligned[0].Add(fragment);
            }
            else bands.Add([fragment]);
        }
        return bands.Select(band => string.Concat(band.OrderBy(f => f.Left).SelectMany(f => f.Glyphs).Select(g => g.Text))).ToArray();
    }
    // Work from consecutive physical edges, including the part of a merged
    // cell outside the label row. A midpoint lookup loses very short parts.
    public IReadOnlyList<PdfBox> Slices(PdfBox row, double x) => Slices(row, x, 0.8);
    internal IReadOnlyList<PdfBox> Slices(PdfBox row, double x, double tolerance)
    {
        var edges = Edges(x, tolerance); Charge(edges.Length);
        var cells = new List<PdfBox>();
        if (edges.Length < 2 || edges[0] > row.Top + 0.8 || edges[^1] < row.Bottom - 0.8)
            throw new PdfParseException("P08");
        for (var i = 1; i < edges.Length; i++)
        {
            var top = edges[i - 1]; var bottom = edges[i];
            if (bottom <= row.Top + 0.3 || top >= row.Bottom - 0.3 || bottom - top <= 0.6) continue;
            var (left, right) = Column(x, (top + bottom) / 2);
            cells.Add(new(left, top, right, bottom));
        }
        if (cells.Count == 0) throw new PdfParseException("P08");
        return cells;
    }
}
