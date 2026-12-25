using Astra.Services;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;

namespace Astra;

public partial class MainWindow
{
    // ───────────────────────────── Звёздная карта ─────────────────────────────
    // Из меню: сайты за сегодня — точками, переходы между ними — линиями.
    // Не больше 100 точек на Canvas. Данные берутся только из локальной истории,
    // никаких сетевых запросов. При закрытии карточки Canvas и данные освобождаются.

    private Canvas? _starMapCanvas;
    private List<HistoryEntry>? _starMapVisits;
    private List<(string Host, int Count)>? _starMapSites;

    private void OpenStarMapSheet()
    {
        if (!_featureFlags.StarMap) return;
        // Сначала закрываем прежнюю карточку (её onClosed освободит старые данные), затем считаем новые:
        // иначе onClosed старой карты обнулил бы уже присвоенные новые списки.
        CloseFeatureSheet();

        // Локальные сутки: с 00:00 сегодняшнего дня по местному времени.
        var dayStart = new DateTimeOffset(DateTime.Today).ToUnixTimeMilliseconds();
        var dayEnd = new DateTimeOffset(DateTime.Today.AddDays(1)).ToUnixTimeMilliseconds();
        var allToday = HistoryStore.Recent(10000)
            .Where(e => e != null && e.VisitedAt >= dayStart && e.VisitedAt < dayEnd && IsWebUrl(e.Url))
            .OrderBy(e => e.VisitedAt)
            .ToList();
        var totalVisits = allToday.Count;
        // Сводка и топ-5 считаются по всем визитам за сутки; на карте рисуем последние 100.
        var allCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var e in allToday)
        {
            var h = HostOfFeatureUrl(e.Url).ToLowerInvariant();
            allCounts[h] = allCounts.TryGetValue(h, out var c) ? c + 1 : 1;
        }
        var topSites = allCounts.Select(kv => (Host: kv.Key, Count: kv.Value))
            .OrderByDescending(x => x.Count)
            .ThenBy(x => x.Host, StringComparer.OrdinalIgnoreCase)
            .ToList();
        var today = allToday.Count > 100 ? allToday.Skip(allToday.Count - 100).ToList() : allToday;
        var hosts = today.Select(e => HostOfFeatureUrl(e.Url).ToLowerInvariant()).ToList();
        var counts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var h in hosts) counts[h] = counts.TryGetValue(h, out var c) ? c + 1 : 1;
        var sites = counts.Select(kv => (Host: kv.Key, Count: kv.Value))
            .OrderByDescending(x => x.Count)
            .ThenBy(x => x.Host, StringComparer.OrdinalIgnoreCase)
            .ToList();

        _starMapVisits = today;
        _starMapSites = sites;

        var body = OpenFeatureSheet("Звёздная карта",
            "Сайты за сегодня — точками, переходы между ними — линиями. Только локальная история; при закрытии карта освобождает память.",
            720, 640, ReleaseStarMap);

        var summary = MakeSheetText(
            totalVisits == 0
                ? "Сегодня в истории пока пусто."
                : $"Сегодня: {totalVisits} {(totalVisits % 10 == 1 && totalVisits % 100 != 11 ? "переход" : "переходов")} · сайтов: {allCounts.Count}" +
                  (totalVisits > 100 ? " · на карте последние 100 точек" : $" · точек на карте: {today.Count}"),
            12, "Text2Brush", false, true);
        summary.Margin = new Thickness(0, 0, 0, 8);
        body.Children.Add(summary);

        if (today.Count == 0)
        {
            var empty = MakeSheetText("Карта появится, когда вы посетите несколько сайтов. История хранится только на этом компьютере.", 12, "MutedBrush", true);
            empty.Margin = new Thickness(0, 8, 0, 8);
            body.Children.Add(empty);
            return;
        }

        var frame = new Border
        {
            Height = 420,
            CornerRadius = new CornerRadius(11),
            BorderThickness = new Thickness(1),
            Margin = new Thickness(0, 0, 0, 8),
            ClipToBounds = true
        };
        frame.SetResourceReference(Border.BackgroundProperty, "SurfaceBrush");
        frame.SetResourceReference(Border.BorderBrushProperty, "ChromeBorder");
        var canvas = new Canvas { ClipToBounds = true, Background = Brushes.Transparent };
        frame.Child = canvas;
        _starMapCanvas = canvas;
        // Размер Canvas известен только после раскладки: рисуем при первом SizeChanged и при изменении размера окна.
        canvas.SizeChanged += (_, _) =>
        {
            if (!ReferenceEquals(canvas, _starMapCanvas)) return;
            DrawStarMap(canvas);
        };
        body.Children.Add(frame);

        var legend = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 0) };
        legend.Children.Add(MakeLegendDot());
        var leg1 = MakeSheetText("точка — сайт (размер по числу визитов)", 10.5, "MutedBrush", false);
        leg1.Margin = new Thickness(0, 0, 14, 0);
        legend.Children.Add(leg1);
        var line = new Border { Width = 18, Height = 1, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 5, 0) };
        line.SetResourceReference(Border.BackgroundProperty, "AccentBrush");
        legend.Children.Add(line);
        legend.Children.Add(MakeSheetText("линия — переход", 10.5, "MutedBrush", false));
        body.Children.Add(legend);

        if (topSites.Count > 0)
        {
            var top = MakeSheetText("Чаще всего сегодня: " + string.Join(" · ", topSites.Take(5).Select(s => s.Host.Replace("www.", "") + " (" + s.Count + ")")),
                10.5, "FaintBrush", true);
            top.Margin = new Thickness(0, 8, 0, 0);
            body.Children.Add(top);
        }
    }

    private FrameworkElement MakeLegendDot()
    {
        var dot = new Ellipse { Width = 7, Height = 7, Margin = new Thickness(0, 0, 5, 0), VerticalAlignment = VerticalAlignment.Center };
        dot.SetResourceReference(Shape.FillProperty, "AccentBrush");
        return dot;
    }

    private void ReleaseStarMap()
    {
        var canvas = _starMapCanvas;
        _starMapCanvas = null;
        _starMapVisits = null;
        _starMapSites = null;
        if (canvas != null)
        {
            try { canvas.Children.Clear(); } catch { }
        }
    }

    private static int StableHash(string s)
    {
        unchecked
        {
            var h = 17;
            foreach (var c in s ?? "") h = h * 31 + c;
            return h & 0x7fffffff;
        }
    }

    private void DrawStarMap(Canvas canvas)
    {
        var visits = _starMapVisits;
        var sites = _starMapSites;
        if (visits == null || sites == null || visits.Count == 0) return;
        var w = canvas.ActualWidth;
        var h = canvas.ActualHeight;
        if (w < 80 || h < 80) return;
        canvas.Children.Clear();
        if (!ReferenceEquals(canvas, _starMapCanvas)) return;

        var accent = Hex(_settings.Accent);
        var light = _settings.Theme == "light";
        var ink = light ? Mix(accent, Hex("#1c1710"), 0.50) : accent;
        var inkBrush = new SolidColorBrush(ink);
        var lineBrush = new SolidColorBrush(Color.FromArgb(light ? (byte)0x5a : (byte)0x52, ink.R, ink.G, ink.B));
        var haloBrush = new SolidColorBrush(Color.FromArgb(light ? (byte)0x30 : (byte)0x26, ink.R, ink.G, ink.B));
        var textBrush = new SolidColorBrush(light ? Hex("#6e6e68") : Hex("#918b80"));
        var ringBrush = new SolidColorBrush(ink);

        var cx = w / 2.0;
        var cy = h / 2.0;
        var radius = Math.Max(40, Math.Min(w, h) / 2.0 - 38);
        var pos = new Dictionary<string, Point>(StringComparer.OrdinalIgnoreCase);
        // Золотой угол: точки-сайты распределяются по спирали равномерно и без наложений.
        const double golden = 2.399963229728653;
        var m = sites.Count;
        for (var i = 0; i < m; i++)
        {
            double x, y;
            if (m == 1)
            {
                x = cx; y = cy;
            }
            else
            {
                var angle = i * golden + (StableHash(sites[i].Host) % 360) * Math.PI / 180.0;
                var r = radius * Math.Sqrt((i + 0.65) / m);
                x = cx + Math.Cos(angle) * r;
                y = cy + Math.Sin(angle) * r;
            }
            pos[sites[i].Host] = new Point(x, y);
        }

        // Переходы: линия от предыдущего сайта к следующему (не больше 99 линий).
        string? prevHost = null;
        for (var i = 0; i < visits.Count; i++)
        {
            var host = HostOfFeatureUrl(visits[i].Url).ToLowerInvariant();
            if (prevHost != null && !string.Equals(prevHost, host, StringComparison.OrdinalIgnoreCase) &&
                pos.TryGetValue(prevHost, out var pa) && pos.TryGetValue(host, out var pb))
            {
                canvas.Children.Add(new Line
                {
                    X1 = pa.X, Y1 = pa.Y, X2 = pb.X, Y2 = pb.Y,
                    Stroke = lineBrush,
                    StrokeThickness = 1.1,
                    StrokeStartLineCap = PenLineCap.Round,
                    StrokeEndLineCap = PenLineCap.Round
                });
            }
            prevHost = host;
        }

        // Точки-сайты.
        var topLimit = m <= 18 ? m : 14;
        var lastHost = HostOfFeatureUrl(visits[^1].Url).ToLowerInvariant();
        for (var i = 0; i < m; i++)
        {
            var site = sites[i];
            if (!pos.TryGetValue(site.Host, out var p)) continue;
            var size = 7.0 + Math.Min(8, site.Count - 1) * 1.15;
            // Мягкий ореол и кольцо у последнего посещённого сайта.
            canvas.Children.Add(new Ellipse
            {
                Width = size + 9, Height = size + 9,
                Fill = haloBrush,
                IsHitTestVisible = false
            });
            Canvas.SetLeft(canvas.Children[^1], p.X - (size + 9) / 2);
            Canvas.SetTop(canvas.Children[^1], p.Y - (size + 9) / 2);

            if (string.Equals(site.Host, lastHost, StringComparison.OrdinalIgnoreCase))
            {
                var ring = new Ellipse
                {
                    Width = size + 7, Height = size + 7,
                    Stroke = ringBrush,
                    StrokeThickness = 1.4,
                    IsHitTestVisible = false
                };
                canvas.Children.Add(ring);
                Canvas.SetLeft(ring, p.X - (size + 7) / 2);
                Canvas.SetTop(ring, p.Y - (size + 7) / 2);
            }

            var dot = new Ellipse
            {
                Width = size, Height = size,
                Fill = inkBrush,
                ToolTip = site.Host.Replace("www.", "") + "\nВизитов сегодня: " + site.Count
            };
            canvas.Children.Add(dot);
            Canvas.SetLeft(dot, p.X - size / 2);
            Canvas.SetTop(dot, p.Y - size / 2);
        }

        // Подписи самых посещаемых сайтов; остальные — в подсказке при наведении на точку.
        for (var i = 0; i < Math.Min(topLimit, m); i++)
        {
            var site = sites[i];
            if (!pos.TryGetValue(site.Host, out var p)) continue;
            var name = site.Host.Replace("www.", "");
            if (name.Length > 26) name = name[..25] + "…";
            var tb = new TextBlock
            {
                Text = name,
                FontSize = 10.5,
                Foreground = textBrush,
                IsHitTestVisible = false
            };
            var est = Math.Min(150, name.Length * 5.8 + 4);
            var left = p.X + 9 + est <= w - 4 ? p.X + 9 : p.X - 9 - est;
            var top = Math.Clamp(p.Y - 8, 2, h - 18);
            Canvas.SetLeft(tb, Math.Clamp(left, 2, Math.Max(2, w - est - 2)));
            Canvas.SetTop(tb, top);
            canvas.Children.Add(tb);
        }
    }
}
