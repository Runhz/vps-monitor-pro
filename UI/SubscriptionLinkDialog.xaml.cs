using System.ComponentModel;
using System.Net.Http;
using System.Runtime.CompilerServices;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using VpsMonitorPro.Core;

namespace VpsMonitorPro.UI;

public enum SubscriptionLinkStatusKind
{
    None,
    Checking,
    Ok,
    Error
}

public sealed class SubscriptionLinkItem : INotifyPropertyChanged
{
    private SubscriptionLinkStatusKind statusKind = SubscriptionLinkStatusKind.None;
    private string statusText = "";
    private bool isSelected;

    public SubscriptionLinkItem(
        string title,
        string tag,
        string shortBadge,
        string url,
        bool isRecommended = false)
    {
        Title = title;
        Tag = tag;
        ShortBadge = shortBadge;
        Url = url;
        IsRecommended = isRecommended;
    }

    public string Title { get; }
    public string Tag { get; }
    public string ShortBadge { get; }
    public string Url { get; }
    public bool IsRecommended { get; }
    public string AutomationCopyName => $"复制{Title}链接";

    public bool IsSelected
    {
        get => isSelected;
        set
        {
            if (isSelected == value) return;
            isSelected = value;
            OnPropertyChanged();
        }
    }

    public SubscriptionLinkStatusKind StatusKind
    {
        get => statusKind;
        set
        {
            if (statusKind == value) return;
            statusKind = value;
            OnPropertyChanged();
        }
    }

