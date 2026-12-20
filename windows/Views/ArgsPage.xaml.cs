using System.Globalization;
using System.Threading;
using System.IO;
using System.Net.Http.Json;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using OASX.Services;

namespace OASX.Views;

/// <summary>
/// 任务参数编辑页：按参数组分节渲染，编辑器按 type 映射，
/// 值变更即 PUT 保存（与 Flutter 版 putScriptArg 相同的接口）。
/// </summary>
public partial class ArgsPage : Page
{
    private string _script = "";
    private string _task = "";
    private readonly Dictionary<Control, (string Group, string Name, string Type)> _saveMap = [];
    private readonly Dictionary<string, SemaphoreSlim> _argSaveGates = [];
    private readonly object _argSaveGateLock = new();

    /// <summary>用户点"返回任务列表"时触发（宿主切回概览）。</summary>
    public event Action? BackRequested;

    /// <summary>参数：(script, task)。宿主以实例导航传入。</summary>
    public ArgsPage(string script, string task)
    {
        InitializeComponent();
        _script = script;
        _task = task;
        TitleText.Text = $"{_script} / {OasI18n.Tr(_task)} 参数";
        _ = LoadArgsAsync();
    }

    private async Task LoadArgsAsync()
    {
        StatusText.Text = "加载中…";
        // 翻译表只拉一次；后端旧版本没有该接口时静默退回本地表
        await OasI18n.EnsureLoadedAsync();
        GroupsPanel.Children.Clear();
        _saveMap.Clear();
        try
        {
            var groups = await OasArgsApi.GetTaskArgsAsync(_script, _task);
            foreach (var (group, args) in groups)
            {
                GroupsPanel.Children.Add(BuildGroupCard(group, args));
            }
            StatusText.Text = $"共 {groups.Count} 组参数，修改后自动保存";
        }
        catch (Exception ex)
        {
            StatusText.Text = $"加载失败：{ex.Message}";
        }
    }

