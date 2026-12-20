using System.Net;
using System.Net.Http;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using OASX.Services;

namespace OASX.Views;

public partial class SettingsPage
{
    private bool _authBusy;
    private int _probeVersion;
    private readonly DispatcherTimer _codeExpiry = new();

    private static bool LocalBackend => Uri.TryCreate(OasSettings.BackendAddress, UriKind.Absolute, out var uri)
        && OasAuthApi.IsLocalBackend(uri);

    private void SetupGuide_Click(object sender, RoutedEventArgs e)
    {
        if (!_authBusy && Window.GetWindow(this) is MainWindow window)
        {
            ClearPairCode();
            window.ShowFirstRun(typeof(DashboardPage), this);
        }
    }

    private void AutoStartBackend_Toggled(object sender, RoutedEventArgs e)
    {
        if (_initializing) return;
        var enabled = AutoStartBackendToggle.IsChecked == true;
        if (enabled && Window.GetWindow(this) is MainWindow window &&
            (!LocalBackend || !OasAuthStore.HasPairingHistory(new Uri(OasSettings.BackendAddress))))
        {
            _initializing = true;
            AutoStartBackendToggle.IsChecked = false;
            _initializing = false;
            ClearPairCode();
            window.ShowFirstRun(typeof(DashboardPage), this, preferLocal: true);
            return;
        }
        if (!OasSettings.Set("autoStartBackend", enabled ? "true" : "false"))
        {
            // 回弹开关，避免 UI 显示与落盘状态不一致
            _initializing = true;
            AutoStartBackendToggle.IsChecked = !enabled;
            _initializing = false;
            SetConnectionStatus("无法保存设置，请检查当前用户的目录写入权限", false);
        }
    }

    private void SaveWorkDir_Click(object sender, RoutedEventArgs e)
    {
        var dir = OasWorkDirBox.Text.Trim();
        if (string.IsNullOrEmpty(dir)) return;
        if (!OasSettings.Set("oasWorkDir", dir))
        {
            SetConnectionStatus("无法保存目录，请检查当前用户的目录写入权限", false);
            return;
        }
        OasWorkDirBox.Text = dir;
    }

    internal void ReloadConnection()
    {
        _initializing = true;
        BackendBox.Text = OasSettings.BackendAddress;
        OasWorkDirBox.Text = OasBackendLauncher.WorkDir;
        AutoStartBackendToggle.IsChecked = OasBackendLauncher.Enabled;
        _initializing = false;
        _probeVersion++;
        ClearPairCode();
        SetConnectionStatus("未检测");
        RefreshAuthState();
        ClearProtectedSettings();
        if (IsLoaded) _ = VerifyConnectionAsync(false);
    }

    private void ClearPairCode()
    {
        PairCodeBox.Clear();
        HideGeneratedCode();
    }

    private void HideGeneratedCode()
    {
        _codeExpiry.Stop();
        GeneratedCodeText.Text = "";
        GeneratedCodeText.Visibility = Visibility.Collapsed;
    }

    private enum AuthState { Deferred, Unpaired, Unverified, Verified, Invalid, Forbidden, Offline }
    private AuthState _authState;
    private bool _manual, _managing, _confirming;

    private void RefreshAuthState()
    {
        _manual = _managing = _confirming = false;
        _authState = OasSettings.SetupDeferred ? AuthState.Deferred :
            OasAuthStore.HasToken ? AuthState.Unverified : AuthState.Unpaired;
        ShowAuthState();
    }

    private void ShowAuthState()
    {
        PairStatusText.Text = _authState switch
        {
            AuthState.Deferred => "请先保存后端地址，或重新打开连接引导。",
            AuthState.Verified => "已配对，凭据由 Windows 当前用户保护",
            AuthState.Unverified => "凭据未验证，请测试连接。",
            AuthState.Invalid => "凭据失效，请重新配对。",
            AuthState.Forbidden => "无权限访问此后端，请检查后端访问策略。",
            AuthState.Offline => "未连接，无法验证凭据。请检查后端后再测试连接。",
            _ => LocalBackend ? "未配对：可直接在本机配对。" : "未配对：请输入后端所在电脑生成的 8 位配对码。",
        };
        SetAuthButtons();
    }

