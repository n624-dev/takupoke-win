using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Takupoke.Core;
using Takupoke.Infrastructure.Materials;
using Takupoke.Infrastructure.Storage;
using Xunit;

namespace Takupoke.Integration.Tests;

/// <summary>Repeats the exporter's corrections of fictional workbooks: open, correct, save, then read a newer version of the same file.</summary>
public sealed class ChangeEditorParityTests
{
    private static readonly JsonArray Cases = JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "fixtures", "ios-parity.json")))!["changeEditor"]!.AsArray();
    private const string Sheet = "xl/worksheets/sheet1.xml";

    [Fact]
    public async Task CorrectionsCarryOverLikeTheOriginalSwiftEditor()
    {
        Assert.NotEmpty(Cases);
        var differences = new System.Collections.Concurrent.ConcurrentQueue<string>();
        await Parallel.ForAsync(0, Cases.Count, new ParallelOptions { MaxDegreeOfParallelism = 4 }, async (index, _) =>
        {
            var found = new List<string>();
            await using (var session = Session.Create(JsonNode.Parse(Cases[index]!.GetValue<string>())!, "case " + index, found)) await session.RunAsync();
            foreach (var difference in found) differences.Enqueue(difference);
        });
        Assert.True(differences.IsEmpty, differences.Count + " differences\n" + string.Join('\n', differences.Take(12)));
    }

    private sealed class Session(JsonNode item, string name, List<string> differences) : IAsyncDisposable
    {
        private readonly string _root = Path.Combine(Path.GetTempPath(), "takupoke-editor-" + Guid.NewGuid());
        private readonly Protector _protector = new();
        private readonly Dictionary<string, string> _known = [];
        private readonly Dictionary<string, string> _scopes = [];
        private readonly HashSet<string> _rescoped = [];
        private readonly int _year = item["schoolYear"]!.GetValue<int>();
        private SchoolDataStore _store = null!;
        private MaterialCoordinator _coordinator = null!;
        private string FilePath => Path.Combine(_root, "完全架空変更.xlsx");

        public static Session Create(JsonNode item, string name, List<string> differences)
        {
            var session = new Session(item, name, differences);
            Directory.CreateDirectory(session._root);
            session._store = new(Path.Combine(session._root, "data"), session._protector);
            session._coordinator = new(session._store, new(new FakeIdentity()));
            return session;
        }
        public async ValueTask DisposeAsync() { await _store.DisposeAsync(); _protector.Dispose(); Directory.Delete(_root, true); }

        public async Task RunAsync()
        {
            var steps = item["steps"]!.AsArray();
            for (var step = 0; step < steps.Count; step++)
            {
                var at = $"{name} step {step} "; var expected = steps[step]!; var correction = expected["correction"]!;
                await File.WriteAllBytesAsync(FilePath, Zip(expected["sheet"]!.GetValue<string>()));
                var read = step == 0 ? await _coordinator.SelectAsync(MaterialKind.Changes, FilePath, _year) : await _coordinator.RefreshAsync(MaterialKind.Changes, _year);
                var failure = read.Parsed ? null : read.Error;
                var code = expected["acquired"]!["error"]?.GetValue<string>();
                var message = code is null ? null : ChangeParseException.MessageFor(Enum.Parse<ChangeErrorCode>(code, true));
                if ((failure is null ? null : System.Text.RegularExpressions.Regex.Replace(failure, "^[0-9]+行目：", "")) != message) differences.Add($"{at}acquired: Swift {code} {message}, C# {failure}");
                ChangeEditorSession session;
                try { session = await _coordinator.OpenChangeEditorAsync(_year); }
                catch (ChangeParseException error) { Compare(at + "open", correction["openError"], Code(error.Code)); continue; }
                if (correction["openError"] is { } refused) { differences.Add($"{at}open: Swift {refused}"); continue; }
                Learn(session.Review.Table.WrittenChanges(_year));
                var acquired = await ResultAsync();
                Compare(at + "acquired.result", Comparable(expected["acquired"]!["result"]), Comparable(acquired));
                var view = session.Review;
                Compare(at + "opened", correction["opened"], View(view, view.Edits));
                Compare(at + "prior", correction["prior"], new JsonObject(view.Conflicts.Order().Select(row => KeyValuePair.Create(row.ToString(), (JsonNode?)new JsonArray(
                    view.Previous.Where(entry => entry.Original == view.Table.Original(row)).Select(entry => view.Table.PriorEdit(entry, row, _year) is { } edit ? Edit(edit) : null).ToArray())))));
                var draft = new ChangeEditorDraft(view, _year);
                draft.ConfirmLayout();
                foreach (var row in draft.Conflicts.ToArray()) draft.KeepRow(row);
                foreach (var row in draft.EditedRows) draft.Reset(row);
                foreach (var pair in correction["entered"]!["edits"]!.AsObject())
                {
                    var row = int.Parse(pair.Key); var edit = Edit(pair.Value!);
                    foreach (var (column, value) in edit.Values) draft.SetValue(row, column, value);
                    // The Swift exporter can set derive directly after choosing the printed weekday for a formula.
                    if (edit.KeepPrintedWeekday) draft.SetWeekday(row, false);
                    if (edit.DeriveWeekday && edit.KeepPrintedWeekday) draft.Set(row, draft.Edit(row) with { DeriveWeekday = true });
                    else if (edit.DeriveWeekday) draft.SetWeekday(row, true);
                    if (edit.Excluded) draft.SetExcluded(row, true);
                }
                Assert.True(await draft.VerifyAsync(default));
                view = draft.Reviewed;
                var edits = draft.Edits;
                var entered = View(view, edits, draft.Verification);
                foreach (var key in entered.Select(pair => pair.Key).Except(correction["entered"]!.AsObject().Select(pair => pair.Key)).ToArray()) entered.Remove(key);
                Compare(at + "entered", correction["entered"], entered);
                string? saved = null;
                try { await _coordinator.SaveChangeEditsAsync(session, view, edits, _year); }
                catch (ChangeParseException error) { saved = Code(error.Code); }
                Compare(at + "saved.error", correction["saved"]!["error"], saved);
                var result = await ResultAsync();
                Compare(at + "saved.result", Comparable(correction["saved"]!["result"]), Comparable(result));
            }
        }

        private byte[] Zip(string sheet)
        {
            using var stream = new MemoryStream();
            using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, true))
                foreach (var (path, text) in item["parts"]!.AsObject().Select(pair => (pair.Key, pair.Value!.GetValue<string>())).Append((Sheet, sheet)))
                {
                    // The same text must give the same file.
                    var entry = zip.CreateEntry(path); entry.LastWriteTime = new(2032, 4, 1, 0, 0, 0, TimeSpan.Zero);
                    using var writer = new StreamWriter(entry.Open(), new UTF8Encoding(false)); writer.Write(text);
                }
            return stream.ToArray();
        }

        private void Learn(IEnumerable<ScheduleChange>? rows)
        {
            foreach (var row in rows ?? [])
            {
                var label = Label(row); var scope = string.Join(',', row.SourceClasses.Order(StringComparer.Ordinal));
                _known[NotificationDiff.Fingerprint(row).Fingerprint] = label;
                if (_scopes.TryAdd(label, scope)) continue;
                if (_scopes[label] != scope) _rescoped.Add(label);
            }
        }
        /// <summary>
        /// The iOS app also takes a row as new when only its other target classes changed. Here such a row stays the same
        /// change for the class, so rows that differ in nothing else are left out of the comparison of notice evidence.
        /// </summary>
        private JsonNode? Comparable(JsonNode? result)
        {
            if (result?["evidence"] is not JsonObject evidence) return result;
            foreach (var key in new[] { "personal", "protected", "exclusions" })
                evidence[key] = Array(evidence[key]!.AsArray().Select(label => label!.GetValue<string>()).Where(label => !_rescoped.Contains(label)));
            foreach (var label in _rescoped) evidence["originals"]!.AsObject().Remove(label);
            return result;
        }
        private static string Label(ScheduleChange row) => string.Join('|', row.ChangeDate, row.DisplayClassName, ScheduleChange.NotificationPeriod(row.Period), row.BeforeSubject,
            row.AfterSubject, row.Teacher, row.Room, row.Note, row.KindLabel, row.NotificationOccurrence?.ToString() ?? "");
        private JsonArray Labels(IEnumerable<string>? prints) => Array((prints ?? []).Select(print => _known.GetValueOrDefault(print) ?? "unknown").Order(StringComparer.Ordinal));
        private static JsonArray Array<T>(IEnumerable<T> values) => new(values.Select(value => (JsonNode?)JsonSerializer.SerializeToNode(value)).ToArray());
        private static string Code(ChangeErrorCode code) => code.ToString();

        private async Task<JsonNode?> ResultAsync()
        {
            if (await _store.ReadAsync<MaterialAnalysis>(await _store.BeginAsync(), "analysis.Changes") is not { } analysis) return null;
            Learn(analysis.Changes); Learn(analysis.RetainedChanges?.SelectMany(edition => edition.Records));
            return new JsonObject
            {
                ["records"] = new JsonArray(analysis.Changes!.Select(row => (JsonNode)new JsonObject
                {
                    ["changeDate"] = row.ChangeDate, ["className"] = row.ClassName, ["period"] = row.Period, ["beforeSubject"] = row.BeforeSubject, ["afterSubject"] = row.AfterSubject,
                    ["teacher"] = row.Teacher, ["room"] = row.Room, ["note"] = row.Note, ["rawText"] = row.RawText, ["canonicalText"] = row.CanonicalText, ["sourceRow"] = row.SourceRow,
                    ["personal"] = Array(new[] { row.PersonallyEdited, row.PersonalReason, row.PersonalUpdate }), ["reason"] = row.Reason, ["updated"] = row.Updated?.Display, ["original"] = row.OriginalForDisplay
                }).ToArray()),
                ["pending"] = new JsonArray((analysis.UnresolvedChanges ?? []).Select(row => (JsonNode)new JsonObject { ["row"] = row.SourceRow, ["original"] = row.Original }).ToArray()),
                ["retained"] = new JsonArray((analysis.RetainedChanges ?? []).Select(edition => (JsonNode)new JsonArray(edition.Records.Select(row =>
                    (JsonNode)Array(new[] { Label(row), string.Join(',', row.RetainedPeriods ?? []) })).ToArray())).ToArray()),
                ["undone"] = Labels(analysis.UndoneChanges),
                ["evidence"] = analysis.NoticeEvidence is not { } evidence ? null : new JsonObject
                {
                    ["personal"] = Labels(evidence.PersonalResults), ["protected"] = Labels(evidence.ProtectedPreviousResults), ["exclusions"] = Labels(evidence.VerifiedExclusions),
                    ["originals"] = new JsonObject(evidence.VerifiedOriginals.Select(pair => KeyValuePair.Create(_known[pair.Key], (JsonNode?)_known[pair.Value])))
                }
            };
        }

        private static JsonNode Edit(ChangeRowEdit edit) => new JsonObject
        {
            ["values"] = new JsonObject(edit.Values.Select(pair => KeyValuePair.Create(pair.Key.ToString(), (JsonNode?)pair.Value))), ["excluded"] = edit.Excluded, ["derive"] = edit.DeriveWeekday, ["keep"] = edit.KeepPrintedWeekday
        };
        private static ChangeRowEdit Edit(JsonNode edit) => new()
        {
            Values = edit["values"]!.AsObject().ToDictionary(pair => int.Parse(pair.Key), pair => pair.Value!.GetValue<string>()), Excluded = edit["excluded"]!.GetValue<bool>(),
            DeriveWeekday = edit["derive"]!.GetValue<bool>(), KeepPrintedWeekday = edit["keep"]!.GetValue<bool>()
        };
        private static JsonNode Group(ChangeIssueGroup group) => new JsonObject
        {
            ["id"] = group.Id, ["rows"] = Array(group.Rows), ["printed"] = group.Printed, ["formula"] = group.Formula, ["blank"] = group.BlankField, ["saved"] = group.SavedValue,
            ["carryover"] = group.Carryover is null ? null : group.OffersPriorExclusion
        };
        private JsonObject View(ChangeWorkbookReview view, IReadOnlyDictionary<int, ChangeRowEdit> edits, ChangeVerification? verified = null)
        {
            var check = verified ?? ChangeVerification.Evaluate(view, edits, view.Conflicts, _year);
            return new()
            {
                ["headers"] = Array(view.Table.Headers), ["original"] = Array(view.Layout.Original), ["headerRow"] = view.Layout.HeaderRow, ["width"] = view.Layout.PhysicalWidth,
                ["confirm"] = view.RequiresLayoutConfirmation, ["rows"] = Array(view.Table.RowIds()), ["conflicts"] = Array(view.Conflicts.Order()),
                ["edits"] = new JsonObject(edits.Select(pair => KeyValuePair.Create(pair.Key.ToString(), (JsonNode?)Edit(pair.Value)))),
                ["previous"] = new JsonArray(view.Previous.Select(entry => (JsonNode)new JsonObject
                {
                    ["row"] = entry.Row, ["edit"] = Edit(entry.Edit), ["shown"] = Array(entry.Original.Values.Select((_, column) => entry.DisplayValue(column, false))),
                    ["entered"] = new JsonObject(entry.Edit.Values.Keys.Select(column => KeyValuePair.Create(column.ToString(), (JsonNode?)entry.DisplayValue(column, true))))
                }).ToArray()),
                ["summaries"] = Array(view.Table.RowIds().Select(row => view.Table.Summary(row, edits.GetValueOrDefault(row) ?? ChangeRowEdit.None, _year))),
                ["issues"] = new JsonObject(check.Issues.Select(pair => KeyValuePair.Create(pair.Key.ToString(), (JsonNode?)new JsonArray(pair.Value.Select(issue =>
                    (JsonNode)Array(new[] { Code(issue.Code), issue.Column?.ToString() ?? "", issue.CompetingColumn?.ToString() ?? "" })).ToArray())))),
                ["groups"] = new JsonArray(check.Groups.Select(Group).ToArray()), ["saved"] = new JsonArray(check.SavedGroups.Select(Group).ToArray()), ["suggested"] = Array(check.Suggestions?.Rows ?? []),
                ["viable"] = check.Viable, ["count"] = check.RecordCount, ["failed"] = check.Error is not null, ["pendingRows"] = check.PendingTargetRows
            };
        }

        /// <summary>Names of codes are written differently on both sides, so letter case is ignored.</summary>
        private void Compare(string at, JsonNode? expected, JsonNode? actual)
        {
            if (expected is JsonObject left && actual is JsonObject right)
                foreach (var key in left.Select(pair => pair.Key).Union(right.Select(pair => pair.Key)))
                    if (left.ContainsKey(key) && right.ContainsKey(key)) Compare(at + "." + key, left[key], right[key]); else differences.Add($"{at}.{key}: only in {(left.ContainsKey(key) ? "Swift" : "C#")} {(left[key] ?? right[key])?.ToJsonString(Readable)}");
            else if (expected is JsonArray first && actual is JsonArray second && first.Count == second.Count)
                for (var index = 0; index < first.Count; index++) Compare($"{at}[{index}]", first[index], second[index]);
            else if (!string.Equals(expected?.ToJsonString(Readable), actual?.ToJsonString(Readable), StringComparison.OrdinalIgnoreCase))
                differences.Add($"{at}: Swift {expected?.ToJsonString(Readable) ?? "null"}, C# {actual?.ToJsonString(Readable) ?? "null"}");
        }
        private static readonly JsonSerializerOptions Readable = new() { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
    }
    private sealed class FakeIdentity : IFileIdentityProvider { public string Identity(FileStream stream) => "fictional-owned-file"; }
    private sealed class Protector : IKeyProtector, IDisposable
    {
        private readonly EnvelopeCipher _cipher = new(RandomNumberGenerator.GetBytes(32));
        public byte[] Protect(byte[] key) => _cipher.Encrypt(key, "fictional-key");
        public byte[] Unprotect(byte[] bytes) => _cipher.Decrypt(bytes, "fictional-key");
        public void Dispose() => _cipher.Dispose();
    }
}
