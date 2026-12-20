using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using OASX.Services;

namespace OASX.Views;

/// <summary>错误记录页：列出后端归档的异常目录，右侧看 log.txt 与截图。
///
/// 对齐 Flutter error_records_panel + error_records_repository。
/// 数据源：GET /logs/errors、/logs/errors/{id}、/logs/errors/{id}/images/{name}。
/// </summary>
public partial class ErrorPage : UserControl
{
    public sealed class ErrorRow
    {
        public string Id { get; init; } = "";
        public string TimeText { get; init; } = "";
        public string SubText { get; init; } = "";
        public OasErrorApi.ErrorItem Source { get; init; } = null!;
    }

    /// <summary>当前打开的详情（复制/保存用）。</summary>
    private OasErrorApi.ErrorDetail? _current;

    /// <summary>使过期的详情和截图加载结果失效。</summary>
    private long _selectionGeneration;

    /// <summary>使过期的列表刷新结果失效（连点刷新/切范围时旧响应不得覆盖新列表）。</summary>
    private long _refreshGeneration;

    /// <summary>删除在途互斥：单条删除与批量清理不得并发，期间禁用删除按钮。</summary>
    private bool _deleteInFlight;

    public ErrorPage()
    {
        InitializeComponent();
        Loaded += async (_, _) => await RefreshAsync();
    }

    private string? CurrentScript()
    {
        if (ScopeSelector?.SelectedIndex != 1) return null;
        return GlobalAccountContext.Instance.Current?.Config;
    }

    private async void ScopeSelector_SelectionChanged(object sender,
        SelectionChangedEventArgs e)
    {
        if (!IsLoaded) return;
        await RefreshAsync();
    }

    private async void Refresh_Click(object sender, RoutedEventArgs e)
        => await RefreshAsync();

    private async Task RefreshAsync()
    {
        var selectedId = (ErrorList.SelectedItem as ErrorRow)?.Id;
        var generation = ++_refreshGeneration;

        var items = await OasErrorApi.ListAsync(CurrentScript());

        if (generation != _refreshGeneration)
        {
            return;
        }

        var rows = items.Select(x => new ErrorRow
        {
            Id = x.Id,
            TimeText = x.Time.Replace('T', ' ')[..Math.Min(19, x.Time.Length)],
            SubText = $"{(x.ScriptName ?? "旧格式")} · {x.LogSize / 1024} KB"
                      + (x.ImageCount > 0 ? $" · {x.ImageCount} 图" : ""),
            Source = x,
        }).ToList();

        ErrorList.ItemsSource = rows;
        EmptyText.Visibility = rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        CountText.Text = rows.Count == 0 ? "" : $"{rows.Count} 条";

        if (rows.Count > 0)
        {
            // 按记录 Id 恢复刷新前的选中行（触发 SelectionChanged 重载详情，
            // 保证详情与新列表一致）；原选中行已不存在时回退首项。
            var selectedIndex = -1;

            if (selectedId is not null)
            {
                selectedIndex = rows.FindIndex(x => Equals(x.Id, selectedId));
            }

            ErrorList.SelectedIndex = selectedIndex >= 0 ? selectedIndex : 0;
        }
        else
        {
            ErrorList.SelectedIndex = -1;

            _selectionGeneration++;
            _current = null;

            DetailTitle.Text = "没有错误记录";
            DetailMeta.Text = "运行异常时后端会自动归档";
            LogText.Text = "";
            ImagePanel.Children.Clear();

            CopyLogButton.IsEnabled = false;
            SaveLogButton.IsEnabled = false;
            SaveAllImagesButton.IsEnabled = false;
            DeleteButton.IsEnabled = false;
        }
    }

