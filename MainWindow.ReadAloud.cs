using System.Globalization;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using Astra.Services;

namespace Astra;

/// <summary>
/// Чтение страницы вслух (Read Aloud): управляет Web Speech API на странице,
/// показывает состояние, скорость чтения и позволяет ставить озвучку на паузу.
/// </summary>
public partial class MainWindow
{
    private static readonly double[] ReadAloudRates = { 0.75, 1.0, 1.25, 1.5, 1.75, 2.0 };

    private BrowserTab? _readAloudActiveTab;
    private bool _readAloudActive;
    private bool _readAloudPaused;

    private void InitReadAloud()
    {
        RenderReadAloudRateButtons();
        UpdateReadAloudUi();
    }

    private static string FormatReadAloudRate(double rate) =>
        rate.ToString("0.##", CultureInfo.InvariantCulture) + "×";

    private double GetReadAloudRate()
    {
        var rate = _settings.ReadAloudRate;
        if (double.IsNaN(rate) || double.IsInfinity(rate)) rate = 1.0;
        return Math.Clamp(Math.Round(rate, 2), 0.5, 2.0);
    }

    private static string ReadAloudErrorText(string? error)
    {
        var e = (error ?? "").Trim().ToLowerInvariant();
        return e switch
        {
            "no-text" => "На странице не найден текст для чтения",
            "unsupported" or "no-script" => "Синтез речи недоступен на этой странице",
            "not-allowed" => "Озвучка заблокирована браузером — попробуйте ещё раз",
            "audio-busy" or "synthesis-unavailable" => "Синтез речи сейчас недоступен",
            _ => "Не удалось запустить чтение вслух"
        };
    }

    private void RenderReadAloudRateButtons()
    {
        if (ReadAloudRatePanel == null) return;
        ReadAloudRatePanel.Children.Clear();
        foreach (var rate in ReadAloudRates)
        {
            var label = new TextBlock { Text = FormatReadAloudRate(rate), FontSize = 12 };
            label.SetBinding(TextBlock.ForegroundProperty, new Binding("Foreground")
            {
                RelativeSource = new RelativeSource(RelativeSourceMode.FindAncestor, typeof(Button), 1)
            });
            var chip = new Button
            {
                Style = (Style)FindResource("ChipButtonStyle"),
                Content = label,
                Tag = rate
            };
            chip.Click += ReadAloudRateChip_Click;
            ReadAloudRatePanel.Children.Add(chip);
        }
        UpdateReadAloudRateChipHighlight(GetReadAloudRate());
    }

    private void UpdateReadAloudRateChipHighlight(double rate)
    {
        if (ReadAloudRatePanel == null) return;
        foreach (var child in ReadAloudRatePanel.Children)
        {
            if (child is not Button chip || chip.Tag is not double r) continue;
            if (Math.Abs(r - rate) < 0.005)
            {
                chip.SetResourceReference(Control.BackgroundProperty, "HoverBrush");
                chip.SetResourceReference(Control.BorderBrushProperty, "AccentBrush");
                chip.SetResourceReference(Control.ForegroundProperty, "AccentInkBrush");
            }
            else
            {
                chip.Background = Brushes.Transparent;
                chip.SetResourceReference(Control.BorderBrushProperty, "ChromeBorder");
                chip.SetResourceReference(Control.ForegroundProperty, "TextBrush");
            }
        }
    }

    private void ResetReadAloudState()
    {
        _readAloudActiveTab = null;
        _readAloudActive = false;
        _readAloudPaused = false;
    }

    private void ResetReadAloudOnTabEvent(BrowserTab tab)
    {
        if (tab == null || !ReferenceEquals(_readAloudActiveTab, tab)) return;
        ResetReadAloudState();
        UpdateReadAloudUi();
    }

    private void HideReadAloudPopup()
    {
        if (ReadAloudPopup != null && ReadAloudPopup.IsOpen) ReadAloudPopup.IsOpen = false;
    }

    private void MenuReadAloud_Click(object sender, RoutedEventArgs e)
    {
        MenuPopup.IsOpen = false;
        OpenReadAloudPopup();
    }

    private void OpenReadAloudPopup()
    {
        if (ReadAloudPopup == null) return;
        if (ReadAloudPopup.IsOpen) { ReadAloudPopup.IsOpen = false; return; }
        CloseOmnibox();
        HideLinkPreview();
        UpdateReadAloudUi();
        ReadAloudPopup.IsOpen = true;
        FocusPopupElementSoon(ReadAloudBorder);
    }