    private Border BuildGroupCard(string group, List<JsonElement> args)
    {
        var stack = new StackPanel();
        foreach (var arg in args)
        {
            if (arg.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            var name = GetStringOrEmpty(arg, "name");
            // ⚠️ i18n 键是 API 的 name（serial='serial'），不是 title（"Serial"）：
            // Tr(name) → 模拟器 Serial；title 仅作回退
            var titleValue = GetStringOrEmpty(arg, "title");
            var title = OasI18n.Tr(name) != name ? OasI18n.Tr(name)
            : (!string.IsNullOrEmpty(titleValue) ? OasI18n.Tr(titleValue) : name);
            var type = GetStringOrEmpty(arg, "type");
            if (type.Length == 0) type = "string";
            var value = arg.TryGetProperty("value", out var v) ? JsonToString(v) : "";
            var desc = GetStringOrEmpty(arg, "description");
            desc = OasI18n.Tr(desc);
            var enumOptions = arg.TryGetProperty("enumEnum", out var ee) && ee.ValueKind == JsonValueKind.Array
            ? ee.EnumerateArray()
            .Where(x => x.ValueKind == JsonValueKind.String)
            .Select(x => x.GetString() ?? "")
            .ToList()
            : null;

            stack.Children.Add(BuildArgRow(group, name, title, type, value, desc, enumOptions));
        }

        return new Border
        {
            CornerRadius = new CornerRadius(10),
                Padding = new Thickness(20, 16, 20, 16),
                Margin = new Thickness(0, 0, 0, 16),
                Background = FindBrush("OasSurfaceBrush"),
                BorderBrush = FindBrush("OasBorderBrush"),
                BorderThickness = new Thickness(1),
                Child = new StackPanel
            {
                Children =
                {
                    new TextBlock
                    {
                        // 参数组名也是 i18n 键（device→模拟器设置）
                        Text = $"{OasI18n.Tr(group)}（{args.Count}）",
                            FontSize = 14,
                            FontWeight = FontWeights.SemiBold,
                            FontFamily = (FontFamily)Application.Current
                        .FindResource("AppFontFamily"),
                            Foreground = FindBrush("OasTextPrimaryBrush"),
                            Margin = new Thickness(0, 0, 0, 14),
                    },
                        stack,
                },
            },
        };
    }

    /// <summary>单行参数：固定标签列（可换行）+ 自适应编辑列。
    /// 工作台右栏较窄，编辑控件必须拉伸而不是写死 MinWidth。</summary>
    private UIElement BuildArgRow(string group, string name, string title, string type,
        string value, string desc, List<string>? enumOptions)
    {
        // 布尔值：标签内嵌复选（避免"标签在最左、小勾在最右"的割裂布局）
        if (type == "boolean")
        {
            var check = BuildBooleanEditor(value == "true");
            var box = (System.Windows.Controls.CheckBox)check;
            box.Content = new TextBlock
            {
                Text = title,
                FontSize = 13,
                TextWrapping = TextWrapping.Wrap,
                Foreground = FindBrush("OasTextPrimaryBrush"),
            };
            box.VerticalAlignment = VerticalAlignment.Center;
            box.Margin = new Thickness(0, 10, 0, 10);
            if (!string.IsNullOrEmpty(desc) && desc != title)
            {
                box.ToolTip = desc;
            }
            // ★ 必须注册 _saveMap：布尔分支在此提前 return，
            //   漏注册会导致 SaveFor 静默跳过（勾选永远保存不上）
            _saveMap[check] = (group, name, type);
            return box;
        }

        var label = new TextBlock
        {
            Text = title,
            FontSize = 13,
            VerticalAlignment = VerticalAlignment.Center,
            TextWrapping = TextWrapping.Wrap,
            Foreground = FindBrush("OasTextPrimaryBrush"),
            Margin = new Thickness(0, 0, 12, 0),
        };
        if (!string.IsNullOrEmpty(desc) && desc != title)
        {
            label.ToolTip = desc;
        }

        // ⚠️ 用完整限定名：WPF-UI 包注入了全局 using，TextBox/TextBlock
        // 与 Wpf.Ui.Controls 的同名控件有二义性
        Control editor = type switch
        {
            "enum" when enumOptions is { Count: > 0 } => BuildEnumEditor(value, enumOptions),
            "multi_line" => BuildTextEditor(value, multiline: true),
            "time" => BuildTextEditor(value, multiline: false, hint: "格式 HH:mm:ss"),
            "time_delta" => BuildTextEditor(value, multiline: false, hint: "格式 dd HH:mm:ss"),
            "date_time" => BuildTextEditor(value, multiline: false, hint: "格式 yyyy-MM-dd HH:mm:ss"),
            _ => BuildTextEditor(value, multiline: false),
        };
        editor.Margin = new Thickness(0, 0, 0, 0);
        editor.MinWidth = 0;
        editor.HorizontalAlignment = HorizontalAlignment.Stretch;

        _saveMap[editor] = (group, name, type);

        var grid = new Grid { Margin = new Thickness(0, 8, 0, 8) };
        grid.ColumnDefinitions.Add(new ColumnDefinition
        {
            Width = new GridLength(0.42, GridUnitType.Star),
            MinWidth = 120,
            MaxWidth = 240,
        });
        grid.ColumnDefinitions.Add(new ColumnDefinition
        {
            Width = new GridLength(1, GridUnitType.Star),
        });
        Grid.SetColumn(label, 0);
        Grid.SetColumn(editor, 1);
        grid.Children.Add(label);
        grid.Children.Add(editor);
        return grid;
    }

    private Control BuildTextEditor(string value, bool multiline, string? hint = null)
    {
        var box = new System.Windows.Controls.TextBox
        {
            Text = value,
            AcceptsReturn = multiline,
            TextWrapping = multiline ? TextWrapping.Wrap : TextWrapping.NoWrap,
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        if (hint is not null) box.ToolTip = hint;
        if (multiline) box.MinHeight = 60;
        // 失焦即保存（TextChanged 每键都 PUT 太吵）
        box.LostFocus += async (_, _) =>
        {
            if (_saveMap.TryGetValue(box, out var meta))
            {
                await SaveArgAsync(meta.Group, meta.Name, meta.Type, box.Text);
            }
        };
        return box;
    }

    /// <summary>枚举下拉项：显示翻译，保存原始枚举值。</summary>
    private sealed class EnumOptionVm
    {
        public string Value { get; init; } = "";
        public string Display { get; init; } = "";
        public override string ToString() => Display;
    }

    private Control BuildEnumEditor(string value, List<string> options)
    {
        var items = options
            .Select(v => new EnumOptionVm { Value = v, Display = OasI18n.Tr(v) })
            .ToList();
        var combo = new System.Windows.Controls.ComboBox
        {
            MinWidth = 140,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            ItemsSource = items,
        };
        combo.SelectedItem = items.FirstOrDefault(x => x.Value == value)
                             ?? items.FirstOrDefault();
        combo.SelectionChanged += async (_, _) =>
        {
            if (combo.SelectedItem is EnumOptionVm v && _saveMap.TryGetValue(combo, out var meta))
            {
                await SaveArgAsync(meta.Group, meta.Name, meta.Type, v.Value);
            }
        };
        return combo;
    }

    private Control BuildBooleanEditor(bool value)
    {
        var check = new System.Windows.Controls.CheckBox { IsChecked = value };
        check.Checked += async (_, _) => await SaveFor(check);
        check.Unchecked += async (_, _) => await SaveFor(check);
        return check;

        async Task SaveFor(System.Windows.Controls.CheckBox c)
        {
            if (_saveMap.TryGetValue(c, out var meta))
            {
                await SaveArgAsync(meta.Group, meta.Name, meta.Type,
                    c.IsChecked == true ? "true" : "false");
            }
        }
    }

    private async Task SaveArgAsync(string group, string name, string type, string value)
    {
        if (type == "date_time" && !DateTime.TryParseExact(value, "yyyy-MM-dd HH:mm:ss",
            CultureInfo.InvariantCulture, DateTimeStyles.None, out _))
        {
            StatusText.Text = $"{name} 格式应为 yyyy-MM-dd HH:mm:ss，未保存";
            return;
        }

        try
        {
            var gate = ArgSaveGate(group, name);
            await gate.WaitAsync();
            try
            {
                var ok = await OasArgsApi.PutArgValueAsync(_script, _task, group, name, type, value);
                if (!ok)
                {
                    StatusText.Text = $"{name} 保存失败";
                    return;
                }

                // ⚠️ 调度器运行中：脚本子进程持有内存配置，任务结束/延迟时会
                // auto save 整体写回，覆盖外部写入。已写入文件仍会被冲掉。
                var state = await OasApi.GetScriptStateAsync(_script);
                if (OasApi.IsScriptRunning(state?.State))
                {
                    StatusText.Text =
                        $"{name} 已写入，但调度器运行中——任务存档时会覆盖本次修改，建议停止脚本后再调整";
                }
                else
                {
                    StatusText.Text = $"{name} 已保存 ✓";
                }
            }
            finally
            {
                gate.Release();
            }
        }
        catch (Exception ex)
        {
            StatusText.Text = $"{name} 保存失败：{ex.Message}";
        }
    }

    private static string JsonToString(JsonElement v) => v.ValueKind switch
    {
        JsonValueKind.String => v.GetString() ?? "",
        JsonValueKind.True => "true",
        JsonValueKind.False => "false",
        _ => v.GetRawText(),
    };

    private static Brush FindBrush(string key) =>
        Application.Current.TryFindResource(key) as Brush ?? Brushes.Transparent;

    private void BackToOverview_Click(object sender, RoutedEventArgs e) =>
        BackRequested?.Invoke();
    private SemaphoreSlim ArgSaveGate(string group, string name)
    {
        lock (_argSaveGateLock)
        {
            var key = $"{group}\0{name}";
            if (!_argSaveGates.TryGetValue(key, out var gate))
            {
                gate = new SemaphoreSlim(1, 1);
                _argSaveGates[key] = gate;
            }
            return gate;
        }
    }

    private static string GetStringOrEmpty(JsonElement obj, string prop) =>
        obj.TryGetProperty(prop, out var value) && value.ValueKind == JsonValueKind.String
    ? value.GetString() ?? ""
    : "";

}
