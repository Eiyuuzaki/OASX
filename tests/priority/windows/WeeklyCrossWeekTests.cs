using System.Text.Json;
using OASX.Services;
using OASX.Views;
using static PriorityRegression.Program;

namespace PriorityRegression;

/// <summary>周常跨周回归：换周后旧周信号不写新周、同周重复装载不清手动标记、
/// 跨周保存不把旧周完成项写进新周；语句顺序与守卫存在性用源级断言补齐。</summary>
internal static class WeeklyCrossWeekTests
{
    private const string WeeklyKey = "weeklyChecklist";

    internal static Task Run()
    {
        var originalSettings = OasSettings.Get(WeeklyKey, "");
        var pages = new List<ActivityPage>();
        try
        {
            const string oldJson = "{\"week\":\"2000-W01\",\"done\":[],\"manual\":[]}";
            var currentWeek = (string)typeof(ActivityPage)
                .GetMethod("CurrentWeekKey", StaticPrivate)!.Invoke(null, null)!;
            var currentJson = $"{{\"week\":\"{currentWeek}\",\"done\":[],\"manual\":[]}}";

            // 跨周瞬间：清单仍是旧周对象时到达的 board 信号必须丢弃。
            OasSettings.Set(WeeklyKey, oldJson);
            var crossWeek = new ActivityPage();
            pages.Add(crossWeek);
            Call(crossWeek, "LoadWeekly");
            Field(typeof(ActivityPage), "_weeklyWeek").SetValue(crossWeek, "2000-W01");
            Call(crossWeek, "ApplyWeeklySignals", null, BoardWith(
                new OasActivityApi.DailyTask(1, "集体任务", "", 1, 1, 0, true, "1/1")));
            var crossItems = (List<WeeklyItemVm>)Field(typeof(ActivityPage), "_weekly")
                .GetValue(crossWeek)!;
            Check(!crossItems.Single(x => x.Id == 5).Done, "跨周信号不勾选新周寮三十");
            Check(OasSettings.Get(WeeklyKey, "") == oldJson, "跨周信号不落盘改写设置");

            // 同周重复 LoadWeekly 不清手动标记：手动取消的狩猎战不被自动判定重新勾上。
            OasSettings.Set(WeeklyKey, currentJson);
            var repeated = new ActivityPage();
            pages.Add(repeated);
            Call(repeated, "LoadWeekly");
            var manualIds = (HashSet<int>)Field(typeof(ActivityPage), "_manualIds")
                .GetValue(repeated)!;
            manualIds.Add(7);
            Call(repeated, "LoadWeekly");
            Check(manualIds.Contains(7), "同周重复 LoadWeekly 保留手动标记");
            Call(repeated, "ApplyWeeklySignals", null, BoardWith(
                new OasActivityApi.DailyTask(2, "狩猎战", "", 1, 1, 0, true, "1/1")));
            var repeatedItems = (List<WeeklyItemVm>)Field(typeof(ActivityPage), "_weekly")
                .GetValue(repeated)!;
            Check(!repeatedItems.Single(x => x.Id == 7).Done,
                "手动取消的狩猎战不被自动勾选");

            // 跨周 SaveWeekly：旧周完成项不写进新周。
            OasSettings.Set(WeeklyKey, currentJson);
            var savePage = new ActivityPage();
            pages.Add(savePage);
            Call(savePage, "LoadWeekly");
            Field(typeof(ActivityPage), "_weeklyWeek").SetValue(savePage, "2000-W01");
            var saveItems = (List<WeeklyItemVm>)Field(typeof(ActivityPage), "_weekly")
                .GetValue(savePage)!;
            saveItems.Single(x => x.Id == 5).Done = true;
            Call(savePage, "SaveWeekly");
            using (var doc = JsonDocument.Parse(OasSettings.Get(WeeklyKey, "")))
            {
                var root = doc.RootElement;
                var done = root.GetProperty("done").EnumerateArray()
                    .Select(x => x.GetInt32()).ToArray();
                Check(root.GetProperty("week").GetString() == currentWeek && done.Length == 0,
                    "跨周保存不把旧周完成项写进新周");
            }
            var reloaded = (List<WeeklyItemVm>)Field(typeof(ActivityPage), "_weekly")
                .GetValue(savePage)!;
            Check(!reloaded.Single(x => x.Id == 5).Done, "跨周后清单按新周重载未勾选");

            // 源级断言：_weeklyWeek 先于 UpdateWeeklySummary 赋值（无递归重载），
            // ApplyWeeklySignals 与 AutoSet 均以 EnsureWeeklyCurrent 返回值作丢弃守卫。
            var src = SourceFiles.Read("windows/Views/ActivityPage.xaml.cs");
            var load = SourceFiles.Slice(src, "private void LoadWeekly()",
                "private readonly HashSet<int> _manualIds");
            var weekAssign = load.IndexOf("_weeklyWeek = week", StringComparison.Ordinal);
            var summary = load.IndexOf("UpdateWeeklySummary()", StringComparison.Ordinal);
            Check(weekAssign >= 0 && summary >= 0 && weekAssign < summary,
                "_weeklyWeek 在 UpdateWeeklySummary 前赋值");
            var apply = SourceFiles.Slice(src, "private void ApplyWeeklySignals",
                "private void UpdateWeeklySummary()");
            Check(apply.Contains("if (!EnsureWeeklyCurrent())", StringComparison.Ordinal),
                "ApplyWeeklySignals 换周时丢弃信号");
            var autoSet = apply.IndexOf("void AutoSet", StringComparison.Ordinal);
            Check(autoSet >= 0 && apply[autoSet..]
                    .Contains("if (!EnsureWeeklyCurrent())", StringComparison.Ordinal),
                "AutoSet 内部同样以换周守卫丢弃信号");
        }
        finally
        {
            foreach (var page in pages) UnloadPage(page);
            OasSettings.Set(WeeklyKey, originalSettings);
            OasApi.Reset();
        }
        return Task.CompletedTask;
    }

    private static OasActivityApi.ActivityBoard BoardWith(params OasActivityApi.DailyTask[] daily) =>
        new(true, "", daily.ToList(), 0, 0,
            new List<OasActivityApi.MonsterTask>(), 0,
            new List<string>(), false,
            new List<OasActivityApi.CurrentActivity>(),
            new List<OasActivityApi.LiveWindow>(),
            null, null, 0, "", null, null);
}
