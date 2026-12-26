using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Astra.Services;

namespace Astra;

/// <summary>
/// Снег 1.2.4 на элементах интерфейса: сугроб на верхнем крае адресной строки и вдоль
/// нижнего края окна. Форма рисуется один раз в WriteableBitmap; перерисовка — только при
/// изменении геометрии, стирании мышкой (мягкая кисть 16 px) и плавном отрастании через 30 с.
/// </summary>
public partial class MainWindow
{
    private sealed class SnowChromeDrift
    {
        public string Key = "";
        public double X0, X1, YBase, H;
        public double Top, Rad;
        public int Seed;
        public int Bx, By, Bw, Bh;
        public double Scale = 1;
        public byte[] Base = Array.Empty<byte>();
        public byte[] Work = Array.Empty<byte>();
        public WriteableBitmap? Bitmap;
        public Image? Target;
        public readonly List<SnowChromeStamp> Stamps = new();
    }

    private struct SnowChromeStamp
    {
        public double Lx, Ly;
        public long T;
    }

    private const double SnowChromeBrushRadius = 16;
    private const long SnowChromeRegrowMs = 30000;
    private const long SnowChromeFadeMs = 3600;

    private readonly List<SnowChromeDrift> _snowChromeDrifts = new();
    private bool _snowChromeInit;
    private bool _snowChromeErasing;
    private SnowChromeDrift? _snowChromeEraseDrift;
    private Point _snowChromeEraseLast;
    private DispatcherTimer? _snowChromeTimer;
    private double _snowChromeDpi = 1;
    private bool _snowChromeRefreshQueued;
    private string _snowChromeGeomSig = "";

    private void InitSnowChrome()
    {
        if (_snowChromeInit || RootGrid == null || SnowChromeLayer == null) return;
        _snowChromeInit = true;
        RootGrid.PreviewMouseDown += SnowChrome_PreviewMouseDown;
        RootGrid.PreviewMouseMove += SnowChrome_PreviewMouseMove;
        RootGrid.PreviewMouseUp += SnowChrome_PreviewMouseUp;
        RootGrid.LostMouseCapture += (_, _) => EndSnowChromeErase();
        RootGrid.LayoutUpdated += (_, _) => QueueSnowChromeRefresh();
        RootGrid.SizeChanged += (_, _) => QueueSnowChromeRefresh();
        RefreshSnowChrome();
    }

    private void QueueSnowChromeRefresh()
    {
        if (!_snowChromeInit || _snowChromeRefreshQueued) return;
        _snowChromeRefreshQueued = true;
        Dispatcher.BeginInvoke(new Action(() =>
        {
            _snowChromeRefreshQueued = false;
            RefreshSnowChrome();
        }), DispatcherPriority.Background);
    }

    private bool SnowChromePrefs(out bool address, out bool bottom, out bool erase)
    {
        var s = _settings;
        // Снег в хроме показывается только на странице новой вкладки, когда окно видимо:
        // поверх сайтов и в полноэкранном видео снега нет, в свёрнутом окне — пауза.
        var on = s != null && s.NewTabSnow && s.SnowDrifts && !_isContentFullscreen
            && _initialized && WindowState != WindowState.Minimized
            && _activeTab != null && _activeTab.IsNewTab && !_activeTab.IsInternal
            && !IsSplitActive;
        address = on && s!.SnowDriftAddress;
        bottom = false; // нижний край окна рисуется самой страницей новой вкладки (newtab.html)
        erase = on && s!.SnowErase;
        return on;
    }

    private static double SnowChromeHash(double n)
    {
        var x = unchecked((uint)(int)(n * 7919.0 + 104729.0));
        x ^= x >> 16; x *= 0x7feb352du; x ^= x >> 15; x *= 0x846ca68bu; x ^= x >> 16;
        return x / 4294967296.0;
    }

    private static double SnowChromeRadius(SnowChromeDrift d) => Math.Min(Math.Max(2.5, d.H * 0.24), 5);

