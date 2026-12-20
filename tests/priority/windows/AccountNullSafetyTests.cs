using System.Net;
using System.Net.Http;
using System.Text;
using OASX.Services;
using static PriorityRegression.Program;

namespace PriorityRegression;

/// <summary>账号加载对后端 null 字段（role/roles/dates/configs）不崩，
/// 且 role 为 null 的聚合条目被跳过，不生成空名 0 级幽灵账号。</summary>
internal static class AccountNullSafetyTests
{
    private static HttpResponseMessage RawJson(string json) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(json, Encoding.UTF8, "application/json"),
    };

    internal static async Task Run()
    {
        try
        {
            // 聚合路径：role/dates/configs 为 null。
            var aggregated = new FakeBackend((_, _) => Task.FromResult(FakeBackend.Error()));
            aggregated.AggregatedOverride = _ => Task.FromResult(RawJson(
                "[{\"config_name\":\"cfg-a\",\"role_key\":\"rk-ghost\",\"role\":null,"
                + "\"dates\":null,\"configs\":null,\"last_updated\":\"2026-12-11\"},"
                + "{\"config_name\":\"cfg-a\",\"role_key\":\"rk-ok\","
                + "\"role\":{\"role_key\":\"rk-ok\",\"name\":\"测试甲\",\"level\":60,"
                + "\"server_id\":\"s1\",\"server_name\":\"测试服\",\"short_id\":\"1001\","
                + "\"avatar_id\":\"0\",\"last_updated\":\"2026-12-11\",\"dates\":null},"
                + "\"dates\":null,\"configs\":null,\"last_updated\":\"2026-12-11\"}]"));
            Inject(aggregated);
            var ctx = new GlobalAccountContext();
            await ctx.LoadAccountsAsync();
            Check(ctx.HasLoaded && !ctx.IsLoading && ctx.Error is null,
                "聚合 null 字段加载完成且无错误");
            Check(ctx.Accounts.Count == 1, "role 为 null 的幽灵账号被跳过");
            var account = ctx.Accounts[0];
            Check(account.RoleKey == "rk-ok" && account.Name == "测试甲" && account.Level == 60,
                "正常账号字段完整保留");
            Check(account.Dates is not null && account.Dates.Count == 0 && account.LatestDate == "",
                "dates 为 null 时 Dates 为空集合、LatestDate 为空串");
            Check(account.SourceConfigs.SequenceEqual(["cfg-a"]),
                "configs 为 null 时 SourceConfigs 回退到 Config");

            // 回退路径：roles 为 null。
            Inject(new FakeBackend((request, _) => Task.FromResult(
                request.RequestUri!.AbsolutePath == "/config_list"
                    ? FakeBackend.Json(new[] { "cfg-a" })
                    : RawJson("{\"config_name\":\"cfg-a\",\"roles\":null}"))));
            ctx = new GlobalAccountContext();
            await ctx.LoadAccountsAsync();
            Check(ctx.Accounts.Count == 0 && ctx.Error is null,
                "回退路径 roles 为 null 时空账号且无错误");

            // 回退路径：role.dates 为 null。
            Inject(new FakeBackend((request, _) => Task.FromResult(
                request.RequestUri!.AbsolutePath == "/config_list"
                    ? FakeBackend.Json(new[] { "cfg-a" })
                    : RawJson("{\"config_name\":\"cfg-a\",\"roles\":[{"
                        + "\"role_key\":\"rk-ok\",\"name\":\"测试乙\",\"level\":55,"
                        + "\"server_id\":\"s1\",\"server_name\":\"测试服\",\"short_id\":\"1002\","
                        + "\"avatar_id\":\"0\",\"last_updated\":\"2026-12-11\",\"dates\":null}]}"))));
            ctx = new GlobalAccountContext();
            await ctx.LoadAccountsAsync();
            Check(ctx.Accounts.Count == 1 && ctx.Error is null,
                "回退路径 dates 为 null 时账号正常加载");
            Check(ctx.Accounts[0].Name == "测试乙" && ctx.Accounts[0].Dates.Count == 0
                && ctx.Accounts[0].LatestDate == "",
                "回退路径 null dates 落为空集合与空 LatestDate");

            // 聚合路径：config_name 为纯空白的条目被过滤（不生成幽灵账号）。
            var blankBackend = new FakeBackend((_, _) => Task.FromResult(FakeBackend.Error()));
            blankBackend.AggregatedOverride = _ => Task.FromResult(RawJson(
                "[{\"config_name\":\"  \",\"role_key\":\"rk-blank\","
                + "\"role\":{\"role_key\":\"rk-blank\",\"name\":\"空白\",\"level\":60,"
                + "\"server_id\":\"s1\",\"server_name\":\"测试服\",\"short_id\":\"1003\","
                + "\"avatar_id\":\"0\",\"last_updated\":\"2026-12-11\",\"dates\":null},"
                + "\"dates\":null,\"configs\":null,\"last_updated\":\"2026-12-11\"},"
                + "{\"config_name\":\"cfg-a\",\"role_key\":\"rk-ok\","
                + "\"role\":{\"role_key\":\"rk-ok\",\"name\":\"测试甲\",\"level\":60,"
                + "\"server_id\":\"s1\",\"server_name\":\"测试服\",\"short_id\":\"1001\","
                + "\"avatar_id\":\"0\",\"last_updated\":\"2026-12-11\",\"dates\":null},"
                + "\"dates\":null,\"configs\":null,\"last_updated\":\"2026-12-11\"}]"));
            Inject(blankBackend);
            ctx = new GlobalAccountContext();
            await ctx.LoadAccountsAsync();
            Check(ctx.Accounts.Count == 1 && ctx.Accounts[0].RoleKey == "rk-ok",
                "空白 config_name 条目被过滤，正常账号保留");

            // 聚合全过滤：聚合端点只返回幽灵条目时落到逐调度器回退，而非空账号。
            var ghostBackend = new FakeBackend((request, _) => Task.FromResult(
                request.RequestUri!.AbsolutePath == "/config_list"
                    ? FakeBackend.Json(new[] { "cfg-a" })
                    : RawJson("{\"config_name\":\"cfg-a\",\"roles\":[{"
                        + "\"role_key\":\"rk-fb\",\"name\":\"回退甲\",\"level\":60,"
                        + "\"server_id\":\"s1\",\"server_name\":\"测试服\",\"short_id\":\"1004\","
                        + "\"avatar_id\":\"0\",\"last_updated\":\"2026-12-11\",\"dates\":null}]}")));
            ghostBackend.AggregatedOverride = _ => Task.FromResult(RawJson(
                "[{\"config_name\":\"cfg-a\",\"role_key\":\"rk-ghost\",\"role\":null,"
                + "\"dates\":null,\"configs\":null,\"last_updated\":\"2026-12-11\"}]"));
            Inject(ghostBackend);
            ctx = new GlobalAccountContext();
            await ctx.LoadAccountsAsync();
            Check(ctx.Accounts.Count == 1 && ctx.Accounts[0].RoleKey == "rk-fb",
                "聚合数据全被过滤时回退逐调度器枚举");
        }
        finally
        {
            OasApi.Reset();
        }
    }
}
