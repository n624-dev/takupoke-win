using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Takupoke.Core;
using Takupoke.Infrastructure.Api;
using Xunit;

namespace Takupoke.Integration.Tests;

public sealed class EventEvidenceParityTests
{
    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);
    private static readonly DateTimeOffset Now = DateTimeOffset.FromUnixTimeSeconds(1_964_000_000);
    private static readonly JsonNode Reference = JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "fixtures", "ios-parity.json")))!["eventSource"]!;
    private static DateTimeOffset? At(JsonNode? node) => node is null ? null : DateTimeOffset.FromUnixTimeSeconds(node.GetValue<long>());
    private static void Same(JsonNode? expected, EventSourcePresentation? actual, string context)
    {
        var value = actual is null ? null : JsonSerializer.SerializeToNode(new { message = actual.Message, warning = actual.Warning, lastMessage = actual.LastSuccessfulMessage,
            lastAt = actual.LastSuccessAt?.ToUnixTimeSeconds(), evidence = actual.Evidence.ToString().ToLowerInvariant(), waiting = actual.UpdateWaiting, official = actual.OfficialSource?.AbsoluteUri, ended = actual.ComparisonEnded }, Web);
        Assert.True(JsonNode.DeepEquals(expected, value), $"{context}\nSwift {expected?.ToJsonString()}\nC# {value?.ToJsonString()}");
    }

    [Fact]
    public void TheDevicesOwnCheckReadsLikeSwift()
    {
        var rows = Reference["device"]!.AsArray(); Assert.NotEmpty(rows);
        foreach (var row in rows)
        {
            var year = row!["year"]!.GetValue<int>();
            var saved = new SavedEvents(Now, new("v1", year, new('a', 64), null, []), null, "sha256-" + new string('b', 64));
            var response = row["response"]?.Deserialize<EventSourceStatus>(Web)?.Validated(year);
            var status = response is null ? null : new SavedEventSourceStatus(At(row["received"])!.Value, response, EventSourceTarget.From(saved), row["previous"]?.Deserialize<EventSourceStatus>(Web));
            var observation = new EventSourceObservation(status, row["failed"]!.GetValue<bool>(), FirstFailureAt: At(row["first"]));
            Same(row["expected"], observation.Present(saved, row["checking"]!.GetValue<bool>(), Now), row.ToJsonString());
        }
    }

    [Fact]
    public void TheWeekdayInstructionIsUsedAndRefusedLikeSwift()
    {
        var rows = Reference["instructions"]!.AsArray(); Assert.Contains(rows, row => row!["weekdays"] is null); Assert.Contains(rows, row => row!["weekdays"] is not null);
        foreach (var row in rows)
        {
            var body = Encoding.UTF8.GetBytes(row!["body"]!.ToJsonString()); int?[]? actual = null;
            try
            {
                var payload = ApiPayloads.Events(body, 2032);
                actual = payload.Project().Select(value => value.ScheduleDay).ToArray();
                // The saved copy is encoded again, so the instruction must survive that.
                Assert.Equal(payload.Project(), Takupoke.Infrastructure.Storage.DataCodec.Decode<EventsPayload>(Takupoke.Infrastructure.Storage.DataCodec.Encode(payload)).Validated(2032).Project());
            }
            // The client reports both as an invalid response.
            catch (Exception error) when (error is JsonException || error is ApiException { Failure: ApiFailure.InvalidResponse }) { }
            Assert.True(JsonNode.DeepEquals(row["weekdays"], JsonSerializer.SerializeToNode(actual)), row.ToJsonString());
        }
    }

    [Fact]
    public void ThePublishersEvidenceIsKeptAndCombinedLikeSwift()
    {
        var sequences = Reference["publisher"]!.AsArray(); Assert.NotEmpty(sequences);
        foreach (var sequence in sequences)
        {
            var publisher = new EventPublisherStatus();
            foreach (var step in sequence!["steps"]!.AsArray())
            {
                var at = At(step!["at"])!.Value;
                var status = FunctionalStatus.Decode(Encoding.UTF8.GetBytes(step["status"]!.ToJsonString()), PublicService.Api);
                publisher.Accept(status, at);
                var device = step["device"]?.GetValue<string>() switch
                {
                    "difference" => new EventSourcePresentation("架空の差異", "架空の差異", null, At(step["deviceAt"]), null, EventSourceEvidence.Differs, true),
                    "result" => new("架空の結果", null, null, At(step["deviceAt"]), null, EventSourceEvidence.Unknown),
                    _ => null
                };
                if (device is not null) device = device with { SourceLink = step["link"]!.GetValue<string>() switch
                { "unspecified" => EventSourceLink.Unspecified, "ended" => EventSourceLink.None, _ => new("https://www.kagawa-nct.ac.jp/fictional/a.pdf", false) } };
                // What another launch reads back from the file.
                var restored = new EventPublisherStatus();
                restored.Restore(Takupoke.Infrastructure.Storage.DataCodec.Decode<PublicEventObservation?[]>(Takupoke.Infrastructure.Storage.DataCodec.Encode(publisher.Archive)));
                foreach (var (year, index) in new[] { (2026, 0), (2032, 1) })
                {
                    Same(step["shown"]![index], publisher.Present(year, "v2", status.Data!.Events!.Find(year, "v2", at), device, at), step.ToJsonString());
                    Assert.Equal(step["recorded"]![index]?.GetValue<string>(), publisher.Recorded(year, "v2")?.DataVersion);
                    Assert.Equal(step["restored"]![index]?.GetValue<string>(), restored.Recorded(year, "v2")?.DataVersion);
                }
            }
        }
    }
}