    private void SetAuthButtons()
    {
        static Visibility Visible(bool value) => value ? Visibility.Visible : Visibility.Collapsed;
        var paired = _authState == AuthState.Verified;
        var local = LocalBackend;
        var canPair = _authState is AuthState.Invalid or AuthState.Unpaired ||
                      (_authState == AuthState.Offline && !OasAuthStore.HasToken);
        if (!paired) _managing = _confirming = false;
        if (!canPair) _manual = false;
        LocalPairButton.Visibility = ManualPairButton.Visibility = Visible(local && canPair);
        LocalPairButton.Content = _authState == AuthState.Invalid ? "重新配对" : "本机一键配对";
        ManualPairButton.Content = _manual ? "收起其他方式" : "其他方式";
        PairCodeBox.Visibility = PairButton.Visibility = Visible(canPair && (!local || _manual));
        PairButton.Content = _authState == AuthState.Invalid ? "重新配对" : "配对";
        GenerateCodeButton.Visibility = Visible(local && (paired || _manual));
        GenerateCodeButton.Content = paired ? "添加其他设备" : "生成配对码";
        ManageAuthButton.Visibility = Visible(paired);
        ManageAuthButton.Content = _managing ? "收起授权" : "管理授权";
        ManageAuthPanel.Visibility = Visible(_managing);
        ManageActions.Visibility = Visible(!_confirming);
        RevokeConfirmation.Visibility = Visible(_confirming);
        LocalPairButton.IsEnabled = ManualPairButton.IsEnabled = PairCodeBox.IsEnabled = PairButton.IsEnabled = canPair && !_authBusy;
        GenerateCodeButton.IsEnabled = local && (paired || _manual) && !_authBusy;
        ManageAuthButton.IsEnabled = RotateTokenButton.IsEnabled = RevokeTokenButton.IsEnabled = paired && !_authBusy;
        ConfirmRevokeButton.IsEnabled = CancelRevokeButton.IsEnabled = _confirming && !_authBusy;
        BackendBox.IsEnabled = SaveBackendButton.IsEnabled = SetupGuideButton.IsEnabled = !_authBusy;
        TestConnectionButton.IsEnabled = !_authBusy && _authState != AuthState.Deferred;
    }

    private void ManualPair_Click(object sender, RoutedEventArgs e)
    {
        _manual = !_manual;
        ClearPairCode();
        ShowAuthState();
    }

    private void ManageAuth_Click(object sender, RoutedEventArgs e)
    {
        if (_authState != AuthState.Verified || _authBusy) return;
        _managing = !_managing;
        _confirming = false;
        ClearPairCode();
        ShowAuthState();
    }

    private void RevokeToken_Click(object sender, RoutedEventArgs e)
    {
        if (!_managing || _authBusy) return;
        _confirming = true;
        SetAuthButtons();
    }

    private void CancelRevoke_Click(object sender, RoutedEventArgs e)
    {
        _confirming = false;
        SetAuthButtons();
    }

    private void ShowVerified(OasAuthApi.AuthStatus? status)
    {
        _authState = AuthState.Verified;
        var issued = status?.CreatedAt is { } time ? $" · 签发于 {time.ToLocalTime():yyyy-MM-dd HH:mm}" : "";
        var count = status?.ClientTokenCount is > 0 ? $" · 有效凭据 {status.ClientTokenCount} 枚" : "";
        AuthDetailsText.Text = $"当前客户端{issued}{count}";
        SetConnectionStatus("连接正常", true);
        ShowAuthState();
    }

    private void ShowProbeError(Exception ex)
    {
        ClearPairCode();
        _authState = ex switch
        {
            HttpRequestException { StatusCode: HttpStatusCode.Unauthorized } =>
                OasAuthStore.HasToken ? AuthState.Invalid : AuthState.Unpaired,
            HttpRequestException { StatusCode: HttpStatusCode.Forbidden } => AuthState.Forbidden,
            HttpRequestException { StatusCode: null } or OperationCanceledException => AuthState.Offline,
            _ => AuthState.Unverified,
        };
        var label = _authState switch
        {
            AuthState.Invalid => "凭据失效", AuthState.Forbidden => "无权限", AuthState.Unpaired => "未配对",
            AuthState.Offline => "未连接", _ => "未验证",
        };
        SetConnectionStatus(label, _authState == AuthState.Offline ? false : null);
        ClearProtectedSettings();
        if (_authState is AuthState.Invalid or AuthState.Forbidden)
            GlobalAccountContext.Instance.ResetForAuthChange();
        if (_authState is AuthState.Offline or AuthState.Unverified or AuthState.Forbidden)
            AlertStatusText.Text = NotifyStatusText.Text = label;
        ShowAuthState();
    }

