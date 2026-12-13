using System.Windows;
using System.Windows.Media;
using OASX.Services;

namespace OASX.Views;

public sealed class AssetCardVm
{
    private static readonly Brush PinnedBrush = Freeze(Color.FromRgb(0x00, 0x78, 0xD4));
    private static readonly Brush IdlePinBrush = Freeze(Color.FromRgb(0x8A, 0x8A, 0x8A));
    private static readonly Brush UpBrush = Freeze(Color.FromRgb(0x4C, 0xAF, 0x50));
    private static readonly Brush DownBrush = Freeze(Color.FromRgb(0xE5, 0x53, 0x53));

    private static Brush Freeze(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }

    public string Name { get; init; } = "";
    public string CountText { get; init; } = "";
    public string DeltaText { get; init; } = "";
    public Brush DeltaBrush { get; init; } = Brushes.Transparent;
    public string BaselineText { get; init; } = "";
    public Visibility BaselineVisibility { get; init; } = Visibility.Collapsed;
    public ImageSource? IconImage { get; init; }
    public string PinKey { get; init; } = "";
    public bool IsPinned { get; init; }
    /// <summary>图钉色：置顶 accent / 未置顶中性灰（模板里 SymbolIcon 直接绑定）。</summary>
    public Brush PinBrush { get; init; } = IdlePinBrush;

    public static AssetCardVm Build(OasResourceApi.ResourceItem item, bool pinned,
        IReadOnlyDictionary<string, long>? firstByName = null)
    {
        var baseline = firstByName is not null && firstByName.TryGetValue(item.Name, out var first)
            ? $"起 {FormatCount(first)}" : "";
        return new AssetCardVm
        {
            Name = item.Name,
            CountText = FormatCount(item.Count),
            DeltaText = item.Delta is { } d && d != 0
                ? FormatDelta(d) : firstByName is null ? "" : "持平",
            DeltaBrush = (item.Delta ?? 0) >= 0 ? UpBrush : DownBrush,
            BaselineText = baseline,
            BaselineVisibility = baseline.Length > 0 ? Visibility.Visible : Visibility.Collapsed,
            IconImage = LoadIcon(item.Icon),
            PinKey = CurrencyIconRegistry.BaseName(item.Icon),
            IsPinned = pinned,
            PinBrush = pinned ? PinnedBrush : IdlePinBrush,
        };
    }
}

public partial class ResourcePage
{
    private sealed record RenderedAssets(ViewRequest Request,
        IReadOnlyList<AssetCardVm> Cards, string DateLabel,
        IReadOnlyList<OasResourceApi.ResourceItem> RawItems,
        IReadOnlyDictionary<string, long>? FirstByName);

    private DateTime _lastShareAt = DateTime.MinValue;
    private const int CoreIdCutoff = 901000;

    private void RecomputeCardWidth(double available)
    {
        var usable = available - 20;
        var cols = Math.Clamp((int)(usable / 230), 2, 4);
        CardWidth = Math.Max(0, Math.Floor((usable - 8 * (cols - 1)) / cols));
    }

