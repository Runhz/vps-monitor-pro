using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;
using Microsoft.Win32;
using VpsMonitorPro.Core;
using VpsMonitorPro.UI;
using IoPath = System.IO.Path;

namespace VpsMonitorPro;

public sealed class UsagePercentToBrushConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        double pct = value switch
        {
            double d => d,
            float f => f,
            int i => i,
            _ => 0.0
        };

        if (pct >= 90.0)
            return ClaudeTheme.GetBrush("Danger", "#C44536");
        if (pct >= 70.0)
            return ClaudeTheme.GetBrush("Warning", "#C57B1C");

        bool isSecondary = string.Equals(parameter as string, "jp", StringComparison.OrdinalIgnoreCase) ||
                           string.Equals(parameter as string, "secondary", StringComparison.OrdinalIgnoreCase);
        return isSecondary
            ? ClaudeTheme.GetBrush("Success", "#2F7D57")
            : ClaudeTheme.GetBrush("Accent", "#D97757");
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => Binding.DoNothing;
}

public partial class MainWindow : Window
{
    private const double NavItemStepY = 46.0;
    private static readonly UTF8Encoding Utf8NoBom = new(false, true);
    private static readonly JsonSerializerOptions PrettyJsonOptions = new() { WriteIndented = true };
    private static readonly TimeZoneInfo TaipeiTz = ResolveTaipeiTimeZone();

    private readonly DispatcherTimer refreshTimer = new() { Interval = TimeSpan.FromSeconds(60) };
    private readonly DispatcherTimer activityClockTimer = new() { Interval = TimeSpan.FromMilliseconds(100) };
    private readonly DispatcherTimer toastTimer = new() { Interval = TimeSpan.FromSeconds(3.5) };
    private readonly DispatcherTimer pipelineAutoDismissTimer = new() { Interval = TimeSpan.FromSeconds(3.5) };

    private readonly ObservableCollection<UserDisplayItem> overviewUsers = [];
    private readonly ObservableCollection<UserDisplayItem> allUsers = [];
    private readonly ObservableCollection<UserDisplayItem> filteredUsers = [];
    private readonly ObservableCollection<DirectProbeResult> directProbes = [];
    private readonly ObservableCollection<EventLogItem> eventItems = [];

    private readonly PipelineProgress pipeline = new();

    private AppProfileConfig currentProfile = new();
    private AppSecrets currentSecrets = new();

    private bool isRefreshing;
    private bool isOperating;
    private string currentBusyVerb = "";
    private bool isDarkTheme;
    private bool isPreviewMode;
    private bool isDemoMode;
    private bool previewActivityPinned;
    private string activeUserFilter = "all";
    private bool chartCurrentMonthOnly = true;
    private bool isUpdatingSettingsUi;

    private JsonElement[] historyData = [];
    private string? currentServerMonth;
    private MonthlyComparisonSnapshot? lastMonthlyComparison;

    // Cached live NIC, Xray & resource telemetry
    private double lastPrimaryXrayGb;
    private long? lastPrimaryNicRx;
    private long? lastPrimaryNicTx;
    private double? lastPrimaryUptime;
    private (DateTimeOffset Timestamp, long RxBytes, long TxBytes)? prevPrimaryNicSample;
    private ServerResourceMetrics? lastPrimaryResources;
    private ServerNodeStatus? lastPrimaryNodeStatus;

    private double lastSecondaryXrayGb;
    private long? lastSecondaryNicRx;
    private long? lastSecondaryNicTx;
    private double? lastSecondaryUptime;
    private (DateTimeOffset Timestamp, long RxBytes, long TxBytes)? prevSecondaryNicSample;
    private ServerResourceMetrics? lastSecondaryResources;
    private ServerNodeStatus? lastSecondaryNodeStatus;

    private RegionQuotaSnapshot? lastPrimaryQuotaSnapshot;
    private RegionQuotaSnapshot? lastSecondaryQuotaSnapshot;
    private bool lastSingleNodeDisplay;

    public MainWindow()
    {
        InitializeComponent();

        isPreviewMode = Environment.GetCommandLineArgs().Contains("--render-preview");
        isDarkTheme = ClaudeTheme.IsDark;

        PipelineStepsControl.ItemsSource = pipeline.Steps;
        PipelineLogList.ItemsSource = pipeline.LogEntries;
        OverviewUserGrid.ItemsSource = overviewUsers;
        UserManagementGrid.ItemsSource = filteredUsers;
        DirectRadarControl.ItemsSource = directProbes;
        TimelineEventGrid.ItemsSource = eventItems;

        DirectRadarEmptyHint.Visibility = Visibility.Visible;

        string iconPath = IoPath.Combine(AppContext.BaseDirectory, "VpsTrafficMonitor.ico");
        if (File.Exists(iconPath))
            Icon = new BitmapImage(new Uri(iconPath));

        refreshTimer.Tick += async (_, _) =>
        {
            if (AutoRefreshCheck.IsChecked == true && !isRefreshing && !isOperating && currentProfile.IsConfigured && !isDemoMode)
                await RefreshAllAsync();
        };
        activityClockTimer.Tick += (_, _) =>
        {
            pipeline.TickElapsed();
            LiveActivityTimerText.Text = pipeline.ElapsedDisplay;
            PipelineElapsedText.Text = pipeline.ElapsedDisplay;
        };
        toastTimer.Tick += (_, _) =>
        {
            toastTimer.Stop();
            Animations.FadeOut(ToastNotification, 200);
        };
        pipelineAutoDismissTimer.Tick += (_, _) =>
        {
            pipelineAutoDismissTimer.Stop();
            if (!pipeline.IsBusy && PipelineHud.Visibility == Visibility.Visible)
                Animations.FadeOut(PipelineHud, 220);
        };

        Loaded += MainWindow_Loaded;
        Closing += MainWindow_Closing;
        StateChanged += MainWindow_StateChanged;
    }

    private static TimeZoneInfo ResolveTaipeiTimeZone()
    {
        try
        {
            return TimeZoneInfo.FindSystemTimeZoneById("Taipei Standard Time");
        }
        catch
        {
            try
            {
                return TimeZoneInfo.FindSystemTimeZoneById("Asia/Taipei");
            }
            catch
            {
                return TimeZoneInfo.CreateCustomTimeZone("UTC+8", TimeSpan.FromHours(8), "UTC+8", "UTC+8");
            }
        }
    }

    private async void MainWindow_Loaded(object sender, RoutedEventArgs e)
    {
        UpdateThemeControls();
        UpdateEnvironmentInfo();
        UpdateWindowChromeState();

        currentProfile = AppConfigStore.LoadProfile();
        currentSecrets = AppConfigStore.LoadSecrets();
        PopulateSettingsUi(currentProfile, currentSecrets);
        LoadSavedQuotaSettings(currentProfile, currentSecrets);

        if (isPreviewMode)
            return;

        await LoadTimelineDataAsync();
        refreshTimer.Start();

        if (!currentProfile.IsConfigured)
        {
            isDemoMode = true;
            SeedPreviewData();
            OnboardingBanner.Visibility = Visibility.Visible;
            GlobalStatusText.Text = "演示体验模式 · 点击横幅接入服务器";
            return;
        }

        isDemoMode = false;
        OnboardingBanner.Visibility = Visibility.Collapsed;
        ApplyNodeDisplayContext(currentProfile);
        await RefreshAllAsync();
    }

    private void MainWindow_Closing(object? sender, CancelEventArgs e)
    {
        if (isOperating && !isPreviewMode)
        {
            bool confirmed = ClaudeConfirmDialog.Show(
                this,
                "后台任务正在执行",
                $"当前正在「{currentBusyVerb}」中，强行退出可能导致远程操作尚未完成校验。确定要立即关闭窗口吗？",
                confirmText: "仍然退出",
                cancelText: "继续等待",
                isDanger: true);

            if (!confirmed)
            {
                e.Cancel = true;
                return;
            }
        }

        refreshTimer.Stop();
        activityClockTimer.Stop();
        toastTimer.Stop();
        pipelineAutoDismissTimer.Stop();
        Animations.StopBreathingPulse(ActivityPulseDot);
        Animations.StopContinuousRotation(RefreshSpinner);
    }

    private void MainWindow_StateChanged(object? sender, EventArgs e) => UpdateWindowChromeState();

    private void UpdateWindowChromeState()
    {
        if (WindowState == WindowState.Maximized)
        {
            RootWindowGrid.Margin = new Thickness(7);
            WindowOuterBorder.BorderThickness = new Thickness(0);
            MaximizeIconPath.Data = Geometry.Parse("M 1.5 3.5 H 8.5 V 10.5 H 1.5 Z M 3.5 3.5 V 1.5 H 10.5 V 8.5 H 8.5");
        }
        else
        {
            RootWindowGrid.Margin = new Thickness(0);
            WindowOuterBorder.BorderThickness = new Thickness(1);
            MaximizeIconPath.Data = Geometry.Parse("M 1.5 1.5 H 10.5 V 10.5 H 1.5 Z");
        }
    }

    private void MinimizeWindow_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    private void MaximizeWindow_Click(object sender, RoutedEventArgs e)
    {
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
    }

    private void CloseWindow_Click(object sender, RoutedEventArgs e) => Close();

    #region UNIFIED TRACKED ACTIVITY WRAPPER

    private async Task<bool> RunTrackedActionAsync(
        string busyVerb,
        string pipelineTitle,
        string[] steps,
        Func<Task> action,
        bool lockOperation = true)
    {
        if (lockOperation && isOperating)
        {
            string activeVerb = string.IsNullOrWhiteSpace(currentBusyVerb) ? "执行后台任务" : currentBusyVerb;
            ShowToast($"当前正在「{activeVerb}」中，请稍候完成", GetSemanticHex("Warning"));
            JellyMotion.JellyPulse(LiveActivityPill);
            return false;
        }

        if (lockOperation)
            isOperating = true;

        string previousVerb = currentBusyVerb;
        currentBusyVerb = busyVerb;

        pipelineAutoDismissTimer.Stop();
        pipeline.Start(pipelineTitle, steps);
        PipelineActionText.Text = pipelineTitle;
        PipelineElapsedText.Text = "0.0s";
        SetActivityPillBusy(busyVerb);
        activityClockTimer.Start();

        try
        {
            await action();
            return true;
        }
        finally
        {
            activityClockTimer.Stop();
            pipeline.TickElapsed();
            PipelineElapsedText.Text = pipeline.ElapsedDisplay;

            if (lockOperation)
                isOperating = false;

            currentBusyVerb = lockOperation ? "" : previousVerb;
            UpdateActivityPillFinished(pipeline.Status != PipelineStatus.Failed);
            SchedulePipelineAutoDismiss();
        }
    }

    private void SetActivityPillBusy(string busyVerb, string elapsedOverride = "0.0s")
    {
        LiveActivityText.Text = $"正在{busyVerb}中…";
        LiveActivityTimerText.Text = elapsedOverride;
        LiveActivityTimerBadge.Visibility = Visibility.Visible;

        ActivityPulseDot.SetResourceReference(Shape.FillProperty, "Accent");
        LiveActivityPill.SetResourceReference(Border.BackgroundProperty, "AccentSubtle");
        LiveActivityPill.SetResourceReference(Border.BorderBrushProperty, "BorderAccent");
        Animations.StartBreathingPulse(ActivityPulseDot);
    }

    private void UpdateActivityPillFinished(bool success)
    {
        Animations.StopBreathingPulse(ActivityPulseDot);
        if (previewActivityPinned)
            return;

        if (success)
        {
            LiveActivityText.Text = isDemoMode ? "演示体验模式 · 本地就绪" : "链路就绪 · 实时监测";
            LiveActivityTimerText.Text = pipeline.ElapsedDisplay;
            LiveActivityTimerBadge.Visibility = pipeline.ElapsedSeconds > 0 ? Visibility.Visible : Visibility.Collapsed;
            ActivityPulseDot.SetResourceReference(Shape.FillProperty, "Success");
            LiveActivityPill.SetResourceReference(Border.BackgroundProperty, "Surface");
            LiveActivityPill.SetResourceReference(Border.BorderBrushProperty, "BorderDefault");
        }
        else
        {
            LiveActivityText.Text = "通信异常 · 点击查看详情";
            LiveActivityTimerText.Text = pipeline.ElapsedDisplay;
            LiveActivityTimerBadge.Visibility = Visibility.Visible;
            ActivityPulseDot.SetResourceReference(Shape.FillProperty, "Danger");
            LiveActivityPill.SetResourceReference(Border.BackgroundProperty, "DangerSubtle");
            LiveActivityPill.SetResourceReference(Border.BorderBrushProperty, "Danger");
        }
    }

    private void SchedulePipelineAutoDismiss()
    {
        pipelineAutoDismissTimer.Stop();
        pipelineAutoDismissTimer.Start();
    }

    private void LiveActivityPill_Click(object sender, MouseButtonEventArgs e)
    {
        if (PipelineHud.Visibility == Visibility.Visible)
        {
            Animations.FadeOut(PipelineHud, 180);
        }
        else
        {
            pipelineAutoDismissTimer.Stop();
            JellyMotion.JellyPopIn(PipelineHud, 240);
        }
    }

    private void ClosePipelineHud_Click(object sender, RoutedEventArgs e)
    {
        pipelineAutoDismissTimer.Stop();
        Animations.FadeOut(PipelineHud, 180);
    }

    private void TogglePipelineLog_Click(object sender, RoutedEventArgs e)
    {
        PipelineLogViewer.Visibility = PipelineLogViewer.Visibility == Visibility.Visible
            ? Visibility.Collapsed
            : Visibility.Visible;
    }

    #endregion

    #region DYNAMIC NODE DISPLAY & SINGLE/DUAL MODE LAYOUT

    private static bool IsSingleNodeMode(AppProfileConfig profile, MonitorFetchResult? monitor = null)
    {
        if (profile.Mode == BackendMode.ThreeXUi)
            return true;
        if (!profile.SecondaryNode.Enabled)
            return true;
        if (profile.Mode == BackendMode.CustomBridge && monitor != null && monitor.SecondaryNode == null)
            return true;
        return false;
    }

    private void ApplyNodeDisplayContext(AppProfileConfig profile, MonitorFetchResult? monitor = null)
    {
        bool singleNode = IsSingleNodeMode(profile, monitor);
        lastSingleNodeDisplay = singleNode;

        string primaryName = string.IsNullOrWhiteSpace(profile.PrimaryNode.Name) ? "Primary Node" : profile.PrimaryNode.Name.Trim();
        string primaryTag = string.IsNullOrWhiteSpace(profile.PrimaryNode.RegionTag) ? "NODE-1" : profile.PrimaryNode.RegionTag.Trim();
        string secondaryName = string.IsNullOrWhiteSpace(profile.SecondaryNode.Name) ? "Backup Node" : profile.SecondaryNode.Name.Trim();
        string secondaryTag = string.IsNullOrWhiteSpace(profile.SecondaryNode.RegionTag) ? "NODE-2" : profile.SecondaryNode.RegionTag.Trim();

        // Sidebar
        SidebarQuotaSectionTitle.Text = singleNode ? "节点真实剩余配额" : "双机真实剩余配额";
        SidebarPrimaryNameText.Text = primaryName;
        SidebarSecondaryNameText.Text = secondaryName;
        SidebarSecondaryQuotaCard.Visibility = singleNode ? Visibility.Collapsed : Visibility.Visible;

        string shortPrimary = ShortNodeDisplayName(primaryName);
        string shortSecondary = ShortNodeDisplayName(secondaryName);

        // Overview Cards
        PrimaryServerTitleText.Text = primaryName;
        PrimaryRegionTagText.Text = primaryTag;
        PrimaryQuotaTitleText.Text = $"{shortPrimary} · 剩余配额";
        PrimaryTrafficSubtitleText.Text = profile.Mode == BackendMode.ThreeXUi
            ? "3x-ui 面板入站累计流量"
            : "Xray / 代理当月累计流量";

        SecondaryServerTitleText.Text = secondaryName;
        SecondaryRegionTagText.Text = secondaryTag;
        SecondaryQuotaTitleText.Text = $"{shortSecondary} · 剩余配额";
        SecondaryTrafficSubtitleText.Text = "Xray / 代理当月累计流量";

        SecondaryServerActivePanel.Visibility = singleNode ? Visibility.Collapsed : Visibility.Visible;
        SecondaryServerDisabledPanel.Visibility = singleNode ? Visibility.Visible : Visibility.Collapsed;
        SecondaryQuotaActivePanel.Visibility = singleNode ? Visibility.Collapsed : Visibility.Visible;
        SecondaryQuotaDisabledPanel.Visibility = singleNode ? Visibility.Visible : Visibility.Collapsed;

        // Overview Table & Monthly Comparison
        OverviewColPrimary.Header = $"{shortPrimary} 用量 / 限额";
        OverviewColSecondary.Header = $"{shortSecondary} 用量 / 限额";
        OverviewColSecondary.Visibility = singleNode ? Visibility.Collapsed : Visibility.Visible;
        OverviewUsersSourceText.Text = profile.Mode switch
        {
            BackendMode.ThreeXUi => "来自 3x-ui 面板实时统计",
            BackendMode.NativeSshXray => singleNode ? "来自 OpenSSH + Xray 采集" : "来自双机 OpenSSH + Xray 采集",
            _ => "来自自定义脚本桥接"
        };

        OverviewPrimaryCompareTitle.Text = $"{primaryName} · 月度对比";
        OverviewSecondaryCompareTitle.Text = $"{secondaryName} · 月度对比";
        OverviewSecondaryCompareBox.Visibility = singleNode ? Visibility.Collapsed : Visibility.Visible;

        // Page 1 Users Table & Protocol Split
        UserPrimaryQuotaCol.Header = $"{primaryName} 用量 / 配额";
        UserSecondaryQuotaCol.Header = $"{secondaryName} 用量 / 配额";
        UserSecondaryQuotaCol.Visibility = singleNode ? Visibility.Collapsed : Visibility.Visible;
        PrimaryRouteSplitTitle.Text = $"{primaryName} 分流占比";
        SecondaryRouteSplitTitle.Text = $"{secondaryName} 分流占比";

        // Page 3 Timeline
        TimelinePrimaryCompareTitle.Text = $"{primaryName} · {primaryTag}";
        TimelineSecondaryCompareTitle.Text = $"{secondaryName} · {secondaryTag}";
        TimelineSecondaryCompareBox.Visibility = singleNode ? Visibility.Collapsed : Visibility.Visible;
        TimelineCompareGapCol.Width = singleNode ? new GridLength(0) : new GridLength(18);
        TimelineCompareSecondaryCol.Width = singleNode ? new GridLength(0) : new GridLength(1, GridUnitType.Star);
        ChartLegendPrimaryText.Text = $"{primaryName} (GB)";
        ChartLegendSecondaryText.Text = $"{secondaryName} (GB)";
        ChartLegendSecondaryDot.Visibility = singleNode ? Visibility.Collapsed : Visibility.Visible;
        ChartLegendSecondaryText.Visibility = singleNode ? Visibility.Collapsed : Visibility.Visible;

        // Page 4 Quota/Anchor section titles
        SettingsPrimaryApiTitle.Text = $"{primaryName} · SolusVM Client API";
        SettingsSecondaryApiTitle.Text = $"{secondaryName} · UCloud / SurferCloud OpenAPI";
        SettingsPrimaryAnchorTitle.Text = $"{primaryName} · 网卡校准锚点";
        SettingsSecondaryAnchorTitle.Text = $"{secondaryName} · 网卡校准锚点";
    }

    #endregion

    #region REFRESH, TELEMETRY, DIRECT SPEED & REAL QUOTA PIPELINE

