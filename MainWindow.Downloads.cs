using System.Collections.Specialized;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Threading;
using Astra.Services;
using Microsoft.Win32;

namespace Astra;

/// <summary>
/// Расширения загрузок: контекстное меню строк, перетаскивание готовых файлов,
/// уведомление о завершении и скачивание ссылок/картинок из меню страницы.
/// </summary>
public partial class MainWindow
{
    private Popup? _downloadCtxPopup;
    private StackPanel? _downloadCtxPanel;
    private string _downloadDragId = "";
    private Point _downloadDragStart;
    private bool _suppressDownloadClick;
    private long _suppressDownloadClickTick;
    private bool _downloadDragActive;

    private void InitDownloadsUpgrade()
    {
        try { _downloads.CookieHeaderProvider = CookieHeaderForDownloadUrlAsync; } catch { }
        try
        {
            _downloadCtxPanel = new StackPanel();
            var border = new Border
            {
                MinWidth = 232,
                CornerRadius = new CornerRadius(10),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(6),
                Margin = new Thickness(0, 0, 8, 8),
                Effect = new DropShadowEffect { BlurRadius = 14, ShadowDepth = 2, Direction = 270, Opacity = 0.24, Color = Colors.Black }
            };
            border.SetResourceReference(Border.BackgroundProperty, "PanelBg");
            border.SetResourceReference(Border.BorderBrushProperty, "ChromeBorder");
            border.Child = _downloadCtxPanel;
            _downloadCtxPopup = new Popup
            {
                Placement = PlacementMode.MousePoint,
                StaysOpen = false,
                AllowsTransparency = true,
                PopupAnimation = PopupAnimation.Fade,
                Child = border
            };
            _downloadCtxPopup.Closed += (_, _) =>
            {
                try { if (DownloadsPopup != null && _downloadCtxPopup?.IsOpen != true) DownloadsPopup.StaysOpen = false; } catch { }
            };
        }
        catch (Exception ex) { App.Log("DOWNLOAD UI INIT: " + ex.Message); }
    }

