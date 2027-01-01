using System.Security.Cryptography;
using Takupoke.Core;
using Takupoke.Infrastructure.Notifications;
using Takupoke.Infrastructure.Storage;
using Xunit;

namespace Takupoke.Integration.Tests;

public sealed class NotificationCoordinatorTests : IAsyncLifetime
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "takupoke-notification-tests-" + Guid.NewGuid().ToString("N"));
    private readonly Protector _protector = new();
    private sealed class Protector : IKeyProtector, IDisposable
    {
        private readonly EnvelopeCipher _cipher = new(RandomNumberGenerator.GetBytes(32));
        public byte[] Protect(byte[] key) => _cipher.Encrypt(key, "fake-key");
        public byte[] Unprotect(byte[] bytes) => _cipher.Decrypt(bytes, "fake-key");
        public void Dispose() => _cipher.Dispose();
    }
    private sealed class Sink : INotificationSink
    {
        public bool Allowed = true, Accept = true, SettingFailed;
        public int Attempts;
        public List<ScheduleNotice> Targets = [];
        public List<(string Kind, string Fingerprint, int Count)> Sends = [];
        public Action? AfterAccepted;
        public HashSet<(string Kind, string Fingerprint)> Delivered = [];
        public Task<bool> IsAllowedAsync(CancellationToken token) => SettingFailed ? throw new InvalidOperationException() : Task.FromResult(WindowsNotice.Allowed(true, Allowed));
        public Task<bool> ContainsAsync(string kind, string fingerprint, CancellationToken token) => Task.FromResult(Delivered.Contains((kind, WindowsNotice.Tag(fingerprint))));
        public Task<bool> ShowAsync(string kind, string fingerprint, int count, ScheduleNotice target, CancellationToken token)
        {
            Attempts++; Assert.True(count > 0); Sends.Add((kind, fingerprint, count)); Targets.Add(target);
            if (Accept) { Delivered.Add((kind, WindowsNotice.Tag(fingerprint))); AfterAccepted?.Invoke(); }
            return Task.FromResult(Accept);
        }
        public Task ClearAsync(CancellationToken token) { Delivered.Clear(); return Task.CompletedTask; }
        public Task ClearKindAsync(string kind, CancellationToken token) { Delivered.RemoveWhere(p => p.Kind == kind); return Task.CompletedTask; }
    }
    private static readonly DateOnly Today = SchoolDate.InJapan(DateTimeOffset.UtcNow);
    private static readonly UserPreferences Preferences = new() { SelectedClasses = ["3_IT"], NotifyChanges = true, NotifySpecials = true };
    private static ScheduleData Changes(string subject) => new(Changes: [new(Today.ToString("yyyy-MM-dd"), "3_IT", "1", "架空科目", subject, "", "", "", "架空原文", "")]);
    public Task InitializeAsync() => Task.CompletedTask;
    public Task DisposeAsync() { _protector.Dispose(); if (Directory.Exists(_root)) Directory.Delete(_root, true); return Task.CompletedTask; }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task UpdatesWhileUnregisteredAreAnnouncedOnlyForKindsThatStayedEnabled(bool keepChanges)
    {
        await using var store = new SchoolDataStore(_root, _protector);
        var sink = new Sink();
        var coordinator = new NotificationCoordinator(store, sink);
        var files = new Dictionary<MaterialKind, string>
        {
            [MaterialKind.Changes] = "old", [MaterialKind.Exam] = "old", [MaterialKind.ExamReturn] = "old"
        };
        await coordinator.CheckAsync(Changes("架空A"), files, Preferences, Today);
        var disabled = Preferences with { NotifyChanges = keepChanges, NotifySpecials = !keepChanges };
        await coordinator.CheckAsync(Changes("架空A"), files, disabled, Today, registered: false);
        files[MaterialKind.Changes] = files[MaterialKind.Exam] = files[MaterialKind.ExamReturn] = "new";
        var data = Changes("架空B");
        await coordinator.CheckAsync(data, files, disabled, Today, registered: false);
        await coordinator.CheckAsync(data, files, Preferences, Today, registered: false);
        Assert.Empty(sink.Sends);

        await coordinator.CheckAsync(data, files, Preferences, Today);
        Assert.Equal(keepChanges ? 1 : 2, sink.Delivered.Count);
        Assert.All(sink.Delivered, item => Assert.Equal(keepChanges, item.Kind == "changes"));
        files[MaterialKind.Changes] = files[MaterialKind.Exam] = files[MaterialKind.ExamReturn] = "later";
        await coordinator.CheckAsync(Changes("架空C"), files, Preferences, Today);
        Assert.Equal(keepChanges ? 4 : 5, sink.Attempts);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task DisablingNotificationsDuringRegistrationFailureDropsOnlyDisabledPendingKinds(bool keepChanges)
    {
        await using var store = new SchoolDataStore(_root, _protector);
        var sink = new Sink { Accept = false };
        var coordinator = new NotificationCoordinator(store, sink);
        var files = new Dictionary<MaterialKind, string> { [MaterialKind.Exam] = "old", [MaterialKind.ExamReturn] = "old" };
        await coordinator.CheckAsync(Changes("架空A"), files, Preferences, Today);
        files[MaterialKind.Exam] = files[MaterialKind.ExamReturn] = "new";
        var data = Changes("架空B");
        await coordinator.CheckAsync(data, files, Preferences, Today);
        Assert.Equal(3, sink.Attempts);

        var disabled = Preferences with { NotifyChanges = keepChanges, NotifySpecials = !keepChanges };
        await coordinator.CheckAsync(data, files, disabled, Today, registered: false);
        var saved = await store.ReadAsync<NotificationBaseline>(await store.BeginAsync(), "notifications");
        Assert.Equal(keepChanges, saved!.Pending!.ContainsKey("changes"));
        Assert.Equal(!keepChanges, saved.Pending.ContainsKey("exam"));
        Assert.Equal(!keepChanges, saved.Pending.ContainsKey("examReturn"));
        Assert.Equal(3, sink.Attempts);

        sink.Accept = true;
        await coordinator.CheckAsync(data, files, Preferences, Today);
        Assert.Equal(keepChanges ? 1 : 2, sink.Delivered.Count);
        Assert.All(sink.Delivered, item => Assert.Equal(keepChanges, item.Kind == "changes"));
    }

    [Fact]
    public async Task UnreadablePermissionPreservesHistoryAndPendingUntilTheNextCheck()
    {
        await using var store = new SchoolDataStore(_root, _protector);
        var sink = new Sink { Accept = false };
        var coordinator = new NotificationCoordinator(store, sink);
        var files = new Dictionary<MaterialKind, string> { [MaterialKind.Exam] = "a" };
        await coordinator.CheckAsync(new(), files, Preferences, Today);
        files[MaterialKind.Exam] = "b";
        await coordinator.CheckAsync(new(), files, Preferences, Today);
        var tag = Assert.Single(sink.Sends).Fingerprint;
        sink.Delivered.Add(("exam", "earlier")); sink.SettingFailed = true;
        await Assert.ThrowsAsync<InvalidOperationException>(() => coordinator.CheckAsync(new(), files, Preferences, Today));
        Assert.Single(sink.Delivered);
        Assert.Equal(tag, (await store.ReadAsync<NotificationBaseline>(await store.BeginAsync(), "notifications"))!.Pending!["exam"].Fingerprint);
        sink.SettingFailed = false; sink.Accept = true;
        await coordinator.CheckAsync(new(), files, Preferences, Today);
        Assert.Equal([tag, tag], sink.Sends.Select(item => item.Fingerprint));
        Assert.Equal(2, sink.Delivered.Count);
    }

    [Theory]
    [InlineData(MaterialKind.Changes, "changes")]
    [InlineData(MaterialKind.Exam, "exam")]
    [InlineData(MaterialKind.ExamReturn, "examReturn")]
    public async Task FailedUpdatesRetryOncePerFileAcrossRestartAndSkipMutedFiles(MaterialKind material, string kind)
    {
        await using var store = new SchoolDataStore(_root, _protector);
        var sink = new Sink { Accept = false };
        Task Check(string digest, bool enabled = true) => new NotificationCoordinator(store, sink).CheckAsync(new(),
            new Dictionary<MaterialKind, string>(), Preferences with { NotifyChanges = enabled, NotifySpecials = enabled }, Today,
            failedDigests: new Dictionary<MaterialKind, string> { [material] = digest });
        await Check("first"); Assert.Empty(sink.Sends);
        await Check("second");
        Assert.Equal(("unreadable." + kind, "second", 1), Assert.Single(sink.Sends));
        sink.Accept = true;
        await Check("second"); await Check("second");
        Assert.Equal(2, sink.Attempts); Assert.Single(sink.Delivered);
        Assert.All(sink.Targets, target => Assert.Equal(kind, target.Kind));
        await Check("third", false); await Check("third"); Assert.Empty(sink.Delivered);
        await Check("fourth"); Assert.Equal(3, sink.Attempts);
        await new NotificationCoordinator(store, sink).CheckAsync(new(), new Dictionary<MaterialKind, string>(), Preferences, Today,
            availability: new Dictionary<string, NotificationSourceState> { [kind] = NotificationSourceState.Absent });
        await Check("new-selection"); Assert.Equal(3, sink.Attempts);
    }

    [Theory]
    [InlineData("")]
    [InlineData(",\"seenFiles\":\"\",\"seenRows\":\"\"")]
    public void EarlierNotificationRecordsDoNotAnnounceTheSameFile(string fields)
    {
        var json = """{"source":{"digest":"old","parserVersion":1},"specialDigests":{"exam":"old","examReturn":"old"}""";
        var original = DataCodec.Decode<NotificationBaseline>(System.Text.Encoding.UTF8.GetBytes(json + fields + "}"));
        var saved = DataCodec.Decode<NotificationBaseline>(DataCodec.Encode(original));
        var pending = """{"fingerprint":"waiting","count":1""" + (fields.Length == 0 ? "" : ",\"waitingRows\":\"\"") + "}";
        var notice = DataCodec.Decode<PendingNotice>(System.Text.Encoding.UTF8.GetBytes(pending));
        Assert.Equal(new PendingNotice("waiting", 1), DataCodec.Decode<PendingNotice>(DataCodec.Encode(notice)));
        foreach (var kind in new[] { "changes", "exam", "examReturn" })
        {
            NotificationBaseline Compare(string digest) => NotificationDiff.NoteUnreadable(saved, saved, kind,
                NotificationSourceState.Unavailable, digest, null, Preferences.SelectedClasses.ToHashSet(), Today, true);
            Assert.Empty(Compare("old").Pending!);
            Assert.Equal("new", Compare("new").Pending!["unreadable." + kind].Fingerprint);
        }
    }

    [Fact]
    public async Task UpgradeDoesNotAnnounceAFailedSelectionAlreadyOnDisk()
    {
        await using var store = new SchoolDataStore(_root, _protector);
        await store.WriteAsync(await store.BeginAsync(), "notifications",
            new NotificationBaseline(SpecialDigests: new Dictionary<string, string> { ["exam"] = "last-good" }));
        var sink = new Sink(); var coordinator = new NotificationCoordinator(store, sink);
        coordinator.RememberLocalFiles(new Dictionary<MaterialKind, string> { [MaterialKind.Exam] = "already-failed" });
        Task Compare(string file) => coordinator.CheckAsync(new(), new Dictionary<MaterialKind, string>(), Preferences, Today,
            failedDigests: new Dictionary<MaterialKind, string> { [MaterialKind.Exam] = file });
        await Compare("already-failed"); Assert.Empty(sink.Sends);
        await Compare("next"); Assert.Equal("unreadable.exam", Assert.Single(sink.Sends).Kind);
    }

    [Fact]
    public async Task PendingRowsFollowTheDayAndClassAndSurviveOtherReadableFiles()
    {
        await using var store = new SchoolDataStore(_root, _protector);
        var sink = new Sink { Accept = false };
        var files = new Dictionary<MaterialKind, string> { [MaterialKind.Exam] = "exam", [MaterialKind.ExamReturn] = "return" };
        ChangeUnresolvedTargets Row(string original, string grade = "3", int offset = 0) =>
            new(2, Today.AddDays(offset).Iso(), "1", new(Today.SchoolYear(), [grade], PendingScopeReason.UndefinedSchoolYear),
                [], null, original, original);
        async Task Check(string file, ChangeUnresolvedTargets[] rows, string cls = "3_IT", bool personal = false)
        {
            files[MaterialKind.Changes] = file;
            await new NotificationCoordinator(store, sink).CheckAsync(new(Changes: [], PendingChanges: rows, PersonalChanges: new(personal)),
                files, Preferences with { SelectedClasses = [cls] }, Today);
        }
        await Check("a", [Row("架空A")]);
        await Check("b", [Row("架空A"), Row("架空B", "2"), Row("架空C", offset: -1)]);
        await Check("b", [Row("架空B", "2")], "2_IT");
        await Check("b", [Row("架空D")], personal: true);
        Assert.Empty(sink.Sends);
        await Check("c", [Row("架空E")]);
        sink.Accept = true;
        await Check("d", [Row("架空E")]); await Check("e", [Row("架空E")]);
        Assert.Equal(["c", "d"], sink.Sends.Select(item => item.Fingerprint));
        Assert.Equal("unreadable.changes", Assert.Single(sink.Delivered).Kind);
        sink.Accept = false;
        await Check("f", [Row("架空F")]); await Check("f", [Row("架空F")], "2_IT");
        await Check("f", [Row("架空F")]);
        Assert.Equal(3, sink.Attempts);
        Assert.Empty((await store.ReadAsync<NotificationBaseline>(await store.BeginAsync(), "notifications"))!.Pending!);
    }

    [Fact]
    public async Task DifferentWithdrawalsAndReissuedPdfsGetFreshWindowsTags()
    {
        await using var store = new SchoolDataStore(_root, _protector);
        var sink = new Sink(); var coordinator = new NotificationCoordinator(store, sink);
        foreach (var edition in new[] { "A", "", "B", "" })
        {
            var pdf = NotificationDiff.Digest(edition);
            await coordinator.CheckAsync(edition == "" ? new(Changes: []) : Changes("架空科目" + edition),
                new Dictionary<MaterialKind, string> { [MaterialKind.Exam] = pdf, [MaterialKind.ExamReturn] = pdf }, Preferences, Today);
        }
        foreach (var kind in new[] { "changes", "exam", "examReturn" })
            Assert.Equal(3, sink.Delivered.Count(item => item.Kind == kind));
    }

    [Fact]
    public async Task NewDeliveryTagsSurviveAnInterruptionBeforeAcknowledgement()
    {
        var sink = new Sink();
        var files = new Dictionary<MaterialKind, string> { [MaterialKind.Exam] = "first", [MaterialKind.ExamReturn] = "first" };
        await using (var store = new SchoolDataStore(_root, _protector))
        {
            var coordinator = new NotificationCoordinator(store, sink);
            await coordinator.CheckAsync(Changes("架空科目A"), files, Preferences, Today);
            files[MaterialKind.Exam] = files[MaterialKind.ExamReturn] = "second";
            sink.AfterAccepted = () => throw new IOException("fictional interruption");
            await Assert.ThrowsAsync<InvalidOperationException>(() => coordinator.CheckAsync(new(Changes: []), files, Preferences, Today));
            var pending = (await store.ReadAsync<NotificationBaseline>(await store.BeginAsync(), "notifications"))!.Pending!;
            Assert.Equal(3, pending.Count);
            Assert.All(pending, pair =>
            {
                Assert.Contains(sink.Sends, sent => sent.Kind == pair.Key && sent.Fingerprint == pair.Value.Fingerprint);
                Assert.Contains((pair.Key, WindowsNotice.Tag(pair.Value.Fingerprint)), sink.Delivered);
            });
        }
        sink.AfterAccepted = null;
        await using var reopened = new SchoolDataStore(_root, _protector);
        await new NotificationCoordinator(reopened, sink).CheckAsync(new(Changes: []), files, Preferences, Today);
        Assert.Equal(3, sink.Attempts);
        Assert.Empty((await reopened.ReadAsync<NotificationBaseline>(await reopened.BeginAsync(), "notifications"))!.Pending!);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task UnrelatedUpdatesRetainPendingTargetsAndTheSameOsTagAcrossRestart(bool pastDay, bool alreadyAccepted)
    {
        ScheduleData State(string selected, string unrelated) => new(Changes: [
            new(Today.Iso(), "3_IT", "1", "架空変更前A", selected, "", "", "", "", ""),
            new((pastDay ? Today.AddDays(-1) : Today).Iso(), pastDay ? "3_IT" : "2_CN", "2", "架空変更前B", unrelated, "", "", "", "", "")]);
        var sink = new Sink { Accept = false }; string tag;
        await using (var store = new SchoolDataStore(_root, _protector))
        {
            var coordinator = new NotificationCoordinator(store, sink);
            await coordinator.CheckAsync(State("架空A", "架空X"), new Dictionary<MaterialKind, string>(), Preferences, Today);
            await coordinator.CheckAsync(State("架空B", "架空X"), new Dictionary<MaterialKind, string>(), Preferences, Today);
            tag = Assert.Single((await store.ReadAsync<NotificationBaseline>(await store.BeginAsync(), "notifications"))!.Pending!).Value.Fingerprint;
            await coordinator.CheckAsync(State("架空B", "架空Y"), new Dictionary<MaterialKind, string>(), Preferences, Today);
            Assert.Equal(2, sink.Attempts);
            Assert.All(sink.Sends, sent => Assert.Equal(tag, sent.Fingerprint));
        }
        if (alreadyAccepted) sink.Delivered.Add(("changes", WindowsNotice.Tag(tag)));
        sink.Accept = true;
        await using var reopened = new SchoolDataStore(_root, _protector);
        await new NotificationCoordinator(reopened, sink).CheckAsync(State("架空B", "架空Y"), new Dictionary<MaterialKind, string>(), Preferences, Today);
        Assert.Equal(alreadyAccepted ? 2 : 3, sink.Attempts);
        Assert.Contains(("changes", WindowsNotice.Tag(tag)), sink.Delivered);
        Assert.All(sink.Sends, sent => Assert.Equal(tag, sent.Fingerprint));
        Assert.Empty((await reopened.ReadAsync<NotificationBaseline>(await reopened.BeginAsync(), "notifications"))!.Pending!);
    }

    [Fact]
    public async Task FirstImportAndClassSwitchDoNotNotifyButChangedSelectedSlotDoes()
    {
        await using var store = new SchoolDataStore(_root, _protector); var sink = new Sink(); var coordinator = new NotificationCoordinator(store, sink);
        await coordinator.CheckAsync(Changes("架空科目A"), new Dictionary<MaterialKind, string> { [MaterialKind.Exam] = "fake-first" }, Preferences, Today);
        Assert.Equal(0, sink.Attempts);
        await coordinator.CheckAsync(Changes("架空科目A"), new Dictionary<MaterialKind, string>(), Preferences with { SelectedClasses = ["2_CN"] }, Today);
        Assert.Equal(0, sink.Attempts);
        await coordinator.CheckAsync(Changes("架空科目B"), new Dictionary<MaterialKind, string> { [MaterialKind.Exam] = "fake-next" }, Preferences, Today);
        Assert.Equal(2, sink.Attempts);
        await coordinator.CheckAsync(Changes("架空科目B"), new Dictionary<MaterialKind, string>(), Preferences, Today);
        Assert.Equal(2, sink.Attempts);
    }
    [Fact]
    public async Task FailedSendSurvivesStoreRestartAndIsSentOnlyOnce()
    {
        var sink = new Sink { Accept = false };
        await using (var store = new SchoolDataStore(_root, _protector))
        {
            var coordinator = new NotificationCoordinator(store, sink);
            await coordinator.CheckAsync(Changes("架空A"), new Dictionary<MaterialKind, string>(), Preferences, Today);
            await coordinator.CheckAsync(Changes("架空B"), new Dictionary<MaterialKind, string>(), Preferences, Today);
            Assert.Single((await store.ReadAsync<NotificationBaseline>(await store.BeginAsync(), "notifications"))!.Pending!);
        }
        sink.Accept = true;
        await using var reopened = new SchoolDataStore(_root, _protector);
        var retry = new NotificationCoordinator(reopened, sink);
        await retry.CheckAsync(Changes("架空B"), new Dictionary<MaterialKind, string>(), Preferences, Today);
        await retry.CheckAsync(Changes("架空B"), new Dictionary<MaterialKind, string>(), Preferences, Today);
        Assert.Equal(2, sink.Attempts);
        Assert.Empty((await reopened.ReadAsync<NotificationBaseline>(await reopened.BeginAsync(), "notifications"))!.Pending!);
    }
    [Fact]
    public async Task PreviouslyAcceptedOsNoticeIsAcknowledgedWithoutResending()
    {
        await using var store = new SchoolDataStore(_root, _protector); var sink = new Sink();
        await store.WriteAsync(await store.BeginAsync(), "notifications", new NotificationBaseline(Pending: new Dictionary<string, PendingNotice> { ["exam"] = new("fake-accepted", 1) }));
        sink.Delivered.Add(("exam", "fake-accepted"));
        await new NotificationCoordinator(store, sink).CheckAsync(new(), new Dictionary<MaterialKind, string> { [MaterialKind.Exam] = "fake-accepted" }, Preferences, Today);
        Assert.Equal(0, sink.Attempts);
        Assert.Empty((await store.ReadAsync<NotificationBaseline>(await store.BeginAsync(), "notifications"))!.Pending!);
    }
    [Fact]
    public async Task OsPermissionDisabledUpdatesBaselineAndClearsPendingAndDelivered()
    {
        await using var store = new SchoolDataStore(_root, _protector); var sink = new Sink { Allowed = false }; var coordinator = new NotificationCoordinator(store, sink);
        sink.Delivered.Add(("changes", "fake-old"));
        await store.WriteAsync(await store.BeginAsync(), "notifications", new NotificationBaseline(Pending: new Dictionary<string, PendingNotice> { ["changes"] = new("fake-pending", 1) }));
        await coordinator.CheckAsync(Changes("架空A"), new Dictionary<MaterialKind, string>(), Preferences, Today);
        Assert.Empty(sink.Delivered); Assert.Equal(0, sink.Attempts);
        Assert.Empty((await store.ReadAsync<NotificationBaseline>(await store.BeginAsync(), "notifications"))!.Pending!);
        sink.Allowed = true;
        await coordinator.CheckAsync(Changes("架空A"), new Dictionary<MaterialKind, string>(), Preferences, Today);
        Assert.Equal(0, sink.Attempts);
    }
    [Fact]
    public async Task CancellationAfterOsAcceptsDoesNotLeaveNoticePending()
    {
        await using var store = new SchoolDataStore(_root, _protector); var sink = new Sink(); var coordinator = new NotificationCoordinator(store, sink);
        await coordinator.CheckAsync(Changes("架空A"), new Dictionary<MaterialKind, string>(), Preferences, Today);
        using var cancellation = new CancellationTokenSource(); sink.AfterAccepted = cancellation.Cancel;
        await coordinator.CheckAsync(Changes("架空B"), new Dictionary<MaterialKind, string>(), Preferences, Today, cancellation.Token);
        Assert.True(cancellation.IsCancellationRequested);
        Assert.Empty((await store.ReadAsync<NotificationBaseline>(await store.BeginAsync(), "notifications"))!.Pending!);
    }
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task FailedChangeSendIsDiscardedAfterClassSwitchOrTheTargetDayPasses(bool switchClass)
    {
        var sink = new Sink { Accept = false };
        await using (var store = new SchoolDataStore(_root, _protector))
        {
            var coordinator = new NotificationCoordinator(store, sink);
            await coordinator.CheckAsync(Changes("架空A"), new Dictionary<MaterialKind, string>(), Preferences, Today);
            await coordinator.CheckAsync(Changes("架空B"), new Dictionary<MaterialKind, string>(), Preferences, Today);
            Assert.Equal(1, sink.Attempts);
            var pending = (await store.ReadAsync<NotificationBaseline>(await store.BeginAsync(), "notifications"))!.Pending!["changes"];
            var target = Assert.Single(pending.ChangeTargets!);
            Assert.Equal((Today.Iso(), "3_IT", "1"), (target.Date, target.ClassName, target.Period));
        }
        sink.Accept = true;
        await using var reopened = new SchoolDataStore(_root, _protector);
        var retry = new NotificationCoordinator(reopened, sink);
        var preferences = switchClass ? Preferences with { SelectedClasses = ["2_CN"] } : Preferences;
        var day = switchClass ? Today : Today.AddDays(1);
        await retry.CheckAsync(Changes("架空B"), new Dictionary<MaterialKind, string>(), preferences, day);
        Assert.Equal(1, sink.Attempts);
        Assert.Empty(sink.Delivered);
        Assert.Empty((await reopened.ReadAsync<NotificationBaseline>(await reopened.BeginAsync(), "notifications"))!.Pending!);
        // Returning to the original selection also does not turn unchanged data into an update.
        await retry.CheckAsync(Changes("架空B"), new Dictionary<MaterialKind, string>(), Preferences, day);
        Assert.Equal(1, sink.Attempts);
    }
    [Fact]
    public async Task AVisibleChangeIsSentWithItsDaysAndAHiddenOneIsNot()
    {
        await using var store = new SchoolDataStore(_root, _protector); var sink = new Sink(); var coordinator = new NotificationCoordinator(store, sink);
        var digests = new Dictionary<MaterialKind, string> { [MaterialKind.Changes] = new('a', 64) };
        ScheduleData Rows(params (int Offset, string Subject)[] rows) => new(Changes: rows.Select(row =>
            new ScheduleChange(Today.AddDays(row.Offset).Iso(), "3_IT", "1", "架空科目", row.Subject, "", "", "", "架空原文", "")).ToArray());
        Task Check(ScheduleData data) => coordinator.CheckAsync(data, digests, Preferences, Today, international: change => change.AfterSubject == "架空留学生科目", mappingRevision: "rules-1");
        await Check(Rows());
        digests[MaterialKind.Changes] = new('b', 64); await Check(Rows((3, "架空留学生科目")));
        Assert.Equal(0, sink.Attempts);
        digests[MaterialKind.Changes] = new('c', 64); await Check(Rows((3, "架空留学生科目"), (9, "架空A"), (2, "架空B")));
        Assert.Equal(2, Assert.Single(sink.Sends).Count);
        var notice = Assert.Single(sink.Targets);
        Assert.Equal([Today.AddDays(2), Today.AddDays(9)], notice.Days); Assert.Equal(new('c', 64), notice.Document);
        Assert.Equal(ScheduleNotice.SelectionRevision(["3_IT"], false, "rules-1"), notice.Selection);
        Assert.DoesNotContain(notice.Arguments(), pair => pair.Value.Contains("架空") || pair.Value.Contains("3_IT"));
    }
    [Fact]
    public async Task RemovingASpecialMaterialWithdrawsItsDeliveredNotice()
    {
        await using var store = new SchoolDataStore(_root, _protector); var sink = new Sink(); var coordinator = new NotificationCoordinator(store, sink);
        await coordinator.CheckAsync(new(), new Dictionary<MaterialKind, string> { [MaterialKind.Exam] = "fake-1" }, Preferences, Today);
        await coordinator.CheckAsync(new(), new Dictionary<MaterialKind, string> { [MaterialKind.Exam] = "fake-2" }, Preferences, Today);
        Assert.Single(sink.Delivered);
        await coordinator.CheckAsync(new(), new Dictionary<MaterialKind, string>(), Preferences, Today, availability: new Dictionary<string, NotificationSourceState> { ["exam"] = NotificationSourceState.Absent });
        Assert.Empty(sink.Delivered);
        // Selecting a file again starts over without a notice.
        await coordinator.CheckAsync(new(), new Dictionary<MaterialKind, string> { [MaterialKind.Exam] = "fake-3" }, Preferences, Today);
        Assert.Single(sink.Sends);
    }
    [Fact]
    public async Task RetryRecountsOnlyRemainingSelectedSlotsAndUsesTheOriginalOsTag()
    {
        await using var store = new SchoolDataStore(_root, _protector);
        var sink = new Sink { Accept = false }; var coordinator = new NotificationCoordinator(store, sink);
        var classes = Preferences with { SelectedClasses = ["3_IT", "2_CN"] };
        ScheduleData Both(string subject) => Changes(subject) with
        {
            Changes = [Changes(subject).Changes![0], Changes(subject).Changes![0] with { ClassName = "2_CN" }]
        };
        await coordinator.CheckAsync(Both("架空A"), new Dictionary<MaterialKind, string>(), classes, Today);
        await coordinator.CheckAsync(Both("架空B"), new Dictionary<MaterialKind, string>(), classes, Today);
        Assert.Equal(2, Assert.Single(sink.Sends).Count);
        sink.Accept = true;
        await coordinator.CheckAsync(Both("架空B"), new Dictionary<MaterialKind, string>(), Preferences, Today);
        Assert.Equal(1, sink.Sends[1].Count);
        Assert.Equal(sink.Sends[0].Fingerprint, sink.Sends[1].Fingerprint);
        await coordinator.CheckAsync(Both("架空B"), new Dictionary<MaterialKind, string>(), Preferences, Today);
        Assert.Equal(2, sink.Attempts);
    }
    [Fact]
    public async Task LegacyChangeNoticeWithoutTargetsIsDiscardedAndDoesNotBreakNewNotifications()
    {
        await using var store = new SchoolDataStore(_root, _protector);
        var legacy = DataCodec.Decode<NotificationBaseline>("""
            {"pending":{"changes":{"fingerprint":"fake-legacy","count":1}}}
            """u8.ToArray());
        await store.WriteAsync(await store.BeginAsync(), "notifications", legacy);
        var sink = new Sink(); var coordinator = new NotificationCoordinator(store, sink);
        await coordinator.CheckAsync(Changes("架空A"), new Dictionary<MaterialKind, string>(), Preferences, Today);
        Assert.Equal(0, sink.Attempts);
        Assert.Empty((await store.ReadAsync<NotificationBaseline>(await store.BeginAsync(), "notifications"))!.Pending!);
        await coordinator.CheckAsync(Changes("架空B"), new Dictionary<MaterialKind, string>(), Preferences, Today);
        Assert.Equal(1, sink.Attempts);
    }
    [Fact]
    public async Task FailedSpecialPdfNoticeRemainsEligibleAfterClassAndDayChanges()
    {
        await using var store = new SchoolDataStore(_root, _protector);
        var sink = new Sink { Accept = false }; var coordinator = new NotificationCoordinator(store, sink);
        await coordinator.CheckAsync(new(), new Dictionary<MaterialKind, string> { [MaterialKind.Exam] = "fake-first" }, Preferences, Today);
        await coordinator.CheckAsync(new(), new Dictionary<MaterialKind, string> { [MaterialKind.Exam] = "fake-next" }, Preferences, Today);
        Assert.Equal(1, sink.Attempts);
        sink.Accept = true;
        await coordinator.CheckAsync(new(), new Dictionary<MaterialKind, string> { [MaterialKind.Exam] = "fake-next" }, Preferences with { SelectedClasses = [] }, Today.AddDays(1));
        Assert.Equal(2, sink.Attempts);
        Assert.Equal("exam", sink.Sends[1].Kind);
        await coordinator.CheckAsync(new(), new Dictionary<MaterialKind, string> { [MaterialKind.Exam] = "fake-next" }, Preferences, Today.AddDays(1));
        Assert.Equal(2, sink.Attempts);
    }

    [Theory]
    [InlineData("cer")]
    [InlineData("cre")]
    [InlineData("ecr")]
    [InlineData("erc")]
    [InlineData("rce")]
    [InlineData("rec")]
    public async Task PersistedThreeKindPendingSurvivesEveryPartialLoadOrderWithoutStaleDelivery(string order)
    {
        var sink = new Sink { Accept = false };
        var digests = new Dictionary<MaterialKind, string> { [MaterialKind.Exam] = "old-exam", [MaterialKind.ExamReturn] = "old-return" };
        await using (var store = new SchoolDataStore(_root, _protector))
        {
            var coordinator = new NotificationCoordinator(store, sink);
            await coordinator.CheckAsync(Changes("架空A"), digests, Preferences, Today);
            digests[MaterialKind.Exam] = "new-exam"; digests[MaterialKind.ExamReturn] = "new-return";
            await coordinator.CheckAsync(Changes("架空B"), digests, Preferences, Today);
            Assert.Equal(3, (await store.ReadAsync<NotificationBaseline>(await store.BeginAsync(), "notifications"))!.Pending!.Count);
        }
        await using var reopened = new SchoolDataStore(_root, _protector);
        sink = new Sink(); var retry = new NotificationCoordinator(reopened, sink);
        await retry.CheckAsync(new(), new Dictionary<MaterialKind, string>(), Preferences, Today);
        Assert.Equal(0, sink.Attempts);
        Assert.Equal(3, (await reopened.ReadAsync<NotificationBaseline>(await reopened.BeginAsync(), "notifications"))!.Pending!.Count);
        var loaded = new HashSet<char>();
        foreach (var kind in order)
        {
            loaded.Add(kind);
            var available = new Dictionary<MaterialKind, string>();
            if (loaded.Contains('e')) available[MaterialKind.Exam] = "new-exam";
            if (loaded.Contains('r')) available[MaterialKind.ExamReturn] = "new-return";
            await retry.CheckAsync(loaded.Contains('c') ? Changes("架空B") : new(), available, Preferences, Today);
            Assert.Equal(loaded.Count, sink.Attempts);
            Assert.Equal(3 - loaded.Count, (await reopened.ReadAsync<NotificationBaseline>(await reopened.BeginAsync(), "notifications"))!.Pending!.Count);
        }
        await retry.CheckAsync(Changes("架空B"), digests, Preferences, Today);
        Assert.Equal(3, sink.Attempts); Assert.Equal(3, sink.Delivered.Count);
    }
}
