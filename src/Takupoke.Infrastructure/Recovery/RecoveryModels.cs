using System.Text.Json.Serialization;
using Takupoke.Core;
using Takupoke.Infrastructure.Parsing;

namespace Takupoke.Infrastructure.Recovery;

public enum RecoveryKind { Timetable, Exam, Return }
public enum RecoveryValueState { Present, Empty, Missing }
public enum RecoveryHeaderAxis { Above, Left }
/// <summary>The three facts of one lesson, always in the printed order of an ordinary timetable cell.</summary>
public enum RecoveryRole { Subject, Teacher, Room }
/// <summary>Fixed: the rows of the cell gave the roles. RoleProposal: printed labels such as 「科目:」 gave them.</summary>
public enum RecoveryBindingMode { Fixed, RoleProposal }

public readonly record struct RecoveryBox(double X, double Y, double Width, double Height)
{
    [JsonIgnore] public double Right => X + Width;
    [JsonIgnore] public double Bottom => Y + Height;
    [JsonIgnore]
    public bool Valid => double.IsFinite(X) && double.IsFinite(Y) && double.IsFinite(Width) && double.IsFinite(Height)
        && double.IsFinite(Right) && double.IsFinite(Bottom) && X >= 0 && Y >= 0 && Width > 0 && Height > 0;
    public bool Contains(RecoveryBox other) => Valid && other.Valid && other.X >= X && other.Y >= Y && other.Right <= Right && other.Bottom <= Bottom;
    public bool OverlapsRows(RecoveryBox other) => Math.Min(Bottom, other.Bottom) > Math.Max(Y, other.Y);
    public bool OverlapsColumns(RecoveryBox other) => Math.Min(Right, other.Right) > Math.Max(X, other.X);
    public static RecoveryBox Of(PdfBox box) => new(box.Left, box.Top, box.Right - box.Left, box.Bottom - box.Top);
    public static RecoveryBox Of(IReadOnlyCollection<PdfGlyph> glyphs)
    {
        if (glyphs.Count == 0) throw new RecoveryException(RecoveryCode.Ambiguous);
        var x = glyphs.Min(g => g.X); var y = glyphs.Min(g => g.Y);
        return new(x, y, glyphs.Max(g => g.X + g.Width) - x, glyphs.Max(g => g.Y + g.Height) - y);
    }
}

/// <summary>Printed text at its position. An empty CellId means a heading, clock or note outside the lesson cells.</summary>
public sealed record RecoverySource(string Id, string CellId, int Page, string Text, RecoveryBox Box, int? SourceLine = null, int? SourceOrder = null);
public sealed record RecoverySlot(string ClassName, string Day, int Period);
public sealed record RecoveryHeaderRegion(int Page, RecoveryBox Box, RecoveryHeaderAxis Axis);
public sealed record RecoveryClockBinding(int Page, RecoveryBox Box, string Day, int SpanStart, int SpanEnd,
    IReadOnlyList<string> PeriodHeaderIds, RecoveryHeaderRegion PeriodRegion, bool CommonScope = false, bool DerivedSpan = false);
public sealed record RecoveryLessonBinding(IReadOnlyList<string> Subject, IReadOnlyList<string> Teacher, IReadOnlyList<string> Room)
{
    public IReadOnlyList<string> Of(RecoveryRole role) => role switch { RecoveryRole.Subject => Subject, RecoveryRole.Teacher => Teacher, _ => Room };
}
public sealed record RecoveryRoleScope(int LessonIndex, RecoveryRole Role, int Page, RecoveryBox Box,
    IReadOnlyList<string> LabelSourceIds, RecoveryHeaderRegion LabelRegion, bool EmptyVerified);