    private async Task VerifyConnectionAsync(bool test)
    {
        var version = ++_probeVersion;
        var backend = OasSettings.BackendAddress;
        bool Current() => version == _probeVersion && backend == OasSettings.BackendAddress;
        if (OasSettings.SetupDeferred) return;
        SetConnectionStatus("检测中…");
        try
        {
            await App.BackendStartup;
            if (!Current()) return;
            var hasToken = OasAuthStore.HasToken;
            var status = hasToken ? await OasAuthApi.VerifyCurrentAsync() : null;
            if (!Current()) return;
            if (test || !hasToken) await OasApi.GetConfigListAsync();
            if (!Current()) return;
            if (status != null) ShowVerified(status);
            else
            {
                RefreshAuthState();
                SetConnectionStatus("连接正常", true);
            }
            if (!NotifySection.IsEnabled || !AlertSection.IsEnabled) ReloadProtectedSettings();
        }
        catch (Exception ex)
        {
            if (Current()) ShowProbeError(ex);
        }
    }

    private void SetConnectionStatus(string text, bool? connected = null)
    {
        BackendStatusText.Text = text;
        BackendDot.Fill = connected switch
        {
            true => new SolidColorBrush(Color.FromRgb(0x16, 0xA3, 0x4A)),
            false => new SolidColorBrush(Color.FromRgb(0xDC, 0x45, 0x45)),
            _ => new SolidColorBrush(Color.FromRgb(0x8A, 0x8A, 0x8A)),
        };
    }

    private static string RequestError(Exception ex, string fallback) => ex switch
    {
        HttpRequestException http when GlobalAccountContext.IsAuthFailure(http) =>
            GlobalAccountContext.DescribeAuthFailure(http).Message,
        HttpRequestException { StatusCode: HttpStatusCode.TooManyRequests } => "请求过于频繁，请稍后再试",
        HttpRequestException { StatusCode: null } => "无法连接后端，请检查地址和服务状态",
        TaskCanceledException => "请求超时，请稍后再试",
        _ => fallback,
    };

    private enum AuthAction { Pair, Rotate, Revoke, GenerateCode }

