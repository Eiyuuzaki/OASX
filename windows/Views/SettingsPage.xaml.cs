using System.Diagnostics;
using System.Threading;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Text.Json;
using Microsoft.Win32;
using OASX.Services;
using ContentDialog = Wpf.Ui.Controls.ContentDialog;
using ContentDialogButton = Wpf.Ui.Controls.ContentDialogButton;
using ContentDialogResult = Wpf.Ui.Controls.ContentDialogResult;

namespace OASX.Views;

/// <summary>
/// 设置页（Windows 11 设置风格）：后端 / 个性化 / 窗口 / 系统 四组。
/// 开关即时持久化（OasSettings），开机自启写 HKCU Run 键（免管理员）。
/// </summary>
public partial class SettingsPage : UserControl
{
    /// <summary>开机自启的注册表键名。</summary>
    private const string RunKeyName = "OASX";

    private bool _initializing = true;

    public SettingsPage()
    {
        InitializeComponent();
        _codeExpiry.Tick += (_, _) =>
        {
            HideGeneratedCode();
            ShowAuthState();
        };
        Loaded += async (_, _) =>
        {
            RefreshAuthState();
            ClearProtectedSettings();
            if (OasSettings.SetupDeferred) return;
            NotifyStatusText.Text = AlertStatusText.Text = App.BackendStartup.IsCompleted ? "验证中…" : "等待后端启动…";
            await VerifyConnectionAsync(false);
        };
        Unloaded += (_, _) =>
        {
            ClearPairCode();
            FlushNotifyOnUnload();
            _probeVersion++;
            ClearProtectedSettings();
        };
        {
            ClearPairCode();
            _probeVersion++;
            ClearProtectedSettings();
        };

        BackendBox.Text = OasSettings.BackendAddress;
        ThemeSelector.SelectedIndex = OasSettings.ThemeMode switch
        {
            "light" => 1,
            "dark" => 2,
            _ => 0,
        };
        BackdropSelector.SelectedIndex = OasSettings.BackdropMode switch
        {
            "acrylic" => 1,
            "none" => 2,
            _ => 0,
        };
        RememberBoundsToggle.IsChecked =
            OasSettings.Get("rememberWindowBounds", "false") == "true";
        MinimizeToTrayToggle.IsChecked =
            OasSettings.Get("minimizeToTray", "false") == "true";
        StopBackendToggle.IsChecked =
            OasSettings.Get("stopBackendOnExit", "false") == "true";
        LaunchAtStartupToggle.IsChecked = IsStartupRegistered();
        AutoStartBackendToggle.IsChecked = OasBackendLauncher.Enabled;
        OasWorkDirBox.Text = OasBackendLauncher.WorkDir;
        VersionText.Text = $"v{Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "??"}";
        RefreshAuthState();
        _initializing = false;
    }

    // ==================== 通知（onepush）====================

    private Dictionary<string, OasNotifyApi.ProviderInfo>? _providers;
    private OasNotifyApi.ProviderInfo? _currentProvider;
    private bool _loadingNotify;
    private readonly Dictionary<string, string> _paramValues = [];
    private readonly SemaphoreSlim _notifySaveGate = new(1, 1);
    private bool _notifyDirty;

    private int _settingsVersion;

    private void ClearProtectedSettings()
    {
        _settingsVersion++;
        _loadingNotify = _loadingAlert = true;
        NotifySection.IsEnabled = AlertSection.IsEnabled = false;
        _paramValues.Clear();
        _notifyDirty = false;
        _providers = null;
        _currentProvider = null;
        NotifyFieldsPanel.Children.Clear();
        NotifyProviderBox.Items.Clear();
        ManualCardBox.SelectedIndex = -1;
        NotifyEnableSwitch.IsChecked = AlertEnableToggle.IsChecked = false;
        AlertThresholdBox.Clear();
        AlertIntervalBox.Clear();
        NotifyStatusText.Text = AlertStatusText.Text = "请先配对";
        _loadingNotify = _loadingAlert = false;
    }

    private void ReloadProtectedSettings()
    {
        ClearProtectedSettings();
        if (!IsLoaded) return;
        NotifyStatusText.Text = AlertStatusText.Text = "加载中…";
        _ = LoadNotifyAsync(_settingsVersion);
        _ = LoadAlertAsync(_settingsVersion);
    }

