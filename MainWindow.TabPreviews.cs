using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Threading;
using Astra.Services;

namespace Astra;

/// <summary>
/// Карточка-превью вкладки при наведении: заголовок, адрес, значок, группа и статусы
/// (закреплена, без звука, спит, приватная, разделённый экран).
/// </summary>
public partial class MainWindow
{
    private DispatcherTimer? _tabPreviewTimer;
    private BrowserTab? _tabPreviewPending;
    private BrowserTab? _tabPreviewShown;

    private void InitTabPreviews()
    {
        _tabPreviewTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(430) };
        _tabPreviewTimer.Tick += (_, _) =>
        {
            _tabPreviewTimer?.Stop();
            var tab = _tabPreviewPending;
            _tabPreviewPending = null;
            if (tab == null || tab.IsClosed || !_settings.TabPreviews || _tabDragKind != TabDragKind.None) return;
            ShowTabPreview(tab);
        };
        try
        {
            if (TabPreviewPopup != null)
                TabPreviewPopup.Opened += (_, _) => MakePopupClickThrough(TabPreviewCard);
        }
        catch { }
    }

    private void ScheduleTabPreview(BrowserTab tab)
    {
        if (!_settings.TabPreviews || tab.IsClosed || _tabDragKind != TabDragKind.None || BlockingPopupForTabPreview())
        {
            CancelTabPreview(tab);
            return;
        }
        _tabPreviewPending = tab;
        if (_tabPreviewTimer == null) return;
        _tabPreviewTimer.Stop();
        _tabPreviewTimer.Start();
    }

    private void CancelTabPreview(BrowserTab tab)
    {
        if (ReferenceEquals(_tabPreviewPending, tab)) _tabPreviewPending = null;
        if (ReferenceEquals(_tabPreviewShown, tab)) HideTabPreview();
        if (_tabPreviewPending == null && _tabPreviewTimer != null) _tabPreviewTimer.Stop();
    }

    private void HideTabPreview()
    {
        if (_tabPreviewTimer != null) _tabPreviewTimer.Stop();
        _tabPreviewPending = null;
        _tabPreviewShown = null;
        if (TabPreviewPopup != null && TabPreviewPopup.IsOpen) TabPreviewPopup.IsOpen = false;
    }

    private bool BlockingPopupForTabPreview()
    {
        if (_isContentFullscreen || _isClosing) return true;
        if (TabContextPopup?.IsOpen == true || GroupEditPopup?.IsOpen == true) return true;
        if (MenuPopup?.IsOpen == true || WorkspacePopup?.IsOpen == true || ClosedTabsPopup?.IsOpen == true) return true;
        if (TabSearchPopup?.IsOpen == true || QuickCommandsPopup?.IsOpen == true || OmniboxPopup?.IsOpen == true) return true;
        if (ResourcesPopup?.IsOpen == true) return true;
        return false;
    }

    private void ShowTabPreview(BrowserTab tab)
    {
        if (TabPreviewPopup == null || TabPreviewCard == null ||
            TabPreviewTitle == null || TabPreviewUrl == null || TabPreviewAccentBar == null) return;
        if (!_settings.TabPreviews || tab.IsClosed || tab.TabVisual == null || _tabDragKind != TabDragKind.None) return;
        if (BlockingPopupForTabPreview() || !tab.TabVisual.IsVisible) return;

        TabPreviewTitle.Text = string.IsNullOrWhiteSpace(tab.Title) ? "Новая вкладка" : tab.Title.Trim();
        if (tab.IsPrivate && string.IsNullOrWhiteSpace(tab.Url)) TabPreviewUrl.Text = "Приватная вкладка";
        else
        {
            var display = tab.IsNewTab ? "astra://newtab" : AddressResolver.DisplayUrl(tab.Url);
            if (string.IsNullOrWhiteSpace(display)) display = tab.IsPrivate ? "Приватная вкладка" : (tab.Url ?? "");
            TabPreviewUrl.Text = display;
        }

        var favicon = tab.FaviconImage;
        var favSource = !tab.IsNewTab && !tab.IsInternal && favicon != null && favicon.Visibility == Visibility.Visible
            ? favicon.Source
            : null;
        var showImage = favSource != null;
        TabPreviewFaviconImage.Source = favSource;
        TabPreviewFaviconImage.Visibility = showImage ? Visibility.Visible : Visibility.Collapsed;
        TabPreviewFaviconGlyph.Visibility = showImage ? Visibility.Collapsed : Visibility.Visible;
        TabPreviewFaviconGlyph.Text = FallbackGlyph(tab);
        TabPreviewFaviconGlyph.SetResourceReference(TextBlock.ForegroundProperty, "AccentInkBrush");

        var group = GroupOfTab(tab);
        if (group != null)
        {
            var gc = GroupRawColor(group);
            var barColor = _settings.Theme == "light" ? Mix(gc, Hex("#1c1710"), 0.24) : gc;
            TabPreviewAccentBar.Background = new SolidColorBrush(barColor);
        }
        else
        {
            TabPreviewAccentBar.SetResourceReference(Border.BackgroundProperty, "AccentBrush");
        }

        if (TabPreviewStatusPanel != null)
        {
            TabPreviewStatusPanel.Children.Clear();
            if (group != null)
            {
                var suffix = group.Collapsed ? " · свёрнута" : "";
                TabPreviewStatusPanel.Children.Add(MakePreviewChip("● " + group.Name + suffix, group));
            }
            if (tab.IsPinned) TabPreviewStatusPanel.Children.Add(MakePreviewChip("⚑ Закреплена"));
            if (tab.IsMuted) TabPreviewStatusPanel.Children.Add(MakePreviewChip("♪ Без звука"));
            if (tab.IsSuspended) TabPreviewStatusPanel.Children.Add(MakePreviewChip("◌ Спящая"));
            if (tab.IsPrivate) TabPreviewStatusPanel.Children.Add(MakePreviewChip("◐ Приватная"));
            if (IsSplitActive && (ReferenceEquals(tab, _splitLeft) || ReferenceEquals(tab, _splitRight)))
                TabPreviewStatusPanel.Children.Add(MakePreviewChip("◫ Разделённый экран"));
            TabPreviewStatusPanel.Visibility = TabPreviewStatusPanel.Children.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        if (TabPreviewHint != null)
        {
            if (group != null)
                TabPreviewHint.Text = "Клик — открыть · перетащите вкладку или всю группу за заголовок";
            else if (tab.IsPinned)
                TabPreviewHint.Text = "Клик — открыть · закреплённые вкладки меняются местами между собой";
            else
                TabPreviewHint.Text = "Клик — открыть · перетаскивание меняет порядок или добавляет в группу";
        }

        var vertical = _settings.VerticalTabs;
        TabPreviewPopup.PlacementTarget = tab.TabVisual;
        TabPreviewPopup.Placement = vertical ? PlacementMode.Right : PlacementMode.Bottom;
        if (vertical)
        {
            TabPreviewPopup.HorizontalOffset = 10;
            TabPreviewPopup.VerticalOffset = -10;
        }
        else
        {
            var width = tab.TabVisual.ActualWidth > 0 ? tab.TabVisual.ActualWidth : 190;
            TabPreviewPopup.HorizontalOffset = Math.Clamp((width - 318) / 2, -150, 0);
            TabPreviewPopup.VerticalOffset = 6;
        }
        _tabPreviewShown = tab;
        if (!TabPreviewPopup.IsOpen) TabPreviewPopup.IsOpen = true;
    }

    private FrameworkElement MakePreviewChip(string text, TabGroupState? group = null)
    {
        var light = _settings.Theme == "light";
        var label = new TextBlock
        {
            Text = text,
            FontSize = 10.5,
            FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center
        };
        var chip = new Border
        {
            CornerRadius = new CornerRadius(7),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(7, 2, 7, 3),
            Margin = new Thickness(0, 0, 5, 5),
            Child = label
        };
        if (group != null)
        {
            var raw = GroupRawColor(group);
            label.Foreground = new SolidColorBrush(GroupInkColor(group));
            chip.Background = new SolidColorBrush(Color.FromArgb((byte)(light ? 26 : 38), raw.R, raw.G, raw.B));
            chip.BorderBrush = new SolidColorBrush(Color.FromArgb((byte)(light ? 112 : 140), raw.R, raw.G, raw.B));
        }
        else
        {
            label.SetResourceReference(TextBlock.ForegroundProperty, "Text2Brush");
            chip.SetResourceReference(Border.BackgroundProperty, "Surface2Brush");
            chip.SetResourceReference(Border.BorderBrushProperty, "ChromeBorder");
        }
        return chip;
    }
}