    private static double SnowChromeHang(SnowChromeDrift d) => Math.Min(2.5, Math.Max(1, d.H * 0.1));

    private static double SnowChromeWave(SnowChromeDrift d, double p)
    {
        p = Math.Clamp(p, 0, 1);
        var ph1 = (d.Seed % 997) / 997.0 * Math.PI * 2;
        var ph2 = ((d.Seed * 7) % 991) / 991.0 * Math.PI * 2;
        var bumps = 2.2 + (d.Seed % 3) * 0.45;
        return 0.80 + 0.13 * Math.Sin(p * Math.PI * 2 * bumps + ph1) + 0.07 * Math.Sin(p * Math.PI * 2 * 5.3 + ph2);
    }

    // Тот же профиль, что и в newtab.html (driftSpanAt): волнистая шапка от края до края,
    // на скруглённых краях повторяет кромку элемента; запасной профиль — с торцами-полуэллипсами.
    private static bool SnowChromeSpanAt(SnowChromeDrift d, double x, out double top, out double bottom)
    {
        top = double.PositiveInfinity;
        bottom = double.NegativeInfinity;
        var w = d.X1 - d.X0;
        if (w <= 0.5 || x < d.X0 || x > d.X1) return false;
        if (d.Rad > 0.2)
        {
            var rad = Math.Min(d.Rad, w * 0.5);
            var dx = x - d.X0;
            var dxr = d.X1 - x;
            var yEdge = d.Top;
            if (dx < rad)
            {
                var q = rad - dx;
                yEdge = d.Top + rad - Math.Sqrt(Math.Max(0, rad * rad - q * q));
            }
            else if (dxr < rad)
            {
                var q = rad - dxr;
                yEdge = d.Top + rad - Math.Sqrt(Math.Max(0, rad * rad - q * q));
            }
            bottom = Math.Max(yEdge, d.YBase);
            var t = Math.Clamp(Math.Min(dx, dxr) / rad, 0, 1);
            top = yEdge - d.H * SnowChromeWave(d, (x - d.X0) / w) * Smooth01(t);
            if (top > bottom) top = bottom;
            return true;
        }
        var r = Math.Min(SnowChromeRadius(d), w * 0.25);
        var hang = SnowChromeHang(d);
        var bx0 = d.X0 + r;
        var bx1 = d.X1 - r;
        if (x >= bx0 && x <= bx1)
        {
            var p = (x - bx0) / Math.Max(0.001, bx1 - bx0);
            top = d.YBase - d.H * SnowChromeWave(d, p);
            var lipLen = Math.Max(1, Math.Min(r * 0.9, (bx1 - bx0) * 0.25));
            var edgeDist = Math.Min(x - bx0, bx1 - x);
            var u = Math.Clamp(1 - edgeDist / lipLen, 0, 1);
            bottom = d.YBase + hang * u * u * (3 - 2 * u);
        }
        if (r > 0.2)
        {
            for (var k = 0; k < 2; k++)
            {
                var cx = k == 0 ? bx0 : bx1;
                var hW = d.H * SnowChromeWave(d, k);
                var tt = (x - cx) / r;
                if (Math.Abs(tt) > 1) continue;
                var cy = d.YBase + (hang - hW) / 2;
                var ry = (hang + hW) / 2;
                var dy = ry * Math.Sqrt(Math.Max(0, 1 - tt * tt));
                top = Math.Min(top, cy - dy);
                bottom = Math.Max(bottom, cy + dy);
            }
        }
        return !double.IsPositiveInfinity(top);
    }

