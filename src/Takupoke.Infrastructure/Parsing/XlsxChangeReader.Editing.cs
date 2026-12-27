using Takupoke.Core;

namespace Takupoke.Infrastructure.Parsing;

public static partial class XlsxChangeReader
{
    /// <summary>
    /// Opens any sheet for corrections. Merged cells, formulas and unknown values are reported on their cells instead of
    /// rejecting the file, and the column names stay a proposal until the user confirms them.
    /// </summary>
    /// <param name="layout">The columns confirmed earlier.</param>
    /// <param name="confirmedDigest">That layout was confirmed for this very file.</param>
    /// <param name="checkProposal">Old automatic reviews could save the proposed columns without a user decision.</param>
    public static ChangeWorkbookReview ReadEditable(byte[] data, ChangeColumnLayout? layout = null, string? sheet = null, int? headerRow = null,
        bool confirmedDigest = false, CancellationToken cancellationToken = default, bool checkProposal = false) => Guard(() =>
    {
        OpenedSheet opened; var renamed = false;
        try { opened = Open(data, sheet ?? layout?.Sheet, cancellationToken); }
        catch (ChangeParseException error) when (error.Code == ChangeErrorCode.MissingSheet && layout is not null && sheet is null)
        { layout = null; renamed = true; opened = Open(data, null, cancellationToken); }
        var review = Editable(opened, layout, headerRow, confirmedDigest, checkProposal, cancellationToken);
        return renamed ? review with { RequiresLayoutConfirmation = true } : review;
    });

    private static ChangeWorkbookReview Editable(OpenedSheet opened, ChangeColumnLayout? layout, int? requestedRow, bool confirmedDigest, bool checkProposal, CancellationToken token)
    {
        var name = opened.Name; var cells = ReadCells(opened, editing: true, token); var rows = cells.Rows;
        if (rows.Count == 0)
            return opened.Names.Count > 1 ? new(opened.Names, new(name, [], [], 0), new(name, 0, [], []), true) : throw new ChangeParseException(ChangeErrorCode.Empty);
        AddMerges(opened, cells, token);
        int Width(int index) => Math.Max(rows[index].ToList().FindLastIndex(value => value.Length > 0) + 1, cells.Sources.GetValueOrDefault(index + 1)?.Keys.Max() + 1 ?? 0);
        string[] Header(int index) => Enumerable.Range(0, Width(index)).Select(column => column < rows[index].Count ? rows[index][column] : "").ToArray();
        int? likely; try { likely = ChangeNormalizer.HeaderIndex(rows); } catch (ChangeParseException) { likely = null; }
        var old = layout?.Sheet == name ? layout : null;
        var matches = old is null ? [] : Enumerable.Range(0, rows.Count).Where(index => Header(index).SequenceEqual(old.Original)).ToArray();
        if (requestedRow is { } row && (row < 1 || row > rows.Count)) throw new ChangeParseException(ChangeErrorCode.Headers);
        var confirmed = confirmedDigest && old is not null && matches.Contains(old.HeaderRow - 1) ? old.HeaderRow - 1 : (int?)null;
        var position = requestedRow - 1 ?? confirmed ?? (matches.Length == 1 ? matches[0] : likely ?? Math.Max(0, Enumerable.Range(0, rows.Count).ToList().FindIndex(index => Width(index) > 0)));
        var original = Header(position); var width = Enumerable.Range(position, rows.Count - position).Max(Width);
        IReadOnlyDictionary<int, string> sources = cells.Sources.GetValueOrDefault(position + 1) ?? [];
        var oldWidth = old is null ? 0 : old.PhysicalWidth ?? old.Original.Count;
        var sameColumns = old is not null && old.Original.SequenceEqual(original) && oldWidth >= width
            && sources.Count == (old.HeaderSources?.Count ?? 0) && sources.All(pair => old.HeaderSources!.GetValueOrDefault(pair.Key) == pair.Value);
        var reuse = sameColumns && (matches.Length == 1 || old!.HeaderRow == position + 1 && (confirmedDigest || requestedRow is not null));
        var headers = original.Concat(Enumerable.Repeat("", width - original.Length)).ToList();
        // Columns the sheet lacks can be filled in by hand, so they are offered after the written ones.
        if (reuse) headers = old!.Headers.ToList();
        else
        {
            headers.AddRange(ChangeNormalizer.MissingHeaders(headers).Take(ChangeNormalizer.MaximumColumns - headers.Count));
            for (var column = 0; column < headers.Count; column++) if (headers[column].Length == 0) headers[column] = "列" + (column + 1);
        }
        var proposed = new ChangeColumnLayout(name, position + 1, original, headers, reuse ? oldWidth : width, sources.Count == 0 ? null : sources);
        var table = new ChangeEditTable(name, headers, rows, position + 1)
        {
            CellIssues = cells.Issues.ToDictionary(pair => pair.Key, pair => (IReadOnlyDictionary<int, ChangeErrorCode>)pair.Value),
            CellSources = cells.Sources.ToDictionary(pair => pair.Key, pair => (IReadOnlyDictionary<int, string>)pair.Value),
            OriginalHeaders = original, HeaderSources = proposed.HeaderSources, PhysicalWidth = proposed.PhysicalWidth, Uses1904 = opened.Uses1904,
            NumericCells = cells.NumericCells, DateCells = cells.DateCells, FormattedDates = cells.FormattedDates
        };
        var named = original.Select(ChangeNormalizer.Text).Where(text => text.Length > 0).ToArray();
        var proposalNeedsConfirmation = name != SheetName || likely != position || width > original.Length || named.Distinct().Count() != named.Length
            || named.Count(ChangeEditTable.IsWeekday) > 1 || cells.Issues.ContainsKey(position + 1);
        var confirm = !reuse && old is not null || (!reuse || checkProposal) && proposalNeedsConfirmation;
        return new(opened.Names, table, proposed, confirm);
    }

    /// <summary>A merged value is never copied to its other cells; each cell records where it lies in the merge and what the merge shows.</summary>
    private static void AddMerges(OpenedSheet opened, WorksheetCells cells, CancellationToken token)
    {
        long area = 0; var rows = cells.Rows;
        var merges = Merges(opened.Sheet).Select(merge => (merge.Start, merge.End)).ToArray();
        // The merge describes the cells as read, before any other merge is noted on them.
        var prints = new List<string>();
        foreach (var (start, end) in merges)
        {
            token.ThrowIfCancellationRequested();
            if (start.Row > end.Row || start.Column > end.Column) throw new ChangeParseException(ChangeErrorCode.MergedCells);
            area += (long)(end.Row - start.Row + 1) * (end.Column - start.Column + 1);
            if (area > 100_000) throw new ChangeParseException(ChangeErrorCode.Limit);
            while (rows.Count < end.Row) rows.Add([]);
            var anchor = start.Column < rows[start.Row - 1].Count ? rows[start.Row - 1][start.Column] : "";
            prints.Add(NotificationDiff.Digest(Framed([anchor, cells.Source(start.Row, start.Column) ?? "", cells.Issue(start.Row, start.Column)?.ToString() ?? ""])));
        }
        foreach (var ((start, end), print) in merges.Zip(prints))
            for (var row = start.Row; row <= end.Row; row++)
                for (var column = start.Column; column <= end.Column; column++)
                {
                    cells.Report(row, column, ChangeErrorCode.MergedCells);
                    cells.AddSource(row, column, $"/merge/{start.Row - row}/{end.Row - row}/{start.Column - column}/{end.Column - column}/{print}");
                }
    }
}
