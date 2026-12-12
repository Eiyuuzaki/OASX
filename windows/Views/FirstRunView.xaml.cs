using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using Microsoft.Win32;

namespace OASX.Views;

public partial class FirstRunView : UserControl
{
    private readonly Action<bool, string, string> _submit;
    private readonly Action _skip;

    public FirstRunView(string address, string directory, bool local,
                        Action<bool, string, string> submit, Action skip)
    {
        InitializeComponent();
        _submit = submit;
        _skip = skip;
        SetupAddress.Text = address;
        SetupDirectory.Text = directory;
        SelectMode(local);
    }

    private void Form_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (!e.WidthChanged) return;
        var compact = e.NewSize.Width < 520;
        Modes.Columns = compact ? 1 : 2;
        Grid.SetRow(SkipNote, compact ? 1 : 0);
        Grid.SetColumn(SkipNote, compact ? 0 : 1);
        Grid.SetColumnSpan(SkipNote, compact ? 3 : 1);
        SkipNote.Margin = compact ? new Thickness(0, 8, 0, 0) : new Thickness(12, 0, 12, 0);
    }

    private void Mode_Click(object sender, RoutedEventArgs e) => SelectMode(sender == SetupLocal);

    private void SelectMode(bool local)
    {
        Selector.SetIsSelected(SetupLocal, local);
        Selector.SetIsSelected(SetupExisting, !local);
        DirectoryPanel.Visibility = LocalNotice.Visibility = local ? Visibility.Visible : Visibility.Collapsed;
        ExistingNotice.Visibility = local ? Visibility.Collapsed : Visibility.Visible;
        SetupContinue.Content = local ? "启动并连接" : "前往设置配对";
        SetupError.Visibility = Visibility.Collapsed;
    }

    private void Browse_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog { Title = "选择包含 server.py 的本机 OAS 目录", AddToRecent = false };
        if (dialog.ShowDialog(Window.GetWindow(this)) == true)
            SetupDirectory.Text = dialog.FolderName;
    }

    private void Continue_Click(object sender, RoutedEventArgs e)
    {
        SetupError.Visibility = Visibility.Collapsed;
        _submit(Selector.GetIsSelected(SetupLocal), SetupAddress.Text, SetupDirectory.Text);
    }

    private void Skip_Click(object sender, RoutedEventArgs e) => _skip();

    internal void BeginLaunch()
    {
        Form.IsEnabled = false;
        SetupContinue.Content = Selector.GetIsSelected(SetupLocal) ? "正在启动并连接…" : "正在连接…";
    }

    public void ShowError(string message)
    {
        Form.IsEnabled = true;
        SetupContinue.Content = Selector.GetIsSelected(SetupLocal) ? "重试启动并连接" : "前往设置配对";
        SetupError.Text = message;
        SetupError.Visibility = Visibility.Visible;
        SetupError.BringIntoView();
        UIElementAutomationPeer.FromElement(SetupError)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
    }
}
