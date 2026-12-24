using Takupoke.Core;
using Takupoke.Infrastructure.Parsing;

namespace Takupoke.Infrastructure.Recovery;

/// <summary>A checked result the user has not confirmed yet.</summary>
public sealed record RecoveryPreview(string OriginalId, MaterialKind Kind, string SourceDigest, RecoveryDocument Document, RecoveryResult Result);

/// <summary>Reads a refused PDF again on this PC. No network, language model or character recognition takes part.</summary>
public static class RecoveryRules
{
    public static RecoveryKind KindOf(MaterialKind kind) => kind switch
    {
        MaterialKind.Timetable => RecoveryKind.Timetable, MaterialKind.Exam => RecoveryKind.Exam, MaterialKind.ExamReturn => RecoveryKind.Return,
        _ => throw new ArgumentOutOfRangeException(nameof(kind))
    };
    public static (RecoveryDocument Document, RecoveryResult Result) Read(byte[] bytes, MaterialKind kind, string digest, CancellationToken token = default) =>
        Recover(PdfPigLayoutReader.Read(bytes, kind, token, keepSpaces: true), KindOf(kind), digest, token);
    public static (RecoveryDocument Document, RecoveryResult Result) Recover(IReadOnlyList<PdfPageLayout> pages, RecoveryKind kind, string digest, CancellationToken token = default)
    {
        var document = RecoveryDocumentBuilder.Build(pages, kind, digest, token);
        var work = new RecoveryWork(token); var index = new RecoverySourceIndex(document.Sources, work);
        RecoveredCell[] cells = [.. document.Cells.Select(cell => cell.ConfirmedEmpty ? new RecoveredCell(cell.Id, RecoveryValueState.Empty, [])
            : Lessons(cell, index, work) is { } lessons ? new(cell.Id, RecoveryValueState.Present, lessons) : throw new RecoveryException(RecoveryCode.Unresolved, "P17"))];
        var result = new RecoveryResult(digest, kind, document.SchoolYear, document.Term, cells, RecoveryMetadata.Rules);
        return RecoveryValidator.Validate(document, result, work).Count == 0 ? (document, result) : throw new RecoveryException(RecoveryCode.Unverified);
    }
    private static IReadOnlyList<RecoveryLesson>? Lessons(RecoveryCell cell, RecoverySourceIndex index, RecoveryWork work)
    {
        work.Charge(cell.SourceIds.Count + 1);
        if (cell.ParallelCount is < 1 or > 4) return null;
        var bindings = cell.BindingMode == RecoveryBindingMode.Fixed ? cell.LessonBindings : Assign(cell, index, work);
        if (bindings is null || bindings.Count != cell.ParallelCount) return null;
        var lessons = new List<RecoveryLesson>();
        foreach (var binding in bindings)
        {
            var fields = new List<RecoveryField>();
            foreach (var role in RecoveryText.Roles)
            {
                var ids = binding.Of(role);
                if (ids.Count == 0)
                {
                    if (role == RecoveryRole.Subject || !cell.BlankFields.Contains(role)) return null;
                    fields.Add(new(RecoveryValueState.Empty, "", []));
                }
                else if (index.Original(ids) is { } text) fields.Add(new(RecoveryValueState.Present, text, ids));
                else return null;
            }
            lessons.Add(new(fields[0], fields[1], fields[2], cell.DayHeaderIds, cell.PeriodHeaderIds));
        }
        return lessons;
    }
    /// <summary>Every row belongs to exactly one printed label's area.</summary>
    private static IReadOnlyList<RecoveryLessonBinding>? Assign(RecoveryCell cell, RecoverySourceIndex index, RecoveryWork work)
    {
        var labels = cell.RoleScopes.SelectMany(s => s.LabelSourceIds).ToHashSet();
        RecoverySource[] body = [.. index.OfCell(cell.Id).Where(s => !labels.Contains(s.Id))]; work.Charge(body.Length * (cell.RoleScopes.Count + 1L));
        if (cell.RoleScopes.Count != cell.ParallelCount * 3 || body.Any(s => cell.RoleScopes.Count(scope => scope.Page == s.Page && scope.Box.Contains(s.Box)) != 1)) return null;
        var bindings = new List<RecoveryLessonBinding>();
        for (var lesson = 0; lesson < cell.ParallelCount; lesson++)
        {
            var ids = new List<string[]>();
            foreach (var role in RecoveryText.Roles)
            {
                RecoveryRoleScope[] scopes = [.. cell.RoleScopes.Where(s => s.LessonIndex == lesson && s.Role == role)];
                if (scopes.Length != 1) return null;
                ids.Add([.. body.Where(s => scopes[0].Box.Contains(s.Box)).Select(s => s.Id)]);
                if (ids[^1].Length == 0 && (role == RecoveryRole.Subject || !scopes[0].EmptyVerified)) return null;
            }
            bindings.Add(new(ids[0], ids[1], ids[2]));
        }
        return bindings;
    }
}
