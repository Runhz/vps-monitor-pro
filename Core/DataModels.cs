using System.ComponentModel;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text.Json;

namespace VpsMonitorPro.Core;

public sealed class ServerNodeStatus : INotifyPropertyChanged
{
    private string region = "";
    private string regionName = "";
    private string statusText = "等待读取";
    private string statusColor = "#94A3B8";
    private double diskFreeGb;
    private double diskUsedPercent;
    private int certDaysLeft = -1;
    private bool servicesActive = true;
    private double usedGb;
    private string lastUpdatedText = "未知";
    private string serviceSummary = "";
    private string slotKey = "";

    public string Region
    {
        get => region;
        set => SetField(ref region, value);
    }

    public string RegionName
    {
        get => regionName;
        set => SetField(ref regionName, value);
    }

    public string StatusText
    {
        get => statusText;
        set => SetField(ref statusText, value);
    }

    public string StatusColor
    {
        get => statusColor;
        set => SetField(ref statusColor, value);
    }

    public double DiskFreeGb
    {
        get => diskFreeGb;
        set => SetField(ref diskFreeGb, value);
    }

    public double DiskUsedPercent
    {
        get => diskUsedPercent;
        set => SetField(ref diskUsedPercent, value);
    }

    public int CertDaysLeft
    {
        get => certDaysLeft;
        set => SetField(ref certDaysLeft, value);
    }

    public bool ServicesActive
    {
        get => servicesActive;
        set => SetField(ref servicesActive, value);
    }

    public double UsedGb
    {
        get => usedGb;
        set => SetField(ref usedGb, value);
    }

    public string LastUpdatedText
    {
        get => lastUpdatedText;
        set => SetField(ref lastUpdatedText, value);
    }

    public string ServiceSummary
    {
        get => serviceSummary;
        set => SetField(ref serviceSummary, value);
    }

    public string SlotKey
    {
        get => slotKey;
        set => SetField(ref slotKey, value);
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void SetField<T>(ref T field, T value, [CallerMemberName] string? prop = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return;
        field = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(prop));
    }
}

public sealed class UserDisplayItem : INotifyPropertyChanged
{
    private string id = "";
    private string name = "";
    private string note = "";
    private string expiresOn = "长期有效";
    private string stateText = "正常";
    private string stateColor = "#10B981";
    private double usUsedGb;
    private int? usQuotaGb;
    private double jpUsedGb;
    private int? jpQuotaGb;
    private double usPercent;
    private double jpPercent;
    private bool suspended;
    private string routeSummary = "";
    private double usRealityGb;
    private double usHy2Gb;
    private double usCfGb;
    private double jpRealityGb;
    private double jpHy2Gb;
    private double jpCfGb;
    private string subscriptionUrl = "";
    private string inboundRemark = "";
    private bool singleNodeMode;
    private int inboundId;
    private string clientUuid = "";
    private string subId = "";
    private string protocol = "";

    public string Id
    {
        get => id;
        set => SetField(ref id, value);
    }

    public string Name
    {
        get => name;
        set => SetField(ref name, value);
    }

    public string Note
    {
        get => note;
        set => SetField(ref note, value);
    }

    public string ExpiresOn
    {
        get => expiresOn;
        set
        {
            if (SetField(ref expiresOn, value))
                NotifyAlertProperties();
        }
    }

    public string StateText
    {
        get => stateText;
        set => SetField(ref stateText, value);
    }

    public string StateColor
    {
        get => stateColor;
        set => SetField(ref stateColor, value);
    }

    public double UsUsedGb
    {
        get => usUsedGb;
        set
        {
            if (SetField(ref usUsedGb, value))
                UpdateUsComputed();
        }
    }

    public int? UsQuotaGb
    {
        get => usQuotaGb;
        set
        {
            if (SetField(ref usQuotaGb, value))
                UpdateUsComputed();
        }
    }

    public double JpUsedGb
    {
        get => jpUsedGb;
        set
        {
            if (SetField(ref jpUsedGb, value))
                UpdateJpComputed();
        }
    }

    public int? JpQuotaGb
    {
        get => jpQuotaGb;
        set
        {
            if (SetField(ref jpQuotaGb, value))
                UpdateJpComputed();
        }
    }

    public double UsPercent
    {
        get => usPercent;
        set
        {
            if (SetField(ref usPercent, value))
                NotifyAlertProperties();
        }
    }

    public double JpPercent
    {
        get => jpPercent;
        set
        {
            if (SetField(ref jpPercent, value))
                NotifyAlertProperties();
        }
    }

    public bool Suspended
    {
        get => suspended;
        set
        {
            if (SetField(ref suspended, value))
                NotifyAlertProperties();
        }
    }

    public string RouteSummary
    {
        get => routeSummary;
        set => SetField(ref routeSummary, value);
    }

    public double UsRealityGb
    {
        get => usRealityGb;
        set
        {
            if (SetField(ref usRealityGb, value))
                OnPropertyChanged(nameof(UsRoutePercentText));
        }
    }

