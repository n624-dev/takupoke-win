using System.Text.Json.Nodes;
using Takupoke.Core;
using Xunit;

namespace Takupoke.Core.Tests;

public sealed class StatusPresentationTests
{
    private static readonly JsonNode Reference = JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "fixtures", "ios-parity.json")))!["status"]!;
    private static readonly DateTimeOffset Now = DateTimeOffset.Parse("2032-04-01T00:00:00Z");
    private static IEnumerable<JsonNode> Rows(string key) { var rows = Reference[key]!.AsArray(); Assert.NotEmpty(rows); return rows.Select(row => row!); }
    private static string Text(JsonNode? node) => node!.GetValue<string>();
    private static T Value<T>(JsonNode? node) where T : struct, Enum => Enum.Parse<T>(Text(node), ignoreCase: true);
    private static void Same(JsonNode expected, StatusPresentation actual)
    {
        Assert.Equal((Text(expected["title"]), Value<StatusTone>(expected["tone"]), expected["detail"]?.GetValue<string>()), (actual.Title, actual.Tone, actual.Detail));
        Assert.Equal(expected["state"] is { } state ? Value<DataUpdateState>(state) : null, actual.UpdateState);
    }

    [Fact]
    public void DataSummariesMatchSwift()
    {
        string[] names = ["架空データA", "架空データB", "架空データC"];
        foreach (var row in Rows("summaries"))
            Same(row["summary"]!, StatusPresentation.DataSummary(row["states"]!.AsArray().Select((state, index) => (names[index], Value<DataUpdateState>(state))).ToArray()));
        Assert.Equal("データを設定してください", StatusPresentation.DataSummary([]).Title);
    }

    [Fact]
    public void DistributedDataStatesMatchSwift()
    {
        foreach (var row in Rows("downloads"))
        {
            var acquired = row["acquired"]!.GetValue<bool>(); var confirmation = Text(row["confirmation"]);
            var state = StatusPresentation.Distributed(acquired, row["available"]!.GetValue<bool>(), row["failed"]!.GetValue<bool>(), row["busy"]!.GetValue<bool>(),
                confirmation switch { "none" => null, "failed" => false, _ => true });
            Assert.Equal(Value<DataUpdateState>(row["state"]), state);
            Same(row["status"]!, StatusPresentation.Downloaded(state, acquired, confirmation == "adopted"));
        }
    }

    [Fact]
    public void SchoolEventStatesMatchSwift()
    {
        foreach (var row in Rows("events"))
        {
            var flags = row["flags"]!.GetValue<int>(); var extra = row["extra"]!.GetValue<int>(); var evidence = Value<EventSourceEvidence>(row["evidence"]);
            var source = extra == 0 && evidence == EventSourceEvidence.Unknown ? null
                : new EventSourcePresentation("架空の確認結果", (extra & 1) == 1 ? "架空の警告" : null, null, null, null, evidence, (extra & 2) == 2);
            Same(row["status"]!, StatusPresentation.SchoolEvents((flags & 1) == 0, (flags & 2) != 0, (flags & 4) != 0, (flags & 8) != 0, (flags & 16) != 0, source));
        }
    }

    [Fact]
    public void MonitoringWordingMatchesSwift()
    {
        foreach (var row in Rows("monitors"))
        {
            Same(row["current"]!, StatusPresentation.Monitor(Text(row["state"])));
            Same(row["history"]!, StatusPresentation.MonitorHistory(Text(row["state"])));
        }
        foreach (var row in Rows("texts")) Assert.Equal(Text(row["shown"]), StatusPresentation.IncidentText(Text(row["text"])));
        foreach (var row in Rows("durations")) Assert.Equal(Text(row["shown"]), StatusPresentation.Duration(row["seconds"]!.GetValue<double>()));
        foreach (var row in Rows("network")) Same(row["status"]!, StatusPresentation.Network(Value<NetworkPathState>(row["path"])));
    }

    [Fact]
    public void FileCheckProgressAndResultsMatchSwift()
    {
        foreach (var row in Rows("files"))
        {
            var kinds = row["kinds"]!.AsArray().Select(Value<MaterialKind>).ToArray(); var ends = row["ends"]!.AsArray().Select(Text).ToArray();
            // A check either waits as a whole or not at all on Windows, so the files that do not wait are begun one by one.
            var run = new FileCheckRun(kinds, waiting: ends.Contains("WaitingForPrevious"), Now);
            if (ends.Contains("WaitingForPrevious") && ends.Contains("Pending")) continue;
            for (var index = 0; index < kinds.Length; index++)
                if (Enum.TryParse<FileCheckStep>(ends[index], out var step)) run.Report(kinds[index], step);
                else if (Enum.Parse<FileCheckOutcome>(ends[index]) is var outcome && FileCheckRun.IsFinished(outcome)) run.Finish(kinds[index], outcome, Now);
            Assert.Equal(row["finished"]!.GetValue<bool>(), run.Finished);
            Assert.Equal((Text(row["progress"]), row["detail"]?.GetValue<string>(), row["result"]?.GetValue<string>(), Value<StatusTone>(row["tone"])),
                (run.ProgressTitle, run.ProgressDetail, run.ResultMessage, run.ResultTone));
        }
    }

    [Fact]
    public void AFinishedFileCheckKeepsItsAnswer()
    {
        var run = new FileCheckRun([MaterialKind.Changes, MaterialKind.Timetable], waiting: true, Now);
        Assert.Equal([MaterialKind.Timetable, MaterialKind.Changes], run.Kinds);
        run.Begin(); Assert.Equal(FileCheckOutcome.Pending, run.Outcome(MaterialKind.Changes));
        run.Finish(MaterialKind.Timetable, FileCheckOutcome.Unchanged, Now); run.Report(MaterialKind.Timetable, FileCheckStep.Saving);
        run.Finish(MaterialKind.Exam, FileCheckOutcome.Failed, Now); Assert.False(run.Finished);
        run.FinishRemaining(FileCheckOutcome.Cancelled, Now.AddSeconds(5));
        Assert.Equal((FileCheckOutcome.Unchanged, FileCheckOutcome.Cancelled, Now.AddSeconds(5)), (run.Outcome(MaterialKind.Timetable), run.Outcome(MaterialKind.Changes), run.FinishedAt));
        run.Finish(MaterialKind.Changes, FileCheckOutcome.Updated, Now); Assert.Equal(FileCheckOutcome.Cancelled, run.Outcome(MaterialKind.Changes));
        Assert.True(new FileCheckRun([], waiting: false, Now).Finished);
    }
}
