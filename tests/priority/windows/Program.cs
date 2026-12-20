using System.IO;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using OASX.Services;
using OASX.Views;

namespace PriorityRegression;

internal static class Program
{
    internal static string Output = "";
    private static int _checks;
    internal static readonly List<string> Results = [];
    private static readonly object ResultsGate = new();
    internal const BindingFlags Private = BindingFlags.NonPublic | BindingFlags.Instance;
    internal const BindingFlags StaticPrivate = BindingFlags.NonPublic | BindingFlags.Static;

    [STAThread]
    private static int Main(string[] args)
    {
        if (args.Length != 1 || Directory.Exists(args[0]))
            throw new ArgumentException("请提供一个尚不存在的隔离输出目录");
        Output = Path.GetFullPath(args[0]);
        Directory.CreateDirectory(Output);
        // 首次读取设置前固定全部持久化位置，禁止候选路径回退到用户目录。
        Field(typeof(OasSettings), "_resolvedPath", true).SetValue(null, Path.Combine(Output, "settings.json"));
        Field(typeof(LogPaths), "_dir", true).SetValue(null, Output);
        OasSettings.BackendAddress = "http://127.0.0.1:1";
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.Resources.MergedDictionaries.Add(new Wpf.Ui.Markup.ThemesDictionary
        {
            Theme = Wpf.Ui.Appearance.ApplicationTheme.Light,
        });
        app.Resources.MergedDictionaries.Add(new Wpf.Ui.Markup.ControlsDictionary());
        foreach (var file in new[] { "Light.xaml", "DesignSystem.xaml" })
            app.Resources.MergedDictionaries.Add(new ResourceDictionary
            {
                Source = new Uri($"pack://application:,,,/oasx;component/Themes/{file}"),
            });
        app.DispatcherUnhandledException += (_, e) =>
        {
            lock (ResultsGate)
            {
                Results.Add("异步异常：" + e.Exception);
                File.WriteAllLines(Path.Combine(Output, "results.txt"), Results.ToArray());
            }
            Environment.ExitCode = 1;
            app.Shutdown(1);
        };
        var timeoutSeconds = int.TryParse(Environment.GetEnvironmentVariable("OASX_TEST_TIMEOUT_SECONDS"),
            out var parsedTimeout) && parsedTimeout > 0 ? parsedTimeout : 600;
        _ = Task.Run(async () =>
        {
            await Task.Delay(TimeSpan.FromSeconds(timeoutSeconds));
            lock (ResultsGate)
            {
                Results.Add($"测试超时：超过 {timeoutSeconds} 秒");
                File.WriteAllLines(Path.Combine(Output, "results.txt"), Results.ToArray());
            }
            Console.Error.WriteLine($"测试超时：超过 {timeoutSeconds} 秒");
            Environment.Exit(1);
        });
        app.Startup += async (_, _) =>
        {
            // 组间重置全局账号上下文：防上一组的 Current/账号列表
            // 泄漏到下一组（测试隔离）。
            async Task RunIsolated(Func<Task> run)
            {
                GlobalAccountContext.Instance.ResetForAuthChange();
                await run();
            }

            try
            {
                await RunIsolated(AccountTests.Run);
                await RunIsolated(AccountNullSafetyTests.Run);
                await RunIsolated(ResourceTests.Run);
                await RunIsolated(FollowerTests.Run);
                await RunIsolated(MergeStatsTests.Run);
                await RunIsolated(DashboardFollowTests.Run);
                await RunIsolated(NetworkTests.Run);
                await RunIsolated(AuthTests.Run);
                await RunIsolated(RotationRecoveryTests.Run);
                await RunIsolated(RedirectTests.Run);
                await RunIsolated(ErrorImageTests.Run);
                await RunIsolated(ErrorCleanupTests.Run);
                await RunIsolated(WeeklyCrossWeekTests.Run);
                await RunIsolated(ErrorRaceTests.Run);
                await RunIsolated(UpdateCheckerTests.Run);
                await RunIsolated(SecurityAndLifecycleTests.Run);
                Console.WriteLine($"通过 {_checks} 个断言，证据目录：{Output}");
            }
            catch (Exception ex)
            {
                lock (ResultsGate)
                    Results.Add("验证失败：" + ex);
                Console.Error.WriteLine(ex);
                Environment.ExitCode = 1;
            }
            finally
            {
                lock (ResultsGate)
                    File.WriteAllLines(Path.Combine(Output, "results.txt"), Results.ToArray());
                app.Shutdown(Environment.ExitCode);
            }
        };
        app.Run();
        return Environment.ExitCode;
    }

