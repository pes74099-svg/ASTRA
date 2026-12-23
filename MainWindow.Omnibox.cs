using System.Globalization;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Astra.Services;

namespace Astra;

/// <summary>
/// Умная адресная строка (омнибокс): подсказки из открытых вкладок, истории и закладок,
/// переход по адресу, поиск, встроенный калькулятор и строчное автодополнение при наборе.
/// </summary>
public partial class MainWindow
{
    private sealed class OmniboxItem
    {
        public string Kind { get; init; } = "";
        public string Glyph { get; init; } = "";
        public string Title { get; init; } = "";
        public string Subtitle { get; init; } = "";
        public string Hint { get; init; } = "";
        public string Url { get; init; } = "";
        public string CalcResult { get; init; } = "";
        public BrowserTab? Tab { get; init; }
    }

    private readonly List<OmniboxItem> _omniboxItems = new();
    private int _omniboxIndex = -1;
    private bool _omniboxHasSelection;
    private bool _omniboxInlineActive;
    private bool _omniboxSuppressText;
    private bool _omniboxTypingPending;

    private static readonly Regex CalcDateRegex = new(@"^\d{4}-\d{1,2}-\d{1,2}$", RegexOptions.Compiled);
    private static readonly Regex CalcPhoneRegex = new(@"^\+\d[\d\s\-()]{6,}$", RegexOptions.Compiled);

    private void InitOmnibox()
    {
        Deactivated += (_, _) => CloseOmnibox();
        if (AddressBox != null)
        {
            AddressBox.PreviewTextInput += AddressBox_PreviewTextInput;
            // Стрелки вверх/вниз TextBox обрабатывает собственным обработчиком ещё до KeyDown,
            // поэтому навигацию по списку омнибокса перехватываем на туннельной стадии.
            AddressBox.PreviewKeyDown += AddressBox_PreviewKeyDown;
        }
    }