    private async Task<string> CookieHeaderForDownloadUrlAsync(string url, string containerId)
    {
        try
        {
            // Cookie берём только из того же профиля/контейнера, где начата загрузка,
            // и никогда из приватной вкладки или чужого контейнера.
            var want = SanitizeContainerId(containerId);
            var tab = _activeTab;
            if (tab == null || tab.IsClosed || !tab.CoreReady || tab.IsPrivate || SanitizeContainerId(tab.ContainerId) != want)
                tab = _tabs.FirstOrDefault(t => !t.IsClosed && t.CoreReady && !t.IsPrivate && SanitizeContainerId(t.ContainerId) == want);
            if (tab == null) return "";
            if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)) return "";
            return await GetCookieHeaderAsync(tab, uri).ConfigureAwait(true);
        }
        catch { return ""; }
    }

    // ───────────────────────────── меню ссылок и картинок ─────────────────────────────

    private async Task StartContextDownloadAsync(BrowserTab tab, string url, bool saveAs)
    {
        try
        {
            if (!RangeDownloadEngine.IsHttpUrl(url))
            {
                ShowDownloadNotice("Загрузки", "Скачать можно только ссылку http или https.");
                return;
            }
            string cookie = "";
            string referer = "";
            string ua = "";
            try
            {
                if (!tab.IsClosed && tab.CoreReady && Uri.TryCreate(url, UriKind.Absolute, out var uri))
                    cookie = await GetCookieHeaderAsync(tab, uri);
            }
            catch { }
            try
            {
                if (!tab.IsClosed && !tab.IsPrivate && !IsEphemeralFeatureTab(tab) && !tab.IsNewTab && !tab.IsInternal && RangeDownloadEngine.IsHttpUrl(tab.Url))
                    referer = tab.Url;
            }
            catch { }
            try { if (tab.CoreReady) ua = tab.Core.Settings.UserAgent ?? ""; } catch { }

            var probe = await _downloads.ProbeUrlAsync(url, referer, cookie, ua).ConfigureAwait(true);
            if (probe == null || !probe.Success)
            {
                var err = probe?.Error ?? "не удалось получить файл";
                ShowDownloadNotice("Не удалось скачать", err);
                if (!tab.IsClosed && ReferenceEquals(tab, _activeTab)) ShowPageToast(tab, "Не удалось скачать: " + err);
                return;
            }
            string? explicitPath = null;
            if (saveAs)
            {
                var suggested = !string.IsNullOrWhiteSpace(probe.FileName) ? probe.FileName : "download.bin";
                try { suggested = Path.GetFileName(suggested); } catch { }
                var safe = SafeDownloadFileName(suggested);
                var dlg = new SaveFileDialog
                {
                    Title = "Скачать как…",
                    FileName = safe,
                    InitialDirectory = DownloadManager.DownloadDir,
                    OverwritePrompt = true,
                    AddExtension = false
                };
                if (dlg.ShowDialog(this) != true || string.IsNullOrWhiteSpace(dlg.FileName)) return;
                explicitPath = dlg.FileName;
            }
            var item = _downloads.StartDirectDownload(probe, url, referer, cookie, ua, explicitPath, probe.FileName,
                tab.IsPrivate || IsEphemeralFeatureTab(tab) ? "" : tab.ContainerId);
            if (item == null)
            {
                ShowDownloadNotice("Не удалось скачать", "Не удалось начать загрузку.");
                return;
            }
            if (!tab.IsClosed && ReferenceEquals(tab, _activeTab) && !tab.IsInternal && !tab.IsNewTab)
                ShowPageToast(tab, "Загрузка началась: " + item.FileName);
            else
                LogDownloadAction("start " + item.FileName);
        }
        catch (Exception ex)
        {
            App.Log("DOWNLOAD FROM MENU: " + ex.Message);
            ShowDownloadNotice("Не удалось скачать", ex.Message);
        }
    }

    private static string SafeDownloadFileName(string? name)
    {
        name = (name ?? "").Trim().Trim('"');
        try { name = Path.GetFileName(name); } catch { }
        foreach (var c in Path.GetInvalidFileNameChars()) name = name.Replace(c, '_');
        name = name.Trim().TrimEnd('.', ' ');
        if (name.Length == 0 || name == "." || name == "..") name = "download.bin";
        return name;
    }

    // ───────────────────────────── действия над загрузкой ─────────────────────────────

    private DownloadItem? FindDownload(string id) => _downloads.Items.FirstOrDefault(x => x.Id == id);

    private void LogDownloadAction(string what)
    {
        try { App.Log("DOWNLOAD UI: " + what); } catch { }
    }

    private void ShowDownloadNotice(string title, string message)
    {
        try { ShowFeatureToast(title, message, null, 4); } catch { }
    }

    private void CopyDownloadUrl(string id)
    {
        try
        {
            var it = FindDownload(id);
            if (it == null || string.IsNullOrWhiteSpace(it.Url)) return;
            Clipboard.SetText(it.Url);
            LogDownloadAction("copy url " + it.Url);
        }
        catch (Exception ex) { App.Log("DOWNLOAD COPY URL: " + ex.Message); }
    }

    private void CopyDownloadFile(string id)
    {
        try
        {
            var it = FindDownload(id);
            if (it == null || it.State != "completed" || string.IsNullOrWhiteSpace(it.FilePath) || !File.Exists(it.FilePath))
            {
                ShowDownloadNotice("Загрузки", "Файл ещё не готов.");
                return;
            }
            var files = new StringCollection { it.FilePath };
            Clipboard.SetFileDropList(files);
            LogDownloadAction("copy file " + it.FileName);
        }
        catch (Exception ex)
        {
            App.Log("DOWNLOAD COPY FILE: " + ex.Message);
            ShowDownloadNotice("Загрузки", "Не удалось скопировать файл в буфер обмена.");
        }
    }

    private void OpenDownloadSourceById(string id)
    {
        try
        {
            var it = FindDownload(id);
            if (it == null || !RangeDownloadEngine.IsHttpUrl(it.SourceUrl))
            {
                ShowDownloadNotice("Загрузки", "Страница-источник этой загрузки неизвестна.");
                return;
            }
            LogDownloadAction("open source " + it.SourceUrl);
            _ = CreateTabAsync(it.SourceUrl, activate: true);
        }
        catch (Exception ex) { App.Log("DOWNLOAD OPEN SOURCE: " + ex.Message); }
    }

    private void HandleDownloadRenameAction(string id, string? name)
    {
        try
        {
            var it = FindDownload(id);
            if (it == null) return;
            if (string.IsNullOrWhiteSpace(name))
            {
                name = PromptDownloadRename(it.FileName);
                if (name == null) return; // отмена
            }
            if (_downloads.Rename(id, name, out var error))
            {
                LogDownloadAction("rename " + id);
                _ = SyncInternalViewsAsync("downloads");
            }
            else
            {
                ShowDownloadNotice("Переименование", error);
                if (DownloadsPopup.IsOpen) RenderDownloadsPopup();
            }
        }
        catch (Exception ex) { App.Log("DOWNLOAD RENAME UI: " + ex.Message); }
    }

    private string? PromptDownloadRename(string currentName)
    {
        var dlg = new Window
        {
            Title = "Переименовать загрузку",
            Width = 400,
            SizeToContent = SizeToContent.Height,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Owner = this,
            ResizeMode = ResizeMode.NoResize,
            ShowInTaskbar = false,
            Background = (Brush)FindResource("PanelBg"),
            Foreground = (Brush)FindResource("TextBrush")
        };
        var root = new StackPanel { Margin = new Thickness(18, 16, 18, 14) };
        var label = new TextBlock { Text = "Новое имя файла", FontSize = 12.5, Margin = new Thickness(0, 0, 0, 6) };
        label.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush");
        root.Children.Add(label);
        var box = new TextBox
        {
            Text = currentName ?? "",
            Height = 34,
            FontSize = 13,
            Padding = new Thickness(8, 5, 8, 5),
            BorderThickness = new Thickness(1),
            Background = (Brush)FindResource("Surface2Brush"),
            Foreground = (Brush)FindResource("TextBrush"),
            BorderBrush = (Brush)FindResource("ChromeBorder"),
            CaretBrush = (Brush)FindResource("TextBrush")
        };
        root.Children.Add(box);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 14, 0, 0) };
        var cancel = new Button { Style = (Style)FindResource("MenuItemStyle"), Height = 32, Padding = new Thickness(12, 0, 12, 0), Content = "Отмена", IsCancel = true };
        var ok = new Button { Style = (Style)FindResource("MenuItemStyle"), Height = 32, Padding = new Thickness(12, 0, 12, 0), Content = "Переименовать", Margin = new Thickness(4, 0, 0, 0), IsDefault = true };
        cancel.Click += (_, _) => { dlg.DialogResult = false; };
        ok.Click += (_, _) => { dlg.DialogResult = true; };
        buttons.Children.Add(cancel);
        buttons.Children.Add(ok);
        root.Children.Add(buttons);
        dlg.Content = root;
        dlg.Loaded += (_, _) => { try { box.Focus(); box.SelectAll(); } catch { } };
        var result = dlg.ShowDialog();
        if (result != true) return null;
        return box.Text;
    }

    private void HandleDownloadDeleteFileAction(string id)
    {
        try
        {
            var it = FindDownload(id);
            if (it == null) return;
            if (_downloads.DeleteFile(id, out var error))
            {
                LogDownloadAction("delete file " + it.FileName);
                _ = SyncInternalViewsAsync("downloads");
            }
            else
            {
                ShowDownloadNotice("Удаление файла", error);
            }
        }
        catch (Exception ex) { App.Log("DOWNLOAD DELETE UI: " + ex.Message); }
    }

    private bool ConfirmDeleteDownloadFile(string id)
    {
        var it = FindDownload(id);
        if (it == null) return false;
        var text = it.State == "completed"
            ? "Удалить файл с диска?\n\n" + it.FileName + "\n" + it.FilePath
            : "Удалить недокачанный файл и убрать загрузку из списка?\n\n" + it.FileName;
        var answer = MessageBox.Show(this, text, "ASTRA — удаление файла",
            MessageBoxButton.YesNo, MessageBoxImage.Warning);
        return answer == MessageBoxResult.Yes;
    }

    // ───────────────────────────── перетаскивание файла ─────────────────────────────

    private static bool IsInsideButton(DependencyObject? source)
    {
        while (source != null)
        {
            if (source is Button) return true;
            source = VisualTreeHelper.GetParent(source);
        }
        return false;
    }

    private void AttachDownloadRowInteractions(Border row, DownloadItem it)
    {
        try
        {
            var id = it.Id;
            row.MouseRightButtonUp += (_, e) =>
            {
                e.Handled = true;
                ShowDownloadContextMenu(row, id);
            };
            var canDrag = it.State == "completed" && !string.IsNullOrWhiteSpace(it.FilePath) && File.Exists(it.FilePath);
            if (canDrag)
            {
                row.PreviewMouseLeftButtonDown += (_, e) =>
                {
                    _downloadDragId = "";
                    if (e.ChangedButton != MouseButton.Left || IsInsideButton(e.OriginalSource as DependencyObject)) return;
                    _downloadDragId = id;
                    _downloadDragStart = e.GetPosition(this);
                };
                row.PreviewMouseMove += (_, e) =>
                {
                    if (_downloadDragId != id || e.LeftButton != MouseButtonState.Pressed) return;
                    var pos = e.GetPosition(this);
                    if (Math.Abs(pos.X - _downloadDragStart.X) < SystemParameters.MinimumHorizontalDragDistance &&
                        Math.Abs(pos.Y - _downloadDragStart.Y) < SystemParameters.MinimumVerticalDragDistance) return;
                    _downloadDragId = "";
                    StartDownloadDrag(row, id);
                    e.Handled = true;
                };
                row.PreviewMouseLeftButtonUp += (_, e) =>
                {
                    if (_downloadDragId == id) _downloadDragId = "";
                    if (_suppressDownloadClick && Environment.TickCount64 - _suppressDownloadClickTick < 600)
                    {
                        _suppressDownloadClick = false;
                        e.Handled = true;
                    }
                };
            }
        }
        catch (Exception ex) { App.Log("DOWNLOAD ROW INTERACTIONS: " + ex.Message); }
    }

    private void StartDownloadDragById(string id)
    {
        try
        {
            var it = FindDownload(id);
            if (it == null || it.State != "completed" || string.IsNullOrWhiteSpace(it.FilePath) || !File.Exists(it.FilePath)) return;
            var source = (_activeTab != null && !_activeTab.IsClosed ? (DependencyObject)_activeTab.View : this);
            StartDownloadDrag(source, id);
        }
        catch (Exception ex) { App.Log("DOWNLOAD DRAG BY ID: " + ex.Message); }
    }

    private void StartDownloadDrag(DependencyObject source, string id)
    {
        if (_downloadDragActive) return;
        try
        {
            var it = FindDownload(id);
            if (it == null || it.State != "completed" || string.IsNullOrWhiteSpace(it.FilePath) || !File.Exists(it.FilePath)) return;
            _downloadDragActive = true;
            var data = new DataObject();
            data.SetFileDropList(new StringCollection { it.FilePath });
            DragDrop.DoDragDrop(source, data, DragDropEffects.Copy);
            LogDownloadAction("drag " + it.FileName);
        }
        catch (Exception ex) { App.Log("DOWNLOAD DRAG: " + ex.Message); }
        finally
        {
            _downloadDragActive = false;
            _suppressDownloadClick = true;
            _suppressDownloadClickTick = Environment.TickCount64;
        }
    }

    // ───────────────────────────── контекстное меню строки ─────────────────────────────

    private void AddDownloadMenuSeparator()
    {
        if (_downloadCtxPanel == null) return;
        var sep = new Border { Height = 1, Margin = new Thickness(8, 4, 8, 4) };
        sep.SetResourceReference(Border.BackgroundProperty, "ChromeBorder");
        _downloadCtxPanel.Children.Add(sep);
    }

    private void AddDownloadMenuButton(string glyph, string text, Action? action, bool enabled = true, bool danger = false)
    {
        if (_downloadCtxPanel == null) return;
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(24) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var g = new TextBlock { Text = glyph, FontSize = 12.5, VerticalAlignment = VerticalAlignment.Center };
        g.SetResourceReference(TextBlock.ForegroundProperty, "AccentInkBrush");
        Grid.SetColumn(g, 0);
        grid.Children.Add(g);
        var t = new TextBlock { Text = text, FontSize = 12.5, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        if (danger) t.Foreground = new SolidColorBrush(Color.FromRgb(0xD9, 0x9B, 0x8D));
        else t.SetResourceReference(TextBlock.ForegroundProperty, "TextBrush");
        Grid.SetColumn(t, 1);
        grid.Children.Add(t);
        var btn = new Button
        {
            Style = (Style)FindResource("MenuItemStyle"),
            Height = 32,
            // Недоступный пункт остаётся в меню серым (как на странице «Загрузки»),
            // а не превращается в разделитель.
            IsEnabled = enabled && action != null,
            Content = grid
        };
        var captured = action;
        if (captured != null)
        {
            btn.Click += (_, e) =>
            {
                e.Handled = true;
                try { _downloadCtxPopup!.IsOpen = false; } catch { }
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    try { captured(); }
                    catch (Exception ex) { App.Log("DOWNLOAD MENU ACTION: " + ex.Message); }
                }), DispatcherPriority.Input);
            };
        }
        _downloadCtxPanel.Children.Add(btn);
    }

    private void ShowDownloadContextMenu(FrameworkElement anchor, string id)
    {
        try
        {
            var it = FindDownload(id);
            if (it == null || _downloadCtxPopup == null || _downloadCtxPanel == null) return;
            var fileReady = it.State == "completed" && !string.IsNullOrWhiteSpace(it.FilePath) && File.Exists(it.FilePath);
            var hasPath = !string.IsNullOrWhiteSpace(it.FilePath);
            var isLive = it.State is "active" or "paused" or "queued";
            var canPause = it.State is "active" or "queued";
            var canResume = it.State == "paused" || (it.State == "interrupted" && it.CanResume);
            var canRetry = it.State is "cancelled" or "interrupted";
            var canRename = it.State == "completed" ||
                            (it.Engine == "range" && (it.State == "paused" || it.State == "interrupted") && File.Exists(it.FilePath + ".part"));

            _downloadCtxPanel.Children.Clear();
            AddDownloadMenuButton("↗", "Открыть", fileReady ? () => _downloads.Open(id, this) : null, fileReady);
            AddDownloadMenuButton("▣", "Показать в папке", hasPath ? () => { _downloads.ShowInFolder(id); AfterDownloadMenuAction(); } : null, hasPath);
            AddDownloadMenuSeparator();
            if (canPause)
                AddDownloadMenuButton("M", "Пауза", () => { _downloads.Pause(id); AfterDownloadMenuAction(); });
            else if (canResume)
                AddDownloadMenuButton("▶", "Продолжить", () => { _downloads.Resume(id); AfterDownloadMenuAction(); });
            else
                AddDownloadMenuButton("M", "Пауза", null, false);
            AddDownloadMenuButton("↻", "Повторить", canRetry ? () => { _downloads.Retry(id); AfterDownloadMenuAction(); } : null, canRetry);
            if (isLive && it.State != "queued")
                AddDownloadMenuButton("×", "Отменить загрузку", () => { _downloads.Cancel(id); AfterDownloadMenuAction(); }, true, true);
            AddDownloadMenuSeparator();
            AddDownloadMenuButton("⧉", "Копировать ссылку", !string.IsNullOrWhiteSpace(it.Url) ? () => CopyDownloadUrl(id) : null, !string.IsNullOrWhiteSpace(it.Url));
            AddDownloadMenuButton("❐", "Копировать файл", fileReady ? () => CopyDownloadFile(id) : null, fileReady);
            AddDownloadMenuButton("✎", "Переименовать", canRename ? () => HandleDownloadRenameAction(id, "") : null, canRename);
            AddDownloadMenuButton("↗", "Открыть страницу-источник", RangeDownloadEngine.IsHttpUrl(it.SourceUrl) ? () => OpenDownloadSourceById(id) : null, RangeDownloadEngine.IsHttpUrl(it.SourceUrl));
            AddDownloadMenuSeparator();
            AddDownloadMenuButton("×", "Убрать из списка", () => { _downloads.Remove(id); AfterDownloadMenuAction(); });
            AddDownloadMenuButton("×", "Удалить файл", () =>
            {
                if (ConfirmDeleteDownloadFile(id)) HandleDownloadDeleteFileAction(id);
            }, true, true);

            // Не даём родительскому попапу закрыться от клика по вложенному меню.
            try { if (DownloadsPopup.IsOpen) DownloadsPopup.StaysOpen = true; } catch { }
            _downloadCtxPopup.PlacementTarget = anchor;
            _downloadCtxPopup.Placement = PlacementMode.MousePoint;
            _downloadCtxPopup.IsOpen = true;
        }
        catch (Exception ex)
        {
            App.Log("DOWNLOAD CONTEXT MENU: " + ex.Message);
            try { if (DownloadsPopup != null) DownloadsPopup.StaysOpen = false; } catch { }
        }
    }

    private void AfterDownloadMenuAction()
    {
        try
        {
            UpdateDownloadsUi();
            if (DownloadsPopup.IsOpen) RenderDownloadsPopup();
            _ = SyncInternalViewsAsync("downloads");
        }
        catch { }
    }

    // ───────────────────────────── уведомление о завершении ─────────────────────────────

    private void OnDownloadCompletedUi(DownloadItem item)
    {
        try
        {
            var t = _activeTab;
            var activeWeb = t != null && !t.IsClosed && t.CoreReady && !t.IsInternal && !t.IsNewTab;
            var size = FormatBytes(item.TotalBytes > 0 ? item.TotalBytes : item.BytesReceived);
            var msg = item.FileName + (size.Length > 0 ? " · " + size : "");
            if (activeWeb && IsActive)
            {
                ShowPageToast(t!, "Загрузка завершена: " + item.FileName);
                return;
            }
            ShowFeatureToast("Загрузка завершена", msg, () => _downloads.Open(item.Id, this), 6);
        }
        catch (Exception ex) { App.Log("DOWNLOAD COMPLETE UI: " + ex.Message); }
    }
}