    public double UsHy2Gb
    {
        get => usHy2Gb;
        set
        {
            if (SetField(ref usHy2Gb, value))
                OnPropertyChanged(nameof(UsRoutePercentText));
        }
    }

    public double UsCfGb
    {
        get => usCfGb;
        set
        {
            if (SetField(ref usCfGb, value))
                OnPropertyChanged(nameof(UsRoutePercentText));
        }
    }

    public double JpRealityGb
    {
        get => jpRealityGb;
        set
        {
            if (SetField(ref jpRealityGb, value))
                OnPropertyChanged(nameof(JpRoutePercentText));
        }
    }

    public double JpHy2Gb
    {
        get => jpHy2Gb;
        set
        {
            if (SetField(ref jpHy2Gb, value))
                OnPropertyChanged(nameof(JpRoutePercentText));
        }
    }

    public double JpCfGb
    {
        get => jpCfGb;
        set
        {
            if (SetField(ref jpCfGb, value))
                OnPropertyChanged(nameof(JpRoutePercentText));
        }
    }

    public string SubscriptionUrl
    {
        get => subscriptionUrl;
        set => SetField(ref subscriptionUrl, value);
    }

    public string InboundRemark
    {
        get => inboundRemark;
        set => SetField(ref inboundRemark, value);
    }

    public bool SingleNodeMode
    {
        get => singleNodeMode;
        set
        {
            if (SetField(ref singleNodeMode, value))
            {
                OnPropertyChanged(nameof(JpDisplay));
                OnPropertyChanged(nameof(JpRemainingDisplay));
                OnPropertyChanged(nameof(JpRoutePercentText));
                NotifyAlertProperties();
            }
        }
    }

    public int InboundId
    {
        get => inboundId;
        set => SetField(ref inboundId, value);
    }

    public string ClientUuid
    {
        get => clientUuid;
        set => SetField(ref clientUuid, value);
    }

    public string SubId
    {
        get => subId;
        set => SetField(ref subId, value);
    }

    public string Protocol
    {
        get => protocol;
        set => SetField(ref protocol, value);
    }

    private bool HideSecondary => SingleNodeMode && JpUsedGb <= 1e-6 && JpQuotaGb is null or <= 0;

    public string UsDisplay => UsQuotaGb is > 0
        ? $"{UsUsedGb:F3} / {UsQuotaGb} GB"
        : $"{UsUsedGb:F3} GB (不限)";

    public string JpDisplay => HideSecondary
        ? "-"
        : JpQuotaGb is > 0
            ? $"{JpUsedGb:F3} / {JpQuotaGb} GB"
            : $"{JpUsedGb:F3} GB (不限)";

    public string UsRemainingDisplay => UsQuotaGb is > 0
        ? $"剩余 {Math.Max(0.0, UsQuotaGb.Value - UsUsedGb):F2} GB"
        : "不限";

    public string JpRemainingDisplay => HideSecondary
        ? "-"
        : JpQuotaGb is > 0
            ? $"剩余 {Math.Max(0.0, JpQuotaGb.Value - JpUsedGb):F2} GB"
            : "不限";

    public string UsRoutePercentText => FormatRoutePercentText(UsRealityGb, UsHy2Gb, UsCfGb, includeCfAlways: true);
    public string JpRoutePercentText => HideSecondary
        ? "-"
        : FormatRoutePercentText(JpRealityGb, JpHy2Gb, JpCfGb, includeCfAlways: false);

    public bool IsHighUsage => (HideSecondary ? UsPercent : Math.Max(UsPercent, JpPercent)) >= 70.0;

    public int? DaysUntilExpiry =>
        TryParseExpiryDate(ExpiresOn, out var expDate)
            ? expDate.DayNumber - DateOnly.FromDateTime(DateTime.Now).DayNumber
            : null;

    public bool IsExpiringSoon => DaysUntilExpiry is >= 0 and <= 7;
    public bool IsExpired => DaysUntilExpiry is < 0;

    public string AlertBadgeText =>
        Suspended ? "已停用"
        : IsExpired ? "已过期"
        : IsHighUsage ? "高用量"
        : IsExpiringSoon ? "临期"
        : "正常";

    public string AlertBadgeKind =>
        (Suspended || IsExpired) ? "Danger"
        : (IsHighUsage || IsExpiringSoon) ? "Warning"
        : "Success";

    public JsonElement Raw { get; set; }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void UpdateUsComputed()
    {
        UsPercent = UsQuotaGb is > 0 ? Math.Clamp(UsUsedGb / UsQuotaGb.Value * 100.0, 0.0, 100.0) : 0.0;
        OnPropertyChanged(nameof(UsDisplay));
        OnPropertyChanged(nameof(UsRemainingDisplay));
    }

    private void UpdateJpComputed()
    {
        JpPercent = JpQuotaGb is > 0 ? Math.Clamp(JpUsedGb / JpQuotaGb.Value * 100.0, 0.0, 100.0) : 0.0;
        OnPropertyChanged(nameof(JpDisplay));
        OnPropertyChanged(nameof(JpRemainingDisplay));
        OnPropertyChanged(nameof(JpRoutePercentText));
        NotifyAlertProperties();
    }