/// <summary>Text outside the independently bounded table; never an ignored lesson cell.</summary>
public sealed record RecoveryAnnotation(int Page, RecoveryBox Box, IReadOnlyList<string> SourceIds, RecoveryBox TableBox);
public sealed record RecoveryRowPiece(string Text, RecoveryBox Box, int? SourceLine, int? SourceOrder)
{
    public static RecoveryRowPiece Of(PdfGlyph glyph) => new(glyph.Text, new(glyph.X, glyph.Y, glyph.Width, glyph.Height), glyph.SourceLine, glyph.SourceOrder);
}
/// <summary>Proof that a cell without labels prints exactly one subject, teacher and room row in that order.</summary>
public sealed record RecoveryRowProof(int Version, IReadOnlyList<string> SourceIds, IReadOnlyList<IReadOnlyList<RecoveryRowPiece>> Rows)
{
    public static bool SingleRow(IReadOnlyList<RecoveryRowPiece> pieces, RecoverySource? source = null)
    {
        if (pieces.Count is 0 or > 256 || pieces.Any(p => !RecoveryText.Single(p.Text) || !p.Box.Valid || p.SourceLine is null or < 0 || p.SourceOrder is null or < 0)
            || pieces.Select(p => p.SourceLine).Distinct().Count() != 1
            || pieces.Zip(pieces.Skip(1)).Any(p => p.First.SourceOrder >= p.Second.SourceOrder || p.First.Box.Right > p.Second.Box.X + 0.1)) return false;
        var ink = pieces.Where(p => !string.IsNullOrWhiteSpace(p.Text)).ToArray();
        if (ink.Length == 0 || ink.Zip(ink.Skip(1)).Any(p => p.Second.Box.X - p.First.Box.X - p.First.Box.Width > Math.Max(p.First.Box.Height, p.Second.Box.Height) * 1.5)) return false;
        if (source is null) return true;
        var left = pieces.Min(p => p.Box.X); var top = pieces.Min(p => p.Box.Y);
        return string.Concat(pieces.Select(p => p.Text)) == source.Text && source.SourceLine == pieces[0].SourceLine && source.SourceOrder == pieces[0].SourceOrder
            && source.Box == new RecoveryBox(left, top, pieces.Max(p => p.Box.Right) - left, pieces.Max(p => p.Box.Bottom) - top);
    }
}
/// <summary>One class served by a physical cell of a split or shared timetable slot.</summary>
public sealed record RecoveryClassPart(string ClassName, IReadOnlyList<string> HeaderIds, RecoveryHeaderRegion Region, double Top, double Bottom);
public sealed record RecoveryCell(string Id, int Page, RecoveryBox Box, IReadOnlyList<RecoverySlot> Slots)
{
    public IReadOnlyList<string> SourceIds { get; init; } = [];
    public IReadOnlyList<RecoveryRole> BlankFields { get; init; } = [];
    public bool ConfirmedEmpty { get; init; }
    public int ParallelCount { get; init; } = 1;
    public IReadOnlyList<string> ClassHeaderIds { get; init; } = [];
    public IReadOnlyList<string> DayHeaderIds { get; init; } = [];
    public IReadOnlyList<string> PeriodHeaderIds { get; init; } = [];
    public IReadOnlyList<RecoveryLessonBinding> LessonBindings { get; init; } = [];
    public RecoveryHeaderRegion? ClassRegion { get; init; }
    public RecoveryHeaderRegion? DayRegion { get; init; }
    public Dictionary<int, RecoveryHeaderRegion> PeriodRegions { get; init; } = [];
    public RecoveryBindingMode BindingMode { get; init; }
    public IReadOnlyList<RecoveryRoleScope> RoleScopes { get; init; } = [];
    public Dictionary<RecoveryRole, string> ParallelSeparators { get; init; } = [];
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<RecoveryClassPart>? ClassParts { get; init; }
    public RecoveryRowProof? OrderedRows { get; init; }
}
/// <summary>
/// The table as printed, with every character assigned to a heading, a lesson cell or a note.
/// Dates are ISO 8601 and weekdays are "1" to "5"; clocks are "HH:mm〜HH:mm" and keyed "day:period" or "day:first-last".
/// </summary>
public sealed record RecoveryDocument(string PdfHash, RecoveryKind Kind, int SchoolYear, string? Term)
{
    // Days is stored in date order. Only the leftmost return column
    // uses the printed clock chart, even when its date is later.
    internal string[] ClockDays()
    {
        var first = Kind == RecoveryKind.Return ? Cells.MinBy(cell => cell.Box.X)?.Slots.FirstOrDefault()?.Day : null;
        return [.. Days.OrderBy(day => day == first ? 0 : 1).ThenBy(day => day, StringComparer.Ordinal)];
    }
    public IReadOnlyList<string> Classes { get; init; } = [];
    public IReadOnlyList<string> Days { get; init; } = [];
    public IReadOnlyList<RecoverySlot> RequiredSlots { get; init; } = [];
    public IReadOnlyList<RecoveryCell> Cells { get; init; } = [];
    public IReadOnlyList<RecoverySource> Sources { get; init; } = [];
    public IReadOnlyList<string> YearEvidence { get; init; } = [];
    public IReadOnlyList<string> TermEvidence { get; init; } = [];
    public Dictionary<string, List<string>> DayEvidence { get; init; } = [];
    public Dictionary<string, List<string>> ClassEvidence { get; init; } = [];
    public Dictionary<int, List<string>> PeriodEvidence { get; init; } = [];
    public Dictionary<string, string> Times { get; init; } = [];
    public IReadOnlyList<string> TimeEvidence { get; init; } = [];
    public IReadOnlyList<string> NormalTimeNoteEvidence { get; init; } = [];
    public Dictionary<string, List<string>> ClockEvidence { get; init; } = [];
    public Dictionary<string, string> SpanTimes { get; init; } = [];
    /// <summary>Consecutive-period clocks printed in the chart, whether or not a cell uses them. Null for a timetable.</summary>
    public IReadOnlyList<string>? ExplicitSpanTimeKeys { get; init; }
    public Dictionary<string, RecoveryClockBinding> ClockBindings { get; init; } = [];
    public Dictionary<string, List<RecoveryClockBinding>> ClockReplicas { get; init; } = [];
    public IReadOnlyList<RecoveryAnnotation> Annotations { get; init; } = [];
    public IReadOnlyList<string> CommonClockEvidence { get; init; } = [];
    public Dictionary<int, RecoveryHeaderRegion> CommonClockRegions { get; init; } = [];
}
public sealed record RecoveryField(RecoveryValueState State, string Value, IReadOnlyList<string> Evidence)
{
    public bool Same(RecoveryField other) => State == other.State && Value == other.Value && Evidence.SequenceEqual(other.Evidence);
}
public sealed record RecoveryLesson(RecoveryField Subject, RecoveryField Teacher, RecoveryField Room,
    IReadOnlyList<string> DateEvidence, IReadOnlyList<string> PeriodEvidence)
{
    [JsonIgnore] public IReadOnlyList<RecoveryField> Fields => [Subject, Teacher, Room];
    public bool Same(RecoveryLesson other) => Fields.Zip(other.Fields).All(p => p.First.Same(p.Second))
        && DateEvidence.SequenceEqual(other.DateEvidence) && PeriodEvidence.SequenceEqual(other.PeriodEvidence);
}
public sealed record RecoveredCell(string CellId, RecoveryValueState State, IReadOnlyList<RecoveryLesson> Lessons);
public sealed record RecoveryMetadata(string Provider, string ModelId, string ModelVersion, string RuntimeVersion, string PromptVersion,
    int SchemaVersion, int ValidatorVersion, string RecoveryVersion)
{
    /// <summary>Only the written rules read the table on Windows; no language model or character recognition takes part.</summary>
    public static RecoveryMetadata Rules { get; } = new("rule", "rules", "4", "4", "1", RecoveryValidator.SchemaVersion, RecoveryValidator.Version, "4");
}
public sealed record RecoveryResult(string PdfHash, RecoveryKind Kind, int SchoolYear, string? Term, IReadOnlyList<RecoveredCell> Cells, RecoveryMetadata Metadata);
/// <summary>What the user confirmed: the hashes of the original file, the result and the table it was read from.</summary>
public sealed record RecoveryAcceptance(string PdfHash, string ResultHash, string ScopeHash, RecoveryMetadata Metadata, DateTimeOffset AcceptedAt);
public sealed record RecoveryAdopted(RecoveryDocument Document, RecoveryResult Result, RecoveryAcceptance Acceptance);

