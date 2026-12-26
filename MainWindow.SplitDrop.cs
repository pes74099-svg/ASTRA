using System.Windows;

namespace Astra;

/// <summary>
/// Перетаскивание вкладки к левому или правому краю области страниц создаёт
/// разделённый экран: вкладка занимает выбранную половину, текущая — другую.
/// </summary>
public partial class MainWindow
{
    private string ComputeSplitDropEdge(BrowserTab src, Point p)
    {
        if (RootGrid == null || ContentHost == null || src == null || src.IsClosed) return "";
        var r = RectInRoot(ContentHost);
        if (r.IsEmpty || r.Width < 260 || r.Height < 160) return "";
        if (!r.Contains(p)) return "";
        var zone = Math.Min(120.0, Math.Max(70.0, r.Width * 0.15));
        if (p.X <= r.Left + zone) return "left";
        if (p.X >= r.Right - zone) return "right";
        return "";
    }

    private TabDropTarget? BuildSplitDropTarget(string edge)
    {
        if (ContentHost == null) return null;
        var r = RectInRoot(ContentHost);
        if (r.IsEmpty) return null;
        var half = edge == "left"
            ? new Rect(r.Left, r.Top, r.Width / 2, r.Height)
            : new Rect(r.Left + r.Width / 2, r.Top, r.Width / 2, r.Height);
        half.Inflate(-4, -4);
        return new TabDropTarget
        {
            SplitEdge = edge,
            HighlightRoot = half,
            Color = AccentMarkerColor()
        };
    }

    private async Task DropTabToSplitEdgeAsync(BrowserTab tab, string edge, BrowserTab? preferredOther = null)
    {
        if (tab == null || tab.IsClosed) return;
        var other = preferredOther;
        if (other == null || other.IsClosed || ReferenceEquals(other, tab) || !_tabs.Contains(other))
        {
            other = _activeTab;
            if (other == null || other.IsClosed || ReferenceEquals(other, tab))
                other = _tabs.LastOrDefault(t => !t.IsClosed && !ReferenceEquals(t, tab));
        }
        if (other == null) return;
        if (!tab.CoreReady) await EnsureTabInitializedAsync(tab);
        if (!other.CoreReady) await EnsureTabInitializedAsync(other);
        if (tab.IsClosed || other.IsClosed || !tab.CoreReady || !other.CoreReady) return;
        var left = edge == "left" ? tab : other;
        var right = edge == "left" ? other : tab;
        if (EnterSplitScreen(left, right))
            ShowPageToast(left, edge == "left"
                ? "Вкладка открыта слева · разделённый экран"
                : "Вкладка открыта справа · разделённый экран");
    }
}
