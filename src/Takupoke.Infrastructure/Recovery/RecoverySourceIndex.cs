namespace Takupoke.Infrastructure.Recovery;

/// <summary>Sources by ID, by cell in document order, and by position on each page.</summary>
internal sealed class RecoverySourceIndex
{
    public Dictionary<string, RecoverySource> ById { get; } = [];
    public Dictionary<string, int> Order { get; } = [];
    private readonly Dictionary<string, List<RecoverySource>> _byCell = [];
    /// <summary>Sorted by top edge, with the lowest bottom edge so far, so that a tall source is never skipped.</summary>
    private readonly Dictionary<int, (RecoverySource[] Sources, double[] Bottoms)> _pages = [];
    private readonly RecoveryWork _work;
    public RecoverySourceIndex(IReadOnlyList<RecoverySource> sources, RecoveryWork work)
    {
        _work = work;
        if (sources.Count > 100000) throw new RecoveryException(RecoveryCode.Limit);
        for (var i = 0; i < sources.Count; i++)
        {
            var source = sources[i]; work.Charge(RecoveryText.Bytes(source.Text) + source.Id.Length + source.CellId.Length + 1L);
            ById[source.Id] = source; Order.TryAdd(source.Id, i);
            if (!_byCell.TryGetValue(source.CellId, out var list)) _byCell[source.CellId] = list = [];
            list.Add(source);
        }
        foreach (var page in sources.GroupBy(s => s.Page))
        {
            RecoverySource[] sorted = [.. page.OrderBy(s => s.Box.Y)]; work.Charge(sorted.Length * (2L + (long)Math.Log2(sorted.Length)));
            var bottoms = new double[sorted.Length]; var lowest = double.NegativeInfinity;
            for (var i = 0; i < sorted.Length; i++) bottoms[i] = lowest = Math.Max(lowest, sorted[i].Box.Bottom);
            _pages[page.Key] = (sorted, bottoms);
        }
    }
    public IReadOnlyList<RecoverySource> OfCell(string id) => _byCell.GetValueOrDefault(id) ?? (IReadOnlyList<RecoverySource>)[];
    /// <summary>The printed text of the sources; null when one is missing.</summary>
    public string? Original(IReadOnlyList<string> ids)
    {
        _work.Charge(ids.Count);
        var parts = new List<string>(ids.Count);
        foreach (var id in ids)
        {
            if (!ById.TryGetValue(id, out var source)) return null;
            _work.Charge(RecoveryText.Bytes(source.Text) + id.Length + 1); parts.Add(source.Text);
        }
        return string.Concat(parts);
    }
    public bool AllInside(int page, RecoveryBox box, Func<RecoverySource, bool> accept)
    {
        if (!_pages.TryGetValue(page, out var entry)) return true;
        if (!box.Valid) return false;
        int Bound(int high, Func<int, bool> before)
        {
            var low = 0;
            while (low < high) { _work.Charge(); var middle = low + (high - low) / 2; if (before(middle)) low = middle + 1; else high = middle; }
            return low;
        }
        var end = Bound(entry.Sources.Length, i => entry.Sources[i].Box.Y < box.Bottom);
        for (var i = Bound(end, i => entry.Bottoms[i] <= box.Y); i < end; i++)
        {
            _work.Charge(); var other = entry.Sources[i].Box;
            if (other.OverlapsColumns(box) && other.OverlapsRows(box) && !accept(entry.Sources[i])) return false;
        }
        return true;
    }
}
