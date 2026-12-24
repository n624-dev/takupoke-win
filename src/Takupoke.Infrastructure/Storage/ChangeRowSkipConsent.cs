using Takupoke.Core;

namespace Takupoke.Infrastructure.Storage;

/// <summary>Excluded rows as versions before the correction screen saved them. Only read, to be converted.</summary>
public sealed record ChangeRowSkipConsent(string SourceId, string Digest, int SchoolYear,
    int ParserVersion, IReadOnlyList<int> Rows)
{
    public bool ValidFor(SourceRecord source, int version) =>
        source.Kind == MaterialKind.Changes && SourceId == source.Id && Digest == source.Digest
        && SchoolYear is >= 1900 and <= 9998 && ParserVersion <= version && Rows is { Count: > 0 }
        && Rows.All(row => row > 1 && row <= ChangeNormalizer.MaximumRows)
        && Rows.SequenceEqual(Rows.Distinct().Order());
}