    public async Task RefreshAllAsync()
    {
        if (isRefreshing)
        {
            ShowToast("正在同步节点流量、直连测速与真实配额中，请稍候", GetSemanticHex("Warning"));
            return;
        }

        currentProfile = AppConfigStore.LoadProfile();
        currentSecrets = AppConfigStore.LoadSecrets();

        if (!currentProfile.IsConfigured)
        {
            isDemoMode = true;
            OnboardingBanner.Visibility = Visibility.Visible;
            await ProbeDirectRoutesAsync();
            ShowToast("当前处于演示模式 · 可前往设置接入你自己的服务器", GetSemanticHex("Accent"));
            return;
        }

        isDemoMode = false;
        OnboardingBanner.Visibility = Visibility.Collapsed;
        ApplyNodeDisplayContext(currentProfile);

        isRefreshing = true;
        RefreshButton.IsEnabled = false;
        RefreshButtonText.Text = "同步中…";
        Animations.StartContinuousRotation(RefreshSpinner, 900);

        try
        {
            string modeLabel = currentProfile.Mode switch
            {
                BackendMode.ThreeXUi => "3x-ui 面板 REST API",
                BackendMode.NativeSshXray => "Linux OpenSSH + Xray",
                BackendMode.CustomBridge => "Custom Bridge",
                _ => "后端采集"
            };

            await RunTrackedActionAsync(
                busyVerb: "刷新节点流量与真实配额",
                pipelineTitle: $"{modeLabel}、独立直连测速与三级配额同步",
                steps: ["校验后端与运行环境", "拉取节点资源与用户流量", "本机直连并发测速 (4轮中位)", "查询服务商真实剩余配额", "更新视图与历史曲线"],
                lockOperation: false,
                action: async () =>
                {
                    try
                    {
                        pipeline.AdvanceStep(0, $"正在初始化 {modeLabel} 与零代理直连测速器...");
                        pipeline.AdvanceStep(1, $"并发采集 {currentProfile.PrimaryNode.Name} 实时状态与用户配额...");
                        var monitorTask = OpenSourceBackendService.FetchMonitorAsync(currentProfile, currentSecrets);

                        pipeline.AdvanceStep(2, "脱离本机代理，独立并发直连已配置节点与公共探针...");
                        var directTask = DirectSpeedTester.ProbeConfiguredTargetsAsync(currentProfile, samplesPerTarget: 4);

                        await Task.WhenAll(monitorTask, directTask);
                        var monitorResult = await monitorTask;
                        var directResults = await directTask;

                        ApplyDirectProbeResults(directResults);

                        if (!monitorResult.Ok)
                        {
                            if (monitorResult.PrimaryNode != null)
                                ApplyNodeStatusOnly(true, monitorResult.PrimaryNode, null, null, null);
                            if (monitorResult.SecondaryNode != null)
                                ApplyNodeStatusOnly(false, monitorResult.SecondaryNode, null, null, null);

                            string errMsg = monitorResult.Errors.Count > 0
                                ? string.Join("；", monitorResult.Errors)
                                : "后端未返回有效的节点监控数据，请检查连接配置。";
                            throw new InvalidOperationException(errMsg);
                        }

                        ApplyMonitorResult(monitorResult);
                        RecordHistory(monitorResult, directResults);
                        RecordEvent("全网同步", $"{monitorResult.SourceSummary} 同步成功（共 {monitorResult.Users.Count} 个账号）", "info");
                        await LoadTimelineDataAsync();

                        pipeline.AdvanceStep(3, "并发解析服务商真实剩余配额（API / 网卡增量 / 面板统计）...");
                        var primaryQuotaTask = ProviderQuotaService.ResolveQuotaAsync(
                            "primary",
                            currentProfile.PrimaryNode,
                            lastPrimaryXrayGb,
                            lastPrimaryNicRx,
                            lastPrimaryNicTx,
                            lastPrimaryUptime);

                        Task<RegionQuotaSnapshot>? secondaryQuotaTask = !IsSingleNodeMode(currentProfile, monitorResult)
                            ? ProviderQuotaService.ResolveQuotaAsync(
                                "secondary",
                                currentProfile.SecondaryNode,
                                lastSecondaryXrayGb,
                                lastSecondaryNicRx,
                                lastSecondaryNicTx,
                                lastSecondaryUptime)
                            : null;

                        if (secondaryQuotaTask != null)
                            await Task.WhenAll(primaryQuotaTask, secondaryQuotaTask);
                        else
                            await primaryQuotaTask;

                        pipeline.AdvanceStep(4, "渲染配额卡片、直连雷达与用户实时表格...");
                        ApplyQuotaSnapshot("primary", await primaryQuotaTask);
                        if (secondaryQuotaTask != null)
                            ApplyQuotaSnapshot("secondary", await secondaryQuotaTask);

                        if (monitorResult.Errors.Count > 0)
                        {
                            string warning = $"部分同步：{string.Join("；", monitorResult.Errors)}";
                            pipeline.Finish(true, warning);
                            GlobalStatusText.Text = warning;
                            ShowToast("已同步可用节点；部分节点存在告警", GetSemanticHex("Warning"));
                        }
                        else
                        {
                            pipeline.Finish(true, $"{monitorResult.SourceSummary} 同步完成");
                            GlobalStatusText.Text = $"已同步 · {monitorResult.SourceSummary}";
                            ShowToast("节点流量与直连测速已刷新", GetSemanticHex("Success"));
                        }

                        LastUpdatedTimeText.Text = $"上次同步: {DateTime.Now:HH:mm:ss}";
                    }
                    catch (Exception ex)
                    {
                        string msg = ProcessRunner.Redact(ex.Message);
                        pipeline.Finish(false, "同步失败: " + msg);
                        GlobalStatusText.Text = "同步失败: " + msg;
                        RecordEvent("同步异常", msg, "error");
                        ShowToast("刷新失败: " + msg, GetSemanticHex("Danger"));
                    }
                });
        }
        finally
        {
            isRefreshing = false;
            RefreshButton.IsEnabled = true;
            RefreshButtonText.Text = "刷新全网";
            Animations.StopContinuousRotation(RefreshSpinner);
        }
    }

    private async void ProbeDirectRoutes_Click(object sender, RoutedEventArgs e) => await ProbeDirectRoutesAsync();
    private async void DirectStatusPill_Click(object sender, MouseButtonEventArgs e) => await ProbeDirectRoutesAsync();

    private async Task ProbeDirectRoutesAsync()
    {
        var profileForProbe = currentProfile;
        await RunTrackedActionAsync(
            busyVerb: "执行本机直连测速",
            pipelineTitle: "独立直连多节点测速（Zero-Proxy TCP + 公共 HTTPS 4 轮中位采样）",
            steps: ["初始化零代理 HTTP/TCP 探针", "并发执行 4 轮直连采样", "统计中位延迟、抖动与丢包"],
            lockOperation: false,
            action: async () =>
            {
                try
                {
                    pipeline.AdvanceStep(0, "正在并发直连已配置节点端口与公共 HTTPS 探针...");
                    var results = await DirectSpeedTester.ProbeConfiguredTargetsAsync(profileForProbe, samplesPerTarget: 4);

                    pipeline.AdvanceStep(2, "计算各目标中位延迟、抖动与丢包率...");
                    ApplyDirectProbeResults(results);

                    int aliveCount = results.Count(r => r.Alive);
                    pipeline.Finish(aliveCount > 0, $"直连测速完成：{aliveCount}/{results.Count} 路目标可达");
                    RecordEvent("直连测速", $"完成本机独立直连探测：{aliveCount}/{results.Count} 路可达", aliveCount > 0 ? "info" : "warn");
                    ShowToast($"独立直连测速完成（{aliveCount}/{results.Count} 可达）",
                        GetSemanticHex(aliveCount > 0 ? "Success" : "Warning"));
                }
                catch (Exception ex)
                {
                    string msg = ProcessRunner.Redact(ex.Message);
                    pipeline.Finish(false, "直连测速异常: " + msg);
                    ShowToast("直连测速失败: " + msg, GetSemanticHex("Danger"));
                }
            });
    }

    private void ApplyDirectProbeResults(IReadOnlyList<DirectProbeResult> results)
    {
        directProbes.Clear();
        foreach (var item in results)
        {
            directProbes.Add(AdjustProbeColorForTheme(item));
        }
        DirectRadarEmptyHint.Visibility = directProbes.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

        string primaryTag = currentProfile.PrimaryNode.RegionTag;
        string secondaryTag = currentProfile.SecondaryNode.RegionTag;

        var primaryBest = directProbes
            .Where(r => r.Alive && (string.Equals(r.RegionTag, primaryTag, StringComparison.OrdinalIgnoreCase) ||
                                    r.RegionTag.Equals("US", StringComparison.OrdinalIgnoreCase) ||
                                    r.Name.StartsWith(currentProfile.PrimaryNode.Name, StringComparison.OrdinalIgnoreCase)))
            .OrderBy(r => r.MedianMs)
            .FirstOrDefault();

        var secondaryBest = !lastSingleNodeDisplay
            ? directProbes
                .Where(r => r.Alive && (string.Equals(r.RegionTag, secondaryTag, StringComparison.OrdinalIgnoreCase) ||
                                        r.RegionTag.Equals("JP", StringComparison.OrdinalIgnoreCase) ||
                                        r.Name.StartsWith(currentProfile.SecondaryNode.Name, StringComparison.OrdinalIgnoreCase)))
                .OrderBy(r => r.MedianMs)
                .FirstOrDefault()
            : null;

        var cfBest = directProbes
            .Where(r => r.Alive && r.RegionTag.Equals("CF", StringComparison.OrdinalIgnoreCase))
            .OrderBy(r => r.MedianMs)
            .FirstOrDefault();

        var overallBest = directProbes.Where(r => r.Alive).OrderBy(r => r.MedianMs).FirstOrDefault();

        if (primaryBest != null && secondaryBest != null)
        {
            DirectStatusText.Text = $"{ShortTag(primaryTag, "主")} {primaryBest.MedianMs}ms · {ShortTag(secondaryTag, "备")} {secondaryBest.MedianMs}ms";
            bool fast = primaryBest.MedianMs < 320 && secondaryBest.MedianMs < 320;
            DirectStatusDot.SetResourceReference(Shape.FillProperty, fast ? "Success" : "Warning");
        }
        else if (primaryBest != null && cfBest != null)
        {
            DirectStatusText.Text = $"{ShortTag(primaryTag, "主")} {primaryBest.MedianMs}ms · CF {cfBest.MedianMs}ms";
            DirectStatusDot.SetResourceReference(Shape.FillProperty, primaryBest.MedianMs < 300 ? "Success" : "Warning");
        }
        else if (primaryBest != null)
        {
            DirectStatusText.Text = $"{ShortTag(primaryTag, "主节点")} {primaryBest.MedianMs}ms";
            DirectStatusDot.SetResourceReference(Shape.FillProperty, primaryBest.MedianMs < 300 ? "Success" : "Warning");
        }
        else if (overallBest != null)
        {
            DirectStatusText.Text = $"直连 {ShortTag(overallBest.RegionTag, overallBest.Name)} {overallBest.MedianMs}ms";
            DirectStatusDot.SetResourceReference(Shape.FillProperty, overallBest.MedianMs < 260 ? "Success" : "Warning");
        }
        else if (directProbes.Count > 0)
        {
            DirectStatusText.Text = "直连目标均超时";
            DirectStatusDot.SetResourceReference(Shape.FillProperty, "Danger");
        }
        else
        {
            DirectStatusText.Text = "待直连测速";
            DirectStatusDot.SetResourceReference(Shape.FillProperty, "TextMuted");
        }

        int alive = directProbes.Count(r => r.Alive);
        OverviewDirectSummaryText.Text = directProbes.Count > 0
            ? (overallBest != null
                ? $"直连雷达：{alive}/{directProbes.Count} 路可达 · 最快 {overallBest.Name} ({overallBest.MedianMs} ms)"
                : $"直连雷达：0/{directProbes.Count} 路可达，请检查本机网络或节点端口")
            : "独立直连雷达就绪 · 支持随时一键并发测速";
    }

    private static string ShortNodeDisplayName(string rawName)
    {
        int dotIdx = rawName.IndexOf('·');
        string candidate = dotIdx > 0 ? rawName[..dotIdx].Trim() : rawName.Trim();
        if (candidate.Length > 14)
            candidate = candidate[..14];
        return string.IsNullOrWhiteSpace(candidate) ? rawName.Trim() : candidate;
    }

    private static string ShortTag(string? raw, string fallback)
    {
        string text = string.IsNullOrWhiteSpace(raw) ? fallback : raw.Trim();
        return text.Length > 10 ? text[..10] : text;
    }

    private DirectProbeResult AdjustProbeColorForTheme(DirectProbeResult r)
    {
        string color = !r.Alive
            ? GetSemanticHex("Danger")
            : r.QualityLabel is "极佳" || (r.QualityLabel == "稳定" && r.LossPercent == 0.0)
                ? GetSemanticHex("Success")
                : GetSemanticHex("Warning");
        return r with { CategoryColor = color };
    }

    private void ApplyMonitorResult(MonitorFetchResult result)
    {
        DateTimeOffset sampleTime = DateTimeOffset.UtcNow;
        ApplyNodeDisplayContext(currentProfile, result);

        if (!string.IsNullOrWhiteSpace(result.MonthLabel))
            currentServerMonth = result.MonthLabel;

        string periodLabel = FormatPeriodLabel(result.MonthLabel ?? currentServerMonth);

        // Primary Node
        if (result.PrimaryNode != null)
        {
            lastPrimaryNodeStatus = result.PrimaryNode;
            lastPrimaryXrayGb = result.PrimaryXrayGb > 0 ? result.PrimaryXrayGb : result.PrimaryNode.UsedGb;
            lastPrimaryNicRx = result.PrimaryNicRx;
            lastPrimaryNicTx = result.PrimaryNicTx;
            lastPrimaryUptime = result.PrimaryResources?.UptimeSeconds;

            var resolvedResources = ResolveLiveSpeed(
                result.PrimaryResources,
                sampleTime,
                result.PrimaryNicRx,
                result.PrimaryNicTx,
                ref prevPrimaryNicSample);
            lastPrimaryResources = resolvedResources;

            ApplyNodeStatusOnly(true, result.PrimaryNode, resolvedResources, result.PrimaryNicRx, result.PrimaryNicTx, periodLabel);
        }

        // Secondary Node
        if (result.SecondaryNode != null && !lastSingleNodeDisplay)
        {
            lastSecondaryNodeStatus = result.SecondaryNode;
            lastSecondaryXrayGb = result.SecondaryXrayGb > 0 ? result.SecondaryXrayGb : result.SecondaryNode.UsedGb;
            lastSecondaryNicRx = result.SecondaryNicRx;
            lastSecondaryNicTx = result.SecondaryNicTx;
            lastSecondaryUptime = result.SecondaryResources?.UptimeSeconds;

            var resolvedResources = ResolveLiveSpeed(
                result.SecondaryResources,
                sampleTime,
                result.SecondaryNicRx,
                result.SecondaryNicTx,
                ref prevSecondaryNicSample);
            lastSecondaryResources = resolvedResources;

            ApplyNodeStatusOnly(false, result.SecondaryNode, resolvedResources, result.SecondaryNicRx, result.SecondaryNicTx, periodLabel);
        }

        // Sync User Collections (Page 0 & Page 1)
        SyncUsersToCollections(result.Users);
    }

    private void SyncUsersToCollections(IReadOnlyList<UserDisplayItem> users)
    {
        string? prevSelectedId = (UserManagementGrid.SelectedItem as UserDisplayItem)?.Id;

        overviewUsers.Clear();
        allUsers.Clear();

        foreach (var u in users)
        {
            u.SingleNodeMode = lastSingleNodeDisplay;
            if (string.IsNullOrWhiteSpace(u.Note) && !string.IsNullOrWhiteSpace(u.InboundRemark))
                u.Note = u.InboundRemark;

            overviewUsers.Add(u);
            allUsers.Add(u);
        }

        FilterUsers();
        UsersCountSummaryText.Text = lastSingleNodeDisplay
            ? $"共 {allUsers.Count} 个账号 · {currentProfile.PrimaryNode.Name}"
            : $"共 {allUsers.Count} 个账号 · {currentProfile.PrimaryNode.Name} / {currentProfile.SecondaryNode.Name}";

        if (!string.IsNullOrEmpty(prevSelectedId))
            UserManagementGrid.SelectedItem = filteredUsers.FirstOrDefault(x => x.Id == prevSelectedId);

        if (UserManagementGrid.SelectedItem == null && filteredUsers.Count > 0)
            UserManagementGrid.SelectedItem = filteredUsers[0];
        else if (UserManagementGrid.SelectedItem is UserDisplayItem sel)
            UpdateSelectedUserProtocolPanel(sel);
    }

    private void ApplyNodeStatusOnly(
        bool isPrimary,
        ServerNodeStatus status,
        ServerResourceMetrics? resources,
        long? nicRx,
        long? nicTx,
        string? periodLabel = null)
    {
        string period = periodLabel ?? FormatPeriodLabel(currentServerMonth);
        string usedText = $"{status.UsedGb:F2} GB";
        string resourceLine = FormatResourceLine(resources);
        string speedLine = FormatSpeedAndUptimeLine(resources);

        string certText = status.CertDaysLeft >= 0 ? $"{status.CertDaysLeft}天" : "面板/未知";
        string svcText = string.IsNullOrWhiteSpace(status.ServiceSummary)
            ? (status.ServicesActive ? "服务正常" : "服务异常")
            : status.ServiceSummary;
        string detailLine = $"磁盘可用 {status.DiskFreeGb:F1}G · 证书 {certText} · {svcText}";
        string nicLine = FormatNicBrief(nicRx, nicTx);

        if (isPrimary)
        {
            PrimaryUsedBytesText.Text = usedText;
            PrimaryPeriodText.Text = period;
            SetNodeStatusBadge(PrimaryStatusBadge, PrimaryStatusText, status.ServicesActive, status.StatusText);
            PrimaryResourceText.Text = resourceLine;
            PrimaryLiveSpeedText.Text = speedLine;
            PrimaryDetailText.Text = detailLine;
            PrimaryNicBriefText.Text = nicLine;
        }
        else
        {
            SecondaryUsedBytesText.Text = usedText;
            SecondaryPeriodText.Text = period;
            SetNodeStatusBadge(SecondaryStatusBadge, SecondaryStatusText, status.ServicesActive, status.StatusText);
            SecondaryResourceText.Text = resourceLine;
            SecondaryLiveSpeedText.Text = speedLine;
            SecondaryDetailText.Text = detailLine;
            SecondaryNicBriefText.Text = nicLine;
        }
    }

    private static ServerResourceMetrics? ResolveLiveSpeed(
        ServerResourceMetrics? metrics,
        DateTimeOffset sampleTime,
        long? nicRx,
        long? nicTx,
        ref (DateTimeOffset Timestamp, long RxBytes, long TxBytes)? prevSample)
    {
        if (metrics == null)
            return null;

        double rxMbps = metrics.LiveRxMbps;
        double txMbps = metrics.LiveTxMbps;

        if (nicRx.HasValue && nicTx.HasValue)
        {
            if (rxMbps < 0 || txMbps < 0)
            {
                if (prevSample.HasValue)
                {
                    var prev = prevSample.Value;
                    double dt = (sampleTime - prev.Timestamp).TotalSeconds;
                    if (dt >= 0.5 && nicRx.Value >= prev.RxBytes && nicTx.Value >= prev.TxBytes)
                    {
                        rxMbps = (nicRx.Value - prev.RxBytes) * 8.0 / (dt * 1_000_000.0);
                        txMbps = (nicTx.Value - prev.TxBytes) * 8.0 / (dt * 1_000_000.0);
                    }
                }
            }
            prevSample = (sampleTime, nicRx.Value, nicTx.Value);
        }

        return metrics with
        {
            LiveRxMbps = Math.Round(rxMbps, 2),
            LiveTxMbps = Math.Round(txMbps, 2)
        };
    }