    private void NotifyAlertProperties()
    {
        OnPropertyChanged(nameof(IsHighUsage));
        OnPropertyChanged(nameof(DaysUntilExpiry));
        OnPropertyChanged(nameof(IsExpiringSoon));
        OnPropertyChanged(nameof(IsExpired));
        OnPropertyChanged(nameof(AlertBadgeText));
        OnPropertyChanged(nameof(AlertBadgeKind));
    }

    private static bool TryParseExpiryDate(string? text, out DateOnly date)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            date = default;
            return false;
        }
        return DateOnly.TryParseExact(text.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out date);
    }

    private static string FormatRoutePercentText(double realityGb, double hy2Gb, double cfGb, bool includeCfAlways)
    {
        double r = Math.Max(0.0, realityGb);
        double h = Math.Max(0.0, hy2Gb);
        double c = Math.Max(0.0, cfGb);
        if (r + h + c <= 1e-6)
            return "暂无分流数据";

        if (c > 1e-6 || includeCfAlways)
        {
            int[] pcts = AllocatePercentages(r, h, c);
            return $"Reality {pcts[0]}% · HY2 {pcts[1]}% · CF {pcts[2]}%";
        }

        int[] two = AllocatePercentages(r, h);
        return $"Reality {two[0]}% · HY2 {two[1]}%";
    }

    private static int[] AllocatePercentages(params double[] values)
    {
        double sum = 0;
        foreach (double v in values) sum += v;
        var result = new int[values.Length];
        if (sum <= 0) return result;

        var remainders = new (double Rem, int Index)[values.Length];
        int allocated = 0;
        for (int i = 0; i < values.Length; i++)
        {
            double exact = values[i] * 100.0 / sum;
            int floorVal = (int)Math.Floor(exact);
            result[i] = floorVal;
            allocated += floorVal;
            remainders[i] = (exact - floorVal, i);
        }

        Array.Sort(remainders, static (a, b) => b.Rem.CompareTo(a.Rem));
        int leftover = 100 - allocated;
        for (int i = 0; i < leftover && i < remainders.Length; i++)
            result[remainders[i].Index]++;

        return result;
    }

    private bool SetField<T>(ref T field, T value, [CallerMemberName] string? prop = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        OnPropertyChanged(prop);
        return true;
    }

    private void OnPropertyChanged([CallerMemberName] string? prop = null)
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(prop));
    }
}

public sealed record DirectProbeResult(
    string Name,
    string Endpoint,
    string RegionTag,
    string ProtocolTag,
    bool Alive,
    int MedianMs,
    int JitterMs,
    double LossPercent,
    string StatusText,
    string QualityLabel,
    string CategoryColor);

public sealed record ExitProbeItem(
    string Target,
    string Url,
    bool Ok,
    int StatusCode,
    int LatencyMs,
    string Detail);

public sealed record ServerResourceMetrics(
    double CpuPercent,
    double MemUsedMb,
    double MemTotalMb,
    double MemPercent,
    double Load1m,
    double Load5m,
    double Load15m,
    double UptimeSeconds,
    double LiveRxMbps,
    double LiveTxMbps);

public sealed record MonthlyComparisonSnapshot(
    string CurrentMonth,
    string PreviousMonth,
    double CurrentUsGb,
    double PreviousUsGb,
    double CurrentJpGb,
    double PreviousJpGb);

public sealed record EventLogItem(string Time, string Kind, string Message, string SeverityColor);

public enum QuotaSourceKind
{
    ProviderApi,
    NicAnchor,
    XrayEstimate
}

public sealed record RegionQuotaSnapshot(
    string Region,
    double TotalGb,
    double UsedGb,
    double RemainingGb,
    double PercentUsed,
    string ResetDateText,
    QuotaSourceKind SourceKind,
    string SourceBadge,
    string SourceDetail,
    double XrayUsedGb,
    double NicRxGb,
    double NicTxGb,
    DateTimeOffset FetchedAt);

public sealed class ProviderCredentials
{
    public string RackNerdApiUrl { get; set; } = "";
    public string RackNerdApiKey { get; set; } = "";
    public string RackNerdApiHash { get; set; } = "";
    public string SurferCloudApiUrl { get; set; } = "https://api.surfercloud.com/";
    public string SurferCloudPublicKey { get; set; } = "";
    public string SurferCloudPrivateKey { get; set; } = "";
    public string SurferCloudRegion { get; set; } = "";
    public string SurferCloudProjectId { get; set; } = "";
    public string SurferCloudInstanceId { get; set; } = "";
}

public sealed class QuotaAnchorConfig
{
    public double PlanGb { get; set; }
    public double AnchorUsedGb { get; set; }
    public string? ResetOn { get; set; }
    public string BillingMode { get; set; } = "outbound";
    public long AnchorNicRx { get; set; }
    public long AnchorNicTx { get; set; }
    public double AnchorUptime { get; set; }
    public string CapturedAt { get; set; } = "";
}
