using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;
using Astra.Services;

namespace Astra;

/// <summary>
/// Оформленное контекстное меню страницы: перехватывает ContextMenuRequested у WebView2,
/// показывает меню в стиле ASTRA с русскими подписями, возвращает выбранный встроенный
/// пункт через SelectedCommandId и добавляет собственные действия (ссылки, поиск выделенного,
/// снимки, быстрые команды).
/// </summary>
public partial class MainWindow
{
    private sealed class PageContextEntry
    {
        public string Kind = "item"; // item | separator
        public string Glyph = "";
        public bool AccentGlyph;
        public string Text = "";
        public string Hint = "";
        public int CommandId = int.MinValue; // int.MinValue — собственное действие, иначе CommandId WebView2
        public Action? Action;
        public bool Enabled = true;
        public bool Checked;
    }

    private CoreWebView2Deferral? _pageCtxDeferral;
    private CoreWebView2ContextMenuRequestedEventArgs? _pageCtxArgs;
    private bool _pageCtxOpen;

    private void InitPageContextMenu()
    {
        if (PageContextPopup != null)
        {
            PageContextBorder.Focusable = true;
            PageContextBorder.FocusVisualStyle = null;
            PageContextPopup.Closed += PageContextPopup_Closed;
            PageContextBorder.PreviewKeyDown += PageContextBorder_PreviewKeyDown;
        }
    }

    private void PageContextPopup_Closed(object? sender, EventArgs e)
    {
        if (!_pageCtxOpen) return;
        _pageCtxOpen = false;
        CompletePageContext(-1);
    }

