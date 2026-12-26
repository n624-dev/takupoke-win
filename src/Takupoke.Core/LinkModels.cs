using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Takupoke.Core;

public enum LinkOpeningMode { InApp, External }
public sealed record LinkItem(string Id, string CategoryId, string Label, string Href, string Color,
    bool Visible, int SortOrder, bool Recommended, int RecommendationOrder, IReadOnlyList<string> SearchAliases, string SearchTerms)
{
    /// <summary>A color added after this version is shown in gray. The list itself keeps the received value.</summary>
    public string DisplayColor() => LinksPayload.Colors.Contains(Color) ? Color : "gray";
}
public sealed record LinkCategory(string Id, string Label, int SortOrder, IReadOnlyList<LinkItem> Buttons);
public sealed record LinksPayload(string Version, string LinksVersion, IReadOnlyList<LinkCategory> Categories)
{
    public static IReadOnlySet<string> Colors { get; } = new HashSet<string>
    { "sky", "blue", "emerald", "green", "amber", "yellow", "orange", "rose", "red", "indigo", "purple", "pink", "teal", "slate", "gray" };
    [System.Text.Json.Serialization.JsonIgnore]
    public IEnumerable<LinkItem> Items => Categories.SelectMany(c => c.Buttons);
    public LinksPayload Validated()
    {
        bool Id(string? value) => value is not null && Regex.IsMatch(value, "^[A-Za-z0-9_-]{1,100}$");
        bool Text(string? value, int length) => value is not null && value.Length is > 0 && value.Length <= length && value.Trim() == value;
        if (Version != "v1" || LinksVersion is null || !Regex.IsMatch(LinksVersion, "^sha256-[a-f0-9]{64}$") || Categories is null || Categories.Count is < 1 or > 100
            || Categories.Any(c => c is null || c.Buttons is null || c.Buttons.Any(i => i is null))
            || Categories.Select(c => c.Id).Distinct().Count() != Categories.Count || Items.Count() > 800 || Items.Select(i => i.Id).Distinct().Count() != Items.Count())
            throw new InvalidDataException("一覧のデータを確認できませんでした。");
        foreach (var category in Categories)
        {
            if (!Id(category.Id) || !Text(category.Label, 80)) throw new InvalidDataException("一覧のカテゴリを確認できませんでした。");
            foreach (var item in category.Buttons)
                if (!Id(item.Id) || item.CategoryId != category.Id || !Text(item.Label, 80) || item.Href is null || !ValidUrl(item.Href) || string.IsNullOrWhiteSpace(item.Color)
                    || item.SearchAliases is null || item.SearchAliases.Count > 20 || item.SearchAliases.Any(a => !Text(a, 80)) || item.SearchTerms is null || item.SearchTerms.Length is < 1 or > 5000)
                    throw new InvalidDataException("一覧のリンクを確認できませんでした。");
        }
        return this;
    }
    public static bool ValidUrl(string value)
    {
        if (Encoding.UTF8.GetByteCount(value) > 2048 || value.Any(c => char.IsWhiteSpace(c) || char.IsControl(c) || c == '\\')
            || !Uri.TryCreate(value, UriKind.Absolute, out var uri)) return false;
        return uri.Scheme == "jrshikoku" || uri.Scheme == "https" && value.StartsWith("https://", StringComparison.OrdinalIgnoreCase)
            && uri.Host.Length > 0 && uri.UserInfo.Length == 0;
    }
    public IEnumerable<LinkItem> Recommendations(IReadOnlySet<string> hidden) => Items.Where(i => i.Visible && i.Recommended && !hidden.Contains(i.Id))
        .OrderBy(i => i.RecommendationOrder).ThenBy(i => i.SortOrder).ThenBy(i => i.Label, StringComparer.Create(CultureInfo.GetCultureInfo("ja-JP"), false));
    public IEnumerable<LinkItem> Search(string query, IReadOnlySet<string> hidden)
    {
        var normalized = LinkSearch.Normalize(query);
        return Items.Where(i => i.Visible && !hidden.Contains(i.Id))
            .Select(i => (Item: i, Score: LinkSearch.Score(i, normalized))).Where(pair => pair.Score >= 0)
            .OrderByDescending(pair => pair.Score).Select(pair => pair.Item);
    }
}