    private async void ErrorList_SelectionChanged(object sender,
        SelectionChangedEventArgs e)
    {
        var generation = ++_selectionGeneration;
        if (ErrorList.SelectedItem is not ErrorRow row) return;

        DetailTitle.Text = "加载中…";
        DetailMeta.Text = "";
        LogText.Text = "";
        ImagePanel.Children.Clear();
        _current = null;
        CopyLogButton.IsEnabled = false;
        SaveLogButton.IsEnabled = false;
        SaveAllImagesButton.IsEnabled = false;
        DeleteButton.IsEnabled = false;

        var detail = await OasErrorApi.DetailAsync(row.Id);
        if (generation != _selectionGeneration
            || !ReferenceEquals(ErrorList.SelectedItem, row))
        {
            return;
        }

        if (detail is null)
        {
            DetailTitle.Text = "详情加载失败";
            DetailMeta.Text = "后端未返回内容";
            return;
        }

        if (detail.Id != row.Id) return;

        DetailTitle.Text = (detail.ScriptName ?? "未知脚本")
                           + " · " + detail.Time.Replace('T', ' ');
        DetailMeta.Text = $"{detail.Log?.FileName ?? "log.txt"} · "
                          + $"{detail.Log?.Content.Length ?? 0} 字符 · "
                          + $"{detail.Images.Count} 张截图";
        _current = detail;
        LogText.Text = detail.Log?.Content ?? "（无内容）";
        CopyLogButton.IsEnabled = true;
        SaveLogButton.IsEnabled = true;
        SaveAllImagesButton.IsEnabled = detail.Images.Count > 0;
        DeleteButton.IsEnabled = true;

        // 截图：逐张加载，结果返回后确认仍是当前选中记录。
        foreach (var img in detail.Images)
        {
            var (bmp, err) = await LoadImageAsync(detail.Id, img.Name);
            if (generation != _selectionGeneration
                || !ReferenceEquals(ErrorList.SelectedItem, row))
            {
                return;
            }

            if (bmp is null)
            {
                ImagePanel.Children.Add(new TextBlock
                {
                    Text = $"截图 {img.Name} 加载失败：{err}",
                    Margin = new Thickness(0, 0, 0, 8),
                    TextWrapping = TextWrapping.Wrap,
                    Foreground = (System.Windows.Media.Brush)Application.Current
                        .FindResource("OasTextTertiaryBrush"),
                });
                continue;
            }
            ImagePanel.Children.Add(new Border
            {
                CornerRadius = new CornerRadius(6),
                Margin = new Thickness(0, 0, 0, 8),
                Child = new Image
                {
                    Source = bmp,
                    Stretch = Stretch.Uniform,
                    MaxHeight = 240,
                },
            });
        }
    }