    private void RefreshSnowChrome()
    {
        if (!_snowChromeInit || RootGrid == null || SnowChromeLayer == null) return;
        var w = RootGrid.ActualWidth;
        var h = RootGrid.ActualHeight;
        if (w < 10 || h < 10) return;
        var wantAddress = SnowChromePrefs(out var addr, out _, out _) && addr;
        _snowChromeDpi = 1;
        try
        {
            var dpi = VisualTreeHelper.GetDpi(this);
            _snowChromeDpi = Math.Max(1, Math.Min(2, dpi.DpiScaleX));
        }
        catch { }

        double aX0 = 0, aX1 = 0, aYBase = 0, aH = 0, aTop = 0, aRad = 0;
        if (wantAddress && AddressBorder != null && AddressBorder.IsVisible && AddressBorder.ActualWidth > 60)
        {
            try
            {
                var origin = AddressBorder.TransformToAncestor(RootGrid).Transform(new Point(0, 0));
                // Сугроб лежит от края до края адресной строки, а на скруглённых краях повторяет её кромку.
                var corner = AddressBorder.CornerRadius.TopLeft;
                if (corner <= 0.2) corner = 9;
                aTop = origin.Y;
                aRad = Math.Max(0, Math.Min(corner, Math.Min(AddressBorder.ActualWidth * 0.5, AddressBorder.ActualHeight * 0.5)));
                aX0 = origin.X;
                aX1 = origin.X + AddressBorder.ActualWidth;
                aYBase = origin.Y + Math.Min(2.5, Math.Max(1.2, AddressBorder.ActualHeight * 0.04));
                var avail = 20.0;
                if (VisualTreeHelper.GetParent(AddressBorder) is FrameworkElement parent)
                {
                    var pTop = parent.TransformToAncestor(RootGrid).Transform(new Point(0, 0)).Y;
                    avail = origin.Y - pTop;
                }
                aH = Math.Max(4, Math.Min(20, avail - 0.5));
                if (aH < 4) wantAddress = false;
            }
            catch { wantAddress = false; }
        }
        else wantAddress = false;

        var sig = $"{w:0.##}|{h:0.##}|{wantAddress}|{aX0:0.##}|{aX1:0.##}|{aYBase:0.##}|{aH:0.##}|{aTop:0.##}|{aRad:0.##}|{_snowChromeDpi:0.##}";
        if (sig == _snowChromeGeomSig) return;
        _snowChromeGeomSig = sig;
        EndSnowChromeErase();

        var oldBook = new Dictionary<string, List<SnowChromeStamp>>();
        foreach (var d in _snowChromeDrifts) oldBook[d.Key] = new List<SnowChromeStamp>(d.Stamps);
        _snowChromeDrifts.Clear();
        if (SnowChromeAddressImage != null) SnowChromeAddressImage.Visibility = Visibility.Collapsed;
        if (wantAddress && aH >= 4 && SnowChromeAddressImage != null)
        {
            var d = new SnowChromeDrift { Key = "address", X0 = aX0, X1 = aX1, YBase = aYBase, Top = aTop, Rad = aRad, H = aH, Seed = 1337, Target = SnowChromeAddressImage };
            BuildSnowChromeDrift(d);
            if (oldBook.TryGetValue("address", out var st)) d.Stamps.AddRange(st);
            _snowChromeDrifts.Add(d);
        }
        foreach (var d in _snowChromeDrifts) DrawSnowChromeDrift(d);
        ScheduleSnowChromeWake();
    }

    private void BuildSnowChromeDrift(SnowChromeDrift d)
    {
        var s = _snowChromeDpi;
        d.Scale = s;
        d.Bx = (int)Math.Floor(d.X0) - 2;
        d.By = (int)Math.Floor((d.Rad > 0.2 ? Math.Min(d.YBase, d.Top) : d.YBase) - d.H) - 3;
        var right = (int)Math.Ceiling(d.X1) + 2;
        var bottomEdge = d.YBase + SnowChromeHang(d);
        if (d.Rad > 0.2) bottomEdge = Math.Max(bottomEdge, d.Top + d.Rad);
        var bottom = (int)Math.Ceiling(bottomEdge) + 2;
        d.Bw = Math.Clamp(right - d.Bx, 2, 4096);
        d.Bh = Math.Clamp(bottom - d.By, 2, 240);
        var pw = Math.Max(1, (int)Math.Ceiling(d.Bw * s));
        var ph = Math.Max(1, (int)Math.Ceiling(d.Bh * s));
        d.Base = new byte[pw * ph * 4];
        d.Work = new byte[pw * ph * 4];
        RenderSnowChromeBase(d, pw, ph);
        if (d.Bitmap == null || d.Bitmap.PixelWidth != pw || d.Bitmap.PixelHeight != ph)
            d.Bitmap = new WriteableBitmap(pw, ph, 96 * s, 96 * s, PixelFormats.Pbgra32, null);
    }