    private List<OasResourceApi.ResourceItem> AggregateCards(
        IEnumerable<OasResourceApi.ResourceItem> raw)
    {
        // 同名多期资源先聚合，再按图标择取常驻资产，沿用原有展示口径。
        var byIconName = raw
            .Where(item => CurrencyIconRegistry.Has(item.Icon)
                           && (item.Count > 0 || (item.Delta ?? 0) != 0))
            .GroupBy(item => (CurrencyIconRegistry.BaseName(item.Icon), item.Name))
            .Select(g =>
            {
                var newest = g.OrderByDescending(x => x.Id).First();
                return new OasResourceApi.ResourceItem(newest.Id, g.Key.Name,
                    g.Key.Item1, g.Sum(x => x.Count), g.Sum(x => x.Delta ?? 0));
            });
        var byIcon = new Dictionary<string, OasResourceApi.ResourceItem>();
        foreach (var item in byIconName)
        {
            var icon = CurrencyIconRegistry.BaseName(item.Icon);
            if (!byIcon.TryGetValue(icon, out var previous) || PreferGroup(item, previous))
                byIcon[icon] = item;
        }
        return byIcon.Values
            .OrderByDescending(x => _pinned.Contains(CurrencyIconRegistry.BaseName(x.Icon)))
            .ThenByDescending(x => Math.Abs(x.Delta ?? 0))
            .ThenBy(x => x.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private List<AssetCardVm> BuildCards(IEnumerable<OasResourceApi.ResourceItem> items,
        IReadOnlyDictionary<string, long>? firstByName = null) => items.Select(item =>
        AssetCardVm.Build(item, _pinned.Contains(CurrencyIconRegistry.BaseName(item.Icon)), firstByName))
        .ToList();

    private static Brush FindBrush(string key) =>
        Application.Current.TryFindResource(key) as Brush ?? Brushes.Transparent;

    private static ImageSource? LoadIcon(string icon)
    {
        var baseName = CurrencyIconRegistry.BaseName(icon);
        if (baseName.Length == 0) return null;
        try
        {
            return new System.Windows.Media.Imaging.BitmapImage(
                new Uri($"pack://application:,,,/Assets/currency/{baseName}.png"));
        }
        catch
        {
            return null;
        }
    }

    private static int IdOf(OasResourceApi.ResourceItem item) =>
        int.TryParse(item.Id, out var n) ? n : 0;

    private static bool PreferGroup(OasResourceApi.ResourceItem a, OasResourceApi.ResourceItem b)
    {
        var aCore = IdOf(a) < CoreIdCutoff;
        var bCore = IdOf(b) < CoreIdCutoff;
        if (aCore != bCore) return aCore;
        if (a.Count != b.Count) return a.Count > b.Count;
        return IdOf(a) < IdOf(b);
    }

    private static string FormatCount(long n) => n switch
    {
        >= 100_000_000 => $"{n / 100_000_000.0:0.0}亿",
        >= 10_000 => $"{n / 10_000.0:0.0}万",
        _ => n.ToString("N0"),
    };

    private static string FormatDelta(long d)
    {
        var sign = d > 0 ? "+" : "";
        var v = Math.Abs(d) switch
        {
            >= 100_000_000 => $"{Math.Abs(d) / 100_000_000.0:0.0}亿",
            >= 10_000 => $"{Math.Abs(d) / 10_000.0:0.0}万",
            _ => Math.Abs(d).ToString("N0"),
        };
        return $"{sign}{v}";
    }

    private async void Share_Click(object sender, RoutedEventArgs e)
    {
        if ((DateTime.Now - _lastShareAt).TotalMilliseconds < 1500) return;
        if (_rendered is not { Cards.Count: > 0 } rendered || !IsCurrent(rendered.Request))
        {
            StatusText.Text = "没有可分享的资产数据";
            return;
        }
        _lastShareAt = DateTime.Now;
        ShareButton.IsEnabled = false;
        try
        {
            // 标题、日期与卡片必须来自同一次成功提交，不能读取正在切换的下拉框。
            var entry = rendered.Request.Account;
            var items = rendered.Cards.Select(c => (Name: c.Name, Count: c.CountText,
                Delta: c.DeltaText.TrimStart('+'), Up: c.DeltaText.StartsWith('+'))).ToList();
            var path = ShareImageRenderer.RenderAssets(entry.Name,
                $"Lv{entry.Level} · {entry.ServerName}", rendered.DateLabel, items);
            var copied = await CopySharePathAsync(path);
            if (!IsCurrent(rendered.Request)) return;
            StatusText.Text = $"分享图已保存：{path}" + (copied ? "" : "（路径复制失败）");
            SharePreviewDialog.Show(Window.GetWindow(this), path);
        }
        catch (Exception ex)
        {
            if (IsCurrent(rendered.Request)) StatusText.Text = $"分享图生成失败：{ex.Message}";
        }
        finally
        {
            ShareButton.IsEnabled = _rendered is { Cards.Count: > 0 } current &&
                IsCurrent(current.Request);
        }
    }

    private static async Task<bool> CopySharePathAsync(string path)
    {
        for (var attempt = 0; attempt < 3; attempt++)
        {
            try
            {
                Clipboard.SetText(path);
                return true;
            }
            catch (System.Runtime.InteropServices.ExternalException)
            {
                if (attempt < 2) await Task.Delay(120);
            }
        }
        return false;
    }
}
