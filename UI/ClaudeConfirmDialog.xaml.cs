using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;

namespace VpsMonitorPro.UI;

public partial class ClaudeConfirmDialog : Window
{
    public ClaudeConfirmDialog() : this("确认操作", "")
    {
    }

    public ClaudeConfirmDialog(
        string title,
        string message,
        string confirmText = "确定",
        string cancelText = "取消",
        bool isDanger = false)
    {
        InitializeComponent();

        Title = title;
        TitleText.Text = title;
        MessageText.Text = message;
        ConfirmButton.Content = confirmText;
        CancelButton.Content = cancelText;

        if (isDanger)
        {
            IconBadge.SetResourceReference(Border.BackgroundProperty, "DangerSubtle");
            BadgeIconPath.Data = VectorPaths.Warning;
            BadgeIconPath.SetResourceReference(Shape.StrokeProperty, "Danger");
            ConfirmButton.Style = (Style)FindResource("DangerButton");
            ConfirmButton.IsDefault = false;
        }
        else
        {
            IconBadge.SetResourceReference(Border.BackgroundProperty, "AccentSubtle");
            BadgeIconPath.Data = VectorPaths.Info;
            BadgeIconPath.SetResourceReference(Shape.StrokeProperty, "Accent");
            ConfirmButton.Style = (Style)FindResource("PrimaryButton");
            ConfirmButton.IsDefault = true;
        }

        Loaded += (_, _) => JellyMotion.JellyPopIn(DialogRoot);
    }

    public static bool Show(
        Window? owner,
        string title,
        string message,
        string confirmText = "确定",
        string cancelText = "取消",
        bool isDanger = false)
    {
        var dialog = new ClaudeConfirmDialog(title, message, confirmText, cancelText, isDanger);
        if (owner != null && owner.IsVisible)
        {
            dialog.Owner = owner;
            dialog.WindowStartupLocation = WindowStartupLocation.CenterOwner;
        }
        else
        {
            dialog.WindowStartupLocation = WindowStartupLocation.CenterScreen;
        }

        return dialog.ShowDialog() == true;
    }

    private void Header_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.Left && e.ButtonState == MouseButtonState.Pressed)
        {
            try { DragMove(); } catch { }
        }
    }

    private void Confirm_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = true;
        Close();
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }
}
