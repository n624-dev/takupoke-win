namespace Takupoke.Core;

public enum DataUpdateState { Unused, Unconfirmed, Checking, Confirmed, UpdateAvailable, UpdateWaiting, Failed, Unavailable }
public enum StatusTone { Good, Checking, Neutral, Unknown, Attention, Unavailable }
public enum EventSourceEvidence { Unknown, Checking, Matched, Differs }
public enum NetworkPathState { Unknown, Satisfied, Unsatisfied, RequiresConnection }

/// <summary>What the original School Events PDF check says about the saved events.</summary>
public sealed record EventSourcePresentation(string Message, string? Warning, string? LastSuccessfulMessage,
    DateTimeOffset? LastSuccessAt, DateTimeOffset? ReceivedAt, EventSourceEvidence Evidence,
    bool UpdateWaiting = false, Uri? OfficialSource = null)
{
    /// <summary>Null until an answer about the saved events was received. An ended comparison also applies to later events of its year.</summary>
    public EventSourceLink? SourceLink { get; init; }
    public bool ComparisonEnded => SourceLink is { Ended: true };
}

/// <summary>Evidence shown to the user, independent of the color or page presenting it.</summary>
public sealed record StatusPresentation(string Title, StatusTone Tone, string? Detail = null, DataUpdateState? UpdateState = null)
{
    public bool NeedsAttention => Tone is StatusTone.Attention or StatusTone.Unavailable;
    public static StatusPresentation Unconfirmed => new(Tr("未確認"), StatusTone.Unknown);

    /// <param name="confirmed">Null: this version was never compared. False: the last comparison failed.</param>
    public static DataUpdateState Distributed(bool acquired, bool updateAvailable, bool failed, bool busy, bool? confirmed)
    {
        if (busy) return DataUpdateState.Checking;
        if (!acquired) return failed ? DataUpdateState.Unavailable : DataUpdateState.Unused;
        if (failed || confirmed == false) return DataUpdateState.Failed;
        if (updateAvailable) return DataUpdateState.UpdateAvailable;
        return confirmed == true ? DataUpdateState.Confirmed : DataUpdateState.Unconfirmed;
    }

    /// <param name="adopted">The confirmed version was downloaded by the latest operation.</param>
    public static StatusPresentation Downloaded(DataUpdateState state, bool acquired, bool adopted) => state switch
    {
        DataUpdateState.Checking => new(Tr("確認・取得中"), StatusTone.Checking),
        DataUpdateState.Failed or DataUpdateState.Unavailable => new(Tr("要確認"), StatusTone.Attention,
            acquired ? Tr("前回取得したデータは保持しています。") : Tr("データを取得できていません。")),
        DataUpdateState.Unused => new(Tr("未取得"), StatusTone.Neutral),
        DataUpdateState.UpdateAvailable => new(Tr("更新あり"), StatusTone.Attention),
        DataUpdateState.Confirmed => adopted ? new(Tr("取得済み"), StatusTone.Good, Tr("配信版を検証して保存しました。")) : new(Tr("更新確認済み"), StatusTone.Good),
        _ => new(Tr("保存済み・更新未確認"), StatusTone.Unknown)
    };

    /// <summary>One sentence for all the data in use. It names the data when only one needs attention.</summary>
    public static StatusPresentation DataSummary(IReadOnlyList<(string Title, DataUpdateState State)> values)
    {
        var issues = values.Where(value => value.State is DataUpdateState.Unavailable or DataUpdateState.Failed
            or DataUpdateState.UpdateAvailable or DataUpdateState.UpdateWaiting).ToArray();
        var checking = values.Any(value => value.State == DataUpdateState.Checking);
        var others = checking ? Tr("他のデータの更新を確認中です。") : null;
        var unavailable = issues.Where(value => value.State == DataUpdateState.Unavailable).ToArray();
        if (unavailable.Length > 0)
            return new(unavailable.Length == 1 ? Trf($"{unavailable[0].Title}を利用できません") : Trf($"{unavailable.Length}件のデータを利用できません"),
                StatusTone.Unavailable, others);
        if (issues.Length > 1) return new(Trf($"要確認 {issues.Length}件"), StatusTone.Attention, others);
        if (issues.Length == 1)
            return issues[0].State switch
            {
                DataUpdateState.UpdateWaiting => new(Tr("更新待ち"), StatusTone.Attention, Trf($"{issues[0].Title}は配信元の更新待ちです。"), DataUpdateState.UpdateWaiting),
                DataUpdateState.UpdateAvailable => new(Trf($"{issues[0].Title}に更新があります"), StatusTone.Attention),
                _ => new(Trf($"{issues[0].Title}の更新を確認できません"), StatusTone.Attention)
            };
        if (checking) return new(Tr("更新を確認中"), StatusTone.Checking);
        var unknown = values.Where(value => value.State == DataUpdateState.Unconfirmed).ToArray();
        if (unknown.Length > 0)
            return new(unknown.Length == 1 ? Trf($"{unknown[0].Title}の更新が未確認") : Trf($"{unknown.Length}件のデータの更新が未確認"), StatusTone.Unknown);
        return values.Any(value => value.State == DataUpdateState.Confirmed)
            ? new(Tr("更新確認済み"), StatusTone.Good) : new(Tr("データを設定してください"), StatusTone.Neutral);
    }

