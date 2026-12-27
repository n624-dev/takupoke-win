namespace Takupoke.Infrastructure.Parsing;

/// <summary>Proves ordinary text contrast over opaque device-colour rectangles.
/// Special documents can prove partial backgrounds by checking all exposed
/// colours. Ordinary timetables retain their prior complete-background checks.
/// No extracted letters are silently removed or replaced.</summary>
public sealed partial class PdfPaintVisibility(CancellationToken token = default, bool partialBackgrounds = false)
{
    private readonly record struct Colour(double R, double G, double B)
    {
        public bool Differs(Colour other) => Math.Max(Math.Abs(R - other.R), Math.Max(Math.Abs(G - other.G), Math.Abs(B - other.B))) > 1.0 / 255;
    }
    private readonly record struct Bounds(double Left, double Top, double Right, double Bottom)
    {
        public bool Intersects(Bounds b) => Left < b.Right && Right > b.Left && Top < b.Bottom && Bottom > b.Top;
        public bool Touches(Bounds b) => Left <= b.Right && Right >= b.Left && Top <= b.Bottom && Bottom >= b.Top;
        // Merely sharing a rectangle edge leaves the stroke's other half
        // visible. A fill obscures a rule only across its centre and length.
        public bool CutsRule(Bounds b)
        {
            if (b.Bottom-b.Top > b.Right-b.Left) {
                var centre=b.Left+(b.Right-b.Left)/2;
                return Left < centre && centre < Right && Math.Min(Bottom,b.Bottom)>Math.Max(Top,b.Top);
            }
            var middle=b.Top+(b.Bottom-b.Top)/2;
            return Top < middle && middle < Bottom && Math.Min(Right,b.Right)>Math.Max(Left,b.Left);
        }
        public bool Contains(Bounds b) => Left <= b.Left && Right >= b.Right && Top <= b.Top && Bottom >= b.Bottom;
    }
    private sealed record State(Colour Fill, Colour Stroke, int Mode = 0, double Width = 1, int FillComponents = 1, int StrokeComponents = 1);
    private sealed record Paint(Bounds Bounds, Colour? Colour, int Order);
    private sealed record Text(Bounds Bounds, State State, int Order);
    private State _state = new(new(0, 0, 0), new(0, 0, 0));
    private readonly Stack<State> _stack = new();
    private readonly List<Paint> _paint = [];
    private readonly List<Paint> _rules = [];
    private readonly List<Text> _text = [];
    private int _order, _work;
    private static readonly IReadOnlyDictionary<string, int> Counts = new Dictionary<string, int>
    { ["q"] = 0, ["Q"] = 0, ["g"] = 1, ["G"] = 1, ["rg"] = 3, ["RG"] = 3, ["k"] = 4, ["K"] = 4, ["Tr"] = 1, ["w"] = 1, ["sc"] = -1, ["SC"] = -1, ["scn"] = -1, ["SCN"] = -1 };
    public static bool Supports(string operation) => Counts.ContainsKey(operation);
    public static bool Unverified(string operation) => operation is "sh" or "BI" or "ID" or "EI";
    private static bool Thin(Bounds b) => b.Right - b.Left <= 2.1 && b.Bottom - b.Top > 3 || b.Bottom - b.Top <= 2.1 && b.Right - b.Left > 3;
    /// <summary>A ruled line may enter the outer tenth of a glyph's font box, which is empty space above, below or beside the
    /// letter. The line must come in from outside, so lines side by side cannot cover more, and a line through a letter is not at the edge.</summary>
    private static bool OnlyAtEdge(Bounds rule, Bounds glyph)
    {
        var margin = 0.1 * (rule.Right - rule.Left > rule.Bottom - rule.Top ? glyph.Bottom - glyph.Top : glyph.Right - glyph.Left);
        return rule.Right - rule.Left > rule.Bottom - rule.Top
            ? rule.Top <= glyph.Top && rule.Bottom <= glyph.Top + margin || rule.Bottom >= glyph.Bottom && rule.Top >= glyph.Bottom - margin
            : rule.Left <= glyph.Left && rule.Right <= glyph.Left + margin || rule.Right >= glyph.Right && rule.Left >= glyph.Right - margin;
    }
    private void Work()
    {
        if (++_work > 10_000_000) throw new PdfParseException("limit");
        if (_work % 128 == 0) token.ThrowIfCancellationRequested();
    }
    public void SelectColourSpace(bool stroke, string name)
    {
        token.ThrowIfCancellationRequested();
        var count = name switch { "DeviceGray" => 1, "DeviceRGB" => 3, "DeviceCMYK" => 4, _ => throw new PdfParseException("P01") };
        // PDF device colour spaces initialize to black. q/Q must preserve the
        // space as well as the colour, and g/rg/k implicitly select a space.
        var black = new Colour(0, 0, 0);
        _state = stroke ? _state with { Stroke = black, StrokeComponents = count }
            : _state with { Fill = black, FillComponents = count };
    }
    public void Operation(string operation, double[] values)
    {
        token.ThrowIfCancellationRequested();
        if (!Counts.TryGetValue(operation, out var count)) throw new PdfParseException("P01");
        var stroke = operation is "G" or "RG" or "K" or "SC" or "SCN";
        if (count == -1) count = stroke ? _state.StrokeComponents : _state.FillComponents;
        if (values.Length != count || !values.All(double.IsFinite)) throw new PdfParseException("P01");
        if (operation is "g" or "G" or "rg" or "RG" or "k" or "K" or "sc" or "SC" or "scn" or "SCN")
        {
            if (values.Any(value => value is < 0 or > 1)) throw new PdfParseException("P01");
            var colour = values.Length switch
            {
                1 => new Colour(values[0], values[0], values[0]),
                3 => new Colour(values[0], values[1], values[2]),
                _ => new Colour(1 - Math.Min(1, values[0] + values[3]), 1 - Math.Min(1, values[1] + values[3]), 1 - Math.Min(1, values[2] + values[3]))
            };
            _state = stroke ? _state with { Stroke = colour, StrokeComponents = count } : _state with { Fill = colour, FillComponents = count };
            return;
        }
        switch (operation)
        {
            case "q": if (_stack.Count >= 64) throw new PdfParseException("limit"); _stack.Push(_state); break;
            case "Q": if (!_stack.TryPop(out var saved)) throw new PdfParseException("P01"); _state = saved; break;
            case "Tr": if (values[0] is not 0 and not 1 and not 2) throw new PdfParseException("P01"); _state = _state with { Mode = (int)values[0] }; break;
            case "w": if (values[0] < 0) throw new PdfParseException("P01"); _state = _state with { Width = values[0] }; break;
        }
    }
    public void Glyph(PdfGlyph glyph)
    {
        if (_text.Count >= 100000) throw new PdfParseException("limit");
        _text.Add(new(new(glyph.X, glyph.Y, glyph.X + glyph.Width, glyph.Y + glyph.Height), _state, _order++));
    }
    public void Paths(PdfPathPaint paint)
    {
        token.ThrowIfCancellationRequested();
        if (paint.Curved || !double.IsFinite(paint.StrokeScale)) throw new PdfParseException("P01");
        var rectangles = new List<Bounds>();
        foreach (var path in paint.Paths)
        {
            Work();
            if (path.Any(point => !double.IsFinite(point.X) || !double.IsFinite(point.Y))) throw new PdfParseException("P01");
            if (paint.Fill && path.Count >= 3)
            {
                var corners = path.Distinct().ToArray();
                var left = path.Min(p => p.X); var right = path.Max(p => p.X); var top = path.Min(p => p.Y); var bottom = path.Max(p => p.Y);
                if (right > left && bottom > top)
                {
                    // Overlapping subpaths can create holes under the fill rule.
                    // A bounding box is not proof of an opaque rectangle.
                    if (path.Count is not 4 and not 5 || path.Count == 5 && path[0] != path[^1]
                        || corners.Length != 4 || corners.Any(p => p.X != left && p.X != right || p.Y != top && p.Y != bottom)) throw new PdfParseException("P01");
                    for (var index = 0; index < path.Count; index++)
                    {
                        var next = path[(index + 1) % path.Count];
                        if (path[index].X != next.X && path[index].Y != next.Y) throw new PdfParseException("P01");
                    }
                    var rectangle = new Bounds(left, top, right, bottom);
                    foreach (var previous in rectangles) { Work(); if (previous.Intersects(rectangle)) throw new PdfParseException("P01"); }
                    rectangles.Add(rectangle);
                }
            }
        }
        // All subpaths belong to one simultaneous fill. Distinct, touching
        // rectangles must not become later overpainting of one another.
        var fillOrder = _order++;
        foreach (var rectangle in rectangles)
        {
            var item = new Paint(rectangle, _state.Fill, fillOrder);
            Add(item);
            if (Thin(rectangle)) _rules.Add(item);
        }
        if (!paint.Stroke) return;
        var radius = (_state.Width == 0 ? 1 : _state.Width) * paint.StrokeScale / 2;
        foreach (var path in paint.Paths)
            for (var index = 1; index < path.Count; index++)
            {
                Work(); var a = path[index - 1]; var b = path[index];
                if (a.X != b.X && a.Y != b.Y) throw new PdfParseException("P01");
                var order = _order++;
                Add(new(new(Math.Min(a.X, b.X) - radius, Math.Min(a.Y, b.Y) - radius,
                    Math.Max(a.X, b.X) + radius, Math.Max(a.Y, b.Y) + radius), null, order));
                if (Math.Max(Math.Abs(a.X - b.X), Math.Abs(a.Y - b.Y)) > 0.1)
                    _rules.Add(new(new(Math.Min(a.X, b.X), Math.Min(a.Y, b.Y),
                        Math.Max(a.X, b.X), Math.Max(a.Y, b.Y)), _state.Stroke, order));
            }
    }
    private void Add(Paint paint)
    {
        if (_paint.Count >= 100000) throw new PdfParseException("limit");
        _paint.Add(paint);
    }
    /// Mode 2 renders the filled glyph, then its outline. An identical opaque
    /// fill/stroke preserves the entire filled shape even if an auxiliary edge
    /// of the outline reaches a clip. Validate() still proves fill contrast and
    /// rejects any later covering paint. Stroke-only or different-colour text
    /// has no such proof and must retain its complete stroked bounds.
    public bool FilledShapePreserved => _state.Mode == 2 && _state.Width > 0 && _state.Fill == _state.Stroke;
    private static bool Visible(State state, Colour background) => state.Mode switch
    {
        0 => state.Fill.Differs(background),
        1 => state.Stroke.Differs(background),
        _ => state.Stroke.Differs(background)
    };
    public void Validate()
    {
        token.ThrowIfCancellationRequested();
        if (_stack.Count != 0) throw new PdfParseException("P01");
        // Thin opaque fills are rules too. Their intersections are not opaque
        // cell backgrounds; each rule proves its own contrast in this pass.
        var filledRuleOrders = _rules.Select(rule => rule.Order).ToHashSet();
        foreach (var rule in _rules)
        {
            var background = new Colour(1, 1, 1);
            for (var index = _paint.Count - 1; index >= 0; index--)
            {
                Work(); var paint = _paint[index];
                // Stroke intersections do not establish an opaque background.
                // Every stroke independently proves its contrast below.
                // "Microsoft Print to PDF" draws every line of a table as a thin fill. Where two of
                // the same colour meet, neither can hide the other; another colour still could.
                var filledRule = filledRuleOrders.Contains(paint.Order) && Thin(paint.Bounds)
                    && (partialBackgrounds || rule.Colour is { } own && paint.Colour is { } crossing && !own.Differs(crossing));
                var overlaps=partialBackgrounds ? paint.Bounds.CutsRule(rule.Bounds) : paint.Bounds.Touches(rule.Bounds);
                if (paint.Order == rule.Order || filledRule || paint.Colour is not { } colour || !overlaps) continue;
                if (paint.Order > rule.Order || !partialBackgrounds && !paint.Bounds.Contains(rule.Bounds)
                    || rule.Colour is not { } ruleInk || !ruleInk.Differs(colour)) throw new PdfParseException("P01");
                // Partial earlier backgrounds are safe only if every possible
                // exposed colour contrasts. Keep searching for the base layer.
                if (!paint.Bounds.Contains(rule.Bounds)) continue;
                background = colour; break;
            }
            if (rule.Colour is not { } ink || !ink.Differs(background)) throw new PdfParseException("P01");
        }
        foreach (var text in _text)
        {
            var background = new Colour(1, 1, 1);
            for (var index = _paint.Count - 1; index >= 0; index--)
            {
                Work(); var paint = _paint[index];
                if (!paint.Bounds.Intersects(text.Bounds)) continue;
                if (!partialBackgrounds && filledRuleOrders.Contains(paint.Order) && Thin(paint.Bounds) && OnlyAtEdge(paint.Bounds, text.Bounds)) continue;
                if (paint.Order > text.Order || paint.Colour is not { } colour
                    || !partialBackgrounds && !paint.Bounds.Contains(text.Bounds) || !Visible(text.State,colour)) throw new PdfParseException("P01");
                if (!paint.Bounds.Contains(text.Bounds)) continue;
                background = colour; break;
            }
            if (!Visible(text.State,background)) throw new PdfParseException("P01");
        }
    }
}