    public string StatusText
    {
        get => statusText;
        set
        {
            if (statusText == value) return;
            statusText = value;
            OnPropertyChanged();
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged([CallerMemberName] string? prop = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(prop));
}

public partial class SubscriptionLinkDialog : Window
{
    private static readonly HttpClient ProbeClient = new()
    {
        Timeout = TimeSpan.FromSeconds(12)
    };

    private static readonly string[] DirectNodeSchemes =
    [
        "vless://",
        "vmess://",
        "trojan://",
        "ss://",
        "ssr://",
        "hysteria2://",
        "hy2://",
        "tuic://",
        "wireguard://"
    ];

    private readonly string? userLabel;
    private readonly string primaryTag;
    private readonly string secondaryTag;
    private readonly List<SubscriptionLinkItem> primaryLinks = [];
    private readonly List<SubscriptionLinkItem> recoveryLinks = [];
    private readonly CancellationTokenSource probeCts = new();
    private string? usagePageUrl;
    private bool isChecking;
    private bool recoveryExpanded;

    public SubscriptionLinkDialog(string url) : this(url, null, null, null, null)
    {
    }

    public SubscriptionLinkDialog(string url, string? userLabel) : this(url, userLabel, null, null, null)
    {
    }

    public SubscriptionLinkDialog(
        string url,
        string? userLabel,
        string? primaryRegionTag,
        string? secondaryRegionTag,
        string? recoveryHost)
    {
        InitializeComponent();
        this.userLabel = string.IsNullOrWhiteSpace(userLabel) ? null : userLabel.Trim();
        primaryTag = string.IsNullOrWhiteSpace(primaryRegionTag) ? "主节点" : primaryRegionTag.Trim();
        secondaryTag = string.IsNullOrWhiteSpace(secondaryRegionTag) ? "备用节点" : secondaryRegionTag.Trim();

        if (this.userLabel != null)
        {
            UserBadgeText.Text = this.userLabel;
            UserBadge.Visibility = Visibility.Visible;
        }

        BuildLinks(url, recoveryHost);
        LinksList.ItemsSource = primaryLinks;
        RecoveryList.ItemsSource = recoveryLinks;

        if (recoveryLinks.Count == 0)
        {
            RecoverySection.Visibility = Visibility.Collapsed;
        }
        else
        {
            RecoveryToggleText.Text = $"展开备用直连恢复入口 ({recoveryLinks.Count} 份)";
        }

        if (primaryLinks.Count == 1)
        {
            CopyAllButtonText.Text = "复制订阅链接";
            CheckLinksButtonText.Text = "实时检测链接";
        }
        else
        {
            CopyAllButtonText.Text = "一键复制全部";
            CheckLinksButtonText.Text = $"实时检测 {primaryLinks.Count} 份链接";
        }

        if (primaryLinks.Count > 0)
        {
            SelectLink(primaryLinks[0], animate: false);
        }

        Loaded += (_, _) => JellyMotion.JellyPopIn(DialogRoot);
    }

    private void BuildLinks(string url, string? recoveryHost)
    {
        string cleanUrl = (url ?? "").Trim();

        if (Uri.TryCreate(cleanUrl, UriKind.Absolute, out var uri) &&
            (uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp))
        {
            string? tokenSegment = uri.Segments switch
            {
                ["/", "s/", var tok, "clash.yaml"] => tok,
                ["/", "s/", var tok, "us/", "clash.yaml"] => tok,
                ["/", "s/", var tok, "jp/", "clash.yaml"] => tok,
                _ => null
            };

            if (!string.IsNullOrEmpty(tokenSegment))
            {
                string normalizedTok = tokenSegment.EndsWith('/') ? tokenSegment : tokenSegment + "/";
                string mergedUrl = new UriBuilder(uri) { Path = $"/s/{normalizedTok}clash.yaml" }.Uri.AbsoluteUri;
                string usUrl = new UriBuilder(uri) { Path = $"/s/{normalizedTok}us/clash.yaml" }.Uri.AbsoluteUri;
                string jpUrl = new UriBuilder(uri) { Path = $"/s/{normalizedTok}jp/clash.yaml" }.Uri.AbsoluteUri;

                usagePageUrl = new UriBuilder(uri)
                {
                    Path = $"/s/{normalizedTok}usage",
                    Query = string.Empty,
                    Fragment = string.Empty
                }.Uri.AbsoluteUri;

                primaryLinks.Add(new SubscriptionLinkItem(
                    "合并订阅 · 双节点自动择优（推荐）",
                    "推荐 · 双节点",
                    "合并订阅",
                    mergedUrl,
                    isRecommended: true));
                primaryLinks.Add(new SubscriptionLinkItem(
                    $"{primaryTag} 单独订阅",
                    $"主 · {primaryTag}",
                    primaryTag,
                    usUrl));
                primaryLinks.Add(new SubscriptionLinkItem(
                    $"{secondaryTag} 单独订阅",
                    $"备 · {secondaryTag}",
                    secondaryTag,
                    jpUrl));

                if (TryCreateRecoveryBaseBuilder(recoveryHost, out var recoveryBuilder))
                {
                    recoveryBuilder.Path = $"/s/{normalizedTok}recovery/clash.yaml";
                    recoveryLinks.Add(new SubscriptionLinkItem(
                        "备用直连 · 双节点自动择优",
                        "备用直连",
                        "备用合并",
                        recoveryBuilder.Uri.AbsoluteUri));

                    recoveryBuilder.Path = $"/s/{normalizedTok}recovery/us/clash.yaml";
                    recoveryLinks.Add(new SubscriptionLinkItem(
                        $"备用直连 · {primaryTag}",
                        "备用直连",
                        $"备用 {primaryTag}",
                        recoveryBuilder.Uri.AbsoluteUri));

                    recoveryBuilder.Path = $"/s/{normalizedTok}recovery/jp/clash.yaml";
                    recoveryLinks.Add(new SubscriptionLinkItem(
                        $"备用直连 · {secondaryTag}",
                        "备用直连",
                        $"备用 {secondaryTag}",
                        recoveryBuilder.Uri.AbsoluteUri));
                }

                return;
            }
        }

        // Clean single-card view for 3x-ui /sub/<id>, sing-box URLs, vless:// node URIs, etc.
        bool isNodeUri = IsDirectNodeUri(cleanUrl);
        primaryLinks.Add(new SubscriptionLinkItem(
            isNodeUri ? "节点导入链接" : "专属订阅链接",
            isNodeUri ? "节点链接" : "当前订阅",
            isNodeUri ? "节点导入" : "专属订阅",
            cleanUrl,
            isRecommended: true));
    }

    private static bool TryCreateRecoveryBaseBuilder(string? recoveryHost, out UriBuilder builder)
    {
        builder = default!;
        if (string.IsNullOrWhiteSpace(recoveryHost))
            return false;

        string trimmed = recoveryHost.Trim().TrimEnd('/');
        if (trimmed.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
            trimmed.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            if (Uri.TryCreate(trimmed, UriKind.Absolute, out var fullUri) && !string.IsNullOrWhiteSpace(fullUri.Host))
            {
                builder = new UriBuilder(fullUri.Scheme, fullUri.Host, fullUri.IsDefaultPort ? -1 : fullUri.Port);
                return true;
            }
            return false;
        }

        if (Uri.TryCreate($"https://{trimmed}", UriKind.Absolute, out var hostUri) && !string.IsNullOrWhiteSpace(hostUri.Host))
        {
            builder = new UriBuilder(Uri.UriSchemeHttps, hostUri.Host, hostUri.IsDefaultPort ? -1 : hostUri.Port);
            return true;
        }

        return false;
    }

    private static bool IsDirectNodeUri(string url)
        => DirectNodeSchemes.Any(prefix => url.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));

    private void SelectLink(SubscriptionLinkItem item, bool animate)
    {
        foreach (var link in primaryLinks)
            link.IsSelected = ReferenceEquals(link, item);

        foreach (var link in recoveryLinks)
            link.IsSelected = ReferenceEquals(link, item);

        QrSelectedBadgeText.Text = item.ShortBadge;
        QrSelectedTitleText.Text = item.Title;

        try
        {
            QrImage.Source = string.IsNullOrWhiteSpace(item.Url)
                ? null
                : QrCodeGenerator.RenderWpfBitmap(
                    item.Url,
                    pixelsPerModule: 8,
                    quietZone: 3,
                    darkColor: Color.FromRgb(0x1F, 0x1E, 0x1C),
                    lightColor: Colors.White);
        }
        catch
        {
            QrImage.Source = null;
        }

        if (animate)
        {
            JellyMotion.JellyPopIn(QrCardBorder, 240);
        }
    }

    private void SubscriptionCard_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: SubscriptionLinkItem link } card)
            return;

        bool changed = !link.IsSelected;
        SelectLink(link, animate: changed);
        JellyMotion.JellySquishPop(card);
        e.Handled = true;
    }

    private void Header_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.Left && e.ButtonState == MouseButtonState.Pressed)
        {
            try { DragMove(); } catch { }
        }
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();

    protected override void OnClosed(EventArgs e)
    {
        probeCts.Cancel();
        probeCts.Dispose();
        Animations.StopBreathingPulse(CheckPulseDot);
        QrImage.Source = null;
        LinksList.ItemsSource = null;
        RecoveryList.ItemsSource = null;
        base.OnClosed(e);
    }

    private void Copy_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: SubscriptionLinkItem link } button)
            return;

        if (TrySetClipboardText(link.Url))
        {
            SetStatus($"✅ 已复制「{link.Title}」链接", isError: false);
            JellyMotion.JellySquishPop(button);
        }
    }

    private void CopyAll_Click(object sender, RoutedEventArgs e)
    {
        if (primaryLinks.Count == 0)
            return;

        if (primaryLinks.Count == 1)
        {
            if (TrySetClipboardText(primaryLinks[0].Url))
            {
                SetStatus("✅ 已复制订阅链接到剪贴板", isError: false);
                JellyMotion.JellySquishPop(CopyAllButton);
            }
            return;
        }

        var sb = new StringBuilder();
        sb.AppendLine(userLabel != null ? $"【{userLabel} · 专属订阅链接】" : "【专属订阅链接】");
        for (int i = 0; i < primaryLinks.Count; i++)
        {
            var item = primaryLinks[i];
            sb.AppendLine($"{i + 1}. {item.Title}");
            sb.AppendLine(item.Url);
            if (i < primaryLinks.Count - 1)
                sb.AppendLine();
        }

        if (TrySetClipboardText(sb.ToString().TrimEnd()))
        {
            SetStatus($"✅ 已复制全部 {primaryLinks.Count} 份订阅链接（含标签说明）", isError: false);
            JellyMotion.JellySquishPop(CopyAllButton);
        }
    }

    private void CopyGuide_Click(object sender, RoutedEventArgs e)
    {
        if (primaryLinks.Count == 0)
            return;

        var sb = new StringBuilder();
        sb.AppendLine(userLabel != null
            ? $"你好 {userLabel}！以下是你的专属节点订阅配置与使用指南："
            : "你好！以下是你的专属节点订阅配置与使用指南：");
        sb.AppendLine();
        sb.AppendLine("【订阅配置链接】");

        if (primaryLinks.Count >= 3)
        {
            sb.AppendLine("1. 双节点合并订阅（推荐日常使用）：");
            sb.AppendLine(primaryLinks[0].Url);
            sb.AppendLine();
            sb.AppendLine($"2. {primaryTag} 单独订阅：");
            sb.AppendLine(primaryLinks[1].Url);
            sb.AppendLine();
            sb.AppendLine($"3. {secondaryTag} 单独订阅：");
            sb.AppendLine(primaryLinks[2].Url);
        }
        else
        {
            for (int i = 0; i < primaryLinks.Count; i++)
            {
                sb.AppendLine($"{i + 1}. {primaryLinks[i].Title}：");
                sb.AppendLine(primaryLinks[i].Url);
                if (i < primaryLinks.Count - 1)
                    sb.AppendLine();
            }
        }

        if (!string.IsNullOrWhiteSpace(usagePageUrl))
        {
            sb.AppendLine();
            sb.AppendLine("【本月个人流量与到期查询】");
            sb.AppendLine(usagePageUrl);
        }

        sb.AppendLine();
        if (primaryLinks.Count >= 3)
        {
            sb.AppendLine("【3 步快速导入】");
            sb.AppendLine("1) 电脑端（Clash Verge / Clash Meta / Mihomo）：进入「订阅」页面 → 粘贴“合并订阅”链接并点击「导入」，随后开启「系统代理」即可。");
            sb.AppendLine("2) 手机端（Shadowrocket / Clash Meta）：点击右上角「+」→ 选择「订阅」粘贴链接（或直接扫描本窗口右侧二维码）→ 更新订阅并连接。");
            sb.AppendLine($"3) 使用建议：日常优先使用“双节点合并订阅”；若需固定出口可切换 {primaryTag} 或 {secondaryTag} 单独订阅。链接含个人凭据，请勿外传。");
        }
        else
        {
            sb.AppendLine("【快速导入说明】");
            sb.AppendLine("1) 电脑端（v2rayN / Clash Verge / sing-box）：复制上方链接 → 在客户端中选择「从剪贴板导入」或「添加订阅」。");
            sb.AppendLine("2) 手机端（Shadowrocket / v2rayNG / NekoBox）：直接扫描右侧二维码，或复制链接后从剪贴板导入并更新配置。");
            sb.AppendLine("3) 提示：链接包含个人凭据，请妥善保管，勿公开分享。");
        }

        if (TrySetClipboardText(sb.ToString().TrimEnd()))
        {
            SetStatus(
                !string.IsNullOrWhiteSpace(usagePageUrl)
                    ? "✅ 已复制完整用户使用指南（含订阅链接、个人流量查询页与导入教程）"
                    : "✅ 已复制用户使用指南（含订阅链接与导入教程）",
                isError: false);
            JellyMotion.JellySquishPop(CopyGuideButton);
        }
    }

    private async void CheckLinks_Click(object sender, RoutedEventArgs e)
    {
        if (isChecking || primaryLinks.Count == 0)
            return;

        if (primaryLinks.All(x => IsDirectNodeUri(x.Url)))
        {
            foreach (var item in primaryLinks)
            {
                item.StatusKind = SubscriptionLinkStatusKind.Ok;
                item.StatusText = "节点 URI · 免拉取";
            }
            SetStatus("ℹ️ 当前为单节点导入 URI，无需 HTTP 订阅拉取，可直接复制或扫码导入", isError: false);
            JellyMotion.JellyPulse(CheckLinksButton);
            return;
        }

        isChecking = true;
        CheckLinksButton.IsEnabled = false;
        CheckActivityText.Text = primaryLinks.Count == 1
            ? "正在向订阅服务器校验链接中…"
            : $"正在向订阅服务器校验 {primaryLinks.Count} 份链接中…";
        CheckActivityPanel.Visibility = Visibility.Visible;
        Animations.StartBreathingPulse(CheckPulseDot);

        foreach (var item in primaryLinks)
        {
            item.StatusKind = SubscriptionLinkStatusKind.Checking;
            item.StatusText = "校验中…";
        }

        try
        {
            await Task.WhenAll(primaryLinks.Select(item => ProbeSingleLinkAsync(item, probeCts.Token)));

            if (!probeCts.IsCancellationRequested)
            {
                int okCount = primaryLinks.Count(x => x.StatusKind == SubscriptionLinkStatusKind.Ok);
                bool allOk = okCount == primaryLinks.Count;
                SetStatus(
                    allOk
                        ? $"✅ 实时校验通过：全部 {okCount} 份订阅链接均可用"
                        : $"⚠️ 校验完成：{okCount}/{primaryLinks.Count} 份可用，请检查异常项",
                    isError: !allOk);
                JellyMotion.JellyPulse(CheckLinksButton);
            }
        }
        finally
        {
            isChecking = false;
            CheckLinksButton.IsEnabled = true;
            Animations.StopBreathingPulse(CheckPulseDot);
            CheckActivityPanel.Visibility = Visibility.Collapsed;
        }
    }

    private static async Task ProbeSingleLinkAsync(SubscriptionLinkItem item, CancellationToken dialogToken)
    {
        if (IsDirectNodeUri(item.Url))
        {
            item.StatusKind = SubscriptionLinkStatusKind.Ok;
            item.StatusText = "节点 URI · 免拉取";
            return;
        }

        if (!Uri.TryCreate(item.Url, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            item.StatusKind = SubscriptionLinkStatusKind.Error;
            item.StatusText = "格式无效";
            return;
        }

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(dialogToken);
        timeoutCts.CancelAfter(TimeSpan.FromSeconds(10));

        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, uri);
            using var response = await ProbeClient.SendAsync(request, HttpCompletionOption.ResponseContentRead, timeoutCts.Token);

            if (!response.IsSuccessStatusCode)
            {
                item.StatusKind = SubscriptionLinkStatusKind.Error;
                item.StatusText = $"异常 · HTTP {(int)response.StatusCode}";
                return;
            }

            byte[] payload = await response.Content.ReadAsByteArrayAsync(timeoutCts.Token);
            string head = Encoding.UTF8.GetString(payload, 0, Math.Min(payload.Length, 256)).TrimStart();
            if (payload.Length == 0 ||
                head.StartsWith("<!DOCTYPE", StringComparison.OrdinalIgnoreCase) ||
                head.StartsWith("<html", StringComparison.OrdinalIgnoreCase))
            {
                item.StatusKind = SubscriptionLinkStatusKind.Error;
                item.StatusText = "异常 · 内容无效";
                return;
            }

            string sizeText = payload.Length >= 1024
                ? $"{payload.Length / 1024.0:F1} KB"
                : $"{payload.Length} B";

            item.StatusKind = SubscriptionLinkStatusKind.Ok;
            item.StatusText = $"可用 · {sizeText}";
        }
        catch (OperationCanceledException) when (dialogToken.IsCancellationRequested)
        {
            // Dialog closed while probing; leave silently
        }
        catch (OperationCanceledException)
        {
            item.StatusKind = SubscriptionLinkStatusKind.Error;
            item.StatusText = "超时 · 无响应";
        }
        catch (HttpRequestException ex)
        {
            item.StatusKind = SubscriptionLinkStatusKind.Error;
            item.StatusText = ex.StatusCode is { } sc
                ? $"异常 · HTTP {(int)sc}"
                : "不可达 · 连接失败";
        }
        catch
        {
            item.StatusKind = SubscriptionLinkStatusKind.Error;
            item.StatusText = "校验失败";
        }
    }

    private void RecoveryToggle_Click(object sender, RoutedEventArgs e)
    {
        recoveryExpanded = !recoveryExpanded;

        if (recoveryExpanded)
        {
            RecoveryPanel.Visibility = Visibility.Visible;
            Animations.FadeIn(RecoveryPanel, 220);
            RecoveryToggleText.Text = $"收起备用直连恢复入口 ({recoveryLinks.Count} 份)";
            RecoveryChevron.RenderTransform = new RotateTransform(0);
        }
        else
        {
            RecoveryPanel.Visibility = Visibility.Collapsed;
            RecoveryToggleText.Text = $"展开备用直连恢复入口 ({recoveryLinks.Count} 份)";
            RecoveryChevron.RenderTransform = new RotateTransform(-90);
        }
    }

    private bool TrySetClipboardText(string text)
    {
        try
        {
            Clipboard.SetText(text);
            return true;
        }
        catch
        {
            SetStatus("⚠️ 剪贴板正忙，请稍后重试", isError: true);
            return false;
        }
    }

    private void SetStatus(string message, bool isError)
    {
        CopyStatusText.Text = message;
        CopyStatusText.SetResourceReference(TextBlock.ForegroundProperty, isError ? "Warning" : "Success");
    }
}
