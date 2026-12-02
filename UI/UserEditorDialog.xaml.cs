using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using VpsMonitorPro.Core;

namespace VpsMonitorPro.UI;

public partial class UserEditorDialog : Window
{
    private readonly UserDisplayItem? targetUser;
    private readonly string primaryLabel;
    private readonly string secondaryLabel;
    private readonly bool singleNodeMode;

    public string UserName => NameBox.Text.Trim();

    public int UsQuota
    {
        get
        {
            string raw = UsQuotaBox.Text.Trim();
            if (singleNodeMode && string.IsNullOrEmpty(raw))
                return 0;

            return int.TryParse(raw, out var v) ? v : (singleNodeMode ? 0 : 200);
        }
    }

    public int JpQuota => int.TryParse(JpQuotaBox.Text.Trim(), out var v) ? v : 30;
    public string Note => NoteBox.Text.Trim();
    public string? Expiry => string.IsNullOrWhiteSpace(ExpiryBox.Text) ? null : ExpiryBox.Text.Trim();

    public UserEditorDialog() : this(null, "主节点", "备用节点", false)
    {
    }

    public UserEditorDialog(UserDisplayItem? user) : this(user, "主节点", "备用节点", false)
    {
    }

    public UserEditorDialog(
        UserDisplayItem? user,
        string primaryLabel = "主节点",
        string secondaryLabel = "备用节点",
        bool singleNodeMode = false)
    {
        InitializeComponent();
        targetUser = user;
        this.primaryLabel = string.IsNullOrWhiteSpace(primaryLabel) ? "主节点" : primaryLabel.Trim();
        this.secondaryLabel = string.IsNullOrWhiteSpace(secondaryLabel) ? "备用节点" : secondaryLabel.Trim();
        this.singleNodeMode = singleNodeMode;

        if (this.singleNodeMode)
        {
            DialogSubtitleText.Text = "配置用户总流量配额与基础信息（支持快捷预设与到期日预选）";
            UsQuotaLabel.Text = "总流量配额 (GB，0 或留空为不限)";
            SecondaryQuotaSection.Visibility = Visibility.Collapsed;
            UnlimitedPresetBtn.Visibility = Visibility.Visible;
        }
        else
        {
            DialogSubtitleText.Text = "配置各节点每月流量配额与基础信息（支持快捷预设与到期日预选）";
            UsQuotaLabel.Text = $"{this.primaryLabel} 配额 (每月 GB)";
            JpQuotaLabel.Text = $"{this.secondaryLabel} 配额 (每月 GB)";
            SecondaryQuotaSection.Visibility = Visibility.Visible;
            UnlimitedPresetBtn.Visibility = Visibility.Collapsed;
        }

        if (user != null)
        {
            DialogTitleText.Text = $"编辑用户 · {user.Name}";
            HeaderIconPath.Data = VectorPaths.Edit;
            NameBox.Text = user.Name;
            NameBox.IsReadOnly = true;
            NameBox.Opacity = 0.68;
            ReadOnlyHintBadge.Visibility = Visibility.Visible;
            UsQuotaBox.Text = this.singleNodeMode
                ? (user.UsQuotaGb is > 0 ? user.UsQuotaGb.Value.ToString() : "0")
                : (user.UsQuotaGb ?? 200).ToString();
            JpQuotaBox.Text = (user.JpQuotaGb ?? 30).ToString();
            NoteBox.Text = user.Note;
            ExpiryBox.Text = user.ExpiresOn == "长期有效" ? "" : user.ExpiresOn;
        }
        else
        {
            DialogTitleText.Text = "新增用户";
            HeaderIconPath.Data = VectorPaths.Users;
            NameBox.Text = "";
            UsQuotaBox.Text = this.singleNodeMode ? "0" : "200";
            JpQuotaBox.Text = "30";
            NoteBox.Text = "";
            ExpiryBox.Text = "";
        }

        Loaded += (_, _) =>
        {
            JellyMotion.JellyPopIn(DialogRoot);
            if (targetUser == null)
                NameBox.Focus();
            else
                UsQuotaBox.Focus();
        };
    }

    private void Header_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.Left && e.ButtonState == MouseButtonState.Pressed)
        {
            try { DragMove(); } catch { }
        }
    }

    private void Close_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }

    private void UsPreset_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button b && b.Tag is string s)
            UsQuotaBox.Text = s;
    }

    private void JpPreset_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button b && b.Tag is string s)
            JpQuotaBox.Text = s;
    }

    private void ExpiryPreset_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button b || b.Tag is not string tag) return;
        if (tag == "clear")
        {
            ExpiryBox.Text = "";
            return;
        }

        var today = DateTime.Today;
        DateTime target = tag switch
        {
            "1m" => today.AddMonths(1),
            "3m" => today.AddMonths(3),
            "6m" => today.AddMonths(6),
            _ => today.AddYears(1)
        };
        ExpiryBox.Text = target.ToString("yyyy-MM-dd");
    }

    private void ShowError(string message)
    {
        ErrorText.Text = message;
        ErrorBanner.Visibility = Visibility.Visible;
        JellyMotion.JellyPulse(ErrorBanner);
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        ErrorText.Text = "";
        ErrorBanner.Visibility = Visibility.Collapsed;

        if (string.IsNullOrWhiteSpace(UserName) || UserName.Length > 40 || UserName.Any(char.IsControl))
        {
            ShowError("用户名必须在 1–40 个字符之间，且不能包含控制字符或换行。");
            return;
        }

        string rawPrimaryQuota = UsQuotaBox.Text.Trim();
        if (singleNodeMode)
        {
            if (!string.IsNullOrEmpty(rawPrimaryQuota) &&
                (!int.TryParse(rawPrimaryQuota, out var totalQuota) || totalQuota is < 0 or > 100000))
            {
                ShowError("总流量配额必须为 0–100000 GB 的有效整数（0 或留空为不限）。");
                return;
            }
        }
        else
        {
            if (!int.TryParse(rawPrimaryQuota, out var us) || us is < 1 or > 10000)
            {
                ShowError($"{primaryLabel} 配额必须为 1–10000 GB 的有效整数。");
                return;
            }

            if (!int.TryParse(JpQuotaBox.Text.Trim(), out var jp) || jp is < 1 or > 10000)
            {
                ShowError($"{secondaryLabel} 配额必须为 1–10000 GB 的有效整数。");
                return;
            }
        }

        if (Note.Length > 160 || Note.Any(char.IsControl))
        {
            ShowError("备注不能超过 160 个字，且不能包含换行。");
            return;
        }

        if (!string.IsNullOrEmpty(Expiry) && !DateTime.TryParseExact(Expiry, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _))
        {
            ShowError("到期日期格式无效，请使用 YYYY-MM-DD 格式或点击快捷预设。");
            return;
        }

        DialogResult = true;
        Close();
    }
}