/// <summary>
/// Unresolved: the table is sound, but labels and rows do not decide the roles of a cell. Unverified: the result failed the final check.
/// The later ones concern the material rather than its content.
/// </summary>
public enum RecoveryCode { Unsupported, Ambiguous, Limit, Unresolved, Unverified, Disabled, NeedsAnalysis, SourceChanged, OriginalChanged, DifferentPeriod, NotSaved }
/// <summary>A refusal. The stage is the P number shown to the user, never text from the file.</summary>
public sealed class RecoveryException(RecoveryCode code, string? stage = null) : Exception(Describe(code, stage))
{
    public RecoveryCode Code { get; } = code;
    public string? Stage { get; } = stage;
    private static string Describe(RecoveryCode code, string? stage)
    {
        var place = stage is null ? null : PdfParseException.StageLabel(stage);
        return code switch
        {
            RecoveryCode.Unsupported when place is null => "対応していないPDFの構造です。元のPDFを確認してください。",
            RecoveryCode.Unsupported => $"対応していないPDFの構造です。確認できなかった箇所は{place}（{stage}）です。元のPDFを確認してください。",
            RecoveryCode.Ambiguous when place is null => "資料の内容と位置を安全に確認できませんでした。",
            RecoveryCode.Ambiguous => $"資料の内容と位置を安全に確認できませんでした。確認できなかった箇所は{place}（{stage}）です。",
            RecoveryCode.Limit => "資料の読み取りが処理上限を超えました。元のPDFを確認してください。",
            RecoveryCode.Unresolved => "授業欄の見出しと行の位置だけでは、科目・教員・教室を確定できませんでした。元のPDFを確認してください。",
            RecoveryCode.Unverified => "原文に基づいて結果を確認できませんでした。",
            RecoveryCode.Disabled => "PDFの復旧はオフです。",
            RecoveryCode.NeedsAnalysis => "最新の通常解析の失敗を確認できませんでした。資料を再解析してから復旧を開始してください。",
            RecoveryCode.SourceChanged => "資料の選択や保存状態が変わりました。元のPDFから復旧をやり直してください。",
            RecoveryCode.OriginalChanged => "元のPDFを再確認できませんでした。",
            RecoveryCode.DifferentPeriod => "PDFの年度・学期とアプリの対象期間が一致しません。対象期間の資料を確認してください。",
            _ => "復旧結果を保存できませんでした。確認済みの内容を保持しています。もう一度お試しください。"
        };
    }
    /// <summary>The strict reader's refusals of the shared geometry, expressed as the recovery's.</summary>
    public static RecoveryException From(PdfParseException error) => error.Stage switch
    {
        "limit" => new(RecoveryCode.Limit),
        "P13" or "P20" or "P21" => new(RecoveryCode.Ambiguous, error.Stage),
        _ => new(RecoveryCode.Unsupported, error.Stage)
    };
}

/// <summary>One budget and cancellation for everything that reads or checks a document.</summary>
public sealed class RecoveryWork(CancellationToken token = default)
{
    public const int Maximum = 32_000_000;
    private int _count;
    public CancellationToken Token { get; } = token;
    public void Charge(long amount = 1)
    {
        if (amount < 0 || amount > Maximum - _count) throw new RecoveryException(RecoveryCode.Limit);
        var old = _count; _count += (int)amount;
        if (old == 0 || old / 128 != _count / 128) Token.ThrowIfCancellationRequested();
    }
}
