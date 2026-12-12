using System.Windows;
using OASX.Services;
using OASX.Views;

namespace OASX;

public partial class MainWindow
{
    internal void ShowFirstRun(Type target, SettingsPage? settings = null, bool preferLocal = false)
    {
        if (FirstRunHost.Content != null || !App.BackendStartup.IsCompleted) return;
        var address = OasSettings.BackendAddress;
        var directory = OasSettings.Get("oasWorkDir", "");
        if (directory.Length == 0 && OasBackendLauncher.IsInstallation(AppContext.BaseDirectory))
            directory = AppContext.BaseDirectory;
        var local = preferLocal || (OasBackendLauncher.TryAddress(address, true, out _) &&
                    (OasSettings.NeedsSetup || OasSettings.SetupDeferred || OasBackendLauncher.Enabled));
        var view = new FirstRunView(address, directory, local,
            (link, input, dir) => SubmitSetup(link, input, dir, target, settings), () => SkipSetup(settings));
        RootNavigation.Visibility = Visibility.Hidden;
        FirstRunHost.Content = view;
        FirstRunHost.Visibility = Visibility.Visible;
    }

    private async void SubmitSetup(bool link, string input, string directory, Type target, SettingsPage? settings)
    {
        if (FirstRunHost.Content is not FirstRunView view || !App.BackendStartup.IsCompleted) return;
        if (!OasBackendLauncher.TryAddress(input, link, out var address))
        {
            view.ShowError(link ? "本机联动请填写本机 HTTP 后端地址，例如 http://127.0.0.1:22288。远端请选择「连接已有服务」。"
                                : "请填写 HTTP 或 HTTPS 后端地址，不包含账号、路径、查询参数或片段。");
            return;
        }
        directory = directory.Trim();
        if (link && !OasBackendLauncher.IsInstallation(directory))
        {
            view.ShowError(@"请选择可信的本机 OAS 后端目录，目录内需有 server.py 和 toolkit\python.exe。");
            return;
        }

        bool Current() => IsLoaded && ReferenceEquals(view, FirstRunHost.Content);
        bool SaveConnection()
        {
            var changed = address != OasSettings.BackendAddress;
            var saved = link
                ? OasSettings.TrySet(("backendAddress", address), ("oasWorkDir", directory), ("autoStartBackend", "true"), ("onboarding", "linked"))
                : OasSettings.TrySet(("backendAddress", address), ("autoStartBackend", "false"), ("onboarding", "existing"));
            if (!saved) return false;
            OasApi.Reset();
            if (changed) GlobalAccountContext.Instance.ResetForAuthChange();
            return true;
        }

        if (!link && !SaveConnection())
        {
            view.ShowError("无法保存后端设置，请检查当前用户的目录写入权限。");
            return;
        }
        view.BeginLaunch();
        var launch = link ? OasBackendLauncher.StartAsync(new Uri(address), directory, Current, SaveConnection) : null;
        var result = await App.BeginConnection(launch);
        if (!Current()) return;
        if (result.Error != null)
        {
            view.ShowError(result.Error);
            return;
        }
        CloseSetup(result.Paired ? target : typeof(SettingsPage), settings);
    }

    private void SkipSetup(SettingsPage? settings)
    {
        if (FirstRunHost.Content is not FirstRunView view || !App.BackendStartup.IsCompleted) return;
        if (settings == null && !OasSettings.TrySet(("onboarding", "later"), ("autoStartBackend", "false")))
        {
            view.ShowError("无法保存后端设置，请检查当前用户的目录写入权限。");
            return;
        }
        CloseSetup(typeof(SettingsPage), settings, refresh: false);
    }

    private void CloseSetup(Type target, SettingsPage? settings, bool refresh = true)
    {
        FirstRunHost.Visibility = Visibility.Collapsed;
        FirstRunHost.Content = null;
        RootNavigation.Visibility = Visibility.Visible;
        if (settings == null || target != typeof(SettingsPage)) RootNavigation.Navigate(target);
        else if (refresh) settings.ReloadConnection();
    }
}