    private async Task RunAuthActionAsync(AuthAction kind, Func<Task> action, string busy, string success)
    {
        if (_authBusy) return;
        var backend = OasSettings.BackendAddress;
        if (OasSettings.SetupDeferred || BackendBox.Text.Trim() != backend)
        {
            PairStatusText.Text = "请先保存后端地址";
            return;
        }
        if (kind == AuthAction.Pair && _authState is AuthState.Verified or AuthState.Unverified) return;
        if (kind == AuthAction.Pair && IsInsecureRemoteBackend() && !ConfirmInsecurePairing()) return;
        if (kind is AuthAction.Revoke or AuthAction.Rotate && (!_managing || _authState != AuthState.Verified)) return;
        var wasLoaded = IsLoaded;
        var version = ++_probeVersion;
        _authBusy = true;
        SetAuthButtons();
        PairStatusText.Text = busy;
        try
        {
            await App.BackendStartup;
            if (version != _probeVersion || backend != OasSettings.BackendAddress) return;
            await action();
            if (backend != OasSettings.BackendAddress) return;
            var accounts = GlobalAccountContext.Instance;
            if (kind is AuthAction.Pair or AuthAction.Revoke) accounts.ResetForAuthChange();
            if (version != _probeVersion) return;
            if (kind == AuthAction.GenerateCode)
            {
                PairStatusText.Text = success;
                return;
            }
            ClearPairCode();
            if (kind == AuthAction.Revoke)
            {
                RefreshAuthState();
                SetConnectionStatus("未配对");
                ClearProtectedSettings();
            }
            else
            {
                ShowVerified(null);
                if (wasLoaded)
                {
                    await VerifyConnectionAsync(false);
                    if (_authState != AuthState.Verified || !IsLoaded || backend != OasSettings.BackendAddress) return;
                    if (kind == AuthAction.Pair) await accounts.LoadAccountsAsync();
                }
            }
            if (backend == OasSettings.BackendAddress && (!wasLoaded || IsLoaded)) PairStatusText.Text = success;
        }
        catch (Exception ex)
        {
            if (backend != OasSettings.BackendAddress || (wasLoaded && !IsLoaded)) return;
            if (kind is AuthAction.Rotate or AuthAction.Revoke) ShowProbeError(ex);
            var message = ex switch
            {
                ArgumentException => "配对码必须为 8 位数字",
                HttpRequestException { StatusCode: HttpStatusCode.Unauthorized } when kind == AuthAction.Pair => "配对码无效或已过期",
                HttpRequestException { StatusCode: HttpStatusCode.NotFound or HttpStatusCode.MethodNotAllowed }
                    when kind == AuthAction.Rotate => "请更新后端后再轮换凭据",
                System.IO.IOException => "无法保存凭据，请检查目录权限后测试连接",
                _ when kind == AuthAction.Rotate => "轮换结果待核验，请测试连接；无需重复轮换",
                _ => RequestError(ex, "请检查后端状态后重试"),
            };
            PairStatusText.Text = $"操作失败：{message}";
        }
        finally
        {
            _authBusy = false;
            if (backend != OasSettings.BackendAddress) RefreshAuthState();
            else SetAuthButtons();
        }
    }

    private async void Pair_Click(object sender, RoutedEventArgs e) =>
        await RunAuthActionAsync(AuthAction.Pair, () => OasAuthApi.PairAsync(PairCodeBox.Text.Trim()), "配对中…", "配对成功");

    private async void LocalPair_Click(object sender, RoutedEventArgs e) =>
        await RunAuthActionAsync(AuthAction.Pair, OasAuthApi.PairLocalAsync, "本机配对中…", "配对成功");

    private async void RotateToken_Click(object sender, RoutedEventArgs e) =>
        await RunAuthActionAsync(AuthAction.Rotate, OasAuthApi.RotateAsync, "轮换中…", "已轮换凭据");

    private async void ConfirmRevoke_Click(object sender, RoutedEventArgs e)
    {
        if (!_confirming) return;
        _confirming = false;
        await RunAuthActionAsync(AuthAction.Revoke, OasAuthApi.RevokeAsync, "撤销中…", "已撤销配对");
        SetAuthButtons();
    }

    private async void GenerateCode_Click(object sender, RoutedEventArgs e) =>
        await RunAuthActionAsync(AuthAction.GenerateCode, ShowCodeAsync, "正在生成…", "请在另一台设备输入此码，仅限使用一次。");

    private async Task ShowCodeAsync()
    {
        ClearPairCode();
        var version = _settingsVersion;
        var challenge = await OasAuthApi.StartPairAsync(OasApi.Http);
        if (version != _settingsVersion) return;
        var remaining = challenge.ExpiresAt - DateTimeOffset.UtcNow;
        if (remaining <= TimeSpan.Zero) throw new InvalidOperationException();
        GeneratedCodeText.Text = $"{challenge.Code}　有效至 {challenge.ExpiresAt.ToLocalTime():HH:mm:ss}";
        GeneratedCodeText.Visibility = Visibility.Visible;
        _codeExpiry.Interval = remaining;
        _codeExpiry.Start();
    }
    private bool IsInsecureRemoteBackend() =>
        Uri.TryCreate(OasSettings.BackendAddress, UriKind.Absolute, out var uri) &&
        uri.Scheme == "http" &&
        !OasAuthApi.IsLocalBackend(uri);

    private bool ConfirmInsecurePairing() =>
        MessageBox.Show(
        "当前后端为非本机 HTTP 地址，配对令牌与后续请求将以明文发送，同一网络中的他人可能截获。仅在可信网络中继续。\n\n确定要继续配对吗？",
        "明文连接警告",
        MessageBoxButton.YesNo,
        MessageBoxImage.Warning) == MessageBoxResult.Yes;

}
