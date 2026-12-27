namespace Takupoke.Core;

public enum FileCheckStep { Acquiring, CheckingDigest, Parsing, Saving }
public enum FileCheckOutcome { Pending, WaitingForPrevious, Running, Unchanged, Reanalyzed, Updated, Failed, Cancelled, Replaced, TimedOut }

/// <summary>One user-requested update check of the selected timetable files. It keeps its own progress and
/// result, so a later automatic check or another operation never rewrites them.</summary>
public sealed class FileCheckRun
{
    private readonly Dictionary<MaterialKind, FileCheckOutcome> _outcomes;
    private readonly Dictionary<MaterialKind, FileCheckStep> _steps = [];
    /// <summary>In the order the files are listed on the page.</summary>
    public IReadOnlyList<MaterialKind> Kinds { get; }
    public DateTimeOffset? FinishedAt { get; private set; }
    public bool Finished => FinishedAt is not null;

    /// <param name="waiting">An earlier operation must finish before this check can start.</param>
    public FileCheckRun(IEnumerable<MaterialKind> kinds, bool waiting, DateTimeOffset startedAt)
    {
        Kinds = kinds.Distinct().Order().ToArray();
        _outcomes = Kinds.ToDictionary(kind => kind, _ => waiting ? FileCheckOutcome.WaitingForPrevious : FileCheckOutcome.Pending);
        if (Kinds.Count == 0) FinishedAt = startedAt;
    }

    public static bool IsFinished(FileCheckOutcome outcome) =>
        outcome is not (FileCheckOutcome.Pending or FileCheckOutcome.WaitingForPrevious or FileCheckOutcome.Running);
    private static bool IsChecked(FileCheckOutcome outcome) =>
        outcome is FileCheckOutcome.Unchanged or FileCheckOutcome.Reanalyzed or FileCheckOutcome.Updated;
    // While a retry is due the last attempt failed, but the request has no final answer yet.
    private readonly HashSet<MaterialKind> _retrying = [];
    public bool AwaitingRetry(MaterialKind kind) => _retrying.Contains(kind);
    public void AwaitRetry(MaterialKind kind) => _retrying.Add(kind);
    public FileCheckOutcome Outcome(MaterialKind kind) => _retrying.Contains(kind) ? FileCheckOutcome.Failed : _outcomes.GetValueOrDefault(kind);
    public int CompletedCount => Kinds.Count(kind => IsFinished(_outcomes[kind]));

    /// <summary>The earlier operation ended and this check can start.</summary>
    public void Begin()
    {
        foreach (var kind in Kinds) if (Outcome(kind) == FileCheckOutcome.WaitingForPrevious) _outcomes[kind] = FileCheckOutcome.Pending;
    }
    public void Report(MaterialKind kind, FileCheckStep step)
    {
        if (Finished || !_outcomes.TryGetValue(kind, out var outcome) || IsFinished(outcome)) return;
        _retrying.Remove(kind);
        _outcomes[kind] = FileCheckOutcome.Running; _steps[kind] = step;
    }
    public void Finish(MaterialKind kind, FileCheckOutcome outcome, DateTimeOffset at)
    {
        if (Finished || !_outcomes.TryGetValue(kind, out var current) || IsFinished(current) || !IsFinished(outcome)) return;
        _retrying.Remove(kind);
        _outcomes[kind] = outcome;
        if (Kinds.All(item => IsFinished(_outcomes[item]))) FinishedAt = at;
    }
    /// <summary>Files without an answer end the same way, so the check never waits forever.</summary>
    public void FinishRemaining(FileCheckOutcome outcome, DateTimeOffset at)
    {
        foreach (var kind in Kinds) Finish(kind, outcome, at);
    }

    public static string Title(MaterialKind kind) => kind switch
    {
        MaterialKind.Timetable => Tr("通常時間割"), MaterialKind.Changes => Tr("時間割変更"), MaterialKind.Exam => Tr("試験時間割"), _ => Tr("試験返却時間割")
    };
    private static string List(IEnumerable<MaterialKind> kinds) => string.Join(Tr("、"), kinds.Select(Title));
    private MaterialKind[] Of(FileCheckOutcome outcome) => Kinds.Where(kind => _outcomes[kind] == outcome).ToArray();

    public string StepTitle(MaterialKind kind) => _steps[kind] switch
    {
        FileCheckStep.Acquiring => Trf($"{Title(kind)}を取得中"),
        FileCheckStep.CheckingDigest => Trf($"{Title(kind)}の変更を確認中"),
        FileCheckStep.Parsing => Trf($"{Title(kind)}を読み取り中"),
        _ => Trf($"{Title(kind)}を保存中")
    };

    public string ProgressTitle => Trf($"更新を確認中 — {CompletedCount}/{Kinds.Count}ファイル完了");
    /// <summary>The files being worked on and their step, or the files that wait for an earlier operation.</summary>
    public string? ProgressDetail
    {
        get
        {
            var lines = Of(FileCheckOutcome.Running).Select(StepTitle).ToList();
            if (Of(FileCheckOutcome.WaitingForPrevious) is { Length: > 0 } waiting) lines.Add(Trf($"{List(waiting)}は前の処理の終了を待っています。"));
            return lines.Count == 0 ? null : string.Join("\n", lines);
        }
    }

    /// <summary>The finished check's answer in one or two sentences, also when nothing changed.</summary>
    public string? ResultMessage
    {
        get
        {
            if (!Finished || Kinds.Count == 0) return null;
            if (Of(FileCheckOutcome.Cancelled).Length > 0)
                return Trf($"更新確認を中止しました。{Kinds.Count(kind => IsChecked(Outcome(kind)))}/{Kinds.Count}ファイルの確認が完了しています。");
            int updated = Of(FileCheckOutcome.Updated).Length, reanalyzed = Of(FileCheckOutcome.Reanalyzed).Length, unchanged = Of(FileCheckOutcome.Unchanged).Length;
            var failed = Of(FileCheckOutcome.Failed); var replaced = Of(FileCheckOutcome.Replaced);
            var text = new List<string>();
            if (updated > 0) text.Add(Trf($"{updated}ファイルを更新しました。"));
            if (reanalyzed > 0) text.Add(Trf($"{reanalyzed}ファイルは変更がなく、解析結果を更新しました。"));
            if (unchanged > 0) text.Add(text.Count == 0 && failed.Length == 0
                ? Trf($"{unchanged}ファイルを確認しました。変更はありません。") : Trf($"ほか{unchanged}ファイルに変更はありません。"));
            if (failed.Length > 0) text.Add(Trf($"{List(failed)}は確認できませんでした。"));
            if (Of(FileCheckOutcome.TimedOut) is { Length: > 0 } expired) text.Add(Trf($"{List(expired)}の確認が時間切れになりました。"));
            if (replaced.Length > 0) text.Add(Trf($"{List(replaced)}は選び直したため、確認を取りやめました。"));
            return string.Join(IsEnglish ? " " : "", text);
        }
    }
    public StatusTone ResultTone => Of(FileCheckOutcome.Failed).Length + Of(FileCheckOutcome.TimedOut).Length > 0 ? StatusTone.Attention
        : Of(FileCheckOutcome.Cancelled).Length + Of(FileCheckOutcome.Replaced).Length > 0 ? StatusTone.Neutral : StatusTone.Good;
}