    private static string FormatPeriodLabel(string? month)
    {
        if (!string.IsNullOrWhiteSpace(month))
            return $"{month.Trim()} 自然月";

        var now = TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, TaipeiTz);
        return $"{now:yyyy-MM} 自然月";
    }

    private static string FormatResourceLine(ServerResourceMetrics? m)
    {
        if (m == null || (m.MemTotalMb <= 0 && m.CpuPercent <= 0))
            return "CPU -- · 内存 -- · 负载 --";

        return m.MemTotalMb > 0
            ? $"CPU {m.CpuPercent:F1}% · 内存 {m.MemPercent:F1}% · 负载 {m.Load1m:F2}"
            : $"CPU {m.CpuPercent:F1}% · 负载 {m.Load1m:F2}";
    }

    private static string FormatSpeedAndUptimeLine(ServerResourceMetrics? m)
    {
        if (m == null)
            return "网速 等待下轮采样 · 运行 -- 天";

        string speed = m.LiveRxMbps >= 0 && m.LiveTxMbps >= 0
            ? $"↓ {m.LiveRxMbps:F1} / ↑ {m.LiveTxMbps:F1} Mbps"
            : "等待下轮采样";
        string uptime = m.UptimeSeconds > 0
            ? $"运行 {m.UptimeSeconds / 86400.0:F1} 天"
            : "运行时间 --";
        return $"{speed} · {uptime}";
    }

    private void ApplyQuotaSnapshot(string slot, RegionQuotaSnapshot snap)
    {
        bool isPrimary = string.Equals(slot, "primary", StringComparison.OrdinalIgnoreCase) ||
                         string.Equals(slot, "us", StringComparison.OrdinalIgnoreCase);
        if (isPrimary) lastPrimaryQuotaSnapshot = snap;
        else lastSecondaryQuotaSnapshot = snap;

        string compactBadge = snap.SourceKind switch
        {
            QuotaSourceKind.ProviderApi => "API 实时",
            QuotaSourceKind.NicAnchor => "网卡推算",
            _ => "统计估算"
        };

        string badgeBgKey = snap.SourceKind switch
        {
            QuotaSourceKind.ProviderApi => "SuccessSubtle",
            QuotaSourceKind.NicAnchor => "AccentSubtle",
            _ => "SurfaceSubtle"
        };
        string badgeFgKey = snap.SourceKind switch
        {
            QuotaSourceKind.ProviderApi => "Success",
            QuotaSourceKind.NicAnchor => "Accent",
            _ => "TextSecondary"
        };

        string barBrushKey = snap.PercentUsed >= 90.0
            ? "Danger"
            : snap.PercentUsed >= 75.0
                ? "Warning"
                : (isPrimary ? "Accent" : "Success");

        string remainingHero = $"剩余 {snap.RemainingGb:F1} GB";
        string usedLine = $"已用 {snap.UsedGb:F1} / {snap.TotalGb:F0} GB · {snap.PercentUsed:F1}%";
        string sidebarTotal = $"{snap.UsedGb:F1} / {snap.TotalGb:F0} GB";

        string currMonthLabel = lastMonthlyComparison?.CurrentMonth
            ?? currentServerMonth
            ?? TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, TaipeiTz).ToString("yyyy-MM", CultureInfo.InvariantCulture);
        double prevMonthGb = isPrimary ? (lastMonthlyComparison?.PreviousUsGb ?? 0.0) : (lastMonthlyComparison?.PreviousJpGb ?? 0.0);
        string prevSuffix = prevMonthGb > 0 ? $" · 上月 {prevMonthGb:F1} GB" : "";

        string noteLine = snap.SourceKind == QuotaSourceKind.XrayEstimate
            ? $"周期：{currMonthLabel} 自然月{prevSuffix}"
            : $"{snap.ResetDateText}{(prevMonthGb > 0 ? prevSuffix : $" · 累计 {snap.XrayUsedGb:F2} GB")}";

        if (isPrimary)
        {
            PrimaryQuotaRemainingText.Text = remainingHero;
            PrimaryQuotaSourceText.Text = snap.SourceBadge;
            PrimaryQuotaSourceBadge.SetResourceReference(Border.BackgroundProperty, badgeBgKey);
            PrimaryQuotaSourceText.SetResourceReference(TextBlock.ForegroundProperty, badgeFgKey);
            PrimaryQuotaSourceBadge.ToolTip = snap.SourceDetail;

            SetProgressValue(OverviewPrimaryPlanProgressBar, snap.PercentUsed);
            OverviewPrimaryPlanProgressBar.SetResourceReference(ProgressBar.ForegroundProperty, barBrushKey);
            OverviewPrimaryPlanTotalText.Text = usedLine;
            OverviewPrimaryPlanNoteText.Text = noteLine;
            OverviewPrimaryPlanNoteText.ToolTip = snap.SourceDetail;
            PrimaryConfigureQuotaChip.Visibility = snap.SourceKind == QuotaSourceKind.XrayEstimate ? Visibility.Visible : Visibility.Collapsed;

            SidebarPrimaryRemainingText.Text = remainingHero;
            SidebarPrimarySourceText.Text = compactBadge;
            SidebarPrimarySourceBadge.SetResourceReference(Border.BackgroundProperty, badgeBgKey);
            SidebarPrimarySourceText.SetResourceReference(TextBlock.ForegroundProperty, badgeFgKey);
            SetProgressValue(SidebarPrimaryProgressBar, snap.PercentUsed);
            SidebarPrimaryProgressBar.SetResourceReference(ProgressBar.ForegroundProperty, barBrushKey);
            SidebarPrimaryTotalText.Text = sidebarTotal;
            SidebarPrimaryPercentText.Text = $"{snap.PercentUsed:F1}%";
        }
        else
        {
            SecondaryQuotaRemainingText.Text = remainingHero;
            SecondaryQuotaSourceText.Text = snap.SourceBadge;
            SecondaryQuotaSourceBadge.SetResourceReference(Border.BackgroundProperty, badgeBgKey);
            SecondaryQuotaSourceText.SetResourceReference(TextBlock.ForegroundProperty, badgeFgKey);
            SecondaryQuotaSourceBadge.ToolTip = snap.SourceDetail;

            SetProgressValue(OverviewSecondaryPlanProgressBar, snap.PercentUsed);
            OverviewSecondaryPlanProgressBar.SetResourceReference(ProgressBar.ForegroundProperty, barBrushKey);
            OverviewSecondaryPlanTotalText.Text = usedLine;
            OverviewSecondaryPlanNoteText.Text = noteLine;
            OverviewSecondaryPlanNoteText.ToolTip = snap.SourceDetail;
            SecondaryConfigureQuotaChip.Visibility = snap.SourceKind == QuotaSourceKind.XrayEstimate ? Visibility.Visible : Visibility.Collapsed;

            SidebarSecondaryRemainingText.Text = remainingHero;
            SidebarSecondarySourceText.Text = compactBadge;
            SidebarSecondarySourceBadge.SetResourceReference(Border.BackgroundProperty, badgeBgKey);
            SidebarSecondarySourceText.SetResourceReference(TextBlock.ForegroundProperty, badgeFgKey);
            SetProgressValue(SidebarSecondaryProgressBar, snap.PercentUsed);
            SidebarSecondaryProgressBar.SetResourceReference(ProgressBar.ForegroundProperty, barBrushKey);
            SidebarSecondaryTotalText.Text = sidebarTotal;
            SidebarSecondaryPercentText.Text = $"{snap.PercentUsed:F1}%";
        }
    }

    private void SetProgressValue(ProgressBar bar, double targetValue)
    {
        if (isPreviewMode)
        {
            bar.BeginAnimation(RangeBase.ValueProperty, null);
            bar.Value = Math.Clamp(targetValue, bar.Minimum, bar.Maximum);
        }
        else
        {
            Animations.AnimateProgress(bar, targetValue, 420);
        }
    }

    private static void SetNodeStatusBadge(Border badge, TextBlock text, bool active, string? customStatusText = null)
    {
        text.Text = string.IsNullOrWhiteSpace(customStatusText)
            ? (active ? "在线" : "异常")
            : customStatusText;
        badge.SetResourceReference(Border.BackgroundProperty, active ? "SuccessSubtle" : "DangerSubtle");
        text.SetResourceReference(TextBlock.ForegroundProperty, active ? "Success" : "Danger");
    }

    private static string FormatNicBrief(long? rx, long? tx)
    {
        if (!rx.HasValue || !tx.HasValue)
            return "网卡累计 · 实时统计待读取";

        return $"网卡累计 · RX {rx.Value / 1e9:F1} GB · TX {tx.Value / 1e9:F1} GB";
    }

    private void RecordHistory(MonitorFetchResult result, IReadOnlyList<DirectProbeResult>? directResults)
    {
        try
        {
            double? primaryGb = result.PrimaryNode != null
                ? Math.Round(result.PrimaryXrayGb > 0 ? result.PrimaryXrayGb : result.PrimaryNode.UsedGb, 3)
                : null;
            double? secondaryGb = result.SecondaryNode != null
                ? Math.Round(result.SecondaryXrayGb > 0 ? result.SecondaryXrayGb : result.SecondaryNode.UsedGb, 3)
                : null;

            StoreManager.Append("history.jsonl", new
            {
                at = DateTimeOffset.UtcNow.ToString("o"),
                us_gb = primaryGb,
                jp_gb = secondaryGb,
                primary_gb = primaryGb,
                secondary_gb = secondaryGb,
                direct_probes = directResults?.Select(p => new
                {
                    name = p.Name,
                    region = p.RegionTag,
                    alive = p.Alive,
                    median_ms = p.MedianMs,
                    jitter_ms = p.JitterMs,
                    loss_percent = p.LossPercent
                })
            });
        }
        catch
        {
            // Ignore local telemetry persistence errors so monitoring never stops
        }
    }

    private static void RecordEvent(string kind, string message, string severity = "info")
    {
        try
        {
            StoreManager.Append("events.jsonl", new
            {
                at = DateTimeOffset.UtcNow.ToString("o"),
                kind,
                message = ProcessRunner.Redact(message),
                severity
            });
        }
        catch
        {
            // Ignore non-critical audit append errors
        }
    }

    #endregion

    #region USER MANAGEMENT OPERATIONS (3x-ui / Native SSH / Custom Bridge)

    public async Task LoadUsersAsync()
    {
        if (isDemoMode)
        {
            FilterUsers();
            ShowToast("演示模式下显示示例用户数据 · 请前往设置接入服务器", GetSemanticHex("Accent"));
            return;
        }

        await RunTrackedActionAsync(
            busyVerb: "同步用户与配额清单",
            pipelineTitle: "从当前配置的后端拉取最新用户与流量配额",
            steps: ["校验后端配置", "读取用户与入站统计", "渲染用户表格与协议面板"],
            lockOperation: true,
            action: LoadUsersCoreAsync);
    }

    private async Task LoadUsersCoreAsync()
    {
        try
        {
            currentProfile = AppConfigStore.LoadProfile();
            currentSecrets = AppConfigStore.LoadSecrets();
            ApplyNodeDisplayContext(currentProfile);

            pipeline.AdvanceStep(0, $"调度 {currentProfile.Mode} 后端采集接口...");
            pipeline.AdvanceStep(1, "正在拉取最新入站账号与用量数据...");
            var monitorResult = await OpenSourceBackendService.FetchMonitorAsync(currentProfile, currentSecrets);

            if (!monitorResult.Ok && monitorResult.Users.Count == 0)
            {
                string err = monitorResult.Errors.Count > 0
                    ? string.Join("；", monitorResult.Errors)
                    : "后端未返回用户清单";
                throw new InvalidOperationException(err);
            }

            pipeline.AdvanceStep(2, "刷新用户列表与协议分流面板...");
            ApplyMonitorResult(monitorResult);
            pipeline.Finish(true, $"已同步 {allUsers.Count} 位用户资料");
            ShowToast($"用户清单已同步（共 {allUsers.Count} 人）", GetSemanticHex("Success"));
        }
        catch (Exception ex)
        {
            string msg = ProcessRunner.Redact(ex.Message);
            pipeline.Finish(false, "用户列表同步失败: " + msg);
            ShowToast("用户加载失败: " + msg, GetSemanticHex("Danger"));
        }
    }

    private void FilterUsers()
    {
        string query = UserSearchBox?.Text?.Trim().ToLowerInvariant() ?? "";
        if (UserSearchPlaceholder != null)
            UserSearchPlaceholder.Visibility = string.IsNullOrEmpty(query) ? Visibility.Visible : Visibility.Collapsed;

        filteredUsers.Clear();
        foreach (var u in allUsers)
        {
            bool matchesQuery = string.IsNullOrEmpty(query) ||
                u.Name.ToLowerInvariant().Contains(query) ||
                u.Note.ToLowerInvariant().Contains(query) ||
                u.InboundRemark.ToLowerInvariant().Contains(query) ||
                u.Id.ToLowerInvariant().Contains(query);

            if (!matchesQuery)
                continue;

            bool matchesFilter = activeUserFilter switch
            {
                "high" => u.IsHighUsage,
                "expiring" => u.IsExpiringSoon,
                "suspended" => u.Suspended || u.IsExpired,
                _ => true
            };

            if (matchesFilter)
                filteredUsers.Add(u);
        }

        if (UserFilterCountText != null)
            UserFilterCountText.Text = $"显示 {filteredUsers.Count} / {allUsers.Count} 位用户";
    }

    private void UserFilter_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not ToggleButton clicked)
            return;

        FilterAll.IsChecked = ReferenceEquals(clicked, FilterAll);
        FilterHighUsage.IsChecked = ReferenceEquals(clicked, FilterHighUsage);
        FilterExpiring.IsChecked = ReferenceEquals(clicked, FilterExpiring);
        FilterSuspended.IsChecked = ReferenceEquals(clicked, FilterSuspended);

        activeUserFilter = clicked == FilterHighUsage ? "high"
            : clicked == FilterExpiring ? "expiring"
            : clicked == FilterSuspended ? "suspended"
            : "all";

        JellyMotion.JellySquishPop(clicked);
        FilterUsers();
    }

    private void UserSearch_Changed(object sender, TextChangedEventArgs e) => FilterUsers();

    private async void ReloadUsers_Click(object sender, RoutedEventArgs e) => await LoadUsersAsync();

    private void UserSelection_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (UserManagementGrid.SelectedItem is UserDisplayItem user)
            UpdateSelectedUserProtocolPanel(user);
        else
        {
            SelectedUserEmptyHint.Visibility = Visibility.Visible;
            SelectedUserProtocolPanel.Visibility = Visibility.Collapsed;
        }
    }

    private void UpdateSelectedUserProtocolPanel(UserDisplayItem user)
    {
        SelectedUserEmptyHint.Visibility = Visibility.Collapsed;
        SelectedUserProtocolPanel.Visibility = Visibility.Visible;

        string primaryName = string.IsNullOrWhiteSpace(currentProfile.PrimaryNode.Name) ? "Primary Node" : currentProfile.PrimaryNode.Name;
        string secondaryName = string.IsNullOrWhiteSpace(currentProfile.SecondaryNode.Name) ? "Backup Node" : currentProfile.SecondaryNode.Name;

        bool hasPerRouteSplit = (user.UsRealityGb + user.UsHy2Gb + user.UsCfGb) > 1e-6 ||
                                (user.JpRealityGb + user.JpHy2Gb + user.JpCfGb) > 1e-6;

        SelectedUserHeaderText.Text = $"【{user.Name}】协议分流与入站详情";
        SelectedUserSummaryText.Text = lastSingleNodeDisplay
            ? $"{primaryName}: {user.UsDisplay}"
            : $"{primaryName}: {user.UsDisplay}  ·  {secondaryName}: {user.JpDisplay}";

        if (hasPerRouteSplit)
        {
            ProtocolSplitDualPanel.Visibility = Visibility.Visible;
            ProtocolRemarkPanel.Visibility = Visibility.Collapsed;

            PrimaryRouteLegendText.Text = user.UsRoutePercentText;
            PrimaryRealityExactText.Text = $"Reality {user.UsRealityGb:F2} GB";
            PrimaryHy2ExactText.Text = $"HY2 {user.UsHy2Gb:F2} GB";
            PrimaryCfExactText.Text = $"CF {user.UsCfGb:F2} GB";

            UpdateThreeSegmentBar(PrimaryProtocolBarGrid, PrimaryRealityCol, PrimaryHy2Col, PrimaryCfCol,
                PrimaryRealitySeg, PrimaryHy2Seg, PrimaryCfSeg,
                user.UsRealityGb, user.UsHy2Gb, user.UsCfGb);

            if (lastSingleNodeDisplay)
            {
                SecondaryRouteSplitPanel.Visibility = Visibility.Collapsed;
                ProtocolSplitGapCol.Width = new GridLength(0);
                ProtocolSplitSecondaryCol.Width = new GridLength(0);
            }
            else
            {
                SecondaryRouteSplitPanel.Visibility = Visibility.Visible;
                ProtocolSplitGapCol.Width = new GridLength(22);
                ProtocolSplitSecondaryCol.Width = new GridLength(1, GridUnitType.Star);

                SecondaryRouteLegendText.Text = user.JpRoutePercentText;
                SecondaryRealityExactText.Text = $"Reality {user.JpRealityGb:F2} GB";
                SecondaryHy2ExactText.Text = $"HY2 {user.JpHy2Gb:F2} GB";

                UpdateThreeSegmentBar(SecondaryProtocolBarGrid, SecondaryRealityCol, SecondaryHy2Col, SecondaryCfCol,
                    SecondaryRealitySeg, SecondaryHy2Seg, SecondaryCfSeg,
                    user.JpRealityGb, user.JpHy2Gb, user.JpCfGb);
            }
        }
        else
        {
            ProtocolSplitDualPanel.Visibility = Visibility.Collapsed;
            ProtocolRemarkPanel.Visibility = Visibility.Visible;

            string remarkLabel = !string.IsNullOrWhiteSpace(user.InboundRemark)
                ? user.InboundRemark
                : !string.IsNullOrWhiteSpace(user.Protocol)
                    ? user.Protocol.ToUpperInvariant()
                    : "标准入站";

            ProtocolInboundBadgeText.Text = remarkLabel;
            SetProgressValue(ProtocolSingleBar, user.UsPercent);
            ProtocolSingleBar.SetResourceReference(ProgressBar.ForegroundProperty,
                user.UsPercent >= 90.0 ? "Danger" : user.UsPercent >= 70.0 ? "Warning" : "Accent");
            ProtocolRemarkDetailText.Text = $"{user.UsDisplay} · {user.UsRemainingDisplay}";
        }
    }

    private static void UpdateThreeSegmentBar(
        Grid barGrid,
        ColumnDefinition col1, ColumnDefinition col2, ColumnDefinition col3,
        Border seg1, Border seg2, Border seg3,
        double v1, double v2, double v3)
    {
        double s1 = Math.Max(0.0, v1);
        double s2 = Math.Max(0.0, v2);
        double s3 = Math.Max(0.0, v3);
        double total = s1 + s2 + s3;

        if (total <= 1e-6)
        {
            barGrid.Visibility = Visibility.Collapsed;
            return;
        }

        barGrid.Visibility = Visibility.Visible;
        col1.Width = s1 > 1e-6 ? new GridLength(s1, GridUnitType.Star) : new GridLength(0);
        col2.Width = s2 > 1e-6 ? new GridLength(s2, GridUnitType.Star) : new GridLength(0);
        col3.Width = s3 > 1e-6 ? new GridLength(s3, GridUnitType.Star) : new GridLength(0);

        seg1.Visibility = s1 > 1e-6 ? Visibility.Visible : Visibility.Collapsed;
        seg2.Visibility = s2 > 1e-6 ? Visibility.Visible : Visibility.Collapsed;
        seg3.Visibility = s3 > 1e-6 ? Visibility.Visible : Visibility.Collapsed;
    }

    private bool EnsureConfiguredForMutation()
    {
        if (!isDemoMode && currentProfile.IsConfigured)
            return true;

        ShowToast("演示模式不支持写入远端服务器 · 请先在设置页接入你的面板或脚本桥接", GetSemanticHex("Warning"));
        return false;
    }

    private async void AddUser_Click(object sender, RoutedEventArgs e)
    {
        if (isOperating)
        {
            ShowToast($"当前正在「{currentBusyVerb}」中，请稍候完成", GetSemanticHex("Warning"));
            return;
        }
        if (!EnsureConfiguredForMutation())
            return;

        bool singleNode = IsSingleNodeMode(currentProfile);
        var dialog = new UserEditorDialog(
            null,
            currentProfile.PrimaryNode.Name,
            currentProfile.SecondaryNode.Name,
            singleNode) { Owner = this };

        if (dialog.ShowDialog() != true) return;

        string quotaDesc = singleNode
            ? $"总流量配额：{(dialog.UsQuota > 0 ? $"{dialog.UsQuota} GB" : "不限")}"
            : $"{currentProfile.PrimaryNode.Name} 配额：{dialog.UsQuota} GB\n{currentProfile.SecondaryNode.Name} 配额：{dialog.JpQuota} GB";

        bool confirmed = ClaudeConfirmDialog.Show(
            this,
            "确认新增用户",
            $"即将新增用户【{dialog.UserName}】：\n{quotaDesc}\n\n确定向当前后端 ({currentProfile.Mode}) 提交新增请求吗？",
            confirmText: "确认新增",
            cancelText: "取消",
            isDanger: false);

        if (!confirmed) return;

        await ExecuteAdminActionAsync(
            busyVerb: $"新增用户【{dialog.UserName}】",
            actionCall: () => OpenSourceBackendService.AddUserAsync(
                dialog.UserName,
                dialog.UsQuota,
                dialog.JpQuota,
                dialog.Note,
                dialog.Expiry,
                profile: currentProfile,
                secrets: currentSecrets),
            eventKind: "新增用户",
            userLabelForSubDialog: dialog.UserName);
    }

    private async void EditUser_Click(object sender, RoutedEventArgs e)
    {
        if (isOperating)
        {
            ShowToast($"当前正在「{currentBusyVerb}」中，请稍候完成", GetSemanticHex("Warning"));
            return;
        }
        if (!EnsureConfiguredForMutation())
            return;

        if (UserManagementGrid.SelectedItem is not UserDisplayItem user)
        {
            ShowToast("请先在列表中选中要修改的用户", GetSemanticHex("Warning"));
            return;
        }

        bool singleNode = IsSingleNodeMode(currentProfile);
        var dialog = new UserEditorDialog(
            user,
            currentProfile.PrimaryNode.Name,
            currentProfile.SecondaryNode.Name,
            singleNode) { Owner = this };

        if (dialog.ShowDialog() != true) return;

        await ExecuteAdminActionAsync(
            busyVerb: $"更新【{user.Name}】配额与资料",
            actionCall: () => OpenSourceBackendService.UpdateUserQuotaAsync(
                user,
                dialog.UsQuota,
                dialog.JpQuota,
                dialog.Note,
                dialog.Expiry,
                currentProfile,
                currentSecrets),
            eventKind: "更新配额");
    }

    private async void ShowLink_Click(object sender, RoutedEventArgs e)
    {
        if (UserManagementGrid.SelectedItem is not UserDisplayItem user)
        {
            ShowToast("请先在列表中选中要查看订阅与二维码的用户", GetSemanticHex("Warning"));
            return;
        }

        AdminActionResult? actionResult = null;
        await RunTrackedActionAsync(
            busyVerb: $"生成【{user.Name}】专属订阅链接",
            pipelineTitle: $"获取【{user.Name}】订阅链接与离线二维码",
            steps: ["读取账号订阅令牌", "应用订阅链接模板", "生成离线二维码视图"],
            lockOperation: true,
            action: async () =>
            {
                try
                {
                    pipeline.AdvanceStep(0, $"正在解析【{user.Name}】订阅入口...");
                    actionResult = await OpenSourceBackendService.BuildSubscriptionLinkAsync(user, currentProfile, currentSecrets);
                    if (!actionResult.Ok || string.IsNullOrWhiteSpace(actionResult.SubscriptionUrl))
                        throw new InvalidOperationException(actionResult.Message);

                    pipeline.AdvanceStep(2, "准备渲染订阅卡片与离线二维码...");
                    pipeline.Finish(true, actionResult.Message);
                }
                catch (Exception ex)
                {
                    string msg = ProcessRunner.Redact(ex.Message);
                    pipeline.Finish(false, "读取订阅失败: " + msg);
                    ShowToast("读取订阅失败: " + msg, GetSemanticHex("Danger"));
                }
            });

        if (actionResult is { Ok: true } && !string.IsNullOrWhiteSpace(actionResult.SubscriptionUrl))
        {
            var dlg = new SubscriptionLinkDialog(
                actionResult.SubscriptionUrl,
                user.Name,
                currentProfile.PrimaryNode.RegionTag,
                currentProfile.SecondaryNode.RegionTag,
                currentProfile.Subscription.RecoveryHost) { Owner = this };
            dlg.ShowDialog();
        }
    }

    private async void ToggleSuspend_Click(object sender, RoutedEventArgs e)
    {
        if (isOperating)
        {
            ShowToast($"当前正在「{currentBusyVerb}」中，请稍候完成", GetSemanticHex("Warning"));
            return;
        }
        if (!EnsureConfiguredForMutation())
            return;

        if (UserManagementGrid.SelectedItem is not UserDisplayItem user)
        {
            ShowToast("请先在列表中选中用户", GetSemanticHex("Warning"));
            return;
        }

        bool enable = user.Suspended;
        string actionName = enable ? "恢复" : "停用";

        bool confirmed = ClaudeConfirmDialog.Show(
            this,
            $"确认{actionName}用户",
            $"确定要【{actionName}】账号【{user.Name}】吗？\n\n操作将在后端 ({currentProfile.Mode}) 立即生效。",
            confirmText: $"确认{actionName}",
            cancelText: "取消",
            isDanger: !enable);

        if (!confirmed) return;

        await ExecuteAdminActionAsync(
            busyVerb: $"{actionName}用户【{user.Name}】",
            actionCall: () => OpenSourceBackendService.ToggleUserAsync(user, enable, currentProfile, currentSecrets),
            eventKind: $"{actionName}账号");
    }

    private async void ResetTraffic_Click(object sender, RoutedEventArgs e)
    {
        if (isOperating)
        {
            ShowToast($"当前正在「{currentBusyVerb}」中，请稍候完成", GetSemanticHex("Warning"));
            return;
        }
        if (!EnsureConfiguredForMutation())
            return;

        if (UserManagementGrid.SelectedItem is not UserDisplayItem user)
        {
            ShowToast("请先在列表中选中要重置流量的用户", GetSemanticHex("Warning"));
            return;
        }

        bool confirmed = ClaudeConfirmDialog.Show(
            this,
            "确认重置用户流量",
            $"确定要将账号【{user.Name}】的已用流量计数清零吗？\n\n清零后不可恢复，其配额上限与到期时间保持不变。",
            confirmText: "确认清零",
            cancelText: "取消",
            isDanger: false);

        if (!confirmed) return;

        await ExecuteAdminActionAsync(
            busyVerb: $"重置【{user.Name}】已用流量",
            actionCall: () => OpenSourceBackendService.ResetUserTrafficAsync(user, currentProfile, currentSecrets),
            eventKind: "重置流量");
    }

    private async void DeleteUser_Click(object sender, RoutedEventArgs e)
    {
        if (isOperating)
        {
            ShowToast($"当前正在「{currentBusyVerb}」中，请稍候完成", GetSemanticHex("Warning"));
            return;
        }
        if (!EnsureConfiguredForMutation())
            return;

        if (UserManagementGrid.SelectedItem is not UserDisplayItem user)
        {
            ShowToast("请先在列表中选中要删除的用户", GetSemanticHex("Warning"));
            return;
        }

        bool confirmed = ClaudeConfirmDialog.Show(
            this,
            "确认永久删除用户",
            $"确定从后端 ({currentProfile.Mode}) 永久删除账号【{user.Name}】吗？\n\n警告：删除后该账号的 UUID、流量统计与订阅令牌将被移除，无法撤销！",
            confirmText: "永久删除",
            cancelText: "取消",
            isDanger: true);

        if (!confirmed) return;

        await ExecuteAdminActionAsync(
            busyVerb: $"删除用户【{user.Name}】",
            actionCall: () => OpenSourceBackendService.DeleteUserAsync(user, currentProfile, currentSecrets),
            eventKind: "删除账号");
    }

    private async Task ExecuteAdminActionAsync(
        string busyVerb,
        Func<Task<AdminActionResult>> actionCall,
        string eventKind,
        string? userLabelForSubDialog = null)
    {
        string? returnedUrl = null;
        bool succeeded = false;

        await RunTrackedActionAsync(
            busyVerb: busyVerb,
            pipelineTitle: $"账号运维：{busyVerb}",
            steps: ["派发后端操作指令", "等待后端执行与校验", "同步最新用户清单"],
            lockOperation: true,
            action: async () =>
            {
                try
                {
                    pipeline.AdvanceStep(0, $"正在执行 {busyVerb}...");
                    var res = await actionCall();
                    if (!res.Ok)
                        throw new InvalidOperationException(res.Message);

                    returnedUrl = res.SubscriptionUrl;
                    pipeline.AdvanceStep(2, "重新同步用户列表与流量统计...");
                    await LoadUsersCoreAsync();
                    succeeded = true;

                    RecordEvent(eventKind, res.Message, "info");
                    pipeline.Finish(true, res.Message);
                    ShowToast(res.Message, GetSemanticHex("Success"));
                }
                catch (Exception ex)
                {
                    string msg = ProcessRunner.Redact(ex.Message);
                    RecordEvent(eventKind, $"失败: {msg}", "error");
                    pipeline.Finish(false, msg);
                    ShowToast("操作未完成: " + msg, GetSemanticHex("Danger"));
                }
            });

        if (succeeded)
        {
            await RefreshAllAsync();

            if (!string.IsNullOrWhiteSpace(returnedUrl))
            {
                var linkDialog = new SubscriptionLinkDialog(
                    returnedUrl,
                    userLabelForSubDialog,
                    currentProfile.PrimaryNode.RegionTag,
                    currentProfile.SecondaryNode.RegionTag,
                    currentProfile.Subscription.RecoveryHost) { Owner = this };
                linkDialog.ShowDialog();
            }
        }
    }

    #endregion

    #region DIAGNOSTICS, NODE EXIT PROBE & SANITIZED EXPORT

    private async void RunVpsExitProbe_Click(object sender, RoutedEventArgs e)
    {
        await RunTrackedActionAsync(
            busyVerb: "执行节点真实出口测试",
            pipelineTitle: "远端节点真实出口探测 (Google / Cloudflare / Claude API / OpenAI API)",
            steps: ["校验 SSH 节点配置", "远端并发探测 4 路出口", "汇总延迟与 HTTP 状态报告"],
            lockOperation: true,
            action: async () =>
            {
                DiagnosticConsoleBox.Text = "正在通过 OpenSSH 在已配置节点上并发执行真实出口探测...\n" +
                                            "探测目标: Google 204 / Cloudflare 204 / Anthropic API / OpenAI API\n\n";
                try
                {
                    pipeline.AdvanceStep(1, "远端服务器正在并发请求 Google / Cloudflare / Claude / OpenAI...");
                    var (byRegion, error) = await DirectSpeedTester.ProbeNodeExitsViaSshAsync(currentProfile);

                    pipeline.AdvanceStep(2, "整理各节点出口可达性与延迟对比...");
                    var sb = new StringBuilder();
                    sb.AppendLine($"========== 节点真实出口测试报告 ({DateTime.Now:yyyy-MM-dd HH:mm:ss}) ==========");
                    sb.AppendLine("探测模式: 远端服务器直接发起 HTTPS 请求（不受本机代理影响）\n");

                    var nodeSlots = new List<(string Id, string Title)>
                    {
                        (currentProfile.PrimaryNode.Id, $"{currentProfile.PrimaryNode.Name} ({currentProfile.PrimaryNode.RegionTag})")
                    };
                    if (currentProfile.SecondaryNode.Enabled)
                        nodeSlots.Add((currentProfile.SecondaryNode.Id, $"{currentProfile.SecondaryNode.Name} ({currentProfile.SecondaryNode.RegionTag})"));

                    foreach (var (nodeId, title) in nodeSlots)
                    {
                        sb.AppendLine($"【{title}】");
                        if (byRegion.TryGetValue(nodeId, out var items) && items.Count > 0)
                        {
                            foreach (var item in items)
                            {
                                string badge = item.Ok ? "[通过]" : "[异常]";
                                string codeText = item.StatusCode > 0 ? $"HTTP {item.StatusCode}" : "无响应";
                                sb.AppendLine($"   {badge} {item.Target,-16} | {item.LatencyMs,4} ms | {codeText,-9} | {item.Detail}");
                            }
                            int passed = items.Count(i => i.Ok);
                            sb.AppendLine($"   => 汇总: {passed}/{items.Count} 项出口可达");
                        }
                        else
                        {
                            sb.AppendLine("   [未配置 SSH Target 或未返回探针结果]");
                        }
                        sb.AppendLine();
                    }

                    if (!string.IsNullOrWhiteSpace(error))
                        sb.AppendLine($"提示：{error}\n");

                    sb.AppendLine("说明：本检测为纯只读探测，未改动任何代理路由或 Xray 配置文件。");
                    DiagnosticConsoleBox.Text = sb.ToString();

                    bool anySuccess = byRegion.Values.Any(list => list.Any(i => i.Ok));
                    RecordEvent("出口探测", anySuccess ? "完成节点真实出口测试" : (error ?? "未返回探针结果"), anySuccess ? "info" : "warn");
                    pipeline.Finish(anySuccess && string.IsNullOrWhiteSpace(error),
                        string.IsNullOrWhiteSpace(error) ? "节点真实出口测试完成" : error);
                    ShowToast(anySuccess ? "节点出口探测完成" : "出口探测未通过，请查看控制台",
                        GetSemanticHex(anySuccess && string.IsNullOrWhiteSpace(error) ? "Success" : "Warning"));
                }
                catch (Exception ex)
                {
                    string msg = ProcessRunner.Redact(ex.Message);
                    DiagnosticConsoleBox.Text += "\n出口探测异常中断: " + msg;
                    pipeline.Finish(false, "出口探测异常: " + msg);
                    ShowToast("出口探测失败: " + msg, GetSemanticHex("Danger"));
                }
            });
    }

    private async void RunDirectProbeDiag_Click(object sender, RoutedEventArgs e)
    {
        await RunTrackedActionAsync(
            busyVerb: "执行本机直连节点测速",
            pipelineTitle: "本机零代理直连测速与抖动丢包诊断",
            steps: ["初始化零代理探针", "并发执行 4 轮 TCP/HTTPS 采样", "刷新雷达并生成诊断报告"],
            lockOperation: true,
            action: async () =>
            {
                DiagnosticConsoleBox.Text = "正在从本机直接发起直连测速（UseProxy = false，零本地代理干扰）...\n\n";
                try
                {
                    pipeline.AdvanceStep(1, "并发探测已配置节点端口与公共 HTTPS 探针...");
                    var results = await DirectSpeedTester.ProbeConfiguredTargetsAsync(currentProfile, samplesPerTarget: 4);
                    ApplyDirectProbeResults(results);

                    pipeline.AdvanceStep(2, "输出各目标中位延迟、抖动与丢包统计...");
                    var sb = new StringBuilder();
                    sb.AppendLine($"========== 本机独立直连测速报告 ({DateTime.Now:yyyy-MM-dd HH:mm:ss}) ==========");
                    sb.AppendLine("探测方式: 本机直连 TCP/TLS 握手 · 每路 4 轮采样 · 零代理干扰\n");

                    foreach (var r in results)
                    {
                        string lat = r.Alive ? $"{r.MedianMs,4} ms" : "超时失活";
                        sb.AppendLine($"【{r.Name}】({r.ProtocolTag} · {r.Endpoint})");
                        sb.AppendLine($"   └─ 状态: {r.QualityLabel,-4} | 中位延迟: {lat} | 抖动: ±{r.JitterMs} ms | 丢包: {r.LossPercent:0.#}%");
                    }

                    int alive = results.Count(r => r.Alive);
                    sb.AppendLine($"\n汇总：{alive}/{results.Count} 路直连目标可达。同步已更新总览雷达与顶部直连状态胶囊。");
                    DiagnosticConsoleBox.Text = sb.ToString();

                    RecordEvent("直连诊断", $"{alive}/{results.Count} 路直连目标可达", alive > 0 ? "info" : "warn");
                    pipeline.Finish(alive > 0, $"直连测速完成：{alive}/{results.Count} 可达");
                    ShowToast($"本机直连测速完成（{alive}/{results.Count} 可达）",
                        GetSemanticHex(alive > 0 ? "Success" : "Warning"));
                }
                catch (Exception ex)
                {
                    string msg = ProcessRunner.Redact(ex.Message);
                    DiagnosticConsoleBox.Text += "\n直连测速异常: " + msg;
                    pipeline.Finish(false, "直连测速异常: " + msg);
                    ShowToast("直连测速异常: " + msg, GetSemanticHex("Danger"));
                }
            });
    }

    private async void VerifyConnectivity_Click(object sender, RoutedEventArgs e)
    {
        await RunTrackedActionAsync(
            busyVerb: "执行连接与数据一致性自检",
            pipelineTitle: "后端连接状态、工具链可用性与配额一致性自检",
            steps: ["检查本地 OpenSSH / 运行环境", "拉取并核对后端实时状态", "校验配额源与数据完整性"],
            lockOperation: true,
            action: async () =>
            {
                var sb = new StringBuilder();
                sb.AppendLine($"========== 连接与数据一致性自检 ({DateTime.Now:yyyy-MM-dd HH:mm:ss}) ==========");
                sb.AppendLine($"当前后端模式 : {currentProfile.Mode}");
                sb.AppendLine($"OpenSSH 可用 : {(Paths.HasSsh ? $"是 ({Paths.Ssh})" : "否")}");
                sb.AppendLine($"Python 3 可用: {(Paths.HasPython ? $"是 ({Paths.Python})" : "未检测到（仅自定义脚本需用）")}");
                sb.AppendLine($"PowerShell 7 : {(Paths.HasPowerShell7 ? $"是 ({Paths.PowerShell7})" : "未检测到")}");
                sb.AppendLine();

                try
                {
                    pipeline.AdvanceStep(1, "正在执行只读连通性与账号采集校验...");
                    if (!currentProfile.IsConfigured)
                    {
                        sb.AppendLine("[提示] 当前尚未配置后端服务器连接参数（处于演示体验模式）。");
                        sb.AppendLine("       请前往左侧「开源接入与系统设置」填写 3x-ui 面板或 Linux SSH 节点信息。");
                        DiagnosticConsoleBox.Text = sb.ToString();
                        pipeline.Finish(true, "自检完成（待配置后端）");
                        ShowToast("自检完成：尚未配置后端服务器", GetSemanticHex("Warning"));
                        return;
                    }

                    var monitor = await OpenSourceBackendService.FetchMonitorAsync(currentProfile, currentSecrets);
                    pipeline.AdvanceStep(2, "校验节点健康状态与配额解析引擎...");

                    sb.AppendLine($"[后端状态] {(monitor.Ok ? "通过" : "异常")} · 数据源: {monitor.SourceSummary}");
                    if (monitor.PrimaryNode != null)
                    {
                        sb.AppendLine($"[主节点]   {monitor.PrimaryNode.RegionName} ({monitor.PrimaryNode.Region}) -> {monitor.PrimaryNode.StatusText} | 累计 {monitor.PrimaryNode.UsedGb:F2} GB | {monitor.PrimaryNode.ServiceSummary}");
                    }
                    if (monitor.SecondaryNode != null)
                    {
                        sb.AppendLine($"[备用节点] {monitor.SecondaryNode.RegionName} ({monitor.SecondaryNode.Region}) -> {monitor.SecondaryNode.StatusText} | 累计 {monitor.SecondaryNode.UsedGb:F2} GB | {monitor.SecondaryNode.ServiceSummary}");
                    }
                    sb.AppendLine($"[账号汇总] 共识别 {monitor.Users.Count} 条账号记录");

                    if (lastPrimaryQuotaSnapshot != null)
                        sb.AppendLine($"[主配额源] {lastPrimaryQuotaSnapshot.SourceBadge} · {lastPrimaryQuotaSnapshot.SourceDetail}");
                    if (lastSecondaryQuotaSnapshot != null && !lastSingleNodeDisplay)
                        sb.AppendLine($"[备配额源] {lastSecondaryQuotaSnapshot.SourceBadge} · {lastSecondaryQuotaSnapshot.SourceDetail}");

                    if (monitor.Errors.Count > 0)
                    {
                        sb.AppendLine("\n[告警明细]");
                        foreach (var err in monitor.Errors)
                            sb.AppendLine($"  - {ProcessRunner.Redact(err)}");
                    }

                    sb.AppendLine("\n说明：本项为只读配置校验，未对服务器执行任何写入操作。");
                    DiagnosticConsoleBox.Text = sb.ToString();

                    RecordEvent("一致性自检", monitor.Ok ? $"通过（{monitor.Users.Count} 账号）" : "存在连接异常", monitor.Ok ? "info" : "warn");
                    pipeline.Finish(monitor.Ok, monitor.Ok ? "连接与一致性自检通过" : "存在连接异常");
                    ShowToast(monitor.Ok ? "连接与数据一致性自检通过" : "自检发现连接问题",
                        GetSemanticHex(monitor.Ok ? "Success" : "Danger"));
                }
                catch (Exception ex)
                {
                    string msg = ProcessRunner.Redact(ex.Message);
                    sb.AppendLine($"\n[自检异常] {msg}");
                    DiagnosticConsoleBox.Text = sb.ToString();
                    pipeline.Finish(false, "自检异常: " + msg);
                    ShowToast("自检失败: " + msg, GetSemanticHex("Danger"));
                }
            });
    }

    private async void ExportSanitizedDiag_Click(object sender, RoutedEventArgs e)
    {
        var save = new SaveFileDialog
        {
            Filter = "脱敏诊断报告 (*.json)|*.json",
            FileName = $"vps-monitor-diagnostics-{DateTime.Now:yyyyMMdd-HHmm}.json"
        };
        if (save.ShowDialog(this) != true) return;

        await RunTrackedActionAsync(
            busyVerb: "生成脱敏诊断报告",
            pipelineTitle: "导出纯本地自动脱敏 JSON 诊断包（不含密码、私钥与订阅令牌）",
            steps: ["收集节点运行状态与直连结果", "执行隐私凭据脱敏过滤", "写入 UTF-8 JSON 诊断报告"],
            lockOperation: true,
            action: async () =>
            {
                try
                {
                    pipeline.AdvanceStep(0, "正在整合直连探针结果、节点健康度与环境参数...");
                    var probesSnapshot = directProbes.Count > 0
                        ? directProbes.ToList()
                        : await DirectSpeedTester.ProbeConfiguredTargetsAsync(currentProfile, samplesPerTarget: 2);

                    pipeline.AdvanceStep(1, "剥离全部密码、API Key、PrivateKey、SSH 路径与订阅链接...");
                    var report = new
                    {
                        generatedAt = DateTimeOffset.UtcNow.ToString("o"),
                        app = "VPS Monitor Pro (Open-Source Edition)",
                        demoMode = isDemoMode,
                        environment = new
                        {
                            os = Environment.OSVersion.ToString(),
                            dotnet = Environment.Version.ToString(),
                            hasOpenSsh = Paths.HasSsh,
                            hasPython = Paths.HasPython,
                            hasPowerShell7 = Paths.HasPowerShell7
                        },
                        sanitizedConfig = new
                        {
                            mode = currentProfile.Mode.ToString(),
                            isConfigured = currentProfile.IsConfigured,
                            primaryNode = new
                            {
                                name = currentProfile.PrimaryNode.Name,
                                regionTag = currentProfile.PrimaryNode.RegionTag,
                                enabled = currentProfile.PrimaryNode.Enabled,
                                probePorts = currentProfile.PrimaryNode.ProbePorts,
                                planQuotaGb = currentProfile.PrimaryNode.PlanQuotaGb,
                                billingMode = currentProfile.PrimaryNode.BillingMode,
                                hasSshTarget = !string.IsNullOrWhiteSpace(currentProfile.PrimaryNode.SshTarget)
                            },
                            secondaryNode = new
                            {
                                name = currentProfile.SecondaryNode.Name,
                                regionTag = currentProfile.SecondaryNode.RegionTag,
                                enabled = currentProfile.SecondaryNode.Enabled,
                                probePorts = currentProfile.SecondaryNode.ProbePorts,
                                planQuotaGb = currentProfile.SecondaryNode.PlanQuotaGb,
                                billingMode = currentProfile.SecondaryNode.BillingMode,
                                hasSshTarget = !string.IsNullOrWhiteSpace(currentProfile.SecondaryNode.SshTarget)
                            },
                            threeXUiConfigured = !string.IsNullOrWhiteSpace(currentProfile.ThreeXUi.BaseUrl),
                            ignoreTlsErrors = currentProfile.ThreeXUi.IgnoreTlsErrors,
                            customBridgeConfigured = !string.IsNullOrWhiteSpace(currentProfile.CustomBridge.MonitorCommand),
                            providerQuotaApisConfigured = new
                            {
                                primarySolusVm = !string.IsNullOrWhiteSpace(currentSecrets.PrimarySolusKey),
                                secondaryUCloud = !string.IsNullOrWhiteSpace(currentSecrets.SecondaryUCloudPublicKey)
                            }
                        },
                        nodeTelemetry = new
                        {
                            primary = lastPrimaryNodeStatus == null ? null : new
                            {
                                status = lastPrimaryNodeStatus.StatusText,
                                usedGb = lastPrimaryNodeStatus.UsedGb,
                                diskFreeGb = lastPrimaryNodeStatus.DiskFreeGb,
                                servicesActive = lastPrimaryNodeStatus.ServicesActive,
                                resources = lastPrimaryResources
                            },
                            secondary = lastSecondaryNodeStatus == null ? null : new
                            {
                                status = lastSecondaryNodeStatus.StatusText,
                                usedGb = lastSecondaryNodeStatus.UsedGb,
                                diskFreeGb = lastSecondaryNodeStatus.DiskFreeGb,
                                servicesActive = lastSecondaryNodeStatus.ServicesActive,
                                resources = lastSecondaryResources
                            }
                        },
                        quotaSnapshots = new
                        {
                            primary = lastPrimaryQuotaSnapshot == null ? null : new
                            {
                                lastPrimaryQuotaSnapshot.TotalGb,
                                lastPrimaryQuotaSnapshot.UsedGb,
                                lastPrimaryQuotaSnapshot.RemainingGb,
                                lastPrimaryQuotaSnapshot.PercentUsed,
                                lastPrimaryQuotaSnapshot.SourceBadge,
                                sourceDetail = ProcessRunner.Redact(lastPrimaryQuotaSnapshot.SourceDetail)
                            },
                            secondary = lastSecondaryQuotaSnapshot == null ? null : new
                            {
                                lastSecondaryQuotaSnapshot.TotalGb,
                                lastSecondaryQuotaSnapshot.UsedGb,
                                lastSecondaryQuotaSnapshot.RemainingGb,
                                lastSecondaryQuotaSnapshot.PercentUsed,
                                lastSecondaryQuotaSnapshot.SourceBadge,
                                sourceDetail = ProcessRunner.Redact(lastSecondaryQuotaSnapshot.SourceDetail)
                            }
                        },
                        directProbes = probesSnapshot.Select(p => new
                        {
                            p.Name,
                            endpoint = IsPublicProbeEndpoint(p.Endpoint) ? p.Endpoint : "[已脱敏节点端口]",
                            p.RegionTag,
                            p.ProtocolTag,
                            p.Alive,
                            p.MedianMs,
                            p.JitterMs,
                            p.LossPercent,
                            p.QualityLabel
                        })
                    };

                    pipeline.AdvanceStep(2, $"写出脱敏诊断文件至 {IoPath.GetFileName(save.FileName)}...");
                    string json = JsonSerializer.Serialize(report, PrettyJsonOptions);
                    await File.WriteAllTextAsync(save.FileName, json, Utf8NoBom);

                    RecordEvent("导出诊断", $"已导出脱敏诊断报告 {IoPath.GetFileName(save.FileName)}", "info");
                    pipeline.Finish(true, "脱敏诊断报告已保存");
                    ShowToast("脱敏诊断报告已导出", GetSemanticHex("Success"));
                    DiagnosticConsoleBox.Text = $"诊断报告已保存至：\n{save.FileName}\n\n" +
                                                "该文件由程序内建引擎直接生成并完成隐私脱敏，不含任何面板密码、私钥、API Key 或用户订阅链接。";
                }
                catch (Exception ex)
                {
                    string msg = ProcessRunner.Redact(ex.Message);
                    pipeline.Finish(false, "诊断报告导出失败: " + msg);
                    ShowToast("导出失败: " + msg, GetSemanticHex("Danger"));
                }
            });
    }

    private static bool IsPublicProbeEndpoint(string endpoint)
        => endpoint.StartsWith("https://", StringComparison.OrdinalIgnoreCase);

    #endregion

    #region TIMELINE, MONTHLY COMPARISON & SMOOTH DUAL-CURVE CHART

    private sealed record ParsedHistoryPoint(
        DateTimeOffset LocalAt,
        string MonthKey,
        double? PrimaryGb,
        double? SecondaryGb);

    private async void ReloadHistory_Click(object sender, RoutedEventArgs e) => await LoadTimelineDataAsync();

    private async Task LoadTimelineDataAsync()
    {
        var data = await Task.Run(() =>
        {
            var history = StoreManager.Tail("history.jsonl", 5000);
            var events = StoreManager.Tail("events.jsonl", 150);
            return (history, events);
        });

        historyData = data.history;
        eventItems.Clear();

        foreach (var ev in data.events.Reverse())
        {
            string timeStr = ev.TryGetProperty("at", out var at) && DateTimeOffset.TryParse(at.GetString(), out var dt)
                ? TimeZoneInfo.ConvertTime(dt, TaipeiTz).ToString("MM-dd HH:mm:ss", CultureInfo.InvariantCulture)
                : "--";
            string kind = ev.TryGetProperty("kind", out var k) ? k.GetString() ?? "系统" : "系统";
            string msg = ev.TryGetProperty("message", out var m) ? m.GetString() ?? "" : "";
            string sev = ev.TryGetProperty("severity", out var s) ? s.GetString() ?? "info" : "info";
            string color = sev == "error"
                ? GetSemanticHex("Danger")
                : sev == "warn"
                    ? GetSemanticHex("Warning")
                    : GetSemanticHex("Accent");

            eventItems.Add(new EventLogItem(timeStr, kind, msg, color));
        }

        UpdateMonthlyComparisonUI(ComputeMonthlyComparison(historyData));
        DrawTrendChart();
    }

    private MonthlyComparisonSnapshot ComputeMonthlyComparison(JsonElement[] samples)
    {
        var nowTaipei = TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, TaipeiTz);
        string currMonth = !string.IsNullOrWhiteSpace(currentServerMonth)
            ? currentServerMonth!.Trim()
            : nowTaipei.ToString("yyyy-MM", CultureInfo.InvariantCulture);

        string prevMonth = DateTime.TryParseExact(currMonth + "-01", "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var monthStart)
            ? monthStart.AddMonths(-1).ToString("yyyy-MM", CultureInfo.InvariantCulture)
            : nowTaipei.AddMonths(-1).ToString("yyyy-MM", CultureInfo.InvariantCulture);

        var monthPeaks = new Dictionary<string, (double MaxPrimary, double MaxSecondary)>(StringComparer.Ordinal);
        foreach (var h in samples)
        {
            if (!h.TryGetProperty("at", out var atProp) ||
                atProp.ValueKind != JsonValueKind.String ||
                !DateTimeOffset.TryParse(atProp.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var dto))
            {
                continue;
            }

            string mk = TimeZoneInfo.ConvertTime(dto, TaipeiTz).ToString("yyyy-MM", CultureInfo.InvariantCulture);
            double pVal = ReadNullableNumber(h, "primary_gb", "us_gb") ?? 0.0;
            double sVal = ReadNullableNumber(h, "secondary_gb", "jp_gb") ?? 0.0;

            if (monthPeaks.TryGetValue(mk, out var prev))
                monthPeaks[mk] = (Math.Max(prev.MaxPrimary, pVal), Math.Max(prev.MaxSecondary, sVal));
            else
                monthPeaks[mk] = (pVal, sVal);
        }

        double currPrimary = monthPeaks.TryGetValue(currMonth, out var cData) ? cData.MaxPrimary : 0.0;
        double currSecondary = monthPeaks.TryGetValue(currMonth, out var cData2) ? cData2.MaxSecondary : 0.0;
        currPrimary = Math.Max(currPrimary, lastPrimaryXrayGb);
        currSecondary = Math.Max(currSecondary, lastSecondaryXrayGb);

        double prevPrimary = monthPeaks.TryGetValue(prevMonth, out var pData) ? pData.MaxPrimary : 0.0;
        double prevSecondary = monthPeaks.TryGetValue(prevMonth, out var pData2) ? pData2.MaxSecondary : 0.0;

        return new MonthlyComparisonSnapshot(currMonth, prevMonth, currPrimary, prevPrimary, currSecondary, prevSecondary);
    }

    private void UpdateMonthlyComparisonUI(MonthlyComparisonSnapshot snap)
    {
        lastMonthlyComparison = snap;

        double pMax = Math.Max(1.0, Math.Max(snap.PreviousUsGb, snap.CurrentUsGb));
        double sMax = Math.Max(1.0, Math.Max(snap.PreviousJpGb, snap.CurrentJpGb));

        double pPrevPct = snap.PreviousUsGb > 0 ? Math.Clamp(snap.PreviousUsGb / pMax * 100.0, 4.0, 100.0) : 0.0;
        double pCurrPct = snap.CurrentUsGb > 0 ? Math.Clamp(snap.CurrentUsGb / pMax * 100.0, 4.0, 100.0) : 0.0;
        double sPrevPct = snap.PreviousJpGb > 0 ? Math.Clamp(snap.PreviousJpGb / sMax * 100.0, 4.0, 100.0) : 0.0;
        double sCurrPct = snap.CurrentJpGb > 0 ? Math.Clamp(snap.CurrentJpGb / sMax * 100.0, 4.0, 100.0) : 0.0;

        string prevPrimaryText = snap.PreviousUsGb > 0 ? $"{snap.PreviousUsGb:F2} GB" : "暂无记录";
        string prevSecondaryText = snap.PreviousJpGb > 0 ? $"{snap.PreviousJpGb:F2} GB" : "暂无记录";
        string currPrimaryText = $"{snap.CurrentUsGb:F2} GB";
        string currSecondaryText = $"{snap.CurrentJpGb:F2} GB";

        string primaryDelta = snap.PreviousUsGb > 0
            ? $"本月相当于上月 {snap.CurrentUsGb / snap.PreviousUsGb * 100.0:F1}%"
            : $"{snap.CurrentMonth} 本月累计";
        string secondaryDelta = snap.PreviousJpGb > 0
            ? $"本月相当于上月 {snap.CurrentJpGb / snap.PreviousJpGb * 100.0:F1}%"
            : $"{snap.CurrentMonth} 本月累计";

        // Overview compact card
        OverviewPrimaryMonthPairText.Text = $"{snap.PreviousMonth} vs {snap.CurrentMonth}";
        OverviewPrimaryPrevLabel.Text = $"{snap.PreviousMonth} (上月总计)";
        OverviewPrimaryPrevValue.Text = prevPrimaryText;
        OverviewPrimaryCurrLabel.Text = $"{snap.CurrentMonth} (本月至今)";
        OverviewPrimaryCurrValue.Text = currPrimaryText;
        SetProgressValue(OverviewComparePrimaryPrevBar, pPrevPct);
        SetProgressValue(OverviewComparePrimaryCurrBar, pCurrPct);

        OverviewSecondaryMonthPairText.Text = $"{snap.PreviousMonth} vs {snap.CurrentMonth}";
        OverviewSecondaryPrevLabel.Text = $"{snap.PreviousMonth} (上月总计)";
        OverviewSecondaryPrevValue.Text = prevSecondaryText;
        OverviewSecondaryCurrLabel.Text = $"{snap.CurrentMonth} (本月至今)";
        OverviewSecondaryCurrValue.Text = currSecondaryText;
        SetProgressValue(OverviewCompareSecondaryPrevBar, sPrevPct);
        SetProgressValue(OverviewCompareSecondaryCurrBar, sCurrPct);

        // Timeline full comparison card
        TimelinePrimaryCompareDeltaText.Text = primaryDelta;
        TimelinePrimaryPrevLabel.Text = $"{snap.PreviousMonth} (上月总计)";
        TimelinePrimaryPrevValue.Text = prevPrimaryText;
        TimelinePrimaryCurrLabel.Text = $"{snap.CurrentMonth} (本月截至目前)";
        TimelinePrimaryCurrValue.Text = currPrimaryText;
        SetProgressValue(TimelinePrimaryPrevBar, pPrevPct);
        SetProgressValue(TimelinePrimaryCurrBar, pCurrPct);

        TimelineSecondaryCompareDeltaText.Text = secondaryDelta;
        TimelineSecondaryPrevLabel.Text = $"{snap.PreviousMonth} (上月总计)";
        TimelineSecondaryPrevValue.Text = prevSecondaryText;
        TimelineSecondaryCurrLabel.Text = $"{snap.CurrentMonth} (本月截至目前)";
        TimelineSecondaryCurrValue.Text = currSecondaryText;
        SetProgressValue(TimelineSecondaryPrevBar, sPrevPct);
        SetProgressValue(TimelineSecondaryCurrBar, sCurrPct);

        if (lastPrimaryQuotaSnapshot != null) ApplyQuotaSnapshot("primary", lastPrimaryQuotaSnapshot);
        if (lastSecondaryQuotaSnapshot != null && !lastSingleNodeDisplay) ApplyQuotaSnapshot("secondary", lastSecondaryQuotaSnapshot);
    }

    private void ChartMode_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not ToggleButton clicked)
            return;

        ChartModeCurrentMonth.IsChecked = ReferenceEquals(clicked, ChartModeCurrentMonth);
        ChartModeAllMonths.IsChecked = ReferenceEquals(clicked, ChartModeAllMonths);
        chartCurrentMonthOnly = ReferenceEquals(clicked, ChartModeCurrentMonth);

        JellyMotion.JellySquishPop(clicked);
        DrawTrendChart();
    }

    private void TrendCanvas_SizeChanged(object sender, SizeChangedEventArgs e) => DrawTrendChart();

    private void DrawTrendChart()
    {
        TimelineTrendCanvas.Children.Clear();
        double canvasW = TimelineTrendCanvas.ActualWidth;
        double canvasH = TimelineTrendCanvas.ActualHeight;
        if (canvasW < 80 || canvasH < 60) return;

        var parsed = ParseHistoryPoints(historyData);
        string activeMonth = lastMonthlyComparison?.CurrentMonth
            ?? currentServerMonth
            ?? TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, TaipeiTz).ToString("yyyy-MM", CultureInfo.InvariantCulture);

        List<ParsedHistoryPoint> displayPoints;
        if (chartCurrentMonthOnly)
        {
            var currentMonthPoints = parsed.Where(p => p.MonthKey == activeMonth).ToList();
            displayPoints = currentMonthPoints.Count >= 2 ? currentMonthPoints : parsed;
        }
        else
        {
            displayPoints = parsed;
        }

        if (displayPoints.Count < 2)
        {
            var emptyLabel = new TextBlock
            {
                Text = "暂无足够的历史采样点（需至少 2 次刷新采样），完成刷新后此处将自动绘制节点流量走势曲线。",
                FontSize = 12.5,
                Foreground = ClaudeTheme.GetBrush("TextMuted")
            };
            Canvas.SetLeft(emptyLabel, 18);
            Canvas.SetTop(emptyLabel, canvasH / 2 - 10);
            TimelineTrendCanvas.Children.Add(emptyLabel);
            return;
        }

        double maxGb = 1.0;
        foreach (var p in displayPoints)
        {
            if (p.PrimaryGb.HasValue) maxGb = Math.Max(maxGb, p.PrimaryGb.Value);
            if (!lastSingleNodeDisplay && p.SecondaryGb.HasValue) maxGb = Math.Max(maxGb, p.SecondaryGb.Value);
        }
        maxGb *= 1.12;

        const double padLeft = 56;
        const double padRight = 22;
        const double padTop = 20;
        const double padBottom = 28;
        double plotW = Math.Max(40, canvasW - padLeft - padRight);
        double plotH = Math.Max(40, canvasH - padTop - padBottom);
        double baselineY = padTop + plotH;

        var gridBrush = ClaudeTheme.GetBrush("BorderDefault");
        var mutedBrush = ClaudeTheme.GetBrush("TextMuted");
        var accentBrush = ClaudeTheme.GetBrush("Accent");

        const int gridSteps = 4;
        for (int g = 0; g <= gridSteps; g++)
        {
            double ratio = g / (double)gridSteps;
            double y = padTop + ratio * plotH;
            double val = maxGb * (1.0 - ratio);

            var line = new Line
            {
                X1 = padLeft,
                X2 = padLeft + plotW,
                Y1 = y,
                Y2 = y,
                Stroke = gridBrush,
                StrokeThickness = 1,
                StrokeDashArray = g == gridSteps ? null : new DoubleCollection([3, 4]),
                Opacity = g == gridSteps ? 0.9 : 0.55
            };
            TimelineTrendCanvas.Children.Add(line);

            var lbl = new TextBlock
            {
                Text = $"{val:F1}G",
                FontSize = 10.5,
                FontFamily = new FontFamily("Cascadia Code, Consolas"),
                Foreground = mutedBrush
            };
            Canvas.SetLeft(lbl, 6);
            Canvas.SetTop(lbl, y - 7);
            TimelineTrendCanvas.Children.Add(lbl);
        }

        var labelIndices = new[] { 0, displayPoints.Count / 2, displayPoints.Count - 1 }.Distinct().ToArray();
        foreach (int idx in labelIndices)
        {
            double x = padLeft + idx * (plotW / (displayPoints.Count - 1));
            var xLbl = new TextBlock
            {
                Text = displayPoints[idx].LocalAt.ToString("MM-dd HH:mm", CultureInfo.InvariantCulture),
                FontSize = 10,
                FontFamily = new FontFamily("Cascadia Code, Consolas"),
                Foreground = mutedBrush
            };
            double clampedX = idx == displayPoints.Count - 1
                ? Math.Max(padLeft, x - 64)
                : idx == 0 ? padLeft : Math.Max(padLeft, x - 32);
            Canvas.SetLeft(xLbl, clampedX);
            Canvas.SetTop(xLbl, baselineY + 6);
            TimelineTrendCanvas.Children.Add(xLbl);
        }

        Color primaryColor = isDarkTheme ? Color.FromRgb(224, 134, 102) : Color.FromRgb(217, 119, 87);
        Color secondaryColor = isDarkTheme ? Color.FromRgb(76, 175, 130) : Color.FromRgb(47, 125, 87);

        var primarySeg = new PointCollection();
        var secondarySeg = new PointCollection();
        string? prevMonthKey = null;

        for (int i = 0; i < displayPoints.Count; i++)
        {
            var pt = displayPoints[i];
            double x = padLeft + i * (plotW / (displayPoints.Count - 1));

            if (prevMonthKey != null && pt.MonthKey != prevMonthKey)
            {
                AddAreaSeries(primarySeg, primaryColor, baselineY);
                if (!lastSingleNodeDisplay)
                    AddAreaSeries(secondarySeg, secondaryColor, baselineY);

                primarySeg = new PointCollection();
                secondarySeg = new PointCollection();

                double dividerX = padLeft + (i - 0.5) * (plotW / (displayPoints.Count - 1));
                var resetLine = new Line
                {
                    X1 = dividerX,
                    X2 = dividerX,
                    Y1 = padTop,
                    Y2 = baselineY,
                    Stroke = accentBrush,
                    StrokeThickness = 1.2,
                    StrokeDashArray = new DoubleCollection([4, 4]),
                    Opacity = 0.7
                };
                TimelineTrendCanvas.Children.Add(resetLine);

                var resetTag = new TextBlock
                {
                    Text = $"↻ {pt.MonthKey} 归零",
                    FontSize = 10,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = accentBrush
                };
                Canvas.SetLeft(resetTag, Math.Min(padLeft + plotW - 90, dividerX + 4));
                Canvas.SetTop(resetTag, padTop - 2);
                TimelineTrendCanvas.Children.Add(resetTag);
            }

            if (pt.PrimaryGb.HasValue)
            {
                double y = padTop + (1.0 - Math.Clamp(pt.PrimaryGb.Value / maxGb, 0, 1)) * plotH;
                primarySeg.Add(new Point(x, y));
            }
            if (!lastSingleNodeDisplay && pt.SecondaryGb.HasValue)
            {
                double y = padTop + (1.0 - Math.Clamp(pt.SecondaryGb.Value / maxGb, 0, 1)) * plotH;
                secondarySeg.Add(new Point(x, y));
            }

            prevMonthKey = pt.MonthKey;
        }

        AddAreaSeries(primarySeg, primaryColor, baselineY);
        if (!lastSingleNodeDisplay)
            AddAreaSeries(secondarySeg, secondaryColor, baselineY);
    }

    private static List<ParsedHistoryPoint> ParseHistoryPoints(JsonElement[] rawItems)
    {
        var list = new List<ParsedHistoryPoint>(rawItems.Length);
        var fallbackNow = TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, TaipeiTz);

        for (int i = 0; i < rawItems.Length; i++)
        {
            var el = rawItems[i];
            DateTimeOffset localAt;
            if (el.TryGetProperty("at", out var atProp) &&
                atProp.ValueKind == JsonValueKind.String &&
                DateTimeOffset.TryParse(atProp.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var dto))
            {
                localAt = TimeZoneInfo.ConvertTime(dto, TaipeiTz);
            }
            else
            {
                localAt = fallbackNow.AddHours(-(rawItems.Length - i));
            }

            string mk = localAt.ToString("yyyy-MM", CultureInfo.InvariantCulture);
            double? pGb = ReadNullableNumber(el, "primary_gb", "us_gb");
            double? sGb = ReadNullableNumber(el, "secondary_gb", "jp_gb");

            list.Add(new ParsedHistoryPoint(localAt, mk, pGb, sGb));
        }

        return list;
    }

    private static double? ReadNullableNumber(JsonElement el, params string[] keys)
    {
        foreach (string key in keys)
        {
            if (el.TryGetProperty(key, out var prop) && prop.ValueKind == JsonValueKind.Number && prop.TryGetDouble(out double d))
                return d;
        }
        return null;
    }

    private void AddAreaSeries(PointCollection points, Color color, double baselineY)
    {
        if (points.Count == 0) return;

        var strokeBrush = new SolidColorBrush(color);
        strokeBrush.Freeze();

        if (points.Count >= 2)
        {
            var areaPoints = new PointCollection(points)
            {
                new(points[^1].X, baselineY),
                new(points[0].X, baselineY)
            };

            var fillBrush = new LinearGradientBrush(
                Color.FromArgb(68, color.R, color.G, color.B),
                Color.FromArgb(4, color.R, color.G, color.B),
                90);
            fillBrush.Freeze();

            var polygon = new Polygon
            {
                Points = areaPoints,
                Fill = fillBrush,
                IsHitTestVisible = false
            };
            TimelineTrendCanvas.Children.Add(polygon);

            var polyline = new Polyline
            {
                Points = points,
                Stroke = strokeBrush,
                StrokeThickness = 2.4,
                StrokeLineJoin = PenLineJoin.Round,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round
            };
            TimelineTrendCanvas.Children.Add(polyline);
        }

        var last = points[^1];
        var dot = new Ellipse
        {
            Width = 7,
            Height = 7,
            Fill = strokeBrush
        };
        Canvas.SetLeft(dot, last.X - 3.5);
        Canvas.SetTop(dot, last.Y - 3.5);
        TimelineTrendCanvas.Children.Add(dot);
    }

    #endregion

    #region OPEN-SOURCE CONNECTION STUDIO, REAL QUOTA SETTINGS & APPEARANCE

    private void PopulateSettingsUi(AppProfileConfig profile, AppSecrets secrets)
    {
        isUpdatingSettingsUi = true;
        try
        {
            // Mode pills & panels
            ModeThreeXUiRadio.IsChecked = profile.Mode == BackendMode.ThreeXUi;
            ModeSshXrayRadio.IsChecked = profile.Mode == BackendMode.NativeSshXray;
            ModeCustomBridgeRadio.IsChecked = profile.Mode == BackendMode.CustomBridge;
            ShowBackendModePanel(profile.Mode, animate: false);

            // 3x-ui
            ThreeXUiBaseUrlBox.Text = profile.ThreeXUi.BaseUrl;
            ThreeXUiUsernameBox.Text = profile.ThreeXUi.Username;
            ThreeXUiPasswordBox.Password = secrets.ThreeXUiPassword;
            ThreeXUiSubBaseUrlBox.Text = profile.ThreeXUi.SubBaseUrl;
            ThreeXUiIgnoreTlsCheck.IsChecked = profile.ThreeXUi.IgnoreTlsErrors;
            ThreeXUiNodeNameBox.Text = profile.PrimaryNode.Name;
            ThreeXUiRegionTagBox.Text = profile.PrimaryNode.RegionTag;
            ThreeXUiProbeHostBox.Text = profile.PrimaryNode.Host;
            ThreeXUiProbePortsBox.Text = profile.PrimaryNode.ProbePorts;
            ThreeXUiPlanQuotaBox.Text = profile.PrimaryNode.PlanQuotaGb.ToString(CultureInfo.InvariantCulture);

            // SSH Primary
            SshPrimaryNameBox.Text = profile.PrimaryNode.Name;
            SshPrimaryRegionTagBox.Text = profile.PrimaryNode.RegionTag;
            SshPrimaryHostBox.Text = profile.PrimaryNode.Host;
            SshPrimaryProbePortsBox.Text = profile.PrimaryNode.ProbePorts;
            SshPrimaryTargetBox.Text = profile.PrimaryNode.SshTarget;
            SshPrimaryPortBox.Text = profile.PrimaryNode.SshPort.ToString(CultureInfo.InvariantCulture);
            SshPrimaryIdentityBox.Text = profile.PrimaryNode.SshIdentityFile;
            SshPrimaryProxyJumpBox.Text = profile.PrimaryNode.ProxyJump;
            SshPrimaryServicesBox.Text = profile.PrimaryNode.MonitoredServices;
            SshPrimaryXrayApiBox.Text = profile.PrimaryNode.XrayApiAddr;
            SshPrimaryPlanQuotaBox.Text = profile.PrimaryNode.PlanQuotaGb.ToString(CultureInfo.InvariantCulture);
            SshPrimaryBillingBox.SelectedIndex = string.Equals(profile.PrimaryNode.BillingMode, "outbound", StringComparison.OrdinalIgnoreCase) ? 1 : 0;

            // SSH Secondary
            SshSecondaryEnabledCheck.IsChecked = profile.SecondaryNode.Enabled;
            SshSecondaryNameBox.Text = profile.SecondaryNode.Name;
            SshSecondaryRegionTagBox.Text = profile.SecondaryNode.RegionTag;
            SshSecondaryHostBox.Text = profile.SecondaryNode.Host;
            SshSecondaryProbePortsBox.Text = profile.SecondaryNode.ProbePorts;
            SshSecondaryTargetBox.Text = profile.SecondaryNode.SshTarget;
            SshSecondaryPortBox.Text = profile.SecondaryNode.SshPort.ToString(CultureInfo.InvariantCulture);
            SshSecondaryIdentityBox.Text = profile.SecondaryNode.SshIdentityFile;
            SshSecondaryProxyJumpBox.Text = profile.SecondaryNode.ProxyJump;
            SshSecondaryServicesBox.Text = profile.SecondaryNode.MonitoredServices;
            SshSecondaryXrayApiBox.Text = profile.SecondaryNode.XrayApiAddr;
            SshSecondaryPlanQuotaBox.Text = profile.SecondaryNode.PlanQuotaGb.ToString(CultureInfo.InvariantCulture);
            SshSecondaryBillingBox.SelectedIndex = string.Equals(profile.SecondaryNode.BillingMode, "bidirectional", StringComparison.OrdinalIgnoreCase) ? 1 : 0;
            UpdateSecondaryFieldsEnabledState();

            // Custom Bridge
            BridgeMonitorCmdBox.Text = profile.CustomBridge.MonitorCommand;
            BridgeAdminCmdBox.Text = profile.CustomBridge.AdminCommand;
            BridgePrimaryNameBox.Text = profile.PrimaryNode.Name;
            BridgePrimaryHostBox.Text = profile.PrimaryNode.Host;
            BridgeSecondaryNameBox.Text = profile.SecondaryNode.Name;
            BridgeSecondaryHostBox.Text = profile.SecondaryNode.Host;
            BridgeSecondaryEnabledCheck.IsChecked = profile.SecondaryNode.Enabled;

            // Subscription
            SubMergedTemplateBox.Text = profile.Subscription.MergedTemplate;
            SubRecoveryHostBox.Text = profile.Subscription.RecoveryHost;
        }
        finally
        {
            isUpdatingSettingsUi = false;
        }
    }

    private void LoadSavedQuotaSettings(AppProfileConfig profile, AppSecrets secrets)
    {
        PrimarySolusUrlBox.Text = secrets.PrimarySolusApiUrl;
        PrimarySolusKeyBox.Text = secrets.PrimarySolusKey;
        PrimarySolusHashBox.Password = secrets.PrimarySolusHash;

        SecondaryUCloudUrlBox.Text = string.IsNullOrWhiteSpace(secrets.SecondaryUCloudApiUrl)
            ? "https://api.surfercloud.com/"
            : secrets.SecondaryUCloudApiUrl;
        SecondaryUCloudRegionBox.Text = secrets.SecondaryUCloudRegion;
        SecondaryUCloudProjectIdBox.Text = secrets.SecondaryUCloudProjectId;
        SecondaryUCloudInstanceIdBox.Text = secrets.SecondaryUCloudInstanceId;
        SecondaryUCloudPublicKeyBox.Text = secrets.SecondaryUCloudPublicKey;
        SecondaryUCloudPrivateKeyBox.Password = secrets.SecondaryUCloudPrivateKey;

        if (!string.IsNullOrWhiteSpace(secrets.PrimarySolusKey) && !string.IsNullOrWhiteSpace(secrets.PrimarySolusHash))
            PrimaryApiTestStatusText.Text = "已检测到本地 DPAPI 加密保存的 SolusVM 凭据。";
        if (!string.IsNullOrWhiteSpace(secrets.SecondaryUCloudPublicKey) && !string.IsNullOrWhiteSpace(secrets.SecondaryUCloudPrivateKey))
            SecondaryApiTestStatusText.Text = "已检测到本地 DPAPI 加密保存的 UCloud / SurferCloud 凭据。";

        var anchors = ProviderQuotaService.LoadAnchors();
        if (anchors.TryGetValue("primary", out var primaryAnchor) || anchors.TryGetValue("us", out primaryAnchor))
        {
            PrimaryAnchorPlanBox.Text = primaryAnchor.PlanGb.ToString(CultureInfo.InvariantCulture);
            PrimaryAnchorUsedBox.Text = primaryAnchor.AnchorUsedGb.ToString(CultureInfo.InvariantCulture);
            PrimaryAnchorResetBox.Text = primaryAnchor.ResetOn ?? "";
            PrimaryAnchorBillingBox.SelectedIndex = string.Equals(primaryAnchor.BillingMode, "outbound", StringComparison.OrdinalIgnoreCase) ? 1 : 0;
            PrimaryAnchorStatusText.Text = $"已保存锚点：{primaryAnchor.AnchorUsedGb:F2} / {primaryAnchor.PlanGb:F0} GB（捕获于 {FormatCapturedTime(primaryAnchor.CapturedAt)}）";
        }
        else
        {
            PrimaryAnchorPlanBox.Text = profile.PrimaryNode.PlanQuotaGb.ToString(CultureInfo.InvariantCulture);
        }

        if (anchors.TryGetValue("secondary", out var secondaryAnchor) || anchors.TryGetValue("jp", out secondaryAnchor))
        {
            SecondaryAnchorPlanBox.Text = secondaryAnchor.PlanGb.ToString(CultureInfo.InvariantCulture);
            SecondaryAnchorUsedBox.Text = secondaryAnchor.AnchorUsedGb.ToString(CultureInfo.InvariantCulture);
            SecondaryAnchorResetBox.Text = secondaryAnchor.ResetOn ?? "";
            SecondaryAnchorBillingBox.SelectedIndex = string.Equals(secondaryAnchor.BillingMode, "bidirectional", StringComparison.OrdinalIgnoreCase) ? 1 : 0;
            SecondaryAnchorStatusText.Text = $"已保存锚点：{secondaryAnchor.AnchorUsedGb:F2} / {secondaryAnchor.PlanGb:F0} GB（捕获于 {FormatCapturedTime(secondaryAnchor.CapturedAt)}）";
        }
        else
        {
            SecondaryAnchorPlanBox.Text = profile.SecondaryNode.PlanQuotaGb.ToString(CultureInfo.InvariantCulture);
        }
    }

    private void BackendModePill_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not RadioButton rb)
            return;

        BackendMode mode = rb == ModeSshXrayRadio
            ? BackendMode.NativeSshXray
            : rb == ModeCustomBridgeRadio
                ? BackendMode.CustomBridge
                : BackendMode.ThreeXUi;

        JellyMotion.JellySquishPop(rb);
        ShowBackendModePanel(mode, animate: true);
    }

    private void ShowBackendModePanel(BackendMode mode, bool animate)
    {
        ThreeXUiConfigPanel.Visibility = Visibility.Collapsed;
        SshNodesConfigPanel.Visibility = Visibility.Collapsed;
        CustomBridgeConfigPanel.Visibility = Visibility.Collapsed;

        UIElement activePanel = mode switch
        {
            BackendMode.NativeSshXray => SshNodesConfigPanel,
            BackendMode.CustomBridge => CustomBridgeConfigPanel,
            _ => ThreeXUiConfigPanel
        };

        if (animate)
            Animations.FadeIn(activePanel, 220);
        else
            activePanel.Visibility = Visibility.Visible;
    }

    private void SshSecondaryEnabled_Changed(object sender, RoutedEventArgs e)
    {
        if (isUpdatingSettingsUi || !IsLoaded)
            return;
        UpdateSecondaryFieldsEnabledState();
    }

    private void UpdateSecondaryFieldsEnabledState()
    {
        if (SshSecondaryEnabledCheck == null || SshSecondaryFieldsStack == null)
            return;

        bool enabled = SshSecondaryEnabledCheck.IsChecked == true;
        SshSecondaryFieldsStack.IsEnabled = enabled;
        SshSecondaryFieldsStack.Opacity = enabled ? 1.0 : 0.48;
    }

    private BackendMode GetSelectedBackendModeFromUi()
        => ModeSshXrayRadio.IsChecked == true
            ? BackendMode.NativeSshXray
            : ModeCustomBridgeRadio.IsChecked == true
                ? BackendMode.CustomBridge
                : BackendMode.ThreeXUi;

    private AppProfileConfig BuildProfileFromUi(BackendMode? modeOverride = null)
    {
        var profile = AppConfigStore.LoadProfile();
        BackendMode mode = modeOverride ?? GetSelectedBackendModeFromUi();
        profile.Mode = mode;

        // Always persist 3x-ui & CustomBridge & Subscription fields from their controls
        profile.ThreeXUi = new ThreeXUiConfig
        {
            BaseUrl = ThreeXUiBaseUrlBox.Text.Trim(),
            Username = ThreeXUiUsernameBox.Text.Trim(),
            IgnoreTlsErrors = ThreeXUiIgnoreTlsCheck.IsChecked == true,
            SubBaseUrl = ThreeXUiSubBaseUrlBox.Text.Trim()
        };

        profile.CustomBridge = new CustomBridgeConfig
        {
            MonitorCommand = BridgeMonitorCmdBox.Text.Trim(),
            AdminCommand = BridgeAdminCmdBox.Text.Trim()
        };

        profile.Subscription = new SubscriptionTemplateConfig
        {
            MergedTemplate = SubMergedTemplateBox.Text.Trim(),
            RecoveryHost = SubRecoveryHostBox.Text.Trim()
        };

        if (mode == BackendMode.ThreeXUi)
        {
            profile.PrimaryNode.Name = NonEmptyOrFallback(ThreeXUiNodeNameBox.Text, "Primary Node");
            profile.PrimaryNode.RegionTag = NonEmptyOrFallback(ThreeXUiRegionTagBox.Text, "NODE-1");
            profile.PrimaryNode.Host = ThreeXUiProbeHostBox.Text.Trim();
            profile.PrimaryNode.ProbePorts = NonEmptyOrFallback(ThreeXUiProbePortsBox.Text, "443,8443");
            if (double.TryParse(ThreeXUiPlanQuotaBox.Text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double q) && q > 0)
                profile.PrimaryNode.PlanQuotaGb = q;
        }
        else if (mode == BackendMode.NativeSshXray)
        {
            profile.PrimaryNode = CollectPrimarySshNodeFromUi();
            profile.SecondaryNode = CollectSecondarySshNodeFromUi();
        }
        else if (mode == BackendMode.CustomBridge)
        {
            profile.PrimaryNode.Name = NonEmptyOrFallback(BridgePrimaryNameBox.Text, "Primary Node");
            profile.PrimaryNode.Host = BridgePrimaryHostBox.Text.Trim();
            profile.SecondaryNode.Name = NonEmptyOrFallback(BridgeSecondaryNameBox.Text, "Backup Node");
            profile.SecondaryNode.Host = BridgeSecondaryHostBox.Text.Trim();
            profile.SecondaryNode.Enabled = BridgeSecondaryEnabledCheck.IsChecked == true;
        }

        profile.Normalize();
        return profile;
    }

    private NodeConfig CollectPrimarySshNodeFromUi() => new()
    {
        Id = "primary",
        Name = NonEmptyOrFallback(SshPrimaryNameBox.Text, "Primary Node"),
        RegionTag = NonEmptyOrFallback(SshPrimaryRegionTagBox.Text, "NODE-1"),
        Enabled = true,
        Host = SshPrimaryHostBox.Text.Trim(),
        ProbePorts = NonEmptyOrFallback(SshPrimaryProbePortsBox.Text, "443,8443"),
        SshTarget = SshPrimaryTargetBox.Text.Trim(),
        SshPort = int.TryParse(SshPrimaryPortBox.Text.Trim(), out int sp) && sp is > 0 and <= 65535 ? sp : 22,
        SshIdentityFile = SshPrimaryIdentityBox.Text.Trim(),
        ProxyJump = SshPrimaryProxyJumpBox.Text.Trim(),
        MonitoredServices = SshPrimaryServicesBox.Text.Trim(),
        XrayApiAddr = NonEmptyOrFallback(SshPrimaryXrayApiBox.Text, "127.0.0.1:10085"),
        PlanQuotaGb = double.TryParse(SshPrimaryPlanQuotaBox.Text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double pq) && pq > 0 ? pq : 1000.0,
        BillingMode = (SshPrimaryBillingBox.SelectedItem as ComboBoxItem)?.Tag as string ?? "bidirectional"
    };

    private NodeConfig CollectSecondarySshNodeFromUi() => new()
    {
        Id = "secondary",
        Name = NonEmptyOrFallback(SshSecondaryNameBox.Text, "Backup Node"),
        RegionTag = NonEmptyOrFallback(SshSecondaryRegionTagBox.Text, "NODE-2"),
        Enabled = SshSecondaryEnabledCheck.IsChecked == true,
        Host = SshSecondaryHostBox.Text.Trim(),
        ProbePorts = NonEmptyOrFallback(SshSecondaryProbePortsBox.Text, "443,8443"),
        SshTarget = SshSecondaryTargetBox.Text.Trim(),
        SshPort = int.TryParse(SshSecondaryPortBox.Text.Trim(), out int sp) && sp is > 0 and <= 65535 ? sp : 22,
        SshIdentityFile = SshSecondaryIdentityBox.Text.Trim(),
        ProxyJump = SshSecondaryProxyJumpBox.Text.Trim(),
        MonitoredServices = SshSecondaryServicesBox.Text.Trim(),
        XrayApiAddr = NonEmptyOrFallback(SshSecondaryXrayApiBox.Text, "127.0.0.1:10085"),
        PlanQuotaGb = double.TryParse(SshSecondaryPlanQuotaBox.Text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double pq) && pq > 0 ? pq : 500.0,
        BillingMode = (SshSecondaryBillingBox.SelectedItem as ComboBoxItem)?.Tag as string ?? "outbound"
    };

    private static string NonEmptyOrFallback(string? raw, string fallback)
        => string.IsNullOrWhiteSpace(raw) ? fallback : raw.Trim();

    private AppSecrets BuildSecretsFromUi() => new()
    {
        ThreeXUiPassword = ThreeXUiPasswordBox.Password,
        PrimarySolusApiUrl = PrimarySolusUrlBox.Text.Trim(),
        PrimarySolusKey = PrimarySolusKeyBox.Text.Trim(),
        PrimarySolusHash = PrimarySolusHashBox.Password.Trim(),
        SecondaryUCloudApiUrl = NonEmptyOrFallback(SecondaryUCloudUrlBox.Text, "https://api.surfercloud.com/"),
        SecondaryUCloudRegion = SecondaryUCloudRegionBox.Text.Trim(),
        SecondaryUCloudProjectId = SecondaryUCloudProjectIdBox.Text.Trim(),
        SecondaryUCloudInstanceId = SecondaryUCloudInstanceIdBox.Text.Trim(),
        SecondaryUCloudPublicKey = SecondaryUCloudPublicKeyBox.Text.Trim(),
        SecondaryUCloudPrivateKey = SecondaryUCloudPrivateKeyBox.Password.Trim()
    };

    private void CommitProfileAndSecrets(AppProfileConfig profile, AppSecrets secrets)
    {
        AppConfigStore.SaveProfile(profile);
        AppConfigStore.SaveSecrets(secrets);
        currentProfile = profile;
        currentSecrets = secrets;

        if (currentProfile.IsConfigured)
        {
            isDemoMode = false;
            OnboardingBanner.Visibility = Visibility.Collapsed;
        }
        ApplyNodeDisplayContext(currentProfile);
    }

    private async void TestAndSaveThreeXUi_Click(object sender, RoutedEventArgs e)
    {
        var profile = BuildProfileFromUi(BackendMode.ThreeXUi);
        var secrets = BuildSecretsFromUi();

        bool testOk = false;
        await RunTrackedActionAsync(
            busyVerb: "保存并测试 3x-ui 面板连接",
            pipelineTitle: "保存 3x-ui 配置并使用 DPAPI 加密密码后测试 REST API",
            steps: ["保存本地配置与 DPAPI 凭据", "登录 3x-ui 面板验证凭据", "读取入站列表与系统状态"],
            lockOperation: true,
            action: async () =>
            {
                try
                {
                    pipeline.AdvanceStep(0, "正在保存 3x-ui 配置至本地存储...");
                    CommitProfileAndSecrets(profile, secrets);

                    pipeline.AdvanceStep(1, "正在请求 3x-ui 登录与入站状态接口...");
                    var res = await OpenSourceBackendService.TestThreeXUiAsync(profile.ThreeXUi, secrets.ThreeXUiPassword);

                    ThreeXUiStatusText.Text = res.Message;
                    ThreeXUiStatusText.SetResourceReference(TextBlock.ForegroundProperty, res.Ok ? "Success" : "Danger");
                    testOk = res.Ok;

                    RecordEvent("3x-ui 测试", res.Message, res.Ok ? "info" : "warn");
                    pipeline.Finish(res.Ok, res.Message);
                    ShowToast(res.Ok ? "3x-ui 连接成功，配置已保存" : "3x-ui 测试未通过",
                        GetSemanticHex(res.Ok ? "Success" : "Warning"));
                }
                catch (Exception ex)
                {
                    string msg = ProcessRunner.Redact(ex.Message);
                    ThreeXUiStatusText.Text = "测试异常: " + msg;
                    ThreeXUiStatusText.SetResourceReference(TextBlock.ForegroundProperty, "Danger");
                    pipeline.Finish(false, msg);
                    ShowToast("3x-ui 测试异常: " + msg, GetSemanticHex("Danger"));
                }
            });

        if (testOk)
            await RefreshAllAsync();
    }

    private async void TestPrimarySsh_Click(object sender, RoutedEventArgs e)
    {
        var node = CollectPrimarySshNodeFromUi();
        await TestSingleSshNodeCoreAsync(node, PrimarySshStatusText);
    }

    private async void TestSecondarySsh_Click(object sender, RoutedEventArgs e)
    {
        var node = CollectSecondarySshNodeFromUi();
        await TestSingleSshNodeCoreAsync(node, SecondarySshStatusText);
    }

    private async Task TestSingleSshNodeCoreAsync(NodeConfig node, TextBlock statusTarget)
    {
        await RunTrackedActionAsync(
            busyVerb: $"测试节点 {node.Name} OpenSSH 连通性",
            pipelineTitle: $"只读测试 Linux OpenSSH + Xray 采集 ({node.Name})",
            steps: ["校验 OpenSSH 客户端", "执行只读系统与 Xray 采集脚本", "输出实时资源摘要"],
            lockOperation: true,
            action: async () =>
            {
                try
                {
                    pipeline.AdvanceStep(1, $"正在通过 SSH 连接 {node.SshTarget} ...");
                    var res = await OpenSourceBackendService.TestSshNodeAsync(node);
                    statusTarget.Text = res.Message;
                    statusTarget.SetResourceReference(TextBlock.ForegroundProperty, res.Ok ? "Success" : "Danger");

                    pipeline.Finish(res.Ok, res.Message);
                    ShowToast(res.Ok ? $"{node.Name} SSH 连通成功" : $"{node.Name} SSH 测试失败",
                        GetSemanticHex(res.Ok ? "Success" : "Warning"));
                }
                catch (Exception ex)
                {
                    string msg = ProcessRunner.Redact(ex.Message);
                    statusTarget.Text = "测试异常: " + msg;
                    statusTarget.SetResourceReference(TextBlock.ForegroundProperty, "Danger");
                    pipeline.Finish(false, msg);
                    ShowToast("SSH 测试异常: " + msg, GetSemanticHex("Danger"));
                }
            });
    }

    private async void SaveSshNodes_Click(object sender, RoutedEventArgs e)
    {
        var profile = BuildProfileFromUi(BackendMode.NativeSshXray);
        var secrets = BuildSecretsFromUi();
        CommitProfileAndSecrets(profile, secrets);
        RecordEvent("保存配置", "已保存 Linux OpenSSH + Xray 节点配置", "info");
        ShowToast("已保存 Linux SSH 节点配置，正在同步...", GetSemanticHex("Success"));

        if (profile.IsConfigured)
            await RefreshAllAsync();
    }

    private async void TestAndSaveCustomBridge_Click(object sender, RoutedEventArgs e)
    {
        var profile = BuildProfileFromUi(BackendMode.CustomBridge);
        var secrets = BuildSecretsFromUi();

        bool testOk = false;
        await RunTrackedActionAsync(
            busyVerb: "保存并测试自定义脚本桥接",
            pipelineTitle: "保存 Custom Bridge 配置并执行只读监控脚本验证",
            steps: ["保存桥接配置", "执行 MonitorCommand 验证 JSON 契约"],
            lockOperation: true,
            action: async () =>
            {
                try
                {
                    pipeline.AdvanceStep(0, "正在保存 Custom Bridge 配置...");
                    CommitProfileAndSecrets(profile, secrets);

                    pipeline.AdvanceStep(1, "正在执行 MonitorCommand 测试脚本...");
                    var res = await OpenSourceBackendService.TestCustomBridgeAsync(profile.CustomBridge);
                    CustomBridgeStatusText.Text = res.Message;
                    CustomBridgeStatusText.SetResourceReference(TextBlock.ForegroundProperty, res.Ok ? "Success" : "Danger");
                    testOk = res.Ok;

                    RecordEvent("Bridge 测试", res.Message, res.Ok ? "info" : "warn");
                    pipeline.Finish(res.Ok, res.Message);
                    ShowToast(res.Ok ? "Custom Bridge 验证通过" : "Custom Bridge 测试未通过",
                        GetSemanticHex(res.Ok ? "Success" : "Warning"));
                }
                catch (Exception ex)
                {
                    string msg = ProcessRunner.Redact(ex.Message);
                    CustomBridgeStatusText.Text = "测试异常: " + msg;
                    CustomBridgeStatusText.SetResourceReference(TextBlock.ForegroundProperty, "Danger");
                    pipeline.Finish(false, msg);
                    ShowToast("Bridge 测试异常: " + msg, GetSemanticHex("Danger"));
                }
            });

        if (testOk)
            await RefreshAllAsync();
    }

    private async void SaveAllProfile_Click(object sender, RoutedEventArgs e)
    {
        var profile = BuildProfileFromUi();
        var secrets = BuildSecretsFromUi();
        CommitProfileAndSecrets(profile, secrets);
        RecordEvent("保存配置", $"已保存后端 ({profile.Mode}) 与订阅模板配置", "info");

        if (profile.IsConfigured)
        {
            ShowToast("配置已保存，正在立即同步最新数据...", GetSemanticHex("Success"));
            await RefreshAllAsync();
        }
        else
        {
            ShowToast("已保存当前模板，请填写至少一个面板或节点连接信息", GetSemanticHex("Warning"));
        }
    }

    private static string FormatCapturedTime(string? iso)
    {
        if (DateTimeOffset.TryParse(iso, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var dto))
            return TimeZoneInfo.ConvertTime(dto, TaipeiTz).ToString("MM-dd HH:mm", CultureInfo.InvariantCulture);
        return "历史记录";
    }

    private async void TestPrimaryQuotaApi_Click(object sender, RoutedEventArgs e)
    {
        var secrets = BuildSecretsFromUi();
        string nodeName = currentProfile.PrimaryNode.Name;

        await RunTrackedActionAsync(
            busyVerb: $"测试 {nodeName} SolusVM 配额 API",
            pipelineTitle: $"加密保存凭据并测试 {nodeName} SolusVM Client API",
            steps: ["Windows DPAPI 本地加密保存", "请求 SolusVM 实时流量接口", "解析并刷新配额卡片"],
            lockOperation: true,
            action: async () =>
            {
                try
                {
                    pipeline.AdvanceStep(0, "正在将 SolusVM 凭据加密写入 DPAPI...");
                    AppConfigStore.SaveSecrets(secrets);
                    currentSecrets = secrets;

                    pipeline.AdvanceStep(1, "正在向 SolusVM API 发起 HTTPS 流量查询...");
                    var (ok, message, snapshot) = await ProviderQuotaService.TestSolusVmAsync(
                        secrets.PrimarySolusApiUrl,
                        secrets.PrimarySolusKey,
                        secrets.PrimarySolusHash,
                        slotKey: "primary");

                    PrimaryApiTestStatusText.Text = message;
                    PrimaryApiTestStatusText.SetResourceReference(TextBlock.ForegroundProperty, ok ? "Success" : "Danger");

                    if (ok && snapshot != null)
                    {
                        pipeline.AdvanceStep(2, "更新仪表盘与侧边栏真实配额卡片...");
                        ApplyQuotaSnapshot("primary", snapshot);
                        RecordEvent("配额 API", $"{nodeName} SolusVM API 连接成功", "info");
                        pipeline.Finish(true, message);
                        ShowToast($"{nodeName} SolusVM 配额已连接", GetSemanticHex("Success"));
                    }
                    else
                    {
                        pipeline.Finish(false, message);
                        ShowToast("SolusVM API 测试未通过", GetSemanticHex("Warning"));
                    }
                }
                catch (Exception ex)
                {
                    string msg = ProcessRunner.Redact(ex.Message);
                    PrimaryApiTestStatusText.Text = "测试异常: " + msg;
                    PrimaryApiTestStatusText.SetResourceReference(TextBlock.ForegroundProperty, "Danger");
                    pipeline.Finish(false, msg);
                    ShowToast("API 测试异常: " + msg, GetSemanticHex("Danger"));
                }
            });
    }

    private async void TestSecondaryQuotaApi_Click(object sender, RoutedEventArgs e)
    {
        var secrets = BuildSecretsFromUi();
        string nodeName = currentProfile.SecondaryNode.Name;

        await RunTrackedActionAsync(
            busyVerb: $"测试 {nodeName} UCloud / SurferCloud 配额 API",
            pipelineTitle: $"加密保存凭据并测试 {nodeName} UCloud OpenAPI",
            steps: ["Windows DPAPI 本地加密保存", "签名请求 UCloud 实例流量包接口", "解析并刷新配额卡片"],
            lockOperation: true,
            action: async () =>
            {
                try
                {
                    pipeline.AdvanceStep(0, "正在将 UCloud / SurferCloud 凭据加密写入 DPAPI...");
                    AppConfigStore.SaveSecrets(secrets);
                    currentSecrets = secrets;

                    pipeline.AdvanceStep(1, "正在向 UCloud OpenAPI 发起签名查询...");
                    var (ok, message, snapshot) = await ProviderQuotaService.TestUCloudAsync(
                        secrets.SecondaryUCloudApiUrl,
                        secrets.SecondaryUCloudPublicKey,
                        secrets.SecondaryUCloudPrivateKey,
                        secrets.SecondaryUCloudRegion,
                        secrets.SecondaryUCloudProjectId,
                        secrets.SecondaryUCloudInstanceId,
                        currentProfile.SecondaryNode.Host,
                        slotKey: "secondary");

                    SecondaryApiTestStatusText.Text = message;
                    SecondaryApiTestStatusText.SetResourceReference(TextBlock.ForegroundProperty, ok ? "Success" : "Danger");

                    if (ok && snapshot != null)
                    {
                        pipeline.AdvanceStep(2, "更新仪表盘与侧边栏真实配额卡片...");
                        if (!lastSingleNodeDisplay)
                            ApplyQuotaSnapshot("secondary", snapshot);
                        RecordEvent("配额 API", $"{nodeName} UCloud API 连接成功", "info");
                        pipeline.Finish(true, message);
                        ShowToast($"{nodeName} UCloud 配额已连接", GetSemanticHex("Success"));
                    }
                    else
                    {
                        pipeline.Finish(false, message);
                        ShowToast("UCloud API 测试未通过", GetSemanticHex("Warning"));
                    }
                }
                catch (Exception ex)
                {
                    string msg = ProcessRunner.Redact(ex.Message);
                    SecondaryApiTestStatusText.Text = "测试异常: " + msg;
                    SecondaryApiTestStatusText.SetResourceReference(TextBlock.ForegroundProperty, "Danger");
                    pipeline.Finish(false, msg);
                    ShowToast("API 测试异常: " + msg, GetSemanticHex("Danger"));
                }
            });
    }

    private async void SavePrimaryAnchor_Click(object sender, RoutedEventArgs e)
    {
        await SaveAnchorCoreAsync(
            "primary",
            currentProfile.PrimaryNode,
            PrimaryAnchorPlanBox,
            PrimaryAnchorUsedBox,
            PrimaryAnchorResetBox,
            PrimaryAnchorBillingBox,
            PrimaryAnchorStatusText,
            lastPrimaryNicRx,
            lastPrimaryNicTx,
            lastPrimaryUptime,
            lastPrimaryXrayGb);
    }

    private async void SaveSecondaryAnchor_Click(object sender, RoutedEventArgs e)
    {
        await SaveAnchorCoreAsync(
            "secondary",
            currentProfile.SecondaryNode,
            SecondaryAnchorPlanBox,
            SecondaryAnchorUsedBox,
            SecondaryAnchorResetBox,
            SecondaryAnchorBillingBox,
            SecondaryAnchorStatusText,
            lastSecondaryNicRx,
            lastSecondaryNicTx,
            lastSecondaryUptime,
            lastSecondaryXrayGb);
    }

    private async Task SaveAnchorCoreAsync(
        string slotKey,
        NodeConfig node,
        TextBox planBox,
        TextBox usedBox,
        TextBox resetBox,
        ComboBox billingBox,
        TextBlock statusText,
        long? liveRx,
        long? liveTx,
        double? liveUptime,
        double liveXrayGb)
    {
        if (!double.TryParse(planBox.Text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double planGb) || planGb is <= 0 or > 100000)
        {
            statusText.Text = "请输入有效的套餐总额（大于 0 GB）。";
            statusText.SetResourceReference(TextBlock.ForegroundProperty, "Danger");
            return;
        }

        if (!double.TryParse(usedBox.Text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double usedGb) || usedGb < 0 || usedGb > planGb * 2)
        {
            statusText.Text = "请输入有效的当前已用流量（GB）。";
            statusText.SetResourceReference(TextBlock.ForegroundProperty, "Danger");
            return;
        }

        string resetOn = resetBox.Text.Trim();
        if (!string.IsNullOrEmpty(resetOn) && !DateTime.TryParseExact(resetOn, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _))
        {
            statusText.Text = "重置日期格式无效，请填写 YYYY-MM-DD（或留空）。";
            statusText.SetResourceReference(TextBlock.ForegroundProperty, "Danger");
            return;
        }

        string billingMode = (billingBox.SelectedItem as ComboBoxItem)?.Tag as string ?? node.BillingMode;

        var anchor = new QuotaAnchorConfig
        {
            PlanGb = planGb,
            AnchorUsedGb = usedGb,
            ResetOn = string.IsNullOrEmpty(resetOn) ? null : resetOn,
            BillingMode = billingMode,
            AnchorNicRx = liveRx ?? 0,
            AnchorNicTx = liveTx ?? 0,
            AnchorUptime = liveUptime ?? 0,
            CapturedAt = DateTimeOffset.UtcNow.ToString("o")
        };

        ProviderQuotaService.SaveAnchor(slotKey, anchor);

        string nicNote = liveRx.HasValue && liveTx.HasValue
            ? $"已绑定实时网卡基线 (RX {liveRx.Value / 1e9:F1}G / TX {liveTx.Value / 1e9:F1}G)"
            : "已保存锚点（下次刷新后自动结合网卡增量推算）";
        statusText.Text = $"保存成功：{usedGb:F2} / {planGb:F0} GB · {nicNote}";
        statusText.SetResourceReference(TextBlock.ForegroundProperty, "Success");

        var resolved = await ProviderQuotaService.ResolveQuotaAsync(slotKey, node, liveXrayGb, liveRx, liveTx, liveUptime);
        if (slotKey == "primary" || !lastSingleNodeDisplay)
            ApplyQuotaSnapshot(slotKey, resolved);

        RecordEvent("网卡锚点", $"已更新 {node.Name} 网卡校准锚点 ({usedGb:F1} / {planGb:F0} GB)", "info");
        ShowToast($"{node.Name} 网卡校准锚点已保存并生效", GetSemanticHex("Success"));
    }

    private void UpdateEnvironmentInfo()
    {
        EnvironmentInfoText.Text =
            $"[应用目录] {AppContext.BaseDirectory}\n" +
            $"[本地数据] {Paths.Data}\n" +
            $"[OpenSSH]  {(Paths.HasSsh ? Paths.Ssh : "未检测到 ssh.exe（使用 3x-ui 面板模式无需 OpenSSH）")}\n" +
            $"[运行框架] .NET {Environment.Version} (.NET 8 WPF) · Claude Theme · 120fps JellyMotion · 零 NuGet 依赖";
    }

    #endregion

    #region THEME, 5-PAGE NAVIGATION WITH 120FPS JELLY MOTION & TOAST

    private void ThemeToggle_Click(object sender, RoutedEventArgs e)
    {
        bool nextDark = !isDarkTheme;
        ApplyTheme(nextDark, persist: true);
        ShowToast(nextDark ? "已切换为 Claude 夜间暖炭黑主题" : "已切换为 Claude 日间羊皮纸主题", GetSemanticHex("Accent"));
    }

    private void ApplyDayTheme_Click(object sender, RoutedEventArgs e)
    {
        ApplyTheme(false, persist: true);
        ShowToast("已切换为 Claude 日间羊皮纸主题", GetSemanticHex("Accent"));
    }

    private void ApplyNightTheme_Click(object sender, RoutedEventArgs e)
    {
        ApplyTheme(true, persist: true);
        ShowToast("已切换为 Claude 夜间暖炭黑主题", GetSemanticHex("Accent"));
    }

    public void ApplyTheme(bool isDark) => ApplyTheme(isDark, persist: false);

    private void ApplyTheme(bool isDark, bool persist)
    {
        ClaudeTheme.Apply(isDark, persist: persist);
        isDarkTheme = isDark;
        UpdateThemeControls();

        for (int i = 0; i < directProbes.Count; i++)
            directProbes[i] = AdjustProbeColorForTheme(directProbes[i]);

        OverviewUserGrid.Items.Refresh();
        UserManagementGrid.Items.Refresh();
        DrawTrendChart();
    }

    private void UpdateThemeControls()
    {
        ThemeToggleIconPath.Data = isDarkTheme ? VectorPaths.Moon : VectorPaths.Sun;
        ThemeButtonText.Text = isDarkTheme ? "夜间" : "日间";

        if (DayThemeSelectedBadge != null && NightThemeSelectedBadge != null)
        {
            DayThemeSelectedBadge.Visibility = isDarkTheme ? Visibility.Collapsed : Visibility.Visible;
            NightThemeSelectedBadge.Visibility = isDarkTheme ? Visibility.Visible : Visibility.Collapsed;
            DayThemeCardButton.SetResourceReference(BorderBrushProperty, isDarkTheme ? "BorderDefault" : "BorderAccent");
            NightThemeCardButton.SetResourceReference(BorderBrushProperty, isDarkTheme ? "BorderAccent" : "BorderDefault");
        }
    }

    private async void Nav_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not RadioButton rb)
            return;

        int pageIndex = rb == NavUsers ? 1
            : rb == NavDiagnostics ? 2
            : rb == NavTimeline ? 3
            : rb == NavSettings ? 4
            : 0;

        JellyMotion.JellySquishPop(rb);
        await SwitchPageAsync(pageIndex, animate: true);
    }

    private async void JumpToSettings_Click(object sender, RoutedEventArgs e)
    {
        NavSettings.IsChecked = true;
        await SwitchPageAsync(4, animate: true);
    }

    private async void JumpToTimeline_Click(object sender, RoutedEventArgs e)
    {
        NavTimeline.IsChecked = true;
        await SwitchPageAsync(3, animate: true);
    }

    private async Task SwitchPageAsync(int index, bool animate)
    {
        SelectPage(index, animate: animate);

        if (index == 1 && allUsers.Count == 0 && !isPreviewMode && !isDemoMode && currentProfile.IsConfigured)
            await LoadUsersAsync();
        else if (index == 3)
        {
            if (!isPreviewMode && !isDemoMode)
                await LoadTimelineDataAsync();
            else
                DrawTrendChart();
        }
    }

    public void SelectPage(int index) => SelectPage(index, animate: false);

    private void SelectPage(int index, bool animate)
    {
        PageOverview.Visibility = Visibility.Collapsed;
        PageUsers.Visibility = Visibility.Collapsed;
        PageDiagnostics.Visibility = Visibility.Collapsed;
        PageTimeline.Visibility = Visibility.Collapsed;
        PageSettings.Visibility = Visibility.Collapsed;

        int clamped = Math.Clamp(index, 0, 4);
        RadioButton activeNav;
        FrameworkElement targetPage;
        UIElement[] staggerCards;

        switch (clamped)
        {
            case 1:
                activeNav = NavUsers;
                targetPage = PageUsers;
                staggerCards = [UsersHeaderGrid, UsersActionCard, UsersFilterBar, UsersGridCard, UsersProtocolCard];
                break;
            case 2:
                activeNav = NavDiagnostics;
                targetPage = PageDiagnostics;
                staggerCards = [DiagHeaderStack, DiagToolbarCard, DiagConsoleCard];
                break;
            case 3:
                activeNav = NavTimeline;
                targetPage = PageTimeline;
                staggerCards = [TimelineHeaderGrid, MonthlyComparisonCard, TimelineChartCard, TimelineEventsCard];
                break;
            case 4:
                activeNav = NavSettings;
                targetPage = PageSettings;
                staggerCards = [SettingsHeaderStack, SettingsBackendCard, SettingsApiCard, SettingsAnchorCard, SettingsThemeCard, SettingsEnvCard];
                break;
            default:
                activeNav = NavOverview;
                targetPage = PageOverview;
                staggerCards = OnboardingBanner.Visibility == Visibility.Visible
                    ? [
                        OnboardingBanner,
                        OverviewCardPrimaryServer,
                        OverviewCardPrimaryQuota,
                        OverviewCardSecondaryServer,
                        OverviewCardSecondaryQuota,
                        OverviewRadarCard,
                        OverviewBottomUsersCard,
                        OverviewBottomCompareCard
                      ]
                    : [
                        OverviewCardPrimaryServer,
                        OverviewCardPrimaryQuota,
                        OverviewCardSecondaryServer,
                        OverviewCardSecondaryQuota,
                        OverviewRadarCard,
                        OverviewBottomUsersCard,
                        OverviewBottomCompareCard
                      ];
                break;
        }

        activeNav.IsChecked = true;
        targetPage.Visibility = Visibility.Visible;

        double targetY = activeNav.ActualHeight > 0 && NavItemsHost.ActualHeight > 0
            ? VisualTreeHelper.GetOffset(activeNav).Y
            : clamped * NavItemStepY;

        if (animate)
        {
            Animations.AnimateSlideY(NavIndicatorTransform, targetY, 340);
            Animations.JellyPageTransition(targetPage, staggerCards, 340);
        }
        else
        {
            NavIndicatorTransform.BeginAnimation(TranslateTransform.YProperty, null);
            NavIndicatorTransform.Y = targetY;

            ResetElementVisualState(targetPage);
            foreach (var card in staggerCards)
                ResetElementVisualState(card);
        }
    }

    private static void ResetElementVisualState(UIElement element)
    {
        element.BeginAnimation(OpacityProperty, null);
        element.Opacity = 1.0;
        element.Visibility = Visibility.Visible;

        if (element.RenderTransform is TransformGroup group && !group.IsFrozen)
        {
            foreach (var child in group.Children)
            {
                if (child is ScaleTransform sc && !sc.IsFrozen)
                {
                    sc.BeginAnimation(ScaleTransform.ScaleXProperty, null);
                    sc.BeginAnimation(ScaleTransform.ScaleYProperty, null);
                    sc.ScaleX = 1.0;
                    sc.ScaleY = 1.0;
                }
                else if (child is TranslateTransform tr && !tr.IsFrozen)
                {
                    tr.BeginAnimation(TranslateTransform.YProperty, null);
                    tr.Y = 0.0;
                }
            }
        }
    }

    private async void RefreshAll_Click(object sender, RoutedEventArgs e) => await RefreshAllAsync();

    private void AutoRefresh_Changed(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded || AutoRefreshCheck == null)
            return;

        if (AutoRefreshCheck.IsChecked == true)
            refreshTimer.Start();
        else
            refreshTimer.Stop();
    }

    public void ShowToast(string message, string borderColorHex = "#D97757")
    {
        if (ToastText == null || ToastNotification == null) return;
        ToastText.Text = message;
        var brush = ClaudeTheme.CreateFrozenBrush(borderColorHex);
        ToastNotification.BorderBrush = brush;
        ToastAccentDot.Fill = brush;
        JellyMotion.JellyPopIn(ToastNotification, 260);

        toastTimer.Stop();
        toastTimer.Start();
    }

    private string GetSemanticHex(string key)
    {
        var b = ClaudeTheme.GetBrush(key);
        var c = b.Color;
        return $"#{c.R:X2}{c.G:X2}{c.B:X2}";
    }

    #endregion

    #region PREVIEW HOOKS & ANONYMIZED DEMO SEEDING

    public void ShowActivityForPreview(string? activityText = null)
    {
        previewActivityPinned = true;
        string verb = string.IsNullOrWhiteSpace(activityText) ? "刷新双节点流量与真实配额" : activityText.Trim();
        SetActivityPillBusy(verb, "1.4s");
    }

    public void SeedPreviewData()
    {
        var demoProfile = new AppProfileConfig
        {
            Mode = BackendMode.NativeSshXray,
            PrimaryNode = new NodeConfig
            {
                Id = "primary",
                Name = "US-West · 主节点",
                RegionTag = "US-LAX",
                Enabled = true,
                Host = "node-a.example.com",
                ProbePorts = "443,8443",
                SshTarget = "root@203.0.113.10",
                SshPort = 22,
                MonitoredServices = "xray, caddy",
                PlanQuotaGb = 2000.0,
                BillingMode = "bidirectional"
            },
            SecondaryNode = new NodeConfig
            {
                Id = "secondary",
                Name = "JP-Tokyo · 备用节点",
                RegionTag = "JP-TYO",
                Enabled = true,
                Host = "node-b.example.com",
                ProbePorts = "443,8443",
                SshTarget = "root@198.51.100.20",
                SshPort = 22,
                MonitoredServices = "xray",
                PlanQuotaGb = 500.0,
                BillingMode = "outbound"
            },
            ThreeXUi = new ThreeXUiConfig
            {
                BaseUrl = "https://panel.example.com:2053/panel",
                Username = "admin",
                SubBaseUrl = "https://sub.example.com:2096/sub/{subId}"
            },
            Subscription = new SubscriptionTemplateConfig
            {
                MergedTemplate = "https://sub.example.com/s/{token}/clash.yaml",
                RecoveryHost = "recovery.example.com"
            }
        };

        // Keep real user profile untouched when in interactive Demo Mode,
        // while rendering rich dual-node context across Overview/Users/Timeline.
        currentProfile = demoProfile;
        ApplyNodeDisplayContext(demoProfile);

        // Hide onboarding banner during headless screenshot capture so screenshots remain clean
        OnboardingBanner.Visibility = isPreviewMode ? Visibility.Collapsed : Visibility.Visible;

        currentServerMonth = "2026-12";
        lastPrimaryXrayGb = 272.93;
        lastSecondaryXrayGb = 56.06;
        lastPrimaryResources = new ServerResourceMetrics(16.4, 384, 1024, 37.5, 0.08, 0.06, 0.04, 1244160, 12.6, 48.2);
        lastSecondaryResources = new ServerResourceMetrics(5.8, 312, 1024, 30.5, 0.02, 0.03, 0.02, 4147200, 4.1, 16.4);

        PrimaryUsedBytesText.Text = "272.93 GB";
        PrimaryPeriodText.Text = "2026-12 自然月";
        SetNodeStatusBadge(PrimaryStatusBadge, PrimaryStatusText, true, "在线");
        PrimaryResourceText.Text = FormatResourceLine(lastPrimaryResources);
        PrimaryLiveSpeedText.Text = FormatSpeedAndUptimeLine(lastPrimaryResources);
        PrimaryDetailText.Text = "磁盘可用 24.8G · 证书 78天 · xray · caddy";
        PrimaryNicBriefText.Text = "网卡累计 · RX 142.4 GB · TX 146.8 GB";

        SecondaryUsedBytesText.Text = "56.06 GB";
        SecondaryPeriodText.Text = "2026-12 自然月";
        SetNodeStatusBadge(SecondaryStatusBadge, SecondaryStatusText, true, "在线");
        SecondaryResourceText.Text = FormatResourceLine(lastSecondaryResources);
        SecondaryLiveSpeedText.Text = FormatSpeedAndUptimeLine(lastSecondaryResources);
        SecondaryDetailText.Text = "磁盘可用 36.2G · 证书 84天 · xray";
        SecondaryNicBriefText.Text = "网卡累计 · RX 31.2 GB · TX 58.9 GB";

        UpdateMonthlyComparisonUI(new MonthlyComparisonSnapshot(
            CurrentMonth: "2026-12",
            PreviousMonth: "2026-11",
            CurrentUsGb: 272.93,
            PreviousUsGb: 418.40,
            CurrentJpGb: 56.06,
            PreviousJpGb: 112.85));

        ApplyQuotaSnapshot("primary", new RegionQuotaSnapshot(
            Region: "primary",
            TotalGb: 2000.0,
            UsedGb: 278.50,
            RemainingGb: 1721.50,
            PercentUsed: 13.9,
            ResetDateText: "每月 28 日重置",
            SourceKind: QuotaSourceKind.ProviderApi,
            SourceBadge: "服务商 API 实时",
            SourceDetail: "SolusVM Client API (node-a.example.com)",
            XrayUsedGb: 272.93,
            NicRxGb: 142.4,
            NicTxGb: 146.8,
            FetchedAt: DateTimeOffset.Now));

        ApplyQuotaSnapshot("secondary", new RegionQuotaSnapshot(
            Region: "secondary",
            TotalGb: 500.0,
            UsedGb: 58.90,
            RemainingGb: 441.10,
            PercentUsed: 11.8,
            ResetDateText: "每月 15 日重置",
            SourceKind: QuotaSourceKind.NicAnchor,
            SourceBadge: "网卡增量推算",
            SourceDetail: "锚点 12.40 GB + 网卡增量 46.50 GB (出站)",
            XrayUsedGb: 56.06,
            NicRxGb: 31.2,
            NicTxGb: 58.9,
            FetchedAt: DateTimeOffset.Now));

        ApplyDirectProbeResults(
        [
            new DirectProbeResult("US-West · TCP 443", "203.0.113.10:443", "US-LAX", "TCP 443", true, 168, 9, 0.0, "168 ms", "极佳", "#2F7D57"),
            new DirectProbeResult("US-West · TCP 8443", "203.0.113.10:8443", "US-LAX", "TCP 8443", true, 174, 12, 0.0, "174 ms", "极佳", "#2F7D57"),
            new DirectProbeResult("JP-Tokyo · TCP 443", "198.51.100.20:443", "JP-TYO", "TCP 443", true, 78, 5, 0.0, "78 ms", "极佳", "#2F7D57"),
            new DirectProbeResult("JP-Tokyo · TCP 8443", "198.51.100.20:8443", "JP-TYO", "TCP 8443", true, 84, 7, 0.0, "84 ms", "极佳", "#2F7D57"),
            new DirectProbeResult("Cloudflare 204", "https://cp.cloudflare.com/generate_204", "CF", "HTTPS 204", true, 46, 4, 0.0, "46 ms", "极佳", "#2F7D57"),
            new DirectProbeResult("Anthropic API", "https://api.anthropic.com/", "API", "HTTPS", true, 132, 11, 0.0, "132 ms", "极佳", "#2F7D57")
        ]);

        overviewUsers.Clear();
        allUsers.Clear();
        string todayPlus4 = DateTime.Today.AddDays(4).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

        var sampleUsers = new (string id, string name, double pUsed, int? pQuota, double sUsed, int? sQuota, string note, string exp, bool susp, double pr, double ph, double pc, double sr, double sh)[]
        {
            ("admin", "Admin", 0.42, null, 0.15, null, "系统管理员账号", "长期有效", false, 0.14, 0.12, 0.16, 0.08, 0.07),
            ("alice", "Alice", 48.62, 200, 6.84, 50, "主力开发工作站 · 多端协同", "长期有效", false, 29.40, 18.10, 1.12, 4.10, 2.74),
            ("bob", "Bob", 162.80, 200, 41.20, 50, "高并发数据同步节点", "长期有效", false, 98.50, 60.10, 4.20, 24.80, 16.40),
            ("charlie", "Charlie", 35.14, 200, 4.32, 50, "移动端与备用订阅", todayPlus4, false, 21.30, 12.80, 1.04, 2.60, 1.72),
            ("diana", "Diana", 19.75, 200, 2.45, 50, "日常办公与文档检索", "长期有效", false, 12.10, 7.20, 0.45, 1.50, 0.95),
            ("evan", "Evan", 6.20, 200, 1.10, 50, "已停用测试账号", "长期有效", true, 3.10, 2.40, 0.70, 0.60, 0.50)
        };

        string okColor = GetSemanticHex("Success");
        string dangerColor = GetSemanticHex("Danger");
        foreach (var s in sampleUsers)
        {
            var item = new UserDisplayItem
            {
                Id = s.id,
                Name = s.name,
                UsUsedGb = s.pUsed,
                UsQuotaGb = s.pQuota,
                JpUsedGb = s.sUsed,
                JpQuotaGb = s.sQuota,
                Note = s.note,
                ExpiresOn = s.exp,
                Suspended = s.susp,
                StateText = s.susp ? "已停用" : "正常",
                StateColor = s.susp ? dangerColor : okColor,
                UsRealityGb = s.pr,
                UsHy2Gb = s.ph,
                UsCfGb = s.pc,
                JpRealityGb = s.sr,
                JpHy2Gb = s.sh,
                JpCfGb = 0.0,
                SubId = $"demo-{s.id}",
                SubscriptionUrl = $"https://sub.example.com/s/demo-{s.id}/clash.yaml"
            };
            overviewUsers.Add(item);
            allUsers.Add(item);
        }

        activeUserFilter = "all";
        FilterAll.IsChecked = true;
        FilterHighUsage.IsChecked = false;
        FilterExpiring.IsChecked = false;
        FilterSuspended.IsChecked = false;
        FilterUsers();
        UsersCountSummaryText.Text = $"共 {allUsers.Count} 个账号 · {demoProfile.PrimaryNode.Name} / {demoProfile.SecondaryNode.Name}";

        if (filteredUsers.Count > 1)
            UserManagementGrid.SelectedItem = filteredUsers[1];

        DiagnosticConsoleBox.Text =
            $"========== 节点真实出口测试报告 ({DateTime.Now:yyyy-MM-dd HH:mm:ss}) ==========\n" +
            "探测模式: 远端服务器直接发起 HTTPS 请求（不受本机代理影响）\n\n" +
            "【US-West · 主节点 (US-LAX)】\n" +
            "   [通过] Google 204       |   38 ms | HTTP 204  | HTTP 204\n" +
            "   [通过] Cloudflare 204   |   16 ms | HTTP 204  | HTTP 204\n" +
            "   [通过] Anthropic API    |   58 ms | HTTP 200  | HTTP 200\n" +
            "   [通过] OpenAI API       |   49 ms | HTTP 421  | HTTP 421\n" +
            "   => 汇总: 4/4 项出口可达\n\n" +
            "【JP-Tokyo · 备用节点 (JP-TYO)】\n" +
            "   [通过] Google 204       |   24 ms | HTTP 204  | HTTP 204\n" +
            "   [通过] Cloudflare 204   |   11 ms | HTTP 204  | HTTP 204\n" +
            "   [通过] Anthropic API    |   82 ms | HTTP 200  | HTTP 200\n" +
            "   [通过] OpenAI API       |   71 ms | HTTP 421  | HTTP 421\n" +
            "   => 汇总: 4/4 项出口可达";

        var sampleHistory = new List<JsonElement>();
        for (int i = 0; i < 6; i++)
        {
            double pVal = 320.0 + i * 19.6;
            double sVal = 84.0 + i * 5.7;
            var at = new DateTimeOffset(2026, 11, 25 + i, 12, 0, 0, TimeSpan.FromHours(8));
            string json = JsonSerializer.Serialize(new { at = at.ToString("o"), us_gb = Math.Round(pVal, 2), jp_gb = Math.Round(sVal, 2) });
            using var d = JsonDocument.Parse(json);
            sampleHistory.Add(d.RootElement.Clone());
        }
        for (int i = 0; i < 12; i++)
        {
            double pVal = 18.0 + i * 23.1 + Math.Sin(i * 0.5) * 4.2;
            double sVal = 4.2 + i * 4.7 + Math.Cos(i * 0.4) * 1.1;
            var at = new DateTimeOffset(2026, 12, 1, 8, 0, 0, TimeSpan.FromHours(8)).AddHours(i * 2.5);
            string json = JsonSerializer.Serialize(new { at = at.ToString("o"), us_gb = Math.Round(pVal, 2), jp_gb = Math.Round(sVal, 2) });
            using var d = JsonDocument.Parse(json);
            sampleHistory.Add(d.RootElement.Clone());
        }
        historyData = [.. sampleHistory];

        eventItems.Clear();
        eventItems.Add(new EventLogItem(DateTime.Now.AddMinutes(-2).ToString("MM-dd HH:mm:ss", CultureInfo.InvariantCulture), "直连测速", "零代理并发探测 6 路目标全部可达（JP 78ms · US 168ms · CF 46ms）", GetSemanticHex("Success")));
        eventItems.Add(new EventLogItem(DateTime.Now.AddMinutes(-14).ToString("MM-dd HH:mm:ss", CultureInfo.InvariantCulture), "出口测试", "US-West 与 JP-Tokyo 真实出口测试通过（Google / CF / Anthropic / OpenAI 4/4）", GetSemanticHex("Accent")));
        eventItems.Add(new EventLogItem(DateTime.Now.AddHours(-1).ToString("MM-dd HH:mm:ss", CultureInfo.InvariantCulture), "配额同步", "三级配额引擎已解析 SolusVM 实时配额与网卡增量锚点（6 位演示用户）", GetSemanticHex("Success")));

        if (isPreviewMode)
        {
            // Populate clean anonymized example settings on Page 4 exclusively for screenshot rendering (never persisted to disk)
            var demoSecrets = new AppSecrets
            {
                PrimarySolusApiUrl = "https://solus.example.com/api/client/command.php",
                PrimarySolusKey = "DEMO-SOLUS-KEY-XXXX",
                SecondaryUCloudApiUrl = "https://api.surfercloud.com/",
                SecondaryUCloudRegion = "jp-tokyo",
                SecondaryUCloudInstanceId = "ulhost-demo-01",
                SecondaryUCloudPublicKey = "DEMO-UCLOUD-PUB-XXXX"
            };
            demoProfile.Mode = BackendMode.ThreeXUi;
            PopulateSettingsUi(demoProfile, demoSecrets);
            LoadSavedQuotaSettings(demoProfile, demoSecrets);
            ThreeXUiStatusText.Text = "示例配置就绪 · 填写你的 3x-ui 面板地址即可一键连接";
            PrimaryApiTestStatusText.Text = "示例配置 · 凭据通过 Windows DPAPI 本地加密保存";
            SecondaryApiTestStatusText.Text = "示例配置 · 凭据通过 Windows DPAPI 本地加密保存";
            // Restore dual-node display on Overview/Users/Timeline after populating Settings UI
            var previewDisplayProfile = new AppProfileConfig
            {
                Mode = BackendMode.NativeSshXray,
                PrimaryNode = demoProfile.PrimaryNode,
                SecondaryNode = demoProfile.SecondaryNode,
                ThreeXUi = demoProfile.ThreeXUi,
                Subscription = demoProfile.Subscription
            };
            currentProfile = previewDisplayProfile;
            ApplyNodeDisplayContext(previewDisplayProfile);
        }

        if (!previewActivityPinned)
        {
            LiveActivityText.Text = isPreviewMode ? "链路就绪 · 实时监测" : "演示体验模式 · 本地就绪";
            LiveActivityTimerBadge.Visibility = Visibility.Collapsed;
            ActivityPulseDot.SetResourceReference(Shape.FillProperty, "Success");
            LiveActivityPill.SetResourceReference(Border.BackgroundProperty, "Surface");
            LiveActivityPill.SetResourceReference(Border.BorderBrushProperty, "BorderDefault");
        }

        PipelineHud.Visibility = Visibility.Collapsed;
        GlobalStatusText.Text = isPreviewMode ? "双节点已同步 · 预览模式" : "演示体验模式 · 待接入服务器";
        LastUpdatedTimeText.Text = $"上次同步: {DateTime.Now:HH:mm:ss}";
    }

    public async Task CapturePreview(string path, int page = 0)
    {
        isPreviewMode = true;
        SeedPreviewData();
        SelectPage(page, animate: false);
        await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
        UpdateLayout();
        if (page == 3)
            DrawTrendChart();
        await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.Render);
        UpdateLayout();

        int w = (int)Math.Max(1380, ActualWidth > 0 ? ActualWidth : Width);
        int h = (int)Math.Max(880, ActualHeight > 0 ? ActualHeight : Height);

        var rtb = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
        rtb.Render(this);

        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(rtb));
        using var fs = File.Create(path);
        encoder.Save(fs);
    }

    #endregion
}
