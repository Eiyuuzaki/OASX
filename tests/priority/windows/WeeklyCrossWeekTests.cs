using System.Net.Http;
using System.Text.Json;
using OASX.Services;
using OASX.Views;
using static PriorityRegression.Program;

namespace PriorityRegression;

/// <summary>周常跨周回归：换周后旧周信号不写新周、同周重复装载不清手动标记、
/// 跨周保存不把旧周完成项写进新周；语句顺序与守卫存在性用源级断言补齐。</summary>
internal static class WeeklyCrossWeekTests
{
    // 存储键从 ActivityPage 私有常量反射读取，不再硬编码副本
    // （生产改键名时测试自动跟随，不会静默测错键）。
    private static readonly string WeeklyKey =
        (string)Field(typeof(ActivityPage), "WeeklyKey", true).GetValue(null)!;

    internal static Task Run()
    {
        var originalSettings = OasSettings.Get(WeeklyKey, "");
        var originalCurrent = GlobalAccountContext.Instance.Current;
        var originalCurrentAccount = OasSettings.Get("currentAccount", "");
        var pages = new List<ActivityPage>();
        try
        {
            // 信号丢弃会触发后台刷新：注入错误后端，避免打到真实网络。
            Inject(new FakeBackend((_, _) => Task.FromResult(FakeBackend.Error())));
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
                new OasActivityApi.DailyTask(1, "集体任务", "", 1, 1, 0, true, "1/1")),
                currentWeek);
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
                new OasActivityApi.DailyTask(2, "狩猎战", "", 1, 1, 0, true, "1/1")),
                currentWeek);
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

            // AutoSet 中途跨周：寮三十保存瞬间跨过周界，狩猎战信号不得再应用。
            OasSettings.Set(WeeklyKey, currentJson);
            var midWeek = new ActivityPage();
            pages.Add(midWeek);
            Call(midWeek, "LoadWeekly");
            var midItems = (List<WeeklyItemVm>)Field(typeof(ActivityPage), "_weekly")
                .GetValue(midWeek)!;
            // 内置 DoneChanged 先注册先执行（保存完成），本处理器随后翻周模拟边界。
            midItems.Single(x => x.Id == 5).DoneChanged += () =>
                Field(typeof(ActivityPage), "_weeklyWeek").SetValue(midWeek, "2000-W01");
            Call(midWeek, "ApplyWeeklySignals", null, BoardWith(
                new OasActivityApi.DailyTask(1, "集体任务", "", 1, 1, 0, true, "1/1"),
                new OasActivityApi.DailyTask(2, "狩猎战", "", 1, 1, 0, true, "1/1")),
                currentWeek);
            var midReloaded = (List<WeeklyItemVm>)Field(typeof(ActivityPage), "_weekly")
                .GetValue(midWeek)!;
            Check(midReloaded.Single(x => x.Id == 5).Done, "跨周前寮三十已应用并保存");
            Check(!midReloaded.Single(x => x.Id == 7).Done, "中途跨周后狩猎战信号被丢弃");

            // board 旧周标识：请求在旧周发出、响应在新周到达，信号整批丢弃。
            OasSettings.Set(WeeklyKey, currentJson);
            var staleBoard = new ActivityPage();
            pages.Add(staleBoard);
            Call(staleBoard, "LoadWeekly");
            Call(staleBoard, "ApplyWeeklySignals", null, BoardWith(
                new OasActivityApi.DailyTask(1, "集体任务", "", 1, 1, 0, true, "1/1")),
                "2000-W01");
            var staleItems = (List<WeeklyItemVm>)Field(typeof(ActivityPage), "_weekly")
                .GetValue(staleBoard)!;
            Check(!staleItems.Single(x => x.Id == 5).Done, "旧周 board 信号不勾选新周寮三十");
            Check(OasSettings.Get(WeeklyKey, "") == currentJson, "旧周 board 不改写设置");

            // _manualIds 跨周清：换周重载后旧周手动标记不残留。
            OasSettings.Set(WeeklyKey, currentJson);
            var manualClear = new ActivityPage();
            pages.Add(manualClear);
            Call(manualClear, "LoadWeekly");
            var clearIds = (HashSet<int>)Field(typeof(ActivityPage), "_manualIds")
                .GetValue(manualClear)!;
            clearIds.Add(7);
            Field(typeof(ActivityPage), "_weeklyWeek").SetValue(manualClear, "2000-W01");
            Call(manualClear, "LoadWeekly");
            Check(!clearIds.Contains(7), "跨周 LoadWeekly 清除手动标记");

            // 账号作用域：旧全局键迁移到首个账号，标记与完成状态不跨账号串扰。
            var accountA = new AccountEntry("cfg-a", "rk-a", "甲", 60, "测试服", "1001", []);
            var accountB = new AccountEntry("cfg-b", "rk-b", "乙", 60, "测试服", "1002", []);
            OasSettings.Set(WeeklyKey,
                $"{{\"week\":\"{currentWeek}\",\"done\":[5],\"manual\":[7]}}");
            GlobalAccountContext.Instance.SetCurrent(accountA);
            var scoped = new ActivityPage();
            pages.Add(scoped);
            Call(scoped, "LoadWeekly");
            var scopedIds = (HashSet<int>)Field(typeof(ActivityPage), "_manualIds")
                .GetValue(scoped)!;
            var scopedItems = (List<WeeklyItemVm>)Field(typeof(ActivityPage), "_weekly")
                .GetValue(scoped)!;
            Check(scopedIds.Contains(7) && scopedItems.Single(x => x.Id == 5).Done,
                "旧全局键迁移到账号 A 作用域");
            Check(OasSettings.Get(WeeklyKey, "") == "", "旧全局键迁移后被消费");
            GlobalAccountContext.Instance.SetCurrent(accountB);
            Call(scoped, "LoadWeekly");
            var scopedItemsB = (List<WeeklyItemVm>)Field(typeof(ActivityPage), "_weekly")
                .GetValue(scoped)!;
            Check(!scopedIds.Contains(7) && !scopedItemsB.Single(x => x.Id == 5).Done,
                "账号 B 不继承账号 A 的标记与完成状态");
            GlobalAccountContext.Instance.SetCurrent(accountA);
            Call(scoped, "LoadWeekly");
            Check(scopedIds.Contains(7), "切回账号 A 后手动标记仍在");

            // S4：账号刚切换、清单未重载时勾选旧清单条目——
            // EnsureWeeklyCurrent 须因 scope 变化先重载到 B 并丢弃
            // 本次修改，A 的勾选不得写进 B 的作用域键。Id 7 在 A
            // 清单为未勾选（手动取消），置 true 必触发 DoneChanged。
            // SetCurrent 可能经 OnContextChanged 同步重载，故显式把
            // _weeklyScope 拨回 A 作用域模拟「重载未发生」的竞态。
            GlobalAccountContext.Instance.SetCurrent(accountB);
            Field(typeof(ActivityPage), "_weeklyScope")
                .SetValue(scoped, $"{WeeklyKey}:cfg-a|rk-a");
            var scopedStaleItems = (List<WeeklyItemVm>)Field(typeof(ActivityPage), "_weekly")
                .GetValue(scoped)!;
            scopedStaleItems.Single(x => x.Id == 7).Done = true;
            var reloadedB = (List<WeeklyItemVm>)Field(typeof(ActivityPage), "_weekly")
                .GetValue(scoped)!;
            Check(!reloadedB.Single(x => x.Id == 7).Done,
                "scope 变化后清单重载到 B，旧勾选被丢弃");
            var bRaw = OasSettings.Get($"{WeeklyKey}:cfg-b|rk-b", "");
            Check(bRaw.Length == 0 || !bRaw.Contains("\"done\":[7]"),
                "账号 A 的勾选不写进账号 B 作用域键");
            OasSettings.Set($"{WeeklyKey}:cfg-a|rk-a", "");
            OasSettings.Set($"{WeeklyKey}:cfg-b|rk-b", "");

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
            var autoSet = apply.IndexOf("bool AutoSet", StringComparison.Ordinal);
            Check(autoSet >= 0 && apply[autoSet..]
                    .Contains("if (!EnsureWeeklyCurrent())", StringComparison.Ordinal),
                "AutoSet 内部同样以换周守卫丢弃信号");
            Check(apply.Contains("boardWeek != CurrentWeekKey()", StringComparison.Ordinal),
                "旧周抓取的 board 信号被丢弃");
            Check(apply.Contains("if (AutoSet(5, guild.Done))", StringComparison.Ordinal),
                "AutoSet 跨周丢弃后外层停止应用剩余信号");
            Check(src.Contains("WeeklyStorageKey()", StringComparison.Ordinal),
                "周常存储按账号作用域隔离");
            Check(src.Contains("OasSettings.Set(_weeklyScope", StringComparison.Ordinal),
                "SaveWeekly 用清单所属作用域键写入");
            var saveWeekly = SourceFiles.Slice(src, "private void SaveWeekly()",
                "private void ApplyWeeklySignals");
            var scopeGuard = saveWeekly.IndexOf("string.IsNullOrEmpty(_weeklyScope)",
                StringComparison.Ordinal);
            var scopeWrite = saveWeekly.IndexOf("OasSettings.Set(_weeklyScope",
                StringComparison.Ordinal);
            Check(scopeGuard >= 0 && scopeWrite >= 0 && scopeGuard < scopeWrite,
                "SaveWeekly 空作用域守卫在写入之前");
            Check(src.Contains("_weeklyScope == WeeklyStorageKey()", StringComparison.Ordinal),
                "EnsureWeeklyCurrent 把 scope 变化视为重载");
            Check(src.Contains("_lastBoardWeek != boardWeek", StringComparison.Ordinal),
                "跨周首抓 board 强制绕过后端缓存");
            var contextChanged = SourceFiles.Slice(src, "private void OnContextChanged",
                "private void OnAccountsLoaded");
            Check(contextChanged.Contains("LoadWeekly();", StringComparison.Ordinal),
                "账号切换时按新账号作用域重载周常");
        }
        finally
        {
            foreach (var page in pages) UnloadPage(page);
            GlobalAccountContext.Instance.SetCurrent(originalCurrent);
            OasSettings.Set("currentAccount", originalCurrentAccount);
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