    private async Task LoadNotifyAsync(int version)
    {
        _loadingNotify = true;
        try
        {
            var providers = await OasNotifyApi.GetProvidersAsync();
            if (version != _settingsVersion) return;
            var cfg = await OasNotifyApi.GetConfigAsync();
            if (version != _settingsVersion) return;
            if (providers is null || cfg is null)
            {
                NotifyStatusText.Text = "通知配置读取失败";
                return;
            }
            _providers = providers;
            NotifyProviderBox.Items.Add(_MakeItem("null", "关闭"));
            foreach (var name in providers.Keys.OrderBy(x => x))
                NotifyProviderBox.Items.Add(_MakeItem(name, name));
            NotifyEnableSwitch.IsChecked = cfg.Enable;
            _SelectProvider(cfg.Provider);
            foreach (var pair in cfg.Params) _paramValues[pair.Key] = pair.Value;
            _RefreshParamFields();
            _SelectManualCard(cfg.ManualCardType);
            NotifyStatusText.Text = "";
            NotifySection.IsEnabled = true;
        }
        catch (Exception ex)
        {
            if (version == _settingsVersion) NotifyStatusText.Text = RequestError(ex, "通知配置读取失败");
        }
        finally
        {
            if (version == _settingsVersion) _loadingNotify = false;
        }
    }

    private static ComboBoxItem _MakeItem(string tag, string content) => new()
    {
        Tag = tag,
        Content = content,
    };

    private void _SelectProvider(string name)
    {
        for (var i = 0; i < NotifyProviderBox.Items.Count; i++)
        {
            if (NotifyProviderBox.Items[i] is ComboBoxItem { Tag: string t } && t == name)
            {
                NotifyProviderBox.SelectedIndex = i;
                return;
            }
        }
        NotifyProviderBox.SelectedIndex = 0;
    }

    private void _SelectManualCard(string card)
    {
        for (var i = 0; i < ManualCardBox.Items.Count; i++)
        {
            if (ManualCardBox.Items[i] is ComboBoxItem { Tag: string t } && t == card)
            {
                ManualCardBox.SelectedIndex = i;
                return;
            }
        }
        ManualCardBox.SelectedIndex = 0;
    }