    private static double Smooth01(double t) => t <= 0 ? 0 : t >= 1 ? 1 : t * t * (3 - 2 * t);

    private void RenderSnowChromeBase(SnowChromeDrift d, int pw, int ph)
    {
        var s = d.Scale;
        var rnd = new Func<int, double>(k => SnowChromeHash(d.Seed * 53 + k * 97 + 11));
        var hang = SnowChromeHang(d);
        var topBound = d.YBase - d.H;
        if (d.Rad > 0.2) topBound = Math.Min(topBound, d.Top - d.H);
        var maxBottom = d.YBase + hang;
        if (d.Rad > 0.2) maxBottom = Math.Max(maxBottom, d.Top + d.Rad);
        // 1. Форма шапки: белая, с плавным переходом к голубоватой тени у основания.
        for (var py = 0; py < ph; py++)
        {
            var y = d.By + (py + 0.5) / s;
            if (y < topBound - 2 || y > maxBottom + 1) continue;
            for (var px = 0; px < pw; px++)
            {
                var x = d.Bx + (px + 0.5) / s;
                if (x < d.X0 || x > d.X1) continue;
                if (!SnowChromeSpanAt(d, x, out var top, out var bottom)) continue;
                if (y < top - 0.8 || y > bottom + 0.8) continue;
                var covTop = Math.Clamp((y - top) / 0.9 + 0.5, 0, 1);
                var covBottom = Math.Clamp((bottom - y) / 0.9 + 0.5, 0, 1);
                var a = covTop * covBottom * 0.985;
                if (a <= 0.004) continue;
                var t = Math.Clamp((y - (d.YBase - d.H)) / Math.Max(1, d.H), 0, 1);
                double r, g, b;
                if (t < 0.55)
                {
                    var k = t / 0.55;
                    r = 255 + (250 - 255) * k; g = 255 + (252 - 255) * k; b = 255;
                }
                else if (t < 0.86)
                {
                    var k = (t - 0.55) / 0.31;
                    r = 250 + (233 - 250) * k; g = 252 + (240 - 252) * k; b = 255 + (250 - 255) * k;
                }
                else
                {
                    var k = (t - 0.86) / 0.14;
                    r = 233 + (218 - 233) * k; g = 240 + (229 - 240) * k; b = 250 + (244 - 250) * k;
                }
                // тонкая тень у нижней кромки (повторяет свисающие края)
                var rim = Math.Clamp(1 - (bottom - y), 0, 1);
                if (rim > 0)
                {
                    r += (150 - r) * 0.34 * rim; g += (168 - g) * 0.34 * rim; b += (194 - b) * 0.34 * rim;
                }
                var idx = (py * pw + px) * 4;
                d.Base[idx] = (byte)Math.Round(b * a);
                d.Base[idx + 1] = (byte)Math.Round(g * a);
                d.Base[idx + 2] = (byte)Math.Round(r * a);
                d.Base[idx + 3] = (byte)Math.Round(255 * a);
            }
        }
        // 2. Лёгкая зернистость: мелкие точки внутри шапки (белые блики и голубоватые крупинки).
        var wDip = d.X1 - d.X0;
        var grains = Math.Max(8, (int)Math.Round(wDip * d.H / 42.0));
        for (var i = 0; i < grains; i++)
        {
            var gx = d.X0 + 2 + rnd(i * 4 + 1) * Math.Max(1, wDip - 4);
            if (!SnowChromeSpanAt(d, gx, out var top, out var bottom)) continue;
            if (bottom - top < 5) continue;
            var rr = 0.35 + rnd(i * 4 + 3) * 0.55;
            var gy = top + 1.2 + rr + rnd(i * 4 + 2) * Math.Max(0, bottom - top - 2.4 - rr * 2);
            var white = (i % 3 == 0);
            var srcA = (white ? 0.85 : 0.20) * Smooth01(Math.Min(1, (bottom - top) / 3));
            var srcR = white ? 255 : 140.0; var srcG = white ? 255 : 160.0; var srcB = white ? 255 : 189.0;
            var cx = (gx - d.Bx) * s; var cy = (gy - d.By) * s;
            var rpx = rr * s;
            var x0 = Math.Max(0, (int)Math.Floor(cx - rpx - 1)); var x1 = Math.Min(pw - 1, (int)Math.Ceiling(cx + rpx + 1));
            var y0 = Math.Max(0, (int)Math.Floor(cy - rpx - 1)); var y1 = Math.Min(ph - 1, (int)Math.Ceiling(cy + rpx + 1));
            for (var py = y0; py <= y1; py++)
            {
                var y = d.By + (py + 0.5) / s;
                if (y < top + 0.8 || y > bottom - 0.6) continue;
                for (var px = x0; px <= x1; px++)
                {
                    var x = d.Bx + (px + 0.5) / s;
                    if (x < d.X0 || x > d.X1) continue;
                    var dist = Math.Sqrt((x - gx) * (x - gx) + (y - gy) * (y - gy));
                    if (dist > rr + 0.45) continue;
                    var cov = Smooth01(Math.Clamp((rr + 0.45 - dist) / 0.8, 0, 1));
                    var sa = srcA * cov;
                    if (sa <= 0.002) continue;
                    var idx = (py * pw + px) * 4;
                    var da = d.Base[idx + 3] / 255.0;
                    if (da <= 0.004) continue;
                    // source-over в прямых цветах, затем снова в premultiplied
                    var dr = d.Base[idx + 2] / 255.0; var dg = d.Base[idx + 1] / 255.0; var db = d.Base[idx] / 255.0;
                    var sr = srcR / 255.0 * sa; var sg = srcG / 255.0 * sa; var sb = srcB / 255.0 * sa;
                    var outA = da * (1 - sa) + sa;
                    var outR = sr + dr * (1 - sa); var outG = sg + dg * (1 - sa); var outB = sb + db * (1 - sa);
                    if (outA > 0.0001)
                    {
                        // обратно в premultiplied (sr уже premultiplied, dr = premultiplied)
                        d.Base[idx + 2] = (byte)Math.Clamp(Math.Round(outR * 255), 0, 255);
                        d.Base[idx + 1] = (byte)Math.Clamp(Math.Round(outG * 255), 0, 255);
                        d.Base[idx] = (byte)Math.Clamp(Math.Round(outB * 255), 0, 255);
                        d.Base[idx + 3] = (byte)Math.Clamp(Math.Round(outA * 255), 0, 255);
                    }
                }
            }
        }
    }

