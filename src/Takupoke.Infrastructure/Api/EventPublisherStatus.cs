using Takupoke.Core;

namespace Takupoke.Infrastructure.Api;

public sealed record PublicEventObservation(PublicEventVersion Version, DateTimeOffset ObservedAt);

/// <summary>What the service information said about each distributed School Events edition. An observation is evidence
/// from its own time, so it is kept after the service information expires and across launches.</summary>
public sealed class EventPublisherStatus
{
    /// <summary>Kept editions; the oldest observations beyond this are dropped.</summary>
    public const int ArchiveLimit = 8;
    private readonly Dictionary<(int Year, string Format), PublicEventObservation> _observations = [];
    private readonly Dictionary<(int Year, string Format), (DateTimeOffset ComparedAt, bool Waiting)> _resolutions = [];

    private static bool Valid(PublicEventVersion? version) => version is { SchoolYear: >= 1900 and <= 9998, Format: "v1" or "v2" }
        && EventSourceStatus.ValidDataVersion(version.DataVersion) && version.SourceState is not null && version.ReviewState is not null;

    public IReadOnlyList<PublicEventObservation> Archive =>
        _observations.Values.OrderByDescending(item => item.ObservedAt).Take(ArchiveLimit).ToArray();
    /// <summary>Entries that cannot be used restore nothing.</summary>
    public void Restore(IEnumerable<PublicEventObservation?> archive)
    {
        foreach (var item in archive.Take(ArchiveLimit))
            if (item is not null && Valid(item.Version)) _observations.TryAdd((item.Version.SchoolYear, item.Version.Format), item);
    }

    public PublicEventVersion? Recorded(int year, string format) => _observations.GetValueOrDefault((year, format))?.Version;

    public void Accept(FunctionalStatus status, DateTimeOffset now)
    {
        if (status.Data?.Events is not { } events) return;
        foreach (var edition in events.Versions.Select(version => (version.SchoolYear, version.Format)).Distinct())
        {
            if (events.Find(edition.SchoolYear, edition.Format, now) is not { } version || !Valid(version)) continue;
            // An older answer, or a contradictory one from the same time, does not replace the record.
            if (_observations.TryGetValue(edition, out var previous) && (events.CheckedAt < previous.ObservedAt
                || events.CheckedAt == previous.ObservedAt && version.DataVersion != previous.Version.DataVersion)) continue;
            _observations[edition] = new(version, events.CheckedAt);
            if (version.SourceCheckedAt is not { } compared || compared > now
                || _resolutions.TryGetValue(edition, out var known) && compared < known.ComparedAt) continue;
            if (version.SourceState == "source_differs") _resolutions[edition] = (compared, true);
            if (version is { SourceState: "matched", ReviewState: "reviewed", ReviewCheckedAt: { } reviewed } && reviewed <= now)
                _resolutions[edition] = (compared, false);
        }
    }

    /// <summary>The device's own check combined with the publisher's. A difference stays until the publisher
    /// compared the PDF again later and reviewed the result.</summary>
    /// <param name="online">The version in the service information while that information is valid.</param>
    public EventSourcePresentation? Present(int year, string format, PublicEventVersion? online, EventSourcePresentation? device, DateTimeOffset now)
    {
        // The server compares no PDF for this year any more, so an earlier difference is not awaited.
        if (device?.ComparisonEnded == true) return device;
        var resolved = _resolutions.TryGetValue((year, format), out var known);
        var waiting = device is { UpdateWaiting: true, LastSuccessAt: { } difference } && (!resolved || known.ComparedAt < difference);
        if (waiting || resolved && known.Waiting)
        {
            if (device?.UpdateWaiting == true) return device;
            var message = Tr("学校の元PDFと配信データに差異があるため、配信元の更新待ちです。");
            var link = device?.SourceLink ?? EventSourceLink.Unspecified;
            return new(message, message, null, online?.SourceCheckedAt, null, EventSourceEvidence.Differs, true, link.For(year)) { SourceLink = link };
        }
        var applicable = device?.UpdateWaiting == true ? null : device;
        return online is { SourceState: "matched", SourceCheckedAt: { } at } && at <= now && at >= (applicable?.LastSuccessAt ?? DateTimeOffset.MinValue)
            ? new(Tr("学校の元PDFと配信データの内容は一致しています。"), null, null, at, null, EventSourceEvidence.Matched) : applicable;
    }
}