    private void PageContextBorder_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape) return;
        e.Handled = true;
        _pageCtxOpen = false;
        try { PageContextPopup.IsOpen = false; } catch { }
        CompletePageContext(-1);
    }

    private void CompletePageContext(int commandId)
    {
        var d = _pageCtxDeferral;
        var args = _pageCtxArgs;
        _pageCtxDeferral = null;
        _pageCtxArgs = null;
        if (args != null)
        {
            try { args.SelectedCommandId = commandId; } catch { }
        }
        if (d != null)
        {
            try { d.Complete(); } catch { }
        }
    }

    private void ChoosePageContext(int commandId, Action? action)
    {
        _pageCtxOpen = false;
        try { PageContextPopup.IsOpen = false; } catch { }
        CompletePageContext(action != null && commandId == int.MinValue ? -1 : commandId);
        try { FocusActiveContent(); } catch { }
        if (action != null)
        {
            Dispatcher.BeginInvoke(new Action(() =>
            {
                try { action(); }
                catch (Exception ex) { App.Log("PAGE CONTEXT ACTION: " + ex.Message); }
            }), DispatcherPriority.Input);
        }
    }

    private void OnPageContextMenuRequested(BrowserTab tab, CoreWebView2ContextMenuRequestedEventArgs e)
    {
        var deferral = e.GetDeferral();
        try
        {
            if (tab.IsClosed || !ReferenceEquals(tab, _activeTab))
            {
                deferral.Complete();
                return;
            }
            if (_pageCtxOpen)
            {
                _pageCtxOpen = false;
                try { PageContextPopup.IsOpen = false; } catch { }
                CompletePageContext(-1);
            }

            e.Handled = true;
            e.SelectedCommandId = -1;
            _pageCtxDeferral = deferral;
            _pageCtxArgs = e;
            _pageCtxOpen = true;
            _ = PrepareAndShowPageContextAsync(tab, e, deferral);
        }
        catch (Exception ex)
        {
            App.Log("PAGE CONTEXT: " + ex.Message);
            try
            {
                _pageCtxOpen = false;
                PageContextPopup.IsOpen = false;
            }
            catch { }
            if (ReferenceEquals(_pageCtxDeferral, deferral))
            {
                _pageCtxDeferral = null;
                _pageCtxArgs = null;
                try { deferral.Complete(); } catch { }
            }
        }
    }

    /// <summary>Забирает у страницы адрес картинки под курсором (WebView2 не отдаёт SourceUri для img).</summary>
    private async Task<string> ReadJsContextImageAsync(BrowserTab tab)
    {
        try
        {
            if (tab.IsClosed || !tab.CoreReady) return "";
            const string js = "(function(){try{var c=window.__astraCtxTarget;window.__astraCtxTarget=null;return c?JSON.stringify(c):'';}catch(_){return '';}})()";
            var raw = await tab.Core.ExecuteScriptAsync(js);
            if (string.IsNullOrEmpty(raw) || raw.Length <= 2) return "";
            var inner = JsonSerializer.Deserialize<string>(raw);
            if (string.IsNullOrWhiteSpace(inner)) return "";
            using var doc = JsonDocument.Parse(inner);
            if (doc.RootElement.TryGetProperty("img", out var im) && im.ValueKind == JsonValueKind.String)
            {
                var src = im.GetString() ?? "";
                return src.Length > 400000 ? "" : src;
            }
        }
        catch { }
        return "";
    }

    private async Task PrepareAndShowPageContextAsync(BrowserTab tab, CoreWebView2ContextMenuRequestedEventArgs e, CoreWebView2Deferral deferral)
    {
        string jsImg = "";
        try
        {
            jsImg = await ReadJsContextImageAsync(tab);
        }
        catch { }
        if (!ReferenceEquals(_pageCtxDeferral, deferral)) return;
        try
        {
            if (tab.IsClosed || !ReferenceEquals(tab, _activeTab))
            {
                _pageCtxOpen = false;
                CompletePageContext(-1);
                return;
            }
            ShowPageContextMenu(tab, e, jsImg);
        }
        catch (Exception ex)
        {
            App.Log("PAGE CONTEXT: " + ex.Message);
            _pageCtxOpen = false;
            try { PageContextPopup.IsOpen = false; } catch { }
            CompletePageContext(-1);
        }
    }

    private static string ContextShortcut(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "";
        var s = (raw ?? "").Trim();
        if (string.Equals(s, "CTRL, CTRL", StringComparison.OrdinalIgnoreCase)) return "";
        s = s.Replace("Стрелка влево", "←").Replace("Стрелка вправо", "→").Replace("Стрелка вверх", "↑").Replace("Стрелка вниз", "↓");
        s = s.Replace("Win+Точка", "Win+.").Replace("Win+точка", "Win+.");
        return s;
    }

    private static string CleanMenuLabel(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "";
        var s = (raw ?? "").Replace("&&", "\u0001").Replace("&", "").Replace("\u0001", "&").Trim();
        if (s.Length == 0) return "";
        return char.ToUpperInvariant(s[0]) + s[1..];
    }

    private static (string glyph, string text, bool accent) MapBuiltInContextItem(string? name, string? label)
    {
        var key = (name ?? "").Trim().ToLowerInvariant();
        var lab = CleanMenuLabel(label).ToLowerInvariant().TrimEnd('.', '…', ' ');
        var k = key.Length > 0 && key != "other" ? key : lab;
        switch (k)
        {
            case "back": case "назад": return ("←", "Назад", false);
            case "forward": case "вперед": case "вперёд": return ("→", "Вперёд", false);
            case "reload": case "обновить": return ("↻", "Обновить", false);
            case "saveas": case "сохранить как": return ("⤓", "Сохранить как…", false);
            case "print": case "печать": return ("⎙", "Печать…", false);
            case "viewpagesource": case "исходный код страницы": return ("‹›", "Исходный код страницы", false);
            case "inspect": case "inspectelement": case "проверить": case "проверить элемент": return ("◎", "Проверить элемент", false);
            case "share": case "поделиться": return ("⇪", "Поделиться", false);
            case "openlinkinnewwindow": case "открыть ссылку в новом окне": return ("↗", "Открыть ссылку в новом окне", false);
            case "openlinkinnewtab": case "открыть ссылку в новой вкладке": return ("↗", "Открыть ссылку в новой вкладке", false);
            case "openlinkinprivatewindow": case "openlinkininprivatewindow": case "открыть в приватной вкладке": return ("◐", "Открыть в приватной вкладке", false);
            case "savelinkas": case "сохранить ссылку как": return ("⤓", "Сохранить ссылку как…", false);
            case "copylinklocation": case "копировать ссылку": return ("⧉", "Копировать адрес ссылки", false);
            case "copylinktohighlight": case "копировать ссылку на фрагмент": case "копировать ссылку на выделенный фрагмент": return ("⧉", "Копировать ссылку на фрагмент", false);
            case "saveimageas": case "сохранить изображение как": return ("⤓", "Сохранить изображение как…", false);
            case "copyimage": case "копировать изображение": return ("❐", "Копировать изображение", false);
            case "copyimagelocation": case "копировать ссылку на изображение": case "копировать адрес изображения": return ("⧉", "Копировать адрес изображения", false);
            case "magnifyimage": case "увеличить изображение": return ("⊕", "Увеличить изображение", false);
            case "copy": case "копировать": return ("❐", "Копировать", false);
            case "cut": case "вырезать": return ("✂", "Вырезать", false);
            case "paste": case "вставить": return ("⇩", "Вставить", false);
            case "pasteandmatchstyle": case "вставить как обычный текст": return ("⇩", "Вставить как обычный текст", false);
            case "pasteandsearch": case "вставить и найти": return ("⌕", "Вставить и найти", false);
            case "pasteandgo": case "вставить и перейти": return ("→", "Вставить и перейти", false);
            case "selectall": case "выбрать все": case "выделить всё": case "выделить все": return ("▭", "Выделить всё", false);
            case "undo": case "отменить": return ("↺", "Отменить", false);
            case "redo": case "вернуть": case "повторить": return ("↻", "Повторить", false);
            case "emoji": case "эмодзи": return ("☺", "Эмодзи", false);
            case "addtospellcheckdictionary": case "добавить в словарь": return ("+", "Добавить в словарь", false);
            case "createqrcodeforthispage": case "create qr code for this page": case "создать qr-код для этой страницы": return ("▩", "QR-код страницы", false);
            case "translate": case "перевести": case "перевести страницу": return ("⇄", "Перевести страницу", false);
            case "импорт паролей": return ("⚿", "Импорт паролей", false);
            case "голосовой ввод": return ("◉", "Голосовой ввод", false);
            case "показать исходный код страницы": return ("‹›", "Исходный код страницы", false);
            case "просмотреть код": return ("◎", "Просмотреть код", false);
        }
        var text = CleanMenuLabel(label);
        if (text.Length == 0) return ("", "", false);
        return ("", text, false);
    }

    private void AddPageCtxSeparator(List<PageContextEntry> entries)
    {
        if (entries.Count == 0 || entries[^1].Kind == "separator") return;
        entries.Add(new PageContextEntry { Kind = "separator" });
    }

    private static bool IsCheckableOnly(IList<CoreWebView2ContextMenuItem>? items)
    {
        if (items == null || items.Count == 0) return false;
        foreach (var c in items)
        {
            if (c == null) continue;
            if (c.Kind != CoreWebView2ContextMenuItemKind.CheckBox && c.Kind != CoreWebView2ContextMenuItemKind.Radio) return false;
        }
        return true;
    }

    private const double PageContextWidth = 292;

    private void AddPageCtxBuiltIns(IEnumerable<CoreWebView2ContextMenuItem> items, List<PageContextEntry> entries, bool hasOwnLink, bool hasOwnImage)
    {
        foreach (var it in items)
        {
            if (it == null) continue;
            if (it.Kind == CoreWebView2ContextMenuItemKind.Separator)
            {
                AddPageCtxSeparator(entries);
                continue;
            }
            if (it.Kind == CoreWebView2ContextMenuItemKind.Submenu)
            {
                if (it.Children == null || it.Children.Count == 0) continue;
                // Подменю вроде «Направление письма» (радиокнопки) не нужно в меню ASTRA.
                if (IsCheckableOnly(it.Children)) continue;
                AddPageCtxSeparator(entries);
                AddPageCtxBuiltIns(it.Children, entries, hasOwnLink, hasOwnImage);
                continue;
            }
            var rawName = (it.Name ?? "").Trim().ToLowerInvariant();
            // Дубли собственных действий ASTRA не показываем.
            if (hasOwnLink && (rawName == "copylinklocation" || rawName == "savelinkas")) continue;
            if (hasOwnImage && (rawName == "copyimagelocation" || rawName == "saveimageas")) continue;
            var mapped = MapBuiltInContextItem(it.Name, it.Label);
            entries.Add(new PageContextEntry
            {
                Glyph = mapped.glyph,
                AccentGlyph = mapped.accent,
                Text = mapped.text,
                Hint = ContextShortcut(it.ShortcutKeyDescription),
                CommandId = it.CommandId,
                Enabled = it.IsEnabled,
                Checked = it.IsChecked
            });
        }
    }

    private void ShowPageContextMenu(BrowserTab tab, CoreWebView2ContextMenuRequestedEventArgs e, string jsImg)
    {
        if (PageContextPanel == null || PageContextPopup == null)
        {
            CompletePageContext(-1);
            return;
        }
        var target = e.ContextMenuTarget;
        var entries = new List<PageContextEntry>();

        // ── собственные действия над ссылкой ──
        var linkUri = target.HasLinkUri && !string.IsNullOrWhiteSpace(target.LinkUri) ? target.LinkUri!.Trim() : "";
        if (linkUri.Length > 0)
        {
            var url = linkUri;
            entries.Add(new PageContextEntry
            {
                Glyph = "↗", AccentGlyph = true, Text = "Открыть в новой вкладке", Hint = "ASTRA",
                Action = () => OpenTabFrom(tab, url)
            });
            if (_featuresReady && _featureFlags.Peek && IsFeatureTabWeb(tab))
                entries.Add(new PageContextEntry
                {
                    Glyph = "◉", AccentGlyph = true, Text = "Подглядеть ссылку", Hint = "Shift+клик",
                    Action = () => OpenPeek(tab, url)
                });
            entries.Add(new PageContextEntry
            {
                Glyph = "◐", AccentGlyph = true, Text = "Открыть в приватной вкладке",
                Action = () => _ = CreateTabAsync(url, activate: true, isPrivate: true)
            });
            entries.Add(new PageContextEntry
            {
                Glyph = "⤓", AccentGlyph = true, Text = "Скачать",
                Action = () => _ = StartContextDownloadAsync(tab, url, saveAs: false)
            });
            entries.Add(new PageContextEntry
            {
                Glyph = "⤓", AccentGlyph = true, Text = "Скачать как…",
                Action = () => _ = StartContextDownloadAsync(tab, url, saveAs: true)
            });
            entries.Add(new PageContextEntry
            {
                Glyph = "⧉", AccentGlyph = true, Text = "Копировать ссылку",
                Action = () => CopyTextToClipboard(url, tab, null)
            });
            var clean = CleanTrackingUrl(url);
            entries.Add(new PageContextEntry
            {
                Glyph = "✂", AccentGlyph = true, Text = "Копировать без трекинга",
                Hint = clean != url ? "очищено" : "",
                Action = () => CopyTextToClipboard(clean, tab, clean != url ? "Ссылка очищена от трекинга" : null)
            });
        }

        // ── собственные действия над изображением ──
        var ownImage = false;
        if (target.Kind == CoreWebView2ContextMenuTargetKind.Image)
        {
            var src = target.HasSourceUri && !string.IsNullOrWhiteSpace(target.SourceUri) ? target.SourceUri!.Trim() : jsImg;
            if (src.Length > 0 && !string.Equals(src, linkUri, StringComparison.Ordinal))
            {
                ownImage = true;
                AddPageCtxSeparator(entries);
                entries.Add(new PageContextEntry
                {
                    Glyph = "⤓", AccentGlyph = true, Text = "Скачать",
                    Action = () => _ = StartContextDownloadAsync(tab, src, saveAs: false)
                });
                entries.Add(new PageContextEntry
                {
                    Glyph = "⤓", AccentGlyph = true, Text = "Скачать как…",
                    Action = () => _ = StartContextDownloadAsync(tab, src, saveAs: true)
                });
                entries.Add(new PageContextEntry
                {
                    Glyph = "▣", AccentGlyph = true, Text = "Открыть изображение в новой вкладке",
                    Action = () => OpenTabFrom(tab, src)
                });
                entries.Add(new PageContextEntry
                {
                    Glyph = "⧉", AccentGlyph = true, Text = "Копировать ссылку",
                    Action = () => CopyTextToClipboard(src, tab, null)
                });
            }
        }

        // ── поиск выделенного текста ──
        var selection = target.HasSelection ? (target.SelectionText ?? "").Trim() : "";
        if (selection.Length > 0)
        {
            var q = selection.Length > 256 ? selection[..256] : selection;
            var oneLine = q.Replace('\n', ' ').Replace('\r', ' ').Trim();
            while (oneLine.Contains("  ")) oneLine = oneLine.Replace("  ", " ");
            var shortQ = oneLine.Length > 26 ? oneLine[..25].TrimEnd() + "…" : oneLine;
            if (entries.Count > 0) AddPageCtxSeparator(entries);
            entries.Add(new PageContextEntry
            {
                Glyph = "⌕", AccentGlyph = true, Text = "Искать «" + shortQ + "»", Hint = QuickEngineName(_settings.Engine) + " ↗",
                Action = () => _ = CreateTabAsync(SearchEngines.SearchUrl(_settings.Engine, q), activate: true)
            });
            if (Uri.TryCreate(q, UriKind.Absolute, out var selUri) && (selUri.Scheme == Uri.UriSchemeHttp || selUri.Scheme == Uri.UriSchemeHttps))
            {
                var url = selUri.AbsoluteUri;
                entries.Add(new PageContextEntry
                {
                    Glyph = "↗", AccentGlyph = true, Text = "Открыть ссылку из выделения",
                    Action = () => OpenTabFrom(tab, url)
                });
            }
        }

        // ── встроенные пункты WebView2 ──
        var builtins = new List<PageContextEntry>();
        AddPageCtxBuiltIns(e.MenuItems, builtins, linkUri.Length > 0, ownImage);
        if (builtins.Count > 0)
        {
            AddPageCtxSeparator(entries);
            foreach (var b in builtins)
            {
                if (b.Kind == "separator") AddPageCtxSeparator(entries);
                else entries.Add(b);
            }
        }

        // ── инструменты ASTRA ──
        AddPageCtxSeparator(entries);
        entries.Add(new PageContextEntry { Glyph = "⬚", AccentGlyph = true, Text = "Снимок области", Hint = "Ctrl+Shift+4", Action = StartRegionScreenshot });
        entries.Add(new PageContextEntry { Glyph = "▣", AccentGlyph = true, Text = "Снимок страницы", Hint = "Ctrl+Shift+S", Action = () => _ = CapturePageScreenshotAsync() });
        entries.Add(new PageContextEntry { Glyph = "⎙", AccentGlyph = true, Text = "Сохранить в PDF", Action = () => _ = SavePagePdfAsync() });
        entries.Add(new PageContextEntry { Glyph = "›_", AccentGlyph = true, Text = "Быстрые команды", Hint = "F2", Action = OpenQuickCommands });
        if (_featuresReady && _featureFlags.Sticker && IsFeatureTabWeb(tab))
        {
            var hasSticker = StickerHasNote(tab);
            entries.Add(new PageContextEntry
            {
                Glyph = "✎", AccentGlyph = true, Text = hasSticker ? "Открыть стикер" : "Добавить стикер", Hint = "заметка",
                Action = () => OpenStickerForTab(tab)
            });
        }
        if (_featuresReady && _featureFlags.Eraser && IsFeatureTabWeb(tab))
        {
            entries.Add(new PageContextEntry
            {
                Glyph = "⌫", AccentGlyph = true, Text = "Стереть элемент", Hint = "ластик",
                Action = () => StartEraserPickForTab(tab)
            });
            var eraserCount = EraserRuleCountForTab(tab);
            if (eraserCount > 0)
                entries.Add(new PageContextEntry
                {
                    Glyph = "↺", AccentGlyph = true, Text = "Вернуть скрытые элементы (" + eraserCount + ")",
                    Action = () => ClearEraserRulesForSite(tab)
                });
        }
        if (_featuresReady && _featureFlags.ChangeRadar && IsFeatureTabWeb(tab))
            entries.Add(new PageContextEntry { Glyph = "◈", AccentGlyph = true, Text = "Следить за блоком", Hint = "радар", Action = () => StartRadarPickForTab(tab, _radarPickInterval, false) });

        // убираем висячие разделители
        while (entries.Count > 0 && entries[^1].Kind == "separator") entries.RemoveAt(entries.Count - 1);
        if (entries.Count == 0)
        {
            CompletePageContext(-1);
            return;
        }

        PageContextPanel.Children.Clear();
        foreach (var en in entries)
        {
            if (en.Kind == "separator")
            {
                var sep = new Border { Height = 1, Margin = new Thickness(8, 4, 8, 4) };
                sep.SetResourceReference(Border.BackgroundProperty, "ChromeBorder");
                PageContextPanel.Children.Add(sep);
                continue;
            }
            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(24) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var glyph = new TextBlock
            {
                Text = en.Checked ? "✓" : en.Glyph,
                FontSize = 12.5,
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            glyph.SetResourceReference(TextBlock.ForegroundProperty, en.Checked || en.AccentGlyph ? "AccentInkBrush" : "MutedBrush");
            Grid.SetColumn(glyph, 0);
            grid.Children.Add(glyph);

            var text = new TextBlock
            {
                Text = en.Text,
                FontSize = 12.5,
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            text.SetResourceReference(TextBlock.ForegroundProperty, "TextBrush");
            Grid.SetColumn(text, 1);
            grid.Children.Add(text);

            if (!string.IsNullOrWhiteSpace(en.Hint))
            {
                var hint = new TextBlock
                {
                    Text = en.Hint,
                    FontSize = 10.5,
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(10, 0, 0, 0),
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    MaxWidth = 96
                };
                hint.SetResourceReference(TextBlock.ForegroundProperty, en.AccentGlyph ? "AccentInkBrush" : "MutedBrush");
                Grid.SetColumn(hint, 2);
                grid.Children.Add(hint);
            }

            var btn = new Button
            {
                Style = (Style)FindResource("MenuItemStyle"),
                Height = 32,
                IsEnabled = en.Enabled,
                Content = grid
            };
            if (en.Text.Length > 26) btn.ToolTip = en.Text;
            var cmd = en.CommandId;
            var action = en.Action;
            btn.Click += (_, args) =>
            {
                args.Handled = true;
                ChoosePageContext(cmd, action);
            };
            PageContextPanel.Children.Add(btn);
        }

        // Позиционируем у курсора/точки вызова, не выходя за пределы вкладки.
        PageContextBorder.Measure(new Size(PageContextWidth, double.PositiveInfinity));
        var popupW = PageContextWidth + 6;
        var popupH = Math.Min(480, PageContextBorder.DesiredSize.Height + 6);
        var vw = Math.Max(1, tab.View.ActualWidth);
        var vh = Math.Max(1, tab.View.ActualHeight);
        double x = e.Location.X + 2, y = e.Location.Y + 2;
        if (x + popupW > vw) x = Math.Max(2, vw - popupW);
        if (y + popupH > vh) y = Math.Max(2, vh - popupH);
        PageContextPopup.PlacementTarget = tab.View;
        PageContextPopup.Placement = PlacementMode.Relative;
        PageContextPopup.HorizontalOffset = x;
        PageContextPopup.VerticalOffset = y;
        PageContextPopup.IsOpen = true;
        try { PageContextBorder.Focus(); } catch { }
    }

    private void CopyTextToClipboard(string text, BrowserTab tab, string? toast)
    {
        try
        {
            Clipboard.SetText(text ?? "");
            if (!string.IsNullOrEmpty(toast) && !tab.IsClosed && ReferenceEquals(tab, _activeTab))
                ShowPageToast(tab, toast);
        }
        catch (Exception ex)
        {
            App.Log("COPY TEXT: " + ex.Message);
        }
    }
}