    private void DrawSnowChromeDrift(SnowChromeDrift d)
    {
        if (d.Bitmap == null || d.Target == null) return;
        var s = d.Scale;
        var pw = d.Bitmap.PixelWidth;
        var ph = d.Bitmap.PixelHeight;
        Buffer.BlockCopy(d.Base, 0, d.Work, 0, d.Base.Length);
        var now = Environment.TickCount64;
        var rpx = SnowChromeBrushRadius * s;
        foreach (var st in d.Stamps)
        {
            var age = now - st.T;
            if (age >= SnowChromeRegrowMs + SnowChromeFadeMs) continue;
            var strength = age <= SnowChromeRegrowMs ? 1.0 : Math.Max(0, 1.0 - (age - SnowChromeRegrowMs) / (double)SnowChromeFadeMs);
            strength = strength * strength * (3 - 2 * strength);
            if (strength <= 0.002) continue;
            var cx = (d.X0 + st.Lx - d.Bx) * s;
            var cy = (d.YBase + st.Ly - d.By) * s;
            var x0 = Math.Max(0, (int)Math.Floor(cx - rpx)); var x1 = Math.Min(pw - 1, (int)Math.Ceiling(cx + rpx));
            var y0 = Math.Max(0, (int)Math.Floor(cy - rpx)); var y1 = Math.Min(ph - 1, (int)Math.Ceiling(cy + rpx));
            for (var py = y0; py <= y1; py++)
            {
                var dy = (py + 0.5 - cy) / rpx;
                for (var px = x0; px <= x1; px++)
                {
                    var dx = (px + 0.5 - cx) / rpx;
                    var dist = Math.Sqrt(dx * dx + dy * dy);
                    if (dist >= 1) continue;
                    double mask;
                    if (dist <= 0.35) mask = 1;
                    else if (dist <= 0.62) mask = 0.96;
                    else mask = Math.Clamp((1 - dist) / 0.38, 0, 1) * 0.96;
                    var kill = strength * mask;
                    if (kill <= 0.003) continue;
                    var keep = 1.0 - kill;
                    var idx = (py * pw + px) * 4;
                    d.Work[idx] = (byte)(d.Work[idx] * keep);
                    d.Work[idx + 1] = (byte)(d.Work[idx + 1] * keep);
                    d.Work[idx + 2] = (byte)(d.Work[idx + 2] * keep);
                    d.Work[idx + 3] = (byte)(d.Work[idx + 3] * keep);
                }
            }
        }
        if (d.Stamps.Count > 0)
            d.Stamps.RemoveAll(st => now - st.T >= SnowChromeRegrowMs + SnowChromeFadeMs);
        d.Bitmap.WritePixels(new Int32Rect(0, 0, pw, ph), d.Work, pw * 4, 0);
        d.Target.Source = d.Bitmap;
        d.Target.Width = d.Bw;
        d.Target.Height = d.Bh;
        Canvas.SetLeft(d.Target, d.Bx);
        Canvas.SetTop(d.Target, d.By);
        d.Target.Visibility = Visibility.Visible;
    }

