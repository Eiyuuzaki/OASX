using System.Net.Http;
using System.Windows.Controls;
using OASX.Services;
using OASX.Views;
using static PriorityRegression.Program;

namespace PriorityRegression;

/// <summary>错误页竞态回归：迟到详情不覆盖新选择（代次+选中引用双校验）、
/// 旧刷新不覆盖新列表且按 Id 恢复选中；删除确认后复查用源级断言
/// （Delete_Click 含模态确认框，无法在无头测试中直测）。</summary>
internal static class ErrorRaceTests
{
    internal static async Task Run()
    {
        ErrorPage? page = null;
        try
        {
            // 详情竞态：e1 详情挂起期间切到 e2，迟到的 e1 详情不得覆盖。
            var firstDetail = new TaskCompletionSource<HttpResponseMessage>(
                TaskCreationOptions.RunContinuationsAsynchronously);
            var detailBackend = new FakeBackend((request, _) =>
            {
                var path = request.RequestUri!.AbsolutePath;
                if (path == "/logs/errors/e1") return firstDetail.Task;
                if (path == "/logs/errors/e2")
                    return Task.FromResult(FakeBackend.Json(Detail("e2", "脚本乙", "内容乙")));
                if (path == "/logs/errors")
                    return Task.FromResult(FakeBackend.Json(ListResponse(Item("e1"), Item("e2"))));
                throw new InvalidOperationException($"意外请求路径：{path}");
            });
            Inject(detailBackend);
            page = new ErrorPage();
            await CallAsync(page, "RefreshAsync");
            await Until(() => detailBackend.Paths.Contains("/logs/errors/e1"),
                "首项详情请求在途");
            var errorList = Control<ListBox>(page, "ErrorList");
            errorList.SelectedIndex = 1;
            await Until(() => CurrentId(page) == "e2", "新选择详情加载完成");
            firstDetail.SetResult(FakeBackend.Json(Detail("e1", "脚本甲", "内容甲")));
            await Task.Delay(100);
            Check(CurrentId(page) == "e2", "迟到详情不替换当前错误");
            Check(Control<TextBlock>(page, "DetailTitle").Text.Contains("脚本乙"),
                "迟到详情不覆盖新详情标题");
            UnloadPage(page);
            page = null;
            OasApi.Reset();

            // 刷新竞态：旧刷新响应迟到不得覆盖新列表；选中按 Id 恢复而非下标。
            var listRequests = 0;
            var staleList = new TaskCompletionSource<HttpResponseMessage>(
                TaskCreationOptions.RunContinuationsAsynchronously);
            Inject(new FakeBackend((request, _) =>
            {
                var path = request.RequestUri!.AbsolutePath;
                if (path == "/logs/errors")
                {
                    return Interlocked.Increment(ref listRequests) switch
                    {
                        1 => Task.FromResult(FakeBackend.Json(ListResponse(Item("e1"), Item("e2")))),
                        2 => staleList.Task,
                        3 => Task.FromResult(FakeBackend.Json(ListResponse(Item("e2"), Item("e1")))),
                        _ => throw new InvalidOperationException("意外的错误列表请求次数"),
                    };
                }
                if (path == "/logs/errors/e1")
                    return Task.FromResult(FakeBackend.Json(Detail("e1", "脚本甲", "内容甲")));
                if (path == "/logs/errors/e2")
                    return Task.FromResult(FakeBackend.Json(Detail("e2", "脚本乙", "内容乙")));
                throw new InvalidOperationException($"意外请求路径：{path}");
            }));
            page = new ErrorPage();
            await CallAsync(page, "RefreshAsync");
            errorList = Control<ListBox>(page, "ErrorList");
            errorList.SelectedIndex = 1;
            await Until(() => CurrentId(page) == "e2", "刷新前选中 e2");
            var staleRefresh = CallAsync(page, "RefreshAsync");
            var freshRefresh = CallAsync(page, "RefreshAsync");
            await freshRefresh;
            staleList.SetResult(FakeBackend.Json(ListResponse(Item("e1"))));
            await staleRefresh;
            var rows = ((IEnumerable<ErrorPage.ErrorRow>)errorList.ItemsSource!).ToList();
            Check(rows.Select(x => x.Id).SequenceEqual(["e2", "e1"]),
                "旧刷新结果不覆盖新列表");
            Check(errorList.SelectedItem is ErrorPage.ErrorRow selected && selected.Id == "e2",
                "刷新按错误 Id 恢复选中项");

            // 源级断言：删除确认后以当前详情/选中行双复查，复查在真正删除之前。
            var src = SourceFiles.Read("windows/Views/ErrorPage.xaml.cs");
            var del = SourceFiles.Slice(src, "private async void Delete_Click",
                "private async void Cleanup_Click");
            Check(del.Contains("current.Id != detail.Id", StringComparison.Ordinal),
                "删除前复查当前详情 Id");
            Check(del.Contains("currentRow.Id != detail.Id", StringComparison.Ordinal),
                "删除前复查当前选中行 Id");
            Check(del.Contains("DeleteAsync(detail.Id)", StringComparison.Ordinal),
                "删除请求使用确认时捕获的详情 Id");
            Check(del.Contains("ReferenceEquals(_current, detail)", StringComparison.Ordinal),
                "删除后仅当详情仍为被删记录才清理面板");
            var rowGuard = del.IndexOf("currentRow.Id != detail.Id", StringComparison.Ordinal);
            var deleteCall = del.IndexOf("DeleteAsync(detail.Id)", StringComparison.Ordinal);
            Check(rowGuard >= 0 && deleteCall >= 0 && rowGuard < deleteCall,
                "选中行复查位于实际删除之前（列表变化不删错项）");
        }
        finally
        {
            OasApi.Reset();
            if (page is not null) UnloadPage(page);
        }
    }

    private static string? CurrentId(ErrorPage page) =>
        Field(typeof(ErrorPage), "_current").GetValue(page) is OasErrorApi.ErrorDetail detail
            ? detail.Id
            : null;

    private static OasErrorApi.ErrorItem Item(string id) =>
        new(id, "", null, 0, "2026-12-11T10:00:00", false, 0, 0);

    private static OasErrorApi.ErrorListResponse ListResponse(params OasErrorApi.ErrorItem[] items) =>
        new(null, null, items.ToList(), null, false);

    private static OasErrorApi.ErrorDetail Detail(string id, string scriptName, string content) =>
        new(id, "", scriptName, 0, "2026-12-11T10:00:00", false,
            new OasErrorApi.ErrorLogText("log.txt", content),
            new List<OasErrorApi.ErrorImageInfo>());
}
