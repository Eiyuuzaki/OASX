using System.Collections.Generic;
using System.IO;
using OASX.Services;
using System.Windows;

namespace OASX;

public partial class App : Application
{
    /// <summary>主窗口引用（设置页切主题时用）。</summary>
    public static System.Windows.Window? MainWindow { get; set; }

    private static void WriteCrashLog(string source, object? detail)
    {
        try
        {
            File.AppendAllText(
                LogPaths.File("crash.log"),
                $"=== {DateTime.Now:yyyy-MM-dd HH:mm:ss} {source} ===\n{detail}\n\n");
        }
        catch
        {
            // 兜底日志失败无从处理
        }
    }

    public App()
    {
        // 全局异常落盘：启动后延迟崩溃没有控制台可看，落文件才能定位
        DispatcherUnhandledException += (_, e) =>
        {
            WriteCrashLog("Dispatcher", e.Exception);
            // 非致命 UI 异常记录后保留界面响应；严重内存/状态破坏交由进程退出。
            if (e.Exception is not (OutOfMemoryException or StackOverflowException or AccessViolationException))
                e.Handled = true;
        };
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
            WriteCrashLog($"AppDomain (terminating={e.IsTerminating})", e.ExceptionObject);
        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            WriteCrashLog("UnobservedTask", e.Exception);
            e.SetObserved();
        };
    }

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        ThemeService.WatchSystem();
        ThemeService.Apply();

        if (!OasSettings.NeedsSetup && !OasSettings.SetupDeferred)
        {
            _ = BeginConnection().ContinueWith(
                t => WriteCrashLog("BeginConnection", t.Exception),
                TaskContinuationOptions.OnlyOnFaulted);
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        OasBackendLauncher.DisposeChildren();
        base.OnExit(e);
    }

    internal static Task BackendStartup { get; private set; } = Task.CompletedTask;

    internal static async Task<OasBackendLauncher.LaunchResult> BeginConnection(
        Task<OasBackendLauncher.LaunchResult>? firstLink = null)
    {
        // 账号加载也要等 BackendStartup，不能把它纳入同一个任务。
        var startup = PrepareConnectionAsync(firstLink);
        BackendStartup = startup;
        var result = await startup;
        if (result.Error == null) _ = GlobalAccountContext.Instance.LoadAccountsAsync();
        return result;
    }

    private static async Task<OasBackendLauncher.LaunchResult> PrepareConnectionAsync(
        Task<OasBackendLauncher.LaunchResult>? firstLink)
    {
        var result = new OasBackendLauncher.LaunchResult();
        if (firstLink == null) await OasBackendLauncher.EnsureRunningAsync();
        else result = await firstLink;
        if (result.Error == null) await OasAuthApi.RecoverPendingRotationAsync();
        return result;
    }

    /// <summary>把持久化的主题应用到全局（设置页切换时也会调用）。</summary>
    public static void ApplySavedTheme() => ThemeService.Apply();
}