    private void ScheduleSnowChromeWake()
    {
        if (!_snowChromeInit) return;
        var now = Environment.TickCount64;
        var regrowing = false;
        var any = false;
        long earliest = long.MaxValue;
        foreach (var d in _snowChromeDrifts)
        {
            foreach (var st in d.Stamps)
            {
                any = true;
                var wake = st.T + SnowChromeRegrowMs;
                if (now >= wake) regrowing = true;
                else if (wake < earliest) earliest = wake;
            }
        }
        if (_snowChromeErasing || regrowing) EnsureSnowChromeTimer(33);
        else if (any && earliest != long.MaxValue) EnsureSnowChromeTimer(Math.Max(20, Math.Min(60000, earliest - now + 25)));
        else StopSnowChromeTimer();
    }

    private void EnsureSnowChromeTimer(double ms)
    {
        if (_snowChromeTimer == null)
        {
            _snowChromeTimer = new DispatcherTimer(DispatcherPriority.Background, Dispatcher);
            _snowChromeTimer.Tick += (_, _) => SnowChromeTimerTick();
        }
        if (_snowChromeTimer.IsEnabled && ms <= 40 && _snowChromeTimer.Interval <= TimeSpan.FromMilliseconds(40)) return;
        _snowChromeTimer.Stop();
        _snowChromeTimer.Interval = TimeSpan.FromMilliseconds(Math.Max(10, ms));
        _snowChromeTimer.Start();
    }

    private void StopSnowChromeTimer()
    {
        if (_snowChromeTimer != null) _snowChromeTimer.Stop();
    }

    private void SnowChromeTimerTick()
    {
        if (!_snowChromeInit) { StopSnowChromeTimer(); return; }
        if (_snowChromeDrifts.Count == 0) { StopSnowChromeTimer(); return; }
        var now = Environment.TickCount64;
        var regrowing = false;
        long earliest = long.MaxValue;
        foreach (var d in _snowChromeDrifts)
        {
            if (d.Stamps.Count > 0) DrawSnowChromeDrift(d);
            foreach (var st in d.Stamps)
            {
                var wake = st.T + SnowChromeRegrowMs;
                if (now >= wake) regrowing = true;
                else if (wake < earliest) earliest = wake;
            }
        }
        if (_snowChromeErasing || regrowing) EnsureSnowChromeTimer(33);
        else if (earliest != long.MaxValue) EnsureSnowChromeTimer(Math.Max(20, Math.Min(60000, earliest - now + 25)));
        else StopSnowChromeTimer();
    }

