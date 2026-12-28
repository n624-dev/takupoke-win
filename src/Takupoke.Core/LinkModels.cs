using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Takupoke.Core;

public enum LinkOpeningMode { InApp, External }
public sealed record LinkItem(string Id, string CategoryId, string Label, string Href, string Color,
    bool Visible, int SortOrder, bool Recommended, int RecommendationOrder, IReadOnlyList<string> SearchAliases, string SearchTerms, string? Note = null)
{
    /// <summary>A color added after this version is shown in gray. The list itself keeps the received value.</summary>
    public string DisplayColor() => LinksPayload.Colors.Contains(Color) ? Color : "gray";
}
public sealed record LinkCategory(string Id, string Label, int SortOrder, IReadOnlyList<LinkItem> Buttons);
public sealed record LinksPayload(string Version, string LinksVersion, IReadOnlyList<LinkCategory> Categories, string? Access = null)
{
    public static IReadOnlySet<string> Colors { get; } = new HashSet<string>
    { "sky", "blue", "emerald", "green", "amber", "yellow", "orange", "rose", "red", "indigo", "purple", "pink", "teal", "slate", "gray" };
    [System.Text.Json.Serialization.JsonIgnore]
    public IEnumerable<LinkItem> Items => Categories.SelectMany(c => c.Buttons);
    public LinkItem? SchoolFileList() => Access == "public"
        ? Items.FirstOrDefault(item => item.Label == "デンパポータル ファイル一覧") : null;
    public LinksPayload Validated()
    {
        bool Id(string? value) => value is not null && Regex.IsMatch(value, @"\A[A-Za-z0-9_-]{1,100}\z");
        bool Text(string? value, int length) => value is not null && value.Length is > 0 && value.Length <= length && value.Trim() == value;
        var validVersion = string.IsNullOrEmpty(Access)
            ? Version == "v1" && Categories is { Count: > 0 }
            : Version == "v2" && Access is "public" or "campus";
        if (!validVersion || LinksVersion is null || !Regex.IsMatch(LinksVersion, @"\Asha256-[a-f0-9]{64}\z")
            || Categories is null || Categories.Count > 100
            || Categories.Any(c => c is null || c.Buttons is null || c.Buttons.Any(i => i is null))
            || Categories.Select(c => c.Id).Distinct().Count() != Categories.Count || Items.Count() > 800 || Items.Select(i => i.Id).Distinct().Count() != Items.Count())
            throw new InvalidDataException("一覧のデータを確認できませんでした。");
        foreach (var category in Categories)
        {
            if (!Id(category.Id) || !Text(category.Label, 80)) throw new InvalidDataException("一覧のカテゴリを確認できませんでした。");
            foreach (var item in category.Buttons)
                if (!Id(item.Id) || item.CategoryId != category.Id || !Text(item.Label, 80) || item.Href is null || !ValidUrl(item.Href) || string.IsNullOrWhiteSpace(item.Color)
                    || !string.IsNullOrEmpty(item.Note) && (item.Note.Trim() != item.Note || item.Note.Any(char.IsControl) || new StringInfo(item.Note).LengthInTextElements > 60)
                    || item.SearchAliases is null || item.SearchAliases.Count > 20 || item.SearchAliases.Any(a => !Text(a, 80)) || item.SearchTerms is null || item.SearchTerms.Length is < 1 or > 5000)
                    throw new InvalidDataException("一覧のリンクを確認できませんでした。");
        }
        return this;
    }
    public static LinksPayload? Merge(LinksPayload? everyone, LinksPayload? campus)
    {
        if ((everyone ?? campus) is not { } first) return null;
        var seen = new HashSet<string>();
        var categories = (everyone?.Categories ?? []).Concat(campus?.Categories ?? [])
            .Select(c => c with { Buttons = c.Buttons.Where(item => seen.Add(item.Id)).ToArray() })
            .GroupBy(c => c.Id)
            .Select(group => group.First() with { Buttons = group.SelectMany(c => c.Buttons).OrderBy(i => i.SortOrder).ToArray() })
            .Where(c => c.Buttons.Count > 0).OrderBy(c => c.SortOrder).ToArray();
        return first with { Categories = categories };
    }

    private static bool LocalHost(Uri uri)
    {
        var host = uri.IdnHost.TrimEnd('.');
        if (System.Net.IPAddress.TryParse(host, out var ip))
        {
            if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();
            if (System.Net.IPAddress.IsLoopback(ip)) return true;
            if (ip.AddressFamily == System.Net.Sockets.AddressFamily.InterNetworkV6)
                return ip.IsIPv6LinkLocal || (ip.GetAddressBytes()[0] & 0xfe) == 0xfc;
            return ip.GetAddressBytes() is [10, ..] or [172, >= 16 and <= 31, ..] or [192, 168, ..] or [169, 254, ..];
        }
        return uri.HostNameType == UriHostNameType.Dns && (host == "localhost"
            || host.EndsWith(".localhost", StringComparison.Ordinal) || host.EndsWith(".local", StringComparison.Ordinal)
            || host.EndsWith(".home.arpa", StringComparison.Ordinal));
    }
    public static bool ValidUrl(string value)
    {
        if (Encoding.UTF8.GetByteCount(value) > 2048 || value.Any(c => char.IsWhiteSpace(c) || char.IsControl(c) || c == '\\')
            || !Uri.TryCreate(value, UriKind.Absolute, out var uri)) return false;
        return uri.Scheme == "jrshikoku" || (uri.Scheme == "https" || uri.Scheme == "http" && LocalHost(uri))
            && value.StartsWith(uri.Scheme + "://", StringComparison.OrdinalIgnoreCase)
            && !value[(uri.Scheme.Length + 3)..].Split('/', '?', '#')[0].Contains('@')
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
    public string ArtElective { get; init; } = "";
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
    private static readonly string[] SetupSteps = ["data", "oneDrive", "files", "classes", "notifications", "schoolEvents"];
    public string SetupStep { get; init; } = "";
    public int SetupIndex() => Array.IndexOf(SetupSteps, SetupStep);
    public UserPreferences AtSetupStep(int index) => this with { SetupStep = SetupSteps[index] };
    public UserPreferences FinishSetup() => this with { SetupCompleted = true, SetupStep = "" };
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