    private void AddressBox_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        HandleOmniboxKeyDown(e);
    }

    private void AddressBox_PreviewTextInput(object sender, TextCompositionEventArgs e)
    {
        _omniboxTypingPending = true;
        // Если ввод почему-то не привёл к TextChanged, сбрасываем флаг после обработки события.
        Dispatcher.BeginInvoke(new Action(() => _omniboxTypingPending = false),
            System.Windows.Threading.DispatcherPriority.Background);
    }

    private void CloseOmnibox()
    {
        _omniboxIndex = -1;
        _omniboxHasSelection = false;
        _omniboxInlineActive = false;
        _omniboxItems.Clear();
        if (OmniboxList != null) OmniboxList.Children.Clear();
        if (OmniboxPopup != null && OmniboxPopup.IsOpen) OmniboxPopup.IsOpen = false;
    }

    /// <summary>Вызывается при получении адресной строкой фокуса: показываем рекомендации по умолчанию.</summary>
    private void OnOmniboxGotFocus()
    {
        if (AddressBox == null) return;
        _omniboxItems.Clear();
        AddDefaultOmniboxItems(_omniboxItems);
        _omniboxIndex = -1;
        _omniboxHasSelection = false;
        _omniboxInlineActive = false;
        PresentOmnibox();
    }

    /// <summary>Вызывается из AddressBox_TextChanged. При наборе дополняет ввод строчно (только ввод с клавиатуры).</summary>
    private void OnOmniboxTextChanged(TextChangedEventArgs e)
    {
        if (_omniboxSuppressText || !_addressEditing || AddressBox == null) return;

        var typedByKeyboard = _omniboxTypingPending;
        _omniboxTypingPending = false;
        _omniboxInlineActive = false;
        var typed = AddressBox.Text ?? "";
        var query = typed;
        if (typedByKeyboard && typed.Length > 0 && TryInlineAutocomplete(typed, out var completed))
        {
            _omniboxSuppressText = true;
            try
            {
                AddressBox.Text = completed;
                AddressBox.Select(typed.Length, completed.Length - typed.Length);
            }
            finally
            {
                _omniboxSuppressText = false;
            }
            _omniboxInlineActive = true;
            query = completed;
        }

        FillOmniboxForQuery(query);
    }

    /// <summary>Клавиши омнибокса. Возвращает true, если событие обработано.</summary>
    private bool HandleOmniboxKeyDown(KeyEventArgs e)
    {
        var popupOpen = OmniboxPopup != null && OmniboxPopup.IsOpen;
        if (e.Key == Key.Escape)
        {
            if (!popupOpen) return false;
            e.Handled = true;
            CloseOmnibox();
            CollapseAddressSelectionToEnd();
            return true;
        }

        if (popupOpen && _omniboxItems.Count > 0)
        {
            if (e.Key == Key.Down)
            {
                e.Handled = true;
                ClearInlineSelection();
                MoveOmniboxSelection(1);
                return true;
            }
            if (e.Key == Key.Up)
            {
                e.Handled = true;
                ClearInlineSelection();
                MoveOmniboxSelection(-1);
                return true;
            }
            if (e.Key == Key.Tab)
            {
                e.Handled = true;
                if (_omniboxInlineActive)
                {
                    ClearInlineSelection();
                }
                else
                {
                    MoveOmniboxSelection(1);
                }
                return true;
            }
            if (e.Key == Key.Enter)
            {
                if (_omniboxHasSelection && _omniboxIndex >= 0 && _omniboxIndex < _omniboxItems.Count)
                {
                    e.Handled = true;
                    ExecuteOmniboxItem(_omniboxItems[_omniboxIndex]);
                    return true;
                }
                CloseOmnibox();
                return false;
            }
        }
        return false;
    }

    private void FillOmniboxForQuery(string? query)
    {
        var raw = (query ?? "").Trim();
        _omniboxItems.Clear();
        if (raw.Length == 0)
        {
            AddDefaultOmniboxItems(_omniboxItems);
            _omniboxIndex = -1;
            _omniboxHasSelection = false;
        }
        else
        {
            AddQueryOmniboxItems(raw, _omniboxItems);
            _omniboxIndex = _omniboxItems.Count > 0 ? 0 : -1;
            _omniboxHasSelection = _omniboxItems.Count > 0;
            // В журнал не пишем сам запрос (приватность) — только длину и состав подсказок.
            App.Log("OMNIBOX qlen=" + raw.Length + " items=" + _omniboxItems.Count + " kinds=" + string.Join(",", _omniboxItems.Select(i => i.Kind)));
        }
        PresentOmnibox();
    }

    private void AddDefaultOmniboxItems(List<OmniboxItem> items)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        var tabCount = 0;
        foreach (var t in _tabs)
        {
            if (t.IsClosed || ReferenceEquals(t, _activeTab)) continue;
            var disp = AddressResolver.DisplayUrl(t.Url);
            if (!string.IsNullOrWhiteSpace(t.Url)) seen.Add(t.Url);
            items.Add(new OmniboxItem
            {
                Kind = "tab",
                Glyph = FallbackGlyph(t),
                Title = string.IsNullOrWhiteSpace(t.Title) ? "Новая вкладка" : t.Title,
                Subtitle = disp.Length > 0 ? disp : (t.IsNewTab ? AddressResolver.NewTabDisplay : "Вкладка"),
                Hint = "вкладка",
                Tab = t
            });
            if (++tabCount >= 5) break;
        }

        var historyCount = 0;
        try
        {
            foreach (var h in HistoryStore.Recent(240))
            {
                if (string.IsNullOrWhiteSpace(h.Url) || seen.Contains(h.Url)) continue;
                seen.Add(h.Url);
                items.Add(new OmniboxItem
                {
                    Kind = "history",
                    Glyph = "↺",
                    Title = string.IsNullOrWhiteSpace(h.Title) ? HostOf(h.Url) : h.Title,
                    Subtitle = AddressResolver.DisplayUrl(h.Url),
                    Hint = "история",
                    Url = h.Url
                });
                if (++historyCount >= 5) break;
            }
        }
        catch { }

        var bookmarkCount = 0;
        try
        {
            foreach (var b in BookmarksStore.All().AsEnumerable().Reverse())
            {
                if (string.IsNullOrWhiteSpace(b.Url) || seen.Contains(b.Url)) continue;
                seen.Add(b.Url);
                items.Add(new OmniboxItem
                {
                    Kind = "bookmark",
                    Glyph = "★",
                    Title = string.IsNullOrWhiteSpace(b.Title) ? HostOf(b.Url) : b.Title,
                    Subtitle = AddressResolver.DisplayUrl(b.Url),
                    Hint = "закладка",
                    Url = b.Url
                });
                if (++bookmarkCount >= 5) break;
            }
        }
        catch { }
    }

    private void AddQueryOmniboxItems(string raw, List<OmniboxItem> items)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        if (TryEvaluateCalculator(raw, out var calcResult))
        {
            items.Add(new OmniboxItem
            {
                Kind = "calc",
                Glyph = "=",
                Title = "= " + calcResult,
                Subtitle = "Скопировать результат в буфер обмена · Enter",
                Hint = "калькулятор",
                CalcResult = calcResult
            });
        }

        string? resolved = null;
        try { resolved = AddressResolver.Resolve(raw, _settings.Engine, NewTabUrl(), _settings.CustomSearchEngines); } catch { }
        var searchUrl = SearchEngines.SearchUrl(_settings.Engine, raw, _settings.CustomSearchEngines);
        var isSearch = resolved != null && string.Equals(resolved, searchUrl, StringComparison.OrdinalIgnoreCase);

        if (resolved != null && !isSearch)
        {
            var disp = AddressResolver.DisplayUrl(resolved);
            if (disp.Length == 0) disp = resolved;
            items.Add(new OmniboxItem
            {
                Kind = "navigate",
                Glyph = "→",
                Title = "Перейти: " + disp,
                Subtitle = "Открыть адрес в текущей вкладке",
                Hint = "перейти",
                Url = resolved
            });
            seen.Add(resolved);
        }

        items.Add(new OmniboxItem
        {
            Kind = "search",
            Glyph = "⌕",
            Title = "Искать: " + Shorten(raw, 72),
            Subtitle = "Поиск · " + EngineTitle(_settings.Engine),
            Hint = "поиск",
            Url = searchUrl
        });

        var terms = raw.ToLowerInvariant().Split(' ', StringSplitOptions.RemoveEmptyEntries);

        var tabMatches = new List<OmniboxItem>();
        foreach (var t in _tabs)
        {
            if (t.IsClosed || ReferenceEquals(t, _activeTab)) continue;
            if (string.IsNullOrWhiteSpace(t.Url) || seen.Contains(t.Url)) continue;
            if (!OmniboxMatches(terms, t.Title + " " + AddressResolver.DisplayUrl(t.Url) + " " + t.Url)) continue;
            seen.Add(t.Url);
            var disp = AddressResolver.DisplayUrl(t.Url);
            tabMatches.Add(new OmniboxItem
            {
                Kind = "tab",
                Glyph = FallbackGlyph(t),
                Title = string.IsNullOrWhiteSpace(t.Title) ? "Новая вкладка" : t.Title,
                Subtitle = disp.Length > 0 ? disp : "Вкладка",
                Hint = "вкладка",
                Tab = t
            });
            if (tabMatches.Count >= 4) break;
        }
        items.AddRange(tabMatches);

        // История и закладки: собираем все совпадения и сортируем по релевантности
        // (совпадение в начале заголовка/домена важнее случайного вхождения), при равенстве — свежие выше.
        var historyMatches = new List<(int Score, int Order, OmniboxItem Item)>();
        try
        {
            var order = 0;
            foreach (var h in HistoryStore.Recent(320))
            {
                order++;
                if (string.IsNullOrWhiteSpace(h.Url) || seen.Contains(h.Url)) continue;
                var disp = AddressResolver.DisplayUrl(h.Url);
                var titleText = string.IsNullOrWhiteSpace(h.Title) ? HostOf(h.Url) : h.Title;
                if (!OmniboxMatches(terms, titleText + " " + disp + " " + h.Url)) continue;
                seen.Add(h.Url);
                historyMatches.Add((OmniboxScore(terms, titleText, h.Url, disp), order, new OmniboxItem
                {
                    Kind = "history",
                    Glyph = "↺",
                    Title = titleText,
                    Subtitle = disp,
                    Hint = "история",
                    Url = h.Url
                }));
            }
        }
        catch { }
        items.AddRange(historyMatches
            .OrderByDescending(x => x.Score)
            .ThenBy(x => x.Order)
            .Take(5)
            .Select(x => x.Item));

        var bookmarkMatches = new List<(int Score, int Order, OmniboxItem Item)>();
        try
        {
            var order = 0;
            foreach (var b in BookmarksStore.All().AsEnumerable().Reverse())
            {
                order++;
                if (string.IsNullOrWhiteSpace(b.Url) || seen.Contains(b.Url)) continue;
                var disp = AddressResolver.DisplayUrl(b.Url);
                var titleText = string.IsNullOrWhiteSpace(b.Title) ? HostOf(b.Url) : b.Title;
                if (!OmniboxMatches(terms, titleText + " " + disp + " " + b.Url)) continue;
                seen.Add(b.Url);
                bookmarkMatches.Add((OmniboxScore(terms, titleText, b.Url, disp), order, new OmniboxItem
                {
                    Kind = "bookmark",
                    Glyph = "★",
                    Title = titleText,
                    Subtitle = disp,
                    Hint = "закладка",
                    Url = b.Url
                }));
            }
        }
        catch { }
        items.AddRange(bookmarkMatches
            .OrderByDescending(x => x.Score)
            .ThenBy(x => x.Order)
            .Take(4)
            .Select(x => x.Item));
    }

    /// <summary>Релевантность подсказки: чем раньше совпадение в заголовке/домене, тем выше балл.</summary>
    private static int OmniboxScore(string[] terms, string title, string url, string display)
    {
        var t = (title ?? "").ToLowerInvariant();
        var u = (url ?? "").ToLowerInvariant();
        var d = (display ?? "").ToLowerInvariant();
        var score = 0;
        foreach (var term in terms)
        {
            if (t.StartsWith(term, StringComparison.Ordinal)) score += 40;
            else if (t.Contains(" " + term, StringComparison.Ordinal)) score += 28;
            else if (t.Contains(term, StringComparison.Ordinal)) score += 14;
            if (d.StartsWith(term, StringComparison.Ordinal)) score += 30;
            else if (d.Contains(term, StringComparison.Ordinal)) score += 10;
            else if (u.Contains(term, StringComparison.Ordinal)) score += 4;
        }
        return score;
    }

    private static bool OmniboxMatches(string[] terms, string haystack)
    {
        if (terms.Length == 0) return true;
        var hay = (haystack ?? "").ToLowerInvariant();
        foreach (var term in terms)
            if (!hay.Contains(term, StringComparison.Ordinal)) return false;
        return true;
    }

    private static string EngineTitle(string engine) => engine switch
    {
        "google" => "Google",
        "ddg" => "DuckDuckGo",
        _ => "Яндекс"
    };

    private static string Shorten(string text, int max)
    {
        if (text.Length <= max) return text;
        return text[..Math.Max(1, max - 1)] + "…";
    }

    private void PresentOmnibox()
    {
        if (OmniboxPopup == null || OmniboxList == null || OmniboxPanel == null || AddressBorder == null || AddressBox == null) return;
        if (_omniboxItems.Count == 0)
        {
            CloseOmnibox();
            return;
        }
        var width = AddressBorder.ActualWidth;
        if (width > 120) OmniboxPanel.Width = width;
        RenderOmniboxList();
        if (!AddressBox.IsKeyboardFocusWithin)
        {
            CloseOmnibox();
            return;
        }
        if (!OmniboxPopup.IsOpen) OmniboxPopup.IsOpen = true;
    }

    private void RenderOmniboxList()
    {
        if (OmniboxList == null) return;
        OmniboxList.Children.Clear();
        for (var i = 0; i < _omniboxItems.Count; i++)
        {
            var item = _omniboxItems[i];
            var idx = i;
            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(26) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var glyph = new TextBlock
            {
                Text = item.Glyph,
                FontSize = 13,
                Width = 22,
                TextAlignment = TextAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            var accent = item.Kind is "calc" or "navigate" or "search" or "tab";
            glyph.SetResourceReference(TextBlock.ForegroundProperty, accent ? "AccentInkBrush" : "MutedBrush");
            Grid.SetColumn(glyph, 0);
            grid.Children.Add(glyph);

            var texts = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            var title = new TextBlock
            {
                Text = item.Title,
                FontSize = 12.5,
                FontWeight = item.Kind == "calc" ? FontWeights.SemiBold : FontWeights.Normal,
                TextTrimming = TextTrimming.CharacterEllipsis,
                TextWrapping = TextWrapping.NoWrap
            };
            title.SetResourceReference(TextBlock.ForegroundProperty, "TextBrush");
            texts.Children.Add(title);
            if (!string.IsNullOrWhiteSpace(item.Subtitle))
            {
                var sub = new TextBlock
                {
                    Text = item.Subtitle,
                    FontSize = 10.5,
                    Margin = new Thickness(0, 1, 0, 0),
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    TextWrapping = TextWrapping.NoWrap
                };
                sub.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush");
                texts.Children.Add(sub);
            }
            Grid.SetColumn(texts, 1);
            grid.Children.Add(texts);

            var hint = new TextBlock
            {
                Text = item.Hint,
                FontSize = 10.5,
                Margin = new Thickness(10, 0, 4, 0),
                VerticalAlignment = VerticalAlignment.Center
            };
            hint.SetResourceReference(TextBlock.ForegroundProperty, "FaintBrush");
            Grid.SetColumn(hint, 2);
            grid.Children.Add(hint);

            var row = new Border
            {
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(6, 7, 6, 7),
                Margin = new Thickness(0, 1, 0, 1),
                BorderThickness = new Thickness(1),
                BorderBrush = Brushes.Transparent,
                Background = Brushes.Transparent,
                Cursor = Cursors.Hand,
                Focusable = false,
                Tag = idx,
                Child = grid
            };
            row.PreviewMouseLeftButtonDown += (_, e) =>
            {
                e.Handled = true;
                if (idx >= 0 && idx < _omniboxItems.Count) ExecuteOmniboxItem(_omniboxItems[idx]);
            };
            row.MouseEnter += (_, _) =>
            {
                if (idx == _omniboxIndex && _omniboxHasSelection) return;
                _omniboxIndex = idx;
                _omniboxHasSelection = true;
                UpdateOmniboxHighlight();
            };
            OmniboxList.Children.Add(row);
        }
        UpdateOmniboxHighlight();
    }

    private void UpdateOmniboxHighlight()
    {
        if (OmniboxList == null) return;
        foreach (var child in OmniboxList.Children)
        {
            if (child is not Border row || row.Tag is not int idx) continue;
            if (_omniboxHasSelection && idx == _omniboxIndex)
            {
                row.SetResourceReference(Border.BackgroundProperty, "HoverBrush");
                row.SetResourceReference(Border.BorderBrushProperty, "ChromeBorder");
            }
            else
            {
                row.Background = Brushes.Transparent;
                row.BorderBrush = Brushes.Transparent;
            }
        }
        if (_omniboxHasSelection && _omniboxIndex >= 0 && _omniboxIndex < OmniboxList.Children.Count &&
            OmniboxList.Children[_omniboxIndex] is FrameworkElement fe)
        {
            try { fe.BringIntoView(); } catch { }
        }
    }

    private void MoveOmniboxSelection(int delta)
    {
        var count = _omniboxItems.Count;
        if (count == 0) return;
        if (!_omniboxHasSelection || _omniboxIndex < 0 || _omniboxIndex >= count)
            _omniboxIndex = delta > 0 ? 0 : count - 1;
        else
            _omniboxIndex = ((_omniboxIndex + delta) % count + count) % count;
        _omniboxHasSelection = true;
        UpdateOmniboxHighlight();
    }

    private void ClearInlineSelection()
    {
        if (!_omniboxInlineActive) return;
        _omniboxInlineActive = false;
        if (AddressBox == null) return;
        AddressBox.SelectionStart = AddressBox.Text.Length;
        AddressBox.SelectionLength = 0;
        AddressBox.CaretIndex = AddressBox.Text.Length;
    }

    private void CollapseAddressSelectionToEnd()
    {
        if (AddressBox == null) return;
        _omniboxInlineActive = false;
        AddressBox.SelectionStart = AddressBox.Text.Length;
        AddressBox.SelectionLength = 0;
        AddressBox.CaretIndex = AddressBox.Text.Length;
    }

    private void ExecuteOmniboxItem(OmniboxItem item)
    {
        switch (item.Kind)
        {
            case "calc":
                CopyOmniboxCalcResult(item.CalcResult);
                return;
            case "tab":
                if (item.Tab != null && !item.Tab.IsClosed)
                {
                    _addressEditing = false;
                    CloseOmnibox();
                    SetActiveTab(item.Tab, true);
                    // Фокус остаётся в адресной строке (клик по строке подсказки его не забирает),
                    // поэтому после переключения вкладки явно передаём фокус содержимому.
                    FocusActiveContent();
                }
                return;
            case "navigate":
            case "search":
            case "history":
            case "bookmark":
                NavigateFromOmnibox(item.Url);
                return;
        }
    }

    private void CopyOmniboxCalcResult(string result)
    {
        var tab = _activeTab;
        try
        {
            Clipboard.SetText(result);
        }
        catch (Exception ex)
        {
            App.Log("OMNIBOX CALC CLIPBOARD: " + ex.Message);
            if (tab != null && !tab.IsClosed) ShowPageToast(tab, "Не удалось скопировать результат");
            return;
        }
        CloseOmnibox();
        _addressEditing = true;
        if (AddressBox != null)
        {
            AddressBox.SelectAll();
            AddressBox.Focus();
        }
        if (tab != null && !tab.IsClosed) ShowPageToast(tab, "Результат скопирован: " + result);
    }

    private void NavigateFromOmnibox(string? url)
    {
        if (string.IsNullOrWhiteSpace(url)) return;
        var tab = _activeTab;
        _addressEditing = false;
        CloseOmnibox();
        if (tab == null || tab.IsClosed)
        {
            _ = CreateTabAsync(url, activate: true);
            return;
        }
        if (AddressBox != null)
        {
            _omniboxSuppressText = true;
            try { AddressBox.Text = AddressResolver.DisplayUrl(url); }
            finally { _omniboxSuppressText = false; }
        }
        NavigateTab(tab, url);
        FocusActiveContent();
    }

    // ───────────────────────────── строчное автодополнение ─────────────────────────────

    private bool TryInlineAutocomplete(string typed, out string completed)
    {
        completed = typed;
        if (typed.Length == 0 || typed.Length > 200) return false;
        foreach (var ch in typed)
            if (char.IsWhiteSpace(ch)) return false;

        var candidates = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void AddUrl(string? url)
        {
            if (string.IsNullOrWhiteSpace(url)) return;
            var trimmed = url.Trim();
            if (trimmed.Length == 0 || trimmed.StartsWith("about:", StringComparison.OrdinalIgnoreCase)) return;
            void AddCandidate(string? c)
            {
                if (string.IsNullOrWhiteSpace(c)) return;
                c = c.Trim();
                if (c.Length == 0 || c.Length > 400) return;
                if (seen.Add(c)) candidates.Add(c);
            }
            AddCandidate(trimmed);
            var noScheme = trimmed;
            if (noScheme.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) noScheme = noScheme[8..];
            else if (noScheme.StartsWith("http://", StringComparison.OrdinalIgnoreCase)) noScheme = noScheme[7..];
            AddCandidate(noScheme);
            if (noScheme.StartsWith("www.", StringComparison.OrdinalIgnoreCase)) AddCandidate(noScheme[4..]);
        }

        try
        {
            foreach (var t in _tabs)
                if (!t.IsClosed && !ReferenceEquals(t, _activeTab)) AddUrl(AddressResolver.DisplayUrl(t.Url));
            foreach (var h in HistoryStore.Recent(240)) AddUrl(h.Url);
            foreach (var b in BookmarksStore.All().AsEnumerable().Reverse()) AddUrl(b.Url);
        }
        catch { }

        foreach (var c in candidates)
        {
            if (c.Length <= typed.Length) continue;
            if (!c.StartsWith(typed, StringComparison.OrdinalIgnoreCase)) continue;
            completed = c;
            return true;
        }
        return false;
    }

    // ───────────────────────────── встроенный калькулятор ─────────────────────────────

    private static bool TryEvaluateCalculator(string raw, out string resultText)
    {
        resultText = "";
        var original = (raw ?? "").Trim();
        if (original.Length == 0 || original.Length > 120) return false;
        if (CalcDateRegex.IsMatch(original) || CalcPhoneRegex.IsMatch(original)) return false;

        var expr = original;
        if (expr.EndsWith('=')) expr = expr[..^1].TrimEnd();
        if (expr.Length == 0) return false;
        expr = expr.Replace('×', '*').Replace('÷', '/').Replace('−', '-').Replace('–', '-').Replace(',', '.');

        var hasDigit = false;
        var hasOp = false;
        var hasInvalid = false;
        foreach (var ch in expr)
        {
            if (char.IsDigit(ch)) { hasDigit = true; continue; }
            if (ch is '+' or '-' or '*' or '/' or '%' or '^')
            {
                hasOp = true;
                continue;
            }
            if (ch is '(' or ')' or '.' || char.IsWhiteSpace(ch)) continue;
            hasInvalid = true;
            break;
        }
        if (!hasDigit || !hasOp || hasInvalid) return false;

        var parser = new ArithmeticParser(expr);
        var value = parser.Parse();
        if (!parser.Ok || double.IsNaN(value) || double.IsInfinity(value)) return false;
        var absValue = Math.Abs(value);
        if (absValue >= 1e12 || (absValue > 0 && absValue < 1e-9))
        {
            if (absValue > 0 && absValue < 1e-9 && absValue < 1e-300) return false;
            resultText = value.ToString("0.############E+0", CultureInfo.InvariantCulture);
            return resultText.Length > 0;
        }
        var rounded = Math.Round(value, 10, MidpointRounding.AwayFromZero);
        if (Math.Abs(rounded) < 1e-12) rounded = 0;
        resultText = rounded.ToString("0.##########", CultureInfo.InvariantCulture);
        return resultText.Length > 0;
    }

    private sealed class ArithmeticParser
    {
        private readonly string _s;
        private int _pos;
        public bool Ok { get; private set; } = true;

        public ArithmeticParser(string s) => _s = s;

        public double Parse()
        {
            var v = ParseExpression();
            SkipSpaces();
            if (_pos != _s.Length) Ok = false;
            return Ok ? v : double.NaN;
        }

        private void SkipSpaces()
        {
            while (_pos < _s.Length && char.IsWhiteSpace(_s[_pos])) _pos++;
        }

        private bool Take(char c)
        {
            SkipSpaces();
            if (_pos < _s.Length && _s[_pos] == c) { _pos++; return true; }
            return false;
        }

        private double ParseExpression()
        {
            var v = ParseTerm();
            if (!Ok) return double.NaN;
            while (true)
            {
                SkipSpaces();
                if (_pos >= _s.Length) break;
                var op = _s[_pos];
                if (op != '+' && op != '-') break;
                _pos++;
                var rhs = ParseTerm();
                if (!Ok) return double.NaN;
                v = op == '+' ? v + rhs : v - rhs;
                if (double.IsNaN(v) || double.IsInfinity(v)) { Ok = false; return double.NaN; }
            }
            return v;
        }

        private double ParseTerm()
        {
            var v = ParsePower();
            if (!Ok) return double.NaN;
            while (true)
            {
                SkipSpaces();
                if (_pos >= _s.Length) break;
                var op = _s[_pos];
                if (op != '*' && op != '/' && op != '%') break;
                _pos++;
                var rhs = ParsePower();
                if (!Ok) return double.NaN;
                if (op == '*') v *= rhs;
                else if (op == '/')
                {
                    if (Math.Abs(rhs) < 1e-15) { Ok = false; return double.NaN; }
                    v /= rhs;
                }
                else
                {
                    if (Math.Abs(rhs) < 1e-15) { Ok = false; return double.NaN; }
                    v %= rhs;
                }
                if (double.IsNaN(v) || double.IsInfinity(v)) { Ok = false; return double.NaN; }
            }
            return v;
        }

        private double ParsePower()
        {
            var v = ParseUnary();
            if (!Ok) return double.NaN;
            SkipSpaces();
            if (_pos < _s.Length && _s[_pos] == '^')
            {
                _pos++;
                var exp = ParsePower();
                if (!Ok) return double.NaN;
                v = Math.Pow(v, exp);
                if (double.IsNaN(v) || double.IsInfinity(v)) { Ok = false; return double.NaN; }
            }
            return v;
        }

        private double ParseUnary()
        {
            SkipSpaces();
            if (_pos < _s.Length && (_s[_pos] == '+' || _s[_pos] == '-'))
            {
                var neg = _s[_pos] == '-';
                _pos++;
                var v = ParseUnary();
                if (!Ok) return double.NaN;
                return neg ? -v : v;
            }
            return ParsePrimary();
        }

        private double ParsePrimary()
        {
            SkipSpaces();
            if (_pos >= _s.Length) { Ok = false; return double.NaN; }
            if (_s[_pos] == '(')
            {
                _pos++;
                var inner = ParseExpression();
                if (!Ok) return double.NaN;
                if (!Take(')')) { Ok = false; return double.NaN; }
                return inner;
            }
            var start = _pos;
            var sawDot = false;
            var sawDigit = false;
            while (_pos < _s.Length)
            {
                var ch = _s[_pos];
                if (char.IsDigit(ch)) { sawDigit = true; _pos++; continue; }
                if (ch == '.' && !sawDot) { sawDot = true; _pos++; continue; }
                break;
            }
            if (!sawDigit)
            {
                Ok = false;
                return double.NaN;
            }
            var token = _s[start.._pos];
            if (!double.TryParse(token, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var v) ||
                double.IsNaN(v) || double.IsInfinity(v))
            {
                Ok = false;
                return double.NaN;
            }
            return v;
        }
    }
}