    private void ReadAloudPopup_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape) return;
        e.Handled = true;
        HideReadAloudPopup();
        FocusActiveContent();
    }

    private void HandleReadAloudState(BrowserTab tab, JsonElement root)
    {
        if (tab.IsClosed) return;
        var active = root.TryGetProperty("active", out var a) && a.ValueKind == JsonValueKind.True;
        var paused = root.TryGetProperty("paused", out var p) && p.ValueKind == JsonValueKind.True;
        var error = root.TryGetProperty("error", out var er) && er.ValueKind == JsonValueKind.String ? (er.GetString() ?? "") : "";
        var wasForTab = ReferenceEquals(_readAloudActiveTab, tab);
        var wasActive = _readAloudActive && wasForTab;

        if (active)
        {
            _readAloudActiveTab = tab;
            _readAloudActive = true;
            _readAloudPaused = paused;
            UpdateReadAloudUi();
            return;
        }

        if (!wasForTab) return;
        ResetReadAloudState();
        if (!string.IsNullOrEmpty(error) && wasActive)
        {
            App.Log("READ ALOUD STATE ERROR: " + error);
            ShowPageToast(tab, ReadAloudErrorText(error));
        }
        UpdateReadAloudUi();
    }

    private void ReadAloudStartBtn_Click(object sender, RoutedEventArgs e) => _ = StartReadAloudAsync();

    private async Task StartReadAloudAsync()
    {
        var tab = _activeTab;
        if (tab == null || tab.IsClosed || !tab.CoreReady) return;
        if (!IsWebPageUrl(tab.Url))
        {
            ShowPageToast(tab, "Чтение вслух доступно только на веб-странице");
            return;
        }

        if (_readAloudActiveTab != null)
            await StopReadAloudAsync();

        var rate = GetReadAloudRate();
        var rateText = rate.ToString("0.##", CultureInfo.InvariantCulture);
        var expr = "(function(){try{if(!window.__astraReadStart)return {ok:false,error:'no-script'};" +
                   $"return window.__astraReadStart({rateText});" +
                   "}catch(e){return {ok:false,error:String(e&&e.message||e)};}})()";
        try
        {
            var parameters = JsonSerializer.Serialize(new
            {
                expression = expr,
                userGesture = true,
                awaitPromise = true,
                returnByValue = true
            });
            var resJson = await tab.Core.CallDevToolsProtocolMethodAsync("Runtime.evaluate", parameters);
            if (tab.IsClosed) return;
            var ok = false;
            var err = "";
            try
            {
                using var doc = JsonDocument.Parse(resJson);
                if (doc.RootElement.TryGetProperty("result", out var result) &&
                    result.TryGetProperty("value", out var value) &&
                    value.ValueKind == JsonValueKind.Object)
                {
                    ok = value.TryGetProperty("ok", out var okEl) && okEl.ValueKind == JsonValueKind.True;
                    if (value.TryGetProperty("error", out var errEl) && errEl.ValueKind == JsonValueKind.String)
                        err = errEl.GetString() ?? "";
                }
            }
            catch { }

            if (ok)
            {
                _readAloudActiveTab = tab;
                _readAloudActive = true;
                _readAloudPaused = false;
                UpdateReadAloudUi();
            }
            else
            {
                if (ReferenceEquals(_readAloudActiveTab, tab)) ResetReadAloudState();
                ShowPageToast(tab, ReadAloudErrorText(err));
                UpdateReadAloudUi();
            }
        }
        catch (Exception ex)
        {
            App.Log("READ ALOUD START: " + ex.Message);
            if (!tab.IsClosed)
            {
                ShowPageToast(tab, "Не удалось запустить чтение вслух");
                UpdateReadAloudUi();
            }
        }
    }

    private void ReadAloudPauseBtn_Click(object sender, RoutedEventArgs e) => _ = ToggleReadAloudPauseAsync();

    private async Task ToggleReadAloudPauseAsync()
    {
        var tab = _readAloudActiveTab;
        if (tab == null || tab.IsClosed || !tab.CoreReady || !_readAloudActive)
        {
            ResetReadAloudState();
            UpdateReadAloudUi();
            return;
        }
        var wasPaused = _readAloudPaused;
        _readAloudPaused = !wasPaused;
        UpdateReadAloudUi();
        var fn = wasPaused ? "__astraReadResume" : "__astraReadPause";
        try
        {
            await tab.Core.ExecuteScriptAsync($"window.{fn} && window.{fn}();");
        }
        catch (Exception ex)
        {
            App.Log("READ ALOUD PAUSE: " + ex.Message);
            if (!tab.IsClosed && ReferenceEquals(tab, _readAloudActiveTab))
            {
                _readAloudPaused = wasPaused;
                UpdateReadAloudUi();
            }
        }
    }

    private void ReadAloudStopBtn_Click(object sender, RoutedEventArgs e) => _ = StopReadAloudAsync();

    private async Task StopReadAloudAsync()
    {
        var tab = _readAloudActiveTab;
        ResetReadAloudState();
        UpdateReadAloudUi();
        if (tab == null || tab.IsClosed || !tab.CoreReady) return;
        try
        {
            await tab.Core.ExecuteScriptAsync("window.__astraReadStop && window.__astraReadStop(true);");
        }
        catch (Exception ex)
        {
            App.Log("READ ALOUD STOP: " + ex.Message);
        }
    }

    private async void ReadAloudRateChip_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: double rate }) return;
        rate = Math.Clamp(Math.Round(rate, 2), 0.5, 2.0);
        _settings.ReadAloudRate = rate;
        SettingsStore.Save(_settings);
        UpdateReadAloudRateChipHighlight(rate);

        var tab = _readAloudActiveTab;
        if (_readAloudActive && tab != null && !tab.IsClosed && tab.CoreReady)
        {
            _readAloudPaused = false;
            UpdateReadAloudUi();
            try
            {
                await tab.Core.ExecuteScriptAsync(
                    $"window.__astraReadSetRate && window.__astraReadSetRate({rate.ToString("0.##", CultureInfo.InvariantCulture)});");
            }
            catch (Exception ex)
            {
                App.Log("READ ALOUD RATE: " + ex.Message);
            }
            return;
        }
        UpdateReadAloudUi();
    }

    private void UpdateReadAloudUi()
    {
        try
        {
            if (_readAloudActive && (_readAloudActiveTab == null || _readAloudActiveTab.IsClosed))
            {
                _readAloudActive = false;
                _readAloudPaused = false;
                _readAloudActiveTab = null;
            }
            var running = _readAloudActive && _readAloudActiveTab != null && !_readAloudActiveTab.IsClosed;

            if (MenuReadAloudHint != null)
                MenuReadAloudHint.Text = !running ? "выкл" : (_readAloudPaused ? "пауза" : "идёт");

            var tab = _activeTab;
            if (ReadAloudPageText != null)
            {
                var line = "Нет активной вкладки";
                if (tab != null && !tab.IsClosed)
                {
                    var title = tab.IsNewTab ? "Новая вкладка" : (tab.Title ?? "").Trim();
                    if (title.Length == 0)
                    {
                        var disp = AddressResolver.DisplayUrl(tab.Url);
                        title = disp.Length > 0 ? disp : (tab.IsInternal ? InternalTitle(tab.Url) : "Страница");
                    }
                    line = title;
                }
                ReadAloudPageText.Text = line.Length > 46 ? line[..45] + "…" : line;
                ReadAloudPageText.ToolTip = line;
            }

            if (ReadAloudStatusText != null)
            {
                if (!running) ReadAloudStatusText.Text = "Озвучка выключена";
                else if (tab == null || tab.IsClosed || !ReferenceEquals(_readAloudActiveTab, tab))
                    ReadAloudStatusText.Text = _readAloudPaused ? "Пауза · читается другая вкладка" : "Читается другая вкладка";
                else
                    ReadAloudStatusText.Text = _readAloudPaused ? "Пауза" : "Читается вслух";
            }

            var activeOnCurrent = running && tab != null && ReferenceEquals(_readAloudActiveTab, tab);
            var canStart = tab != null && !tab.IsClosed && tab.CoreReady && IsWebPageUrl(tab.Url) && !activeOnCurrent;
            if (ReadAloudStartBtn != null)
            {
                ReadAloudStartBtn.IsEnabled = canStart;
                ReadAloudStartBtn.Opacity = canStart ? 1.0 : 0.45;
            }
            if (ReadAloudPauseBtn != null)
            {
                ReadAloudPauseBtn.IsEnabled = running;
                ReadAloudPauseBtn.Opacity = running ? 1.0 : 0.45;
            }
            if (ReadAloudStopBtn != null)
            {
                ReadAloudStopBtn.IsEnabled = running;
                ReadAloudStopBtn.Opacity = running ? 1.0 : 0.45;
            }
            if (ReadAloudPauseBtnText != null) ReadAloudPauseBtnText.Text = _readAloudPaused ? "Продолжить" : "Пауза";
            UpdateReadAloudRateChipHighlight(GetReadAloudRate());
        }
        catch { /* элементы могли ещё не создаться */ }
    }
}
