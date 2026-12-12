using System.Collections.Generic;
using System.IO;
using OASX.Services;
using System.Windows;

namespace OASX;

public partial class App : Application
{
    /// <summary>主窗口引用（设置页切主题时用）。</summary>
    public static System.Windows.Window? MainWindow { get; set; }

    private static readonly string CrashLogPath = Path.Combine(
        "crash.log");

    public App()
    {
        // 全局异常落盘：启动后延迟崩溃没有控制台可看，落文件才能定位
        DispatcherUnhandledException += (_, e) =>
        {
            File.WriteAllText(CrashLogPath, "Dispatcher: " + e.Exception);
            e.Handled = true;
        };
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
            File.AppendAllText(CrashLogPath,
                "AppDomain: " + e.ExceptionObject + "\n");
        TaskScheduler.UnobservedTaskException += (_, e) =>
            File.AppendAllText(CrashLogPath,
                "UnobservedTask: " + e.Exception + "\n");
    }

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        // 兜底：UI 线程以外的未处理异常（DispatcherUnhandledException 抓不到）
        // 也落盘，否则进程静默退出时完全没有线索
        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
        {
            try
            {
                var ex = args.ExceptionObject as Exception;
                System.IO.File.AppendAllText(
                    Services.LogPaths.File("crash.log"),
                    $"=== {DateTime.Now:yyyy-MM-dd HH:mm:ss} AppDomain " +
                    $"(terminating={args.IsTerminating}) ===\n{ex}\n\n");
            }
            catch
            {
                // 兜底日志失败无从处理
            }
        };
        TaskScheduler.UnobservedTaskException += (_, args) =>
        {
            try
            {
                System.IO.File.AppendAllText(
                    Services.LogPaths.File("crash.log"),
                    $"=== {DateTime.Now:yyyy-MM-dd HH:mm:ss} unobserved task ===\n" +
                    $"{args.Exception}\n\n");
            }
            catch
            {
                // 同上
            }
        };

        ThemeService.WatchSystem();
        ThemeService.Apply();

        if (!OasSettings.NeedsSetup && !OasSettings.SetupDeferred) _ = BeginConnection();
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