    public static StatusPresentation SchoolEvents(bool ready, bool failed, bool checking, bool cacheFailed, bool acquired, EventSourcePresentation? source)
    {
        if (!ready) return failed ? new(Tr("保存データを読み込めません"), StatusTone.Unavailable) : new(Tr("保存データを確認中"), StatusTone.Checking);
        if (cacheFailed) return new(Tr("再取得が必要"), StatusTone.Attention);
        if (acquired && source is not null && (source.UpdateWaiting || source.Evidence == EventSourceEvidence.Differs))
            return new(Tr("更新待ち"), StatusTone.Attention, source.Warning ?? source.Message, DataUpdateState.UpdateWaiting);
        if (checking) return new(acquired ? Tr("行事データを確認中") : Tr("行事データを取得中"), StatusTone.Checking);
        if (failed) return new(Tr("取得状況の確認が必要"), StatusTone.Attention, acquired ? Tr("前回取得した行事データは保持しています。") : null);
        if (!acquired) return new(Tr("未取得"), StatusTone.Neutral);
        if (source is null) return new(Tr("元PDFは未確認"), StatusTone.Unknown);
        if (source.Warning is { } warning) return new(Tr("内容・更新状況の確認が必要"), StatusTone.Attention, warning);
        return source.Evidence switch
        {
            EventSourceEvidence.Matched => new(Tr("元PDFの一致を確認"), StatusTone.Good, Tr("行事内容の正確さを保証する判定ではありません。")),
            EventSourceEvidence.Checking => new(Tr("元PDFを確認中"), StatusTone.Checking),
            _ => new(Tr("元PDFは未確認"), StatusTone.Unknown, source.Message)
        };
    }

    public static StatusPresentation Network(NetworkPathState path)
    {
        var detail = Tr("端末の接続状況です。APIの応答を保証するものではありません。");
        return path switch
        {
            NetworkPathState.Satisfied => new(Tr("ネットワーク接続あり"), StatusTone.Good, detail),
            NetworkPathState.Unsatisfied => new(Tr("ネットワーク接続なし"), StatusTone.Unavailable, detail),
            NetworkPathState.RequiresConnection => new(Tr("接続の確立が必要"), StatusTone.Attention, detail),
            _ => Unconfirmed
        };
    }

    /// <summary>The current state of a monitored service.</summary>
    public static StatusPresentation Monitor(string state) => state switch
    {
        "operational" => new(Tr("正常稼働"), StatusTone.Good),
        "degraded" => new(Tr("一部機能に影響"), StatusTone.Attention),
        "downtime" => new(Tr("停止中"), StatusTone.Unavailable),
        "maintenance" => new(Tr("メンテナンス中"), StatusTone.Attention),
        "not_monitored" => new(Tr("監視対象外"), StatusTone.Neutral),
        "recovered" => new(Tr("障害から復旧"), StatusTone.Attention),
        "recovered_degraded" => new(Tr("一部機能の障害から復旧"), StatusTone.Attention),
        _ => Unconfirmed
    };

    /// <summary>Past days are described in the past tense; 「停止中」 belongs to the current state only.</summary>
    public static StatusPresentation MonitorHistory(string state) => state switch
    {
        "downtime" => Monitor(state) with { Title = Tr("停止あり") },
        "degraded" => Monitor(state) with { Title = Tr("一部機能に影響あり") },
        "maintenance" => Monitor(state) with { Title = Tr("メンテナンスあり") },
        _ => Monitor(state)
    };

    /// <summary>The monitoring service's automatic report texts in plain Japanese. An administrator's own text is shown as written.</summary>
    public static string IncidentText(string text)
    {
        var value = text.Trim();
        bool Automatic(string suffix) => value.Length > suffix.Length && value.EndsWith(suffix, StringComparison.Ordinal)
            && !value.AsSpan(0, value.Length - suffix.Length).Contains('\n');
        return Automatic(" is down") ? Tr("サービス障害") : Automatic(" went down.") ? Tr("障害発生") : Automatic(" recovered.") ? Tr("復旧") : text;
    }

    /// <summary>For example 「1時間11分47秒」 or "1h 11m 47s". Units of zero are left out.</summary>
    public static string Duration(double seconds)
    {
        var total = (long)Math.Max(0, Math.Round(seconds, MidpointRounding.AwayFromZero));
        var parts = new[] { (total / 86_400, "日", "d"), (total % 86_400 / 3_600, "時間", "h"), (total % 3_600 / 60, "分", "m"), (total % 60, "秒", "s") };
        var shown = string.Join(IsEnglish ? " " : "", parts.Where(part => part.Item1 > 0).Select(part => part.Item1 + (IsEnglish ? part.Item3 : part.Item2)));
        return shown.Length > 0 ? shown : IsEnglish ? "0s" : "0秒";
    }
}