    internal static void Check(bool condition, string label)
    {
        if (!condition) throw new InvalidOperationException(label);
        _checks++;
        lock (ResultsGate)
            Results.Add("通过：" + label);
    }

    internal static FieldInfo Field(Type type, string name, bool isStatic = false) =>
        type.GetField(name, isStatic ? StaticPrivate : Private)
        ?? throw new MissingFieldException(type.Name, name);

    internal static object? Call(object instance, string name, params object?[] args) =>
        instance.GetType().GetMethod(name, Private)!.Invoke(instance, args);

    internal static Task CallAsync(object instance, string name, params object?[] args) =>
        (Task)Call(instance, name, args)!;

    internal static T Control<T>(FrameworkElement root, string name) where T : FrameworkElement =>
        (T)root.FindName(name);

    // 离页时停页面定时器并解绑，防止残留定时器污染后续测试。
    internal static void UnloadPage(FrameworkElement page)
    {
        var unloaded = page.GetType().GetMethod("Page_Unloaded", Private);
        if (unloaded is not null)
            unloaded.Invoke(page, [page, new RoutedEventArgs()]);
        else
            page.RaiseEvent(new RoutedEventArgs(FrameworkElement.UnloadedEvent));
    }

    internal static void Inject(HttpMessageHandler handler)
    {
        OasApi.Reset();
        var factory = typeof(OasApi).GetMethod("CreateClient", StaticPrivate)!;
        var client = (HttpClient)factory.Invoke(null, [TimeSpan.FromSeconds(5), handler])!;
        Field(typeof(OasApi), "_http", true).SetValue(null, client);
    }

    internal static async Task Until(Func<bool> ready, string label)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        try
        {
            while (!ready()) await Task.Delay(10, deadline.Token);
        }
        catch (OperationCanceledException)
        {
            throw new TimeoutException(label);
        }
    }

    internal static void SaveVisual(FrameworkElement visual, string name, double? width = null)
    {
        if (width is { } w)
        {
            visual.Measure(new Size(w, double.PositiveInfinity));
            visual.Arrange(new Rect(0, 0, w, visual.DesiredSize.Height));
        }
        visual.UpdateLayout();
        var bitmap = new RenderTargetBitmap((int)Math.Ceiling(visual.ActualWidth),
            (int)Math.Ceiling(visual.ActualHeight), 96, 96, PixelFormats.Pbgra32);
        var drawing = new DrawingVisual();
        using (var context = drawing.RenderOpen())
        {
            var bounds = new Rect(0, 0, visual.ActualWidth, visual.ActualHeight);
            context.DrawRectangle((Brush)Application.Current.FindResource("OasSurfaceBrush"), null, bounds);
        }
        bitmap.Render(drawing);
        bitmap.Render(visual);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = File.Create(Path.Combine(Output, name));
        encoder.Save(stream);
    }
}

internal sealed class FakeBackend(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> respond)
    : HttpMessageHandler
{
    internal int Requests;
    internal int Writes;
    internal readonly List<string> Paths = [];
    internal Func<HttpRequestMessage, Task<HttpResponseMessage>>? AggregatedOverride;

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
    {
        Program.Check(request.RequestUri!.IsLoopback, "请求被限制到 loopback 假后端");
        Requests++;
        Paths.Add(request.RequestUri.PathAndQuery);
        if (request.Method != HttpMethod.Get)
        {
            Writes++;
            throw new InvalidOperationException("测试后端拒绝所有写端点");
        }
        // /resource/accounts 是新版聚合端点：各测试的响应路由都按旧端点
        // 写的，这里统一模拟"旧后端没有该端点"（501），让账号加载走回退路径。
        if (request.RequestUri.AbsolutePath == "/resource/accounts")
            return AggregatedOverride is not null
                ? AggregatedOverride(request)
                : Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotImplemented));
        return respond(request, token);
    }

    internal int CountPath(string path) => Paths.Count(p => p == path);

    internal static HttpResponseMessage Json(object value) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(JsonSerializer.Serialize(value, OasApi.JsonOptions), Encoding.UTF8,
            "application/json"),
    };

    internal static HttpResponseMessage Error() => new(HttpStatusCode.ServiceUnavailable)
    {
        Content = new StringContent("隔离测试错误"),
    };
}
