namespace Takupoke.Infrastructure.Parsing;

public sealed partial class PdfPaintVisibility
{
    private sealed record Run(double Axis, double Start, double End, Paint[] Dots);

    // Fill order identifies a single compound path. Only the original solid
    // rules can anchor a divider, even if they were painted after the dots.
    internal IReadOnlyList<PdfRule> SpecialRules(IReadOnlyList<PdfRule> rules, IReadOnlySet<PdfRule> dashed)
    {
        var fills = _paint.Where(p =>
        {
            var w = p.Bounds.Right - p.Bounds.Left; var h = p.Bounds.Bottom - p.Bounds.Top;
            return p.Colour is not null && w is > 0.1 and <= 2.1 && h is > 0.1 and <= 2.1 && Math.Abs(w - h) < 0.3;
        }).GroupBy(p => p.Order).Where(group => group.Count() >= 8).ToArray();
        if (fills.Length == 0) return rules;
        var result = rules.ToList();
        var solid = rules.Where(rule => !dashed.Contains(rule)).ToArray();
        foreach (var horizontal in new[] { true, false })
        {
            double Edge(Paint p) => horizontal ? p.Bounds.Top : p.Bounds.Left;
            static double Size(Paint p) => p.Bounds.Right - p.Bounds.Left;
            double Axis(Paint p) => horizontal ? (p.Bounds.Top + p.Bounds.Bottom) / 2 : (p.Bounds.Left + p.Bounds.Right) / 2;
            double Start(Paint p) => horizontal ? p.Bounds.Left : p.Bounds.Top;
            double End(Paint p) => horizontal ? p.Bounds.Right : p.Bounds.Bottom;
            var runs = new List<Run>();
            foreach (var fill in fills)
            {
                var dots = fill.OrderBy(Edge).ToArray();
                for (var i = 0; i < dots.Length;)
                {
                    Work();
                    var edge = Edge(dots[i]); var next = i + 1;
                    while (next < dots.Length && Edge(dots[next]) - edge < 0.2) next++;
                    var line = dots[i..next].OrderBy(Start).ToArray();
                    for (var j = 0; j < line.Length;)
                    {
                        var k = j + 1;
                        while (k < line.Length && Start(line[k]) - Start(line[k - 1]) <= 3 * Size(line[k]) + 0.05) k++;
                        if (k - j >= 8) runs.Add(new(Axis(line[j]), Start(line[j]), End(line[k - 1]), line[j..k]));
                        j = k;
                    }
                    i = next;
                }
            }
            runs.Sort((a, b) => a.Axis.CompareTo(b.Axis));
            var shaded = new HashSet<Run>();
            const double reach = 2.2;
            for (var i = 0; i < runs.Count; i++)
            {
                var run = runs[i];
                var distance = Math.Max(4, 3 * Size(run.Dots[0]) + 0.2);
                for (var j = i + 1; j < runs.Count && runs[j].Axis - run.Axis <= distance; j++)
                {
                    Work();
                    var other = runs[j];
                    if (other.Axis - run.Axis >= 0.2 && Math.Min(other.End, run.End) - Math.Max(other.Start, run.Start) > 2 * reach)
                    { shaded.Add(run); shaded.Add(other); }
                }
            }
            foreach (var run in runs)
            {
                bool Anchored(double at) => solid.Any(rule =>
                {
                    Work();
                    return horizontal
                        ? rule.Vertical && Math.Abs(rule.X1 - at) <= reach && rule.Y1 <= run.Axis + reach && rule.Y2 >= run.Axis - reach
                        : rule.Horizontal && Math.Abs(rule.Y1 - at) <= reach && rule.X1 <= run.Axis + reach && rule.X2 >= run.Axis - reach;
                });
                if (shaded.Contains(run) || !Anchored(run.Start) || !Anchored(run.End)) continue;
                // Require the same proof of contrast as for thin filled rules.
                _rules.AddRange(run.Dots);
                result.Add(horizontal ? new(run.Start, run.Axis, run.End, run.Axis) : new(run.Axis, run.Start, run.Axis, run.End));
            }
        }
        return result;
    }
}