    /// <summary>删除当前选中的错误记录。</summary>
    private async void Delete_Click(object sender, RoutedEventArgs e)
    {
        if (_deleteInFlight) return;
        if (_current is not OasErrorApi.ErrorDetail detail) return;

        if (ErrorList.SelectedItem is not ErrorRow selectedRow
            || selectedRow.Id != detail.Id)
        {
            System.Windows.MessageBox.Show(
                "当前详情与选中的错误记录不一致，请重新选择记录后再删除。",
                "删除错误记录", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        var confirm = System.Windows.MessageBox.Show(
            $"确定删除这条错误记录吗？\n\n记录 Id：{detail.Id}\n"
            + $"{detail.Time.Replace('T', ' ')}\n"
            + $"日志 {detail.Log?.Content.Length ?? 0} 字符 · 截图 {detail.Images.Count} 张\n\n"
            + "删除后不可恢复。",
            "删除错误记录", MessageBoxButton.YesNo, MessageBoxImage.Warning);
        if (confirm != MessageBoxResult.Yes) return;

        if (_current is not OasErrorApi.ErrorDetail current
            || current.Id != detail.Id
            || ErrorList.SelectedItem is not ErrorRow currentRow
            || currentRow.Id != detail.Id)
        {
            System.Windows.MessageBox.Show(
                "当前详情与选中的错误记录不一致，请重新选择记录后再删除。",
                "删除错误记录", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        _deleteInFlight = true;
        DeleteButton.IsEnabled = false;
        try
        {
            OasErrorApi.DeleteResult res;
            try
            {
                res = await OasErrorApi.DeleteAsync(detail.Id);
            }
            catch (Exception ex)
            {
                System.Windows.MessageBox.Show(
                    $"删除失败：{OasErrorApi.DescribeError(ex)}", "删除错误记录",
                    MessageBoxButton.OK, MessageBoxImage.Error);
                return;
            }
            if (res.Deleted == 0)
            {
                System.Windows.MessageBox.Show("删除失败：后端未确认删除。", "删除错误记录",
                    MessageBoxButton.OK, MessageBoxImage.Error);
                return;
            }
            // 删除在途期间用户可能已切换选中项：仅当当前详情仍是被删记录时才清理面板，
            // 不覆盖新选择；列表刷新照常执行并按 Id 恢复选中行。
            if (ReferenceEquals(_current, detail))
            {
                _current = null;
                DetailTitle.Text = "已删除";
                DetailMeta.Text = "";
                LogText.Text = "";
                ImagePanel.Children.Clear();
                DeleteButton.IsEnabled = false;
            }

            await RefreshAsync();
        }
        finally
        {
            _deleteInFlight = false;
            DeleteButton.IsEnabled = _current is not null;
        }
    }

    /// <summary>批量清理：按保留天数删除历史错误记录。</summary>
    private async void Cleanup_Click(object sender, RoutedEventArgs e)
    {
        if (_deleteInFlight) return;

        var dlg = new CleanupDialog { Owner = Window.GetWindow(this) };
        if (dlg.ShowDialog() != true) return;

        _deleteInFlight = true;
        DeleteButton.IsEnabled = false;
        try
        {
            if (dlg.DeleteAll)
            {
                // 全部清空不受当前范围筛选影响，必须统计后端全部记录。
                OasErrorApi.DeleteResult all;
                try
                {
                    var counted = await OasErrorApi.CountAllAsync();
                    var scope = counted switch
                    {
                        null => "全部错误记录（暂时无法获取总数）",
                        { Complete: true } c => $"全部 {c.Count} 条错误记录",
                        { } c => $"全部错误记录（至少 {c.Count} 条）",
                    };
                    var confirm = System.Windows.MessageBox.Show(
                        $"确定要清空{scope}吗？\n\n"
                        + "包含所有脚本、所有日期的日志与截图，删除后不可恢复。",
                        "清空错误记录", MessageBoxButton.YesNo, MessageBoxImage.Warning);
                    if (confirm != MessageBoxResult.Yes) return;

                    all = await OasErrorApi.DeleteManyAsync(confirmAll: true);
                }
                catch (Exception ex)
                {
                    ReportFailure(ex, "清空");
                    return;
                }
                ReportDeleted(all, "清空");
            }
            else
            {
                var days = dlg.KeepDays;
                var confirm = System.Windows.MessageBox.Show(
                    $"确定删除 {days} 天前的错误记录吗？\n\n"
                    + $"最近 {days} 天的记录会保留，删除后不可恢复。",
                    "清理错误记录", MessageBoxButton.YesNo, MessageBoxImage.Question);
                if (confirm != MessageBoxResult.Yes) return;

                OasErrorApi.DeleteResult res;
                try
                {
                    res = await OasErrorApi.DeleteManyAsync(olderThanDays: days);
                }
                catch (Exception ex)
                {
                    ReportFailure(ex, $"清理 {days} 天前");
                    return;
                }
                ReportDeleted(res, $"清理 {days} 天前");
            }
            await RefreshAsync();
        }
        finally
        {
            _deleteInFlight = false;
            DeleteButton.IsEnabled = _current is not null;
        }
    }

    private static void ReportFailure(Exception ex, string action)
    {
        System.Windows.MessageBox.Show(
            $"{action}失败：{OasErrorApi.DescribeError(ex)}", "错误记录",
            MessageBoxButton.OK, MessageBoxImage.Error);
    }

    private static void ReportDeleted(OasErrorApi.DeleteResult? res, string action)
    {
        System.Windows.MessageBox.Show(
            res is null ? $"{action}失败：后端未响应。" : $"{action}完成，已删除 {res.Deleted} 条。",
            "错误记录", MessageBoxButton.OK,
            res is null ? MessageBoxImage.Error : MessageBoxImage.Information);
    }

    /// <summary>清理参数对话框：保留天数 或 全部清空。</summary>
    private sealed class CleanupDialog : Window
    {
        public bool DeleteAll { get; private set; }
        public int KeepDays { get; private set; } = 30;

        public CleanupDialog()
        {
            Title = "清理错误记录";
            Width = 380;
            SizeToContent = SizeToContent.Height;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            ResizeMode = ResizeMode.NoResize;
            Background = (System.Windows.Media.Brush)Application.Current
                .FindResource("OasSurfaceBrush");

            var panel = new StackPanel { Margin = new Thickness(20) };
            panel.Children.Add(new TextBlock
            {
                Text = "保留最近多少天的错误记录？",
                Margin = new Thickness(0, 0, 0, 12),
            });

            var box = new System.Windows.Controls.TextBox
            {
                Text = "30",
                Width = 80,
                HorizontalAlignment = HorizontalAlignment.Left,
            };
            panel.Children.Add(box);

            panel.Children.Add(new TextBlock
            {
                Text = "更早的记录会被删除（含日志与截图）。",
                Margin = new Thickness(0, 8, 0, 0),
                FontSize = 12,
                Foreground = (System.Windows.Media.Brush)Application.Current
                    .FindResource("OasTextTertiaryBrush"),
            });

            var row = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Right,
                Margin = new Thickness(0, 18, 0, 0),
            };
            var allBtn = new System.Windows.Controls.Button
            {
                Content = "全部清空…", Padding = new Thickness(12, 4, 12, 4),
            };
            allBtn.Click += (_, _) => { DeleteAll = true; DialogResult = true; };
            var okBtn = new System.Windows.Controls.Button
            {
                Content = "清理", Padding = new Thickness(16, 4, 16, 4),
                Margin = new Thickness(8, 0, 0, 0), IsDefault = true,
            };
            okBtn.Click += (_, _) =>
            {
                if (int.TryParse(box.Text.Trim(), out var d) && d >= 0)
                {
                    KeepDays = d;
                    DeleteAll = false;
                    DialogResult = true;
                }
                else
                {
                    System.Windows.MessageBox.Show("请输入不小于 0 的整数天数。");
                }
            };
            var cancelBtn = new System.Windows.Controls.Button
            {
                Content = "取消", Padding = new Thickness(16, 4, 16, 4),
                Margin = new Thickness(8, 0, 0, 0), IsCancel = true,
            };
            row.Children.Add(allBtn);
            row.Children.Add(okBtn);
            row.Children.Add(cancelBtn);
            panel.Children.Add(row);

            Content = panel;
        }
    }

    /// <summary>经带凭据的客户端下载并解码一张截图；失败时返回可读原因，不抛。</summary>
    private static async Task<(BitmapImage? Image, string? Error)> LoadImageAsync(string id, string name)
    {
        byte[] bytes;
        try
        {
            bytes = await OasErrorApi.ImageBytesAsync(id, name);
        }
        catch (Exception ex)
        {
            return (null, OasErrorApi.DescribeImageError(ex));
        }
        try
        {
            using var ms = new System.IO.MemoryStream(bytes);
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.StreamSource = ms;
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.EndInit();
            bmp.Freeze();
            return (bmp, null);
        }
        catch (Exception ex)
        {
            return (null, $"图片解码失败：{ex.Message}");
        }
    }

    // ==================== 复制 / 保存（对齐 Flutter error_records_panel） ====================

    /// <summary>把当前错误日志复制到剪贴板。</summary>
    private void CopyLog_Click(object sender, RoutedEventArgs e)
    {
        var text = _current?.Log?.Content;
        if (string.IsNullOrEmpty(text)) return;
        try
        {
            Clipboard.SetText(text);
            DetailMeta.Text = "已复制日志到剪贴板";
        }
        catch (Exception ex)
        {
            DetailMeta.Text = $"复制失败：{ex.Message}";
        }
    }

    /// <summary>另存为 .txt（默认文件名对齐 Flutter：错误日志-{id}.txt）。</summary>
    private void SaveLog_Click(object sender, RoutedEventArgs e)
    {
        var detail = _current;
        var text = detail?.Log?.Content;
        if (detail is null || string.IsNullOrEmpty(text)) return;

        var dlg = new Microsoft.Win32.SaveFileDialog
        {
            Title = "保存错误日志",
            FileName = $"错误日志-{detail.Id}.txt",
            Filter = "文本文件 (*.txt)|*.txt|所有文件 (*.*)|*.*",
        };
        if (dlg.ShowDialog() != true) return;
        try
        {
            System.IO.File.WriteAllText(dlg.FileName, text, System.Text.Encoding.UTF8);
            DetailMeta.Text = $"已保存到 {dlg.FileName}";
        }
        catch (Exception ex)
        {
            DetailMeta.Text = $"保存失败：{ex.Message}";
        }
    }

    /// <summary>把该记录的所有截图保存到用户选择的目录。</summary>
    private async void SaveAllImages_Click(object sender, RoutedEventArgs e)
    {
        var detail = _current;
        if (detail is null || detail.Images.Count == 0) return;

        var dlg = new Microsoft.Win32.OpenFolderDialog { Title = "选择截图保存目录" };
        if (dlg.ShowDialog() != true) return;

        var ok = 0;
        var fail = 0;
        string? firstError = null;
        var usedPaths = new System.Collections.Generic.HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var img in detail.Images)
        {
            try
            {
                var bytes = await OasErrorApi.ImageBytesAsync(detail.Id, img.Name);
                var safe = System.IO.Path.GetFileName(img.Name);
                foreach (var ch in new[] { '<', '>', ':', '"', '/', '\\', '|', '?', '*' })
                    safe = safe.Replace(ch, '_');
                safe = safe.Replace("..", "_").Trim(' ', '.');
                if (string.IsNullOrEmpty(safe)) safe = $"image_{ok}.png";
                // 重名不覆盖：与目标目录已有文件及本批已分配名冲突时加序号后缀
                var extension = System.IO.Path.GetExtension(safe);
                var nameWithoutExtension = System.IO.Path.GetFileNameWithoutExtension(safe);
                var path = System.IO.Path.Combine(dlg.FolderName, safe);
                var suffix = 1;
                while (System.IO.File.Exists(path) || !usedPaths.Add(path))
                {
                    path = System.IO.Path.Combine(dlg.FolderName, $"{nameWithoutExtension} ({suffix}){extension}");
                    suffix++;
                }
                await System.IO.File.WriteAllBytesAsync(path, bytes);
                ok++;
            }
            catch (Exception ex)
            {
                fail++;
                firstError ??= ex is System.IO.IOException or UnauthorizedAccessException
                    ? $"写入失败：{ex.Message}"
                    : OasErrorApi.DescribeImageError(ex);
            }
        }
        DetailMeta.Text = fail == 0
            ? $"已保存 {ok} 张截图到 {dlg.FolderName}"
            : $"已保存 {ok} 张，{fail} 张失败（{firstError}）";
    }
}