    private void ManualCard_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (!_loadingNotify)
        {
            _ = SaveNotifyAsync();
        }
    }

    private void NotifyProvider_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_loadingNotify)
        {
            return;
        }
        // 用户手动换渠道：旧渠道参数作废，清空后重建字段
        _paramValues.Clear();
        _RefreshParamFields();
        _ = SaveNotifyAsync();
    }

    private void NotifyEnable_Toggled(object sender, RoutedEventArgs e)
    {
        if (!_loadingNotify)
        {
            _ = SaveNotifyAsync();
        }
    }

    private void _RefreshParamFields()
    {
        NotifyFieldsPanel.Children.Clear();
        // 注意：这里**不能**清 _paramValues——加载配置时刚按 YAML 填好参数，
        // 清空会导致字段永远空（既有 bug：设置页看不到已保存的凭据）。
        if (NotifyProviderBox.SelectedItem is not ComboBoxItem { Tag: string tag } ||
            tag == "null" || _providers is null || !_providers.TryGetValue(tag, out var info))
        {
            _currentProvider = null;
            return;
        }
        _currentProvider = info;
        foreach (var name in info.Required.Concat(info.Optional))
        {
            var row = new Grid { Margin = new Thickness(0, 0, 0, 8) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(150) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var label = new TextBlock
            {
                Text = name + (info.Required.Contains(name) ? " *" : ""),
                    FontSize = 13,
                    VerticalAlignment = VerticalAlignment.Center,
            };
            var box = new Wpf.Ui.Controls.TextBox
            {
                PlaceholderText = info.Required.Contains(name)
                ? "必填" : "选填",
                    Text = _paramValues.TryGetValue(name, out var v) ? v : "",
            };
            box.TextChanged += (o, _) =>
            {
                _paramValues[name] = box.Text;
                _notifyDirty = true;
            };
            Grid.SetColumn(label, 0);
            Grid.SetColumn(box, 1);
            row.Children.Add(label);
            row.Children.Add(box);
            NotifyFieldsPanel.Children.Add(row);
        }
    }

    private async Task<bool> SaveNotifyAsync()
    {
        if (_currentProvider is not null)
        {
            var missing = _currentProvider.Required
            .Where(r => !_paramValues.TryGetValue(r, out var v)
            || string.IsNullOrWhiteSpace(v))
            .ToList();
            if (missing.Count > 0)
            {
                NotifyStatusText.Text = $"缺少必填参数：{string.Join("、", missing)}";
                return false;
            }
        }

        var version = _settingsVersion;
        await _notifySaveGate.WaitAsync();
        try
        {
            // 离页/切后端后 ClearProtectedSettings 已清 UI 快照源，
            // 排队中的旧保存若继续快照会把空配置写回，覆盖离页快照。
            if (version != _settingsVersion) return false;
            while (true)
            {
                var provider = NotifyProviderBox.SelectedItem is ComboBoxItem { Tag: string t }
                ? t : "null";
                var enable = NotifyEnableSwitch.IsChecked == true;
                var parameters = new Dictionary<string, string>(_paramValues);
                var manualCard = ManualCardBox.SelectedItem is ComboBoxItem { Tag: string mc }
                ? mc : "";
                var snapshot = (Provider: provider, Enable: enable, Params: parameters, ManualCard: manualCard);
                _notifyDirty = false;

                if (snapshot.Provider != "null" &&
                    _providers is not null &&
                    _providers.TryGetValue(snapshot.Provider, out var providerInfo))
                {
                    var missing = providerInfo.Required
                    .Where(r => !snapshot.Params.TryGetValue(r, out var v)
                    || string.IsNullOrWhiteSpace(v))
                    .ToList();
                    if (missing.Count > 0)
                    {
                        NotifyStatusText.Text = $"缺少必填参数：{string.Join("、", missing)}";
                        _notifyDirty = true;
                        return false;
                    }
                }

                try
                {
                    const int cycle = 6; // 寄养周期固定 6h（游戏机制）
                    var ok = await OasNotifyApi.SaveConfigAsync(
                        snapshot.Enable, snapshot.Provider, snapshot.Params, cycle, snapshot.ManualCard);
                    if (!ok)
                    {
                        _notifyDirty = true;
                        NotifyStatusText.Text = "保存失败";
                        return false;
                    }
                }
                catch (Exception ex)
                {
                    _notifyDirty = true;
                    NotifyStatusText.Text = $"保存失败：{ex.Message}";
                    return false;
                }

                if (version != _settingsVersion) return false;
                if (_notifyDirty) continue;
                NotifyStatusText.Text = $"已保存 {DateTime.Now:HH:mm:ss}" +
                    (snapshot.Enable ? "（已启用）" : "");
                return true;
            }
        }
        finally
        {
            _notifySaveGate.Release();
        }
    }

    private async void NotifyTest_Click(object sender, RoutedEventArgs e)
    {
        NotifyTestButton.IsEnabled = false;
        try
        {
            var saved = await SaveNotifyAsync();
            if (!saved)
            {
                NotifyStatusText.Text += "（未执行测试）";
                return;
            }

            NotifyStatusText.Text = "测试中…";
            var result = await OasNotifyApi.TestAsync();
            NotifyStatusText.Text = $"测试：{result}";
        }
        catch (Exception ex)
        {
            NotifyStatusText.Text = $"测试失败：{ex.Message}";
        }
        finally
        {
            NotifyTestButton.IsEnabled = true;
        }
    }

    // ==================== 绘卷进度提醒 ====================

    private bool _loadingAlert;

    private async Task LoadAlertAsync(int version)
    {
        _loadingAlert = true;
        try
        {
            var cfg = await OasNotifyApi.GetAlertConfigAsync();
            if (version != _settingsVersion) return;
            if (cfg is not { Success: true })
            {
                AlertStatusText.Text = "提醒配置读取失败";
                return;
            }
            AlertEnableToggle.IsChecked = cfg.Enabled;
            AlertThresholdBox.Text = cfg.Threshold.ToString();
            AlertIntervalBox.Text = Math.Max(1, cfg.IntervalSeconds / 60).ToString();
            AlertStatusText.Text = "";
            AlertSection.IsEnabled = true;
        }
        catch (Exception ex)
        {
            if (version == _settingsVersion) AlertStatusText.Text = RequestError(ex, "提醒配置读取失败");
        }
        finally
        {
            if (version == _settingsVersion) _loadingAlert = false;
        }
    }

    /// <summary>开关切换即保存（阈值/间隔取当前输入，后端钳制范围）。</summary>
    private async void AlertSave_Changed(object sender, RoutedEventArgs e)
    {
        if (_loadingAlert) return;
        await SaveAlertAsync();
    }

    private async Task SaveAlertAsync()
    {
        var threshold = int.TryParse(AlertThresholdBox.Text.Trim(), out var t)
            ? Math.Clamp(t, 50, 99) : 90;
        var minutes = int.TryParse(AlertIntervalBox.Text.Trim(), out var m)
            ? Math.Clamp(m, 5, 60) : 10;
        try
        {
            var saved = await OasNotifyApi.SaveAlertConfigAsync(
                AlertEnableToggle.IsChecked == true, threshold, minutes * 60);
            // 后端钳制值回填：用户输入 30 会被悄悄抬到 50，不回填就没人知道
            var savedMinutes = Math.Max(1, saved.IntervalSeconds / 60);
            if (saved.Threshold != threshold) AlertThresholdBox.Text = saved.Threshold.ToString();
            if (savedMinutes != minutes) AlertIntervalBox.Text = savedMinutes.ToString();
            if (AlertEnableToggle.IsChecked == true != saved.Enabled)
            {
                _loadingAlert = true;
                AlertEnableToggle.IsChecked = saved.Enabled;
                _loadingAlert = false;
            }
            AlertStatusText.Text = $"已保存 {DateTime.Now:HH:mm:ss}" +
                (saved.Script.Length > 0 ? $"（目标调度器 {saved.Script}）" : "");
        }
        catch (Exception ex)
        {
            AlertStatusText.Text = $"保存失败：{GlobalAccountContext.DescribeOpFailure(ex)}";
        }
    }

    private async void AlertSave_Click(object sender, RoutedEventArgs e) =>
        await SaveAlertAsync();

    private async void AlertTest_Click(object sender, RoutedEventArgs e)
    {
        AlertTestButton.IsEnabled = false;
        try
        {
            // 只发送测试，不代用户保存——保存是显式按钮的职责，
            // 测试却把输入框里的半成品写进后端会违反预期。
            AlertStatusText.Text = "测试中…";
            var result = await OasNotifyApi.TestAlertAsync();
            AlertStatusText.Text = $"测试：{result}";
        }
        catch (Exception ex)
        {
            AlertStatusText.Text = $"测试失败：{GlobalAccountContext.DescribeOpFailure(ex)}";
        }
        finally
        {
            AlertTestButton.IsEnabled = true;
        }
    }

    private void SaveBackend_Click(object sender, RoutedEventArgs e)
    {
        // 与首次引导共用同一套校验（TryAddress）：拒绝 UserInfo/Query/Fragment，
        // 只接受 HTTP/HTTPS。旧写法允许带路径和查询串，而凭据按
        // scheme://host:port 隔离、WebSocket 拼接路径——两套规则会让
        // 同一端口不同路径的地址共用凭据，串到别的服务上。
        if (!OasBackendLauncher.TryAddress(BackendBox.Text, local: false, out var addr))
        {
            BackendStatusText.Text = "地址无效：请输入 HTTP/HTTPS 地址，不包含账号、路径或参数";
            return;
        }
        var changed = addr != OasSettings.BackendAddress || OasSettings.SetupDeferred;
        var mode = OasSettings.SetupDeferred ? "existing" : OasSettings.Get("onboarding", "existing");
        if (!OasSettings.TrySet(("backendAddress", addr), ("onboarding", mode)))
        {
            SetConnectionStatus("无法保存地址", false);
            return;
        }
        BackendBox.Text = addr;
        _probeVersion++;
        SetConnectionStatus("地址已保存");
        if (!changed) return;
        ClearPairCode();
        OasApi.Reset();
        RefreshAuthState();
        var accounts = GlobalAccountContext.Instance;
        accounts.ResetForAuthChange();
        ClearProtectedSettings();
        if (IsLoaded) _ = RefreshBackendAsync();
    }

    private async Task RefreshBackendAsync()
    {
        var version = _settingsVersion;
        await OasAuthApi.RecoverPendingRotationAsync();
        if (!IsLoaded || version != _settingsVersion) return;
        _ = GlobalAccountContext.Instance.LoadAccountsAsync();
        await VerifyConnectionAsync(false);
    }

    private async void TestBackend_Click(object sender, RoutedEventArgs e)
    {
        if (_authBusy) return;
        if (OasSettings.SetupDeferred || BackendBox.Text.Trim() != OasSettings.BackendAddress)
        {
            SetConnectionStatus("请先保存地址");
            return;
        }
        await VerifyConnectionAsync(true);
    }

    /// <summary>校验后端返回的诊断包路径仅指向本机真实存在的 oas_diag_*.zip 文件。</summary>
    internal static bool TryResolveLocalDiagnosticZipPath(Uri? backend, string? rawPath, out string fullPath)
    {
        fullPath = "";
        if (backend is null || !OasAuthApi.IsLocalBackend(backend)) return false;
        if (string.IsNullOrWhiteSpace(rawPath)) return false;
        var trimmed = rawPath.Trim();
        if (trimmed.Contains('"') || trimmed.Any(char.IsControl)) return false;
        if (trimmed.Length < 4 || !char.IsAsciiLetter(trimmed[0]) || trimmed[1] != ':' || trimmed[2] != '\\')
            return false;
        if (!Path.IsPathFullyQualified(trimmed)) return false;
        string resolved;
        try
        {
            resolved = Path.GetFullPath(trimmed);
        }
        catch (Exception)
        {
            return false;
        }
        if (!resolved.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)) return false;
        var fileName = Path.GetFileName(resolved);
        if (!fileName.StartsWith("oas_diag_", StringComparison.OrdinalIgnoreCase)) return false;
        if (!File.Exists(resolved)) return false;
        try
        {
            var attrs = File.GetAttributes(resolved);
            if ((attrs & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0) return false;
        }
        catch (IOException)
        {
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
        fullPath = resolved;
        return true;
    }

    /// <summary>导出诊断包：GET /home/export_diagnostic → 打开产物所在目录。</summary>
    private async void ExportDiagnostic_Click(object sender, RoutedEventArgs e)
    {
        BackendStatusText.Text = "生成诊断包…";
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            var (ok0, body) = await OasApi.GetTextAsync(OasApi.Http, "/home/export_diagnostic", cts.Token);
            if (!ok0) throw new System.Net.Http.HttpRequestException(
                $"后端返回错误：{body[..Math.Min(body.Length, 160)]}");
            using var doc = JsonDocument.Parse(body);
            var root = doc.RootElement;
            var ok = root.ValueKind == JsonValueKind.Object
            && root.TryGetProperty("success", out var sEl)
            && sEl.ValueKind is JsonValueKind.True or JsonValueKind.False
            && sEl.GetBoolean();
            var path = root.ValueKind == JsonValueKind.Object
            && root.TryGetProperty("path", out var pEl)
            && pEl.ValueKind == JsonValueKind.String
            ? pEl.GetString() ?? ""
            : "";
            if (ok && path.Length > 0)
            {
                BackendStatusText.Text = $"已导出：{path}";
                if (Uri.TryCreate(OasSettings.BackendAddress, UriKind.Absolute, out var backendUri)
                && TryResolveLocalDiagnosticZipPath(backendUri, path, out var safePath))
                {
                    var psi = new ProcessStartInfo("explorer.exe") { UseShellExecute = false };
                    psi.ArgumentList.Add("/select,");
                    psi.ArgumentList.Add(safePath);
                    Process.Start(psi);
                }
            }
            else
            {
                var err = root.ValueKind == JsonValueKind.Object
                && root.TryGetProperty("error", out var eEl)
                && eEl.ValueKind == JsonValueKind.String
                ? eEl.GetString() ?? ""
                : "";
                BackendStatusText.Text = $"导出失败：{err}";
            }
        }
        catch (Exception ex)
        {
            BackendStatusText.Text = $"导出失败：{ex.Message}";
        }
    }

    /// <summary>停止后端：POST /home/kill_server（需确认）。</summary>
    private async void StopBackend_Click(object sender, RoutedEventArgs e)
    {
        var host = (Window.GetWindow(this) as MainWindow)?.DialogHost;
        if (host is not null)
        {
            var dialog = new ContentDialog(host)
            {
                Title = "停止后端",
                    Content = new TextBlock
                {
                    Text = "将向后端发送停止指令。停止后需重新启动 OAS 才能继续使用（可开启「启动时自动拉起后端」）。",
                        TextWrapping = TextWrapping.Wrap,
                        MaxWidth = 360,
                },
                    PrimaryButtonText = "停止",
                    CloseButtonText = "取消",
                    DefaultButton = ContentDialogButton.Primary,
                    DialogWidth = 420,
            };
            if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;
        }
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(8));
            var (ok, body) = await OasApi.StopServerAsync(cts.Token);
            if (ok)
            {
                BackendStatusText.Text = "已发送停止指令";
                BackendDot.Fill = new SolidColorBrush(Color.FromRgb(0x8A, 0x8A, 0x8A));
            }
            else
            {
                BackendStatusText.Text = $"停止失败：{body[..Math.Min(body.Length, 160)]}";
            }
        }
        catch (Exception ex)
        {
            BackendStatusText.Text = $"未能确认停止结果：{ex.Message}（后端可能已退出，请测试连接确认）";
        }
    }

    // ==================== 个性化 ====================

    private void ThemeSelector_SelectionChanged(object sender,
        SelectionChangedEventArgs e)
    {
        if (_initializing) return;
        if (ThemeSelector.SelectedItem is ComboBoxItem { Tag: string mode })
        {
            OasSettings.ThemeMode = mode;
            App.ApplySavedTheme();
        }
    }

    private void BackdropSelector_SelectionChanged(object sender,
        SelectionChangedEventArgs e)
    {
        if (_initializing) return;
        if (BackdropSelector.SelectedItem is ComboBoxItem { Tag: string mode })
        {
            OasSettings.BackdropMode = mode;
            App.ApplySavedTheme();
        }
    }

    // ==================== 窗口 ====================

    private void RememberBounds_Toggled(object sender, RoutedEventArgs e)
    {
        if (_initializing) return;
        OasSettings.Set("rememberWindowBounds",
            RememberBoundsToggle.IsChecked == true ? "true" : "false");
    }

    private void MinimizeToTray_Toggled(object sender, RoutedEventArgs e)
    {
        if (_initializing) return;
        OasSettings.Set("minimizeToTray",
            MinimizeToTrayToggle.IsChecked == true ? "true" : "false");
    }

    // ==================== 系统 ====================

    private void StopBackend_Toggled(object sender, RoutedEventArgs e)
    {
        if (_initializing) return;
        OasSettings.Set("stopBackendOnExit",
            StopBackendToggle.IsChecked == true ? "true" : "false");
    }

    private static string RunKeyPath =>
        @"Software\Microsoft\Windows\CurrentVersion\Run";

    private static bool IsStartupRegistered()
    {
        using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath);
        return key?.GetValue(RunKeyName) is string;
    }

    private void LaunchAtStartup_Toggled(object sender, RoutedEventArgs e)
    {
        if (_initializing) return;
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(RunKeyPath);
            if (LaunchAtStartupToggle.IsChecked == true)
            {
                var exe = Environment.ProcessPath ?? Process.GetCurrentProcess().MainModule?.FileName;
                if (string.IsNullOrEmpty(exe)) return;
                key.SetValue(RunKeyName, $"\"{exe}\"");
            }
            else
            {
                key.DeleteValue(RunKeyName, false);
            }
        }
        catch (Exception ex)
        {
            MessageBox.Show($"开机自启设置失败：{ex.Message}", "OASX",
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }
    private void FlushNotifyOnUnload()
    {
        if (!_notifyDirty || !NotifySection.IsEnabled) return;

        var provider = NotifyProviderBox.SelectedItem is ComboBoxItem { Tag: string t }
        ? t : "null";
        var enable = NotifyEnableSwitch.IsChecked == true;
        var parameters = new Dictionary<string, string>(_paramValues);
        var manualCard = ManualCardBox.SelectedItem is ComboBoxItem { Tag: string mc }
        ? mc : "";
        // 必填未齐的半成品不落盘（与 SaveNotifyAsync 校验口径一致）
        if (_currentProvider is not null &&
            _currentProvider.Required.Any(r =>
            !parameters.TryGetValue(r, out var v) || string.IsNullOrWhiteSpace(v)))
        {
            _notifyDirty = false;
            LogPaths.Append("startup.log", "通知配置离页未保存：缺少必填参数");
            return;
        }
        var snapshot = (Provider: provider, Enable: enable, Params: parameters, ManualCard: manualCard);
        _notifyDirty = false;
        _ = SaveNotifySnapshotAsync(snapshot);
    }

    private async Task SaveNotifySnapshotAsync(
        (string Provider, bool Enable, Dictionary<string, string> Params, string ManualCard) snap)
    {
        await _notifySaveGate.WaitAsync();
        try
        {
            const int cycle = 6; // 寄养周期固定 6h（游戏机制）
            var ok = await OasNotifyApi.SaveConfigAsync(
                snap.Enable, snap.Provider, snap.Params, cycle, snap.ManualCard);
            if (!ok)
            LogPaths.Append("startup.log", "通知配置离页保存失败：后端返回失败");
        }
        catch (Exception ex)
        {
            LogPaths.Append("startup.log", $"通知配置离页保存失败：{ex.Message}");
        }
        finally
        {
            _notifySaveGate.Release();
        }
    }

}
