namespace Takupoke.Core;

/// <summary>The link a countdown notice opens. It names an item on this PC and carries nothing readable about it.</summary>
public static class CountdownLink
{
    public static Uri For(Guid id, string targetKey) => new("jp.n624.takupoke.win://countdown/" + id.ToString("D") + "/" + Target(targetKey));
    /// <summary>The automatic display can have reserved notices for several exams, so the exam is part of the link.</summary>
    public static bool TryRead(Uri uri, out Guid id, out string target)
    {
        id = default; target = "";
        if (uri is not { IsAbsoluteUri: true, Scheme: "jp.n624.takupoke.win", Host: "countdown", Query: "", Fragment: "", UserInfo: "" }) return false;
        var parts = uri.AbsolutePath.Split('/');
        if (parts.Length != 3 || parts[0].Length != 0 || !Guid.TryParseExact(parts[1], "D", out id)
            || parts[2].Length != 32 || !parts[2].All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f')) return false;
        target = parts[2];
        return true;
    }
    public static bool Opens(this CountdownCard card, Guid id, string target) => card.Id == id && Target(card.TargetKey) == target;
    private static string Target(string key) => CountdownText.Digest([key])[..32];
}