    private SnowChromeDrift? SnowChromeHit(double x, double y)
    {
        var now = Environment.TickCount64;
        foreach (var d in _snowChromeDrifts)
        {
            if (x < d.X0 - 1 || x > d.X1 + 1) continue;
            if (!SnowChromeSpanAt(d, x, out var top, out var bottom)) continue;
            if (y < top - 1 || y > bottom + 1) continue;
            var erasedHere = false;
            foreach (var st in d.Stamps)
            {
                if (now - st.T > SnowChromeRegrowMs) continue;
                var dx = d.X0 + st.Lx - x;
                var dy = d.YBase + st.Ly - y;
                if (dx * dx + dy * dy <= Math.Pow(SnowChromeBrushRadius * 0.82, 2)) { erasedHere = true; break; }
            }
            if (erasedHere) continue;
            return d;
        }
        return null;
    }

    private void AddSnowChromeStamp(SnowChromeDrift d, double x, double y)
    {
        d.Stamps.Add(new SnowChromeStamp { Lx = x - d.X0, Ly = y - d.YBase, T = Environment.TickCount64 });
        if (d.Stamps.Count > 900) d.Stamps.RemoveRange(0, d.Stamps.Count - 900);
    }

    private void SnowChrome_PreviewMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (_snowChromeErasing || e.ChangedButton != MouseButton.Left) return;
        if (!SnowChromePrefs(out _, out _, out var erase) || !erase) return;
        var p = e.GetPosition(RootGrid);
        var d = SnowChromeHit(p.X, p.Y);
        if (d == null) return;
        e.Handled = true;
        _snowChromeErasing = true;
        _snowChromeEraseDrift = d;
        _snowChromeEraseLast = p;
        AddSnowChromeStamp(d, p.X, p.Y);
        DrawSnowChromeDrift(d);
        try { Mouse.Capture(RootGrid, CaptureMode.Element); } catch { }
        EnsureSnowChromeTimer(33);
    }

    private void SnowChrome_PreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (!_snowChromeErasing || _snowChromeEraseDrift == null) return;
        if (e.LeftButton != MouseButtonState.Pressed) { EndSnowChromeErase(); return; }
        var p = e.GetPosition(RootGrid);
        var d = _snowChromeEraseDrift;
        var lx = _snowChromeEraseLast.X;
        var ly = _snowChromeEraseLast.Y;
        var dist = Math.Sqrt((p.X - lx) * (p.X - lx) + (p.Y - ly) * (p.Y - ly));
        if (dist >= 0.5)
        {
            var steps = Math.Min(240, Math.Max(1, (int)Math.Ceiling(dist / 3)));
            for (var i = 1; i <= steps; i++)
            {
                var t = (double)i / steps;
                AddSnowChromeStamp(d, lx + (p.X - lx) * t, ly + (p.Y - ly) * t);
            }
            _snowChromeEraseLast = p;
            DrawSnowChromeDrift(d);
        }
        e.Handled = true;
    }

    private void SnowChrome_PreviewMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (!_snowChromeErasing) return;
        e.Handled = true;
        EndSnowChromeErase();
    }

    private void EndSnowChromeErase()
    {
        if (!_snowChromeErasing) return;
        _snowChromeErasing = false;
        _snowChromeEraseDrift = null;
        try { if (Mouse.Captured == RootGrid) Mouse.Capture(null); } catch { }
        foreach (var d in _snowChromeDrifts) if (d.Stamps.Count > 0) DrawSnowChromeDrift(d);
        ScheduleSnowChromeWake();
    }
}