public sealed record UserPreferences
{
    public string[] SelectedClasses { get; init; } = [];
    public string[] ChangeClasses { get; init; } = [];
    public bool International { get; init; }
    public bool IncludesChanges { get; init; } = true;
    public ChangeRange ChangeRange { get; init; } = ChangeRange.Today;
    public string? DefaultSchoolYear { get; init; }
    public string[] TimetableAnalysisClasses { get; init; } = [];
    public string[] ChangeAnalysisClasses { get; init; } = [];
    public int TimetableAnalysisWeekday { get; init; }
    public HashSet<string> FavoriteIds { get; init; } = [];
    public HashSet<string> HiddenIds { get; init; } = [];
    public Dictionary<string, string> LinkColors { get; init; } = [];
    public LinkOpeningMode OpeningMode { get; init; } = LinkOpeningMode.InApp;
    public string MainColor { get; init; } = "default";
    /// <summary>The display language: "system" follows Windows.</summary>
    public string Language { get; init; } = "system";
    public static IReadOnlyList<string> Languages { get; } = ["system", "ja", "en"];
    /// <summary>The languages are written in their own words, so that anyone can find theirs.</summary>
    public static string LanguageLabel(string language) => language switch { "ja" => "日本語", "en" => "English", _ => Tr("Windowsに合わせる") };
    /// <summary>The department on the syllabus site. Empty means none.</summary>
    public string SyllabusDepartment { get; init; } = "";
    /// <summary>Whether a PDF the ordinary parser refuses may be read with the recovery rules, on the user's request only.</summary>
    public bool RecoverPdfs { get; init; }
    public bool SetupCompleted { get; init; }
    public bool NotificationsSetupCompleted { get; init; }
    public bool NotifyChanges { get; init; }
    public bool NotifySpecials { get; init; }
    public bool KeepInTray { get; init; }
    public bool AutoStart { get; init; }
    public static IReadOnlyList<string> MainColors { get; } = ["default", "blue", "green", "yellow", "orange", "red", "pink", "purple"];
    public static string MainColorLabel(string color) => color switch
    { "default" => Tr("デフォルト"), "blue" => Tr("青"), "green" => Tr("緑"), "yellow" => Tr("黄色"), "orange" => Tr("オレンジ"), "red" => Tr("赤"), "pink" => Tr("ピンク"), "purple" => Tr("紫"), _ => Tr("デフォルト") };
    public UserPreferences Validated()
    {
        static bool Missing(IEnumerable<string>? values) => values is null || values.Any(value => value is null);
        if (Missing(SelectedClasses) || Missing(ChangeClasses) || Missing(TimetableAnalysisClasses) || Missing(ChangeAnalysisClasses)
            || Missing(FavoriteIds) || Missing(HiddenIds) || TimetableAnalysisWeekday is < 0 or > 5 || SelectedClasses.Length > 2 || ChangeClasses.Length > 30 || !MainColors.Contains(MainColor) || !Languages.Contains(Language) || SyllabusDepartment is null
            || LinkColors is null || LinkColors.Values.Any(string.IsNullOrWhiteSpace)) throw new InvalidDataException("個人設定の形式を確認できません。");
        return this;
    }
    /// <summary>A color saved by another version stays as it is until the user picks a new one; no other unknown color is accepted.</summary>
    public UserPreferences ValidatedChange(UserPreferences previous) =>
        Validated().LinkColors.Any(pair => !LinksPayload.Colors.Contains(pair.Value) && previous.LinkColors.GetValueOrDefault(pair.Key) != pair.Value)
            ? throw new InvalidDataException("リンクの色を確認できません。") : this;
    /// <summary>The user's color of a link, or the link's own when there is none this version knows.</summary>
    public string LinkColor(LinkItem link) => LinkColors.GetValueOrDefault(link.Id) is { } own && LinksPayload.Colors.Contains(own) ? own : link.DisplayColor();
}
