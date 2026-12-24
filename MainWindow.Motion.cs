using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace Astra;

/// <summary>
/// Единая система микроанимаций WPF-интерфейса в духе Apple: кривая easeOutQuint
/// (cubic-bezier(.22,1,.36,1)), короткие переходы 140–320 мс, плавное появление
/// попапов и новых вкладок, кроссфейд цветов темы и пружинящее изменение ширины
/// боковых панелей. Всё запускается по событию, не держит фоновых таймеров
/// в простое и уважает системную настройку «Анимации в Windows».
/// </summary>
public partial class MainWindow
{
    private const double PopupMotionMs = 200;
    private static readonly KeySpline AppleEaseSpline = CreateAppleEaseSpline();
    private readonly HashSet<FrameworkElement> _motionRoots = new();

    private static KeySpline CreateAppleEaseSpline()
    {
        var spline = new KeySpline(new Point(0.22, 1), new Point(0.36, 1));
        spline.Freeze();
        return spline;
    }

    // ───────────────────────────── общие помощники ─────────────────────────────

    /// <summary>Системные анимации включены (Windows → Специальные возможности → Анимации).</summary>
    private static bool MotionEnabled => SystemParameters.MenuAnimation;

    /// <summary>Плавно меняет Opacity элемента от текущего значения к целевому.</summary>
    private static void AnimateOpacity(UIElement element, double to, int ms, bool animate = true)
    {
        var from = element.Opacity;
        element.BeginAnimation(UIElement.OpacityProperty, null);
        element.Opacity = to;
        if (!animate || !MotionEnabled || Math.Abs(from - to) < 0.001) return;
        var anim = new DoubleAnimation(from, to, TimeSpan.FromMilliseconds(ms))
        {
            EasingFunction = ms <= 160
                ? new CubicEase { EasingMode = EasingMode.EaseOut }
                : new QuinticEase { EasingMode = EasingMode.EaseOut },
            FillBehavior = FillBehavior.Stop
        };
        anim.Freeze();
        element.BeginAnimation(UIElement.OpacityProperty, anim);
    }

    private static DoubleAnimationUsingKeyFrames SplineAnim(double from, double to, TimeSpan duration)
    {
        var anim = new DoubleAnimationUsingKeyFrames { FillBehavior = FillBehavior.Stop };
        anim.KeyFrames.Add(new SplineDoubleKeyFrame(from, KeyTime.FromTimeSpan(TimeSpan.Zero)));
        anim.KeyFrames.Add(new SplineDoubleKeyFrame(to, KeyTime.FromTimeSpan(duration))
        {
            KeySpline = AppleEaseSpline
        });
        anim.Freeze();
        return anim;
    }

    private static ColorAnimation ColorAnim(Color from, Color to, int ms)
    {
        var anim = new ColorAnimation(from, to, TimeSpan.FromMilliseconds(ms))
        {
            EasingFunction = new QuinticEase { EasingMode = EasingMode.EaseOut },
            FillBehavior = FillBehavior.Stop
        };
        anim.Freeze();
        return anim;
    }

    // ───────────────────────────── попапы ─────────────────────────────

    private void InitPopupMotion()
    {
        Popup?[] popups =
        {
            MenuPopup, TranslatePopup, DownloadsPopup, ResourcesPopup, FindPopup,
            TabContextPopup, GroupEditPopup, TabPreviewPopup, BookmarkContextPopup, TabSearchPopup,
            PageContextPopup, QuickCommandsPopup, WorkspacePopup, ClosedTabsPopup, VideoSpeedPopup,
            LinkPreviewPopup, OmniboxPopup, SiteInfoPopup, GesturesPopup, ReadAloudPopup, QrPopup
        };
        foreach (var popup in popups)
        {
            if (popup == null) continue;
            popup.Opened += (_, _) => BeginPopupEntrance(popup);
        }
    }

    private static Point PopupTransformOrigin(Popup popup)
    {
        if (popup.Placement == PlacementMode.MousePoint) return new Point(0, 0);
        // Меню у правого края раскрываются из своего правого верхнего угла,
        // левые — из левого; остальные — из середины верхней кромки.
        return popup.Name switch
        {
            "MenuPopup" or "ResourcesPopup" or "ClosedTabsPopup" or "GesturesPopup" or "ReadAloudPopup" or "QrPopup" => new Point(1, 0),
            "WorkspacePopup" or "SiteInfoPopup" or "OmniboxPopup" => new Point(0, 0),
            _ => new Point(0.5, 0)
        };
    }

    private void BeginPopupEntrance(Popup popup)
    {
        // Уважаем системную настройку «Анимации в Windows» / «Затухание или скольжение меню».
        if (!MotionEnabled) return;
        if (popup.Child is not FrameworkElement child) return;
        try
        {
            var existing = child.RenderTransform;
            if (existing != null && !_motionRoots.Contains(child) && existing != Transform.Identity && !existing.Value.IsIdentity)
                return; // у корня попапа уже есть собственная трансформация — не ломаем её

            _motionRoots.Add(child);
            var fromMouse = popup.Placement == PlacementMode.MousePoint;
            double fromY = fromMouse ? -4 : -6;
            const double fromScale = 0.98;

            // База — нейтральные значения: после окончания анимации (FillBehavior.Stop)
            // элемент остаётся ровно в обычном состоянии.
            var scale = new ScaleTransform(1, 1);
            var translate = new TranslateTransform(0, 0);
            var group = new TransformGroup();
            group.Children.Add(scale);
            group.Children.Add(translate);
            child.RenderTransformOrigin = PopupTransformOrigin(popup);
            child.RenderTransform = group;

            scale.BeginAnimation(ScaleTransform.ScaleXProperty, SplineAnim(fromScale, 1, TimeSpan.FromMilliseconds(PopupMotionMs)));
            scale.BeginAnimation(ScaleTransform.ScaleYProperty, SplineAnim(fromScale, 1, TimeSpan.FromMilliseconds(PopupMotionMs)));
            translate.BeginAnimation(TranslateTransform.YProperty, SplineAnim(fromY, 0, TimeSpan.FromMilliseconds(PopupMotionMs)));
            child.BeginAnimation(UIElement.OpacityProperty, SplineAnim(0, 1, TimeSpan.FromMilliseconds(140)));
        }
        catch
        {
            // анимация — только украшение, сбой не должен мешать открытию попапа
        }
    }

    // ───────────────────────────── вкладки ─────────────────────────────

    private readonly HashSet<BrowserTab> _pendingTabEntrance = new();

    private void MaybePlayTabEntrance(BrowserTab tab)
    {
        if (!_pendingTabEntrance.Remove(tab)) return;
        PlayTabEntrance(tab);
    }

    /// <summary>Мягкое появление новой вкладки в ленте: fade + лёгкий подъём и масштаб.</summary>
    private void PlayTabEntrance(BrowserTab tab)
    {
        if (tab.TabVisual == null) return;
        var el = tab.TabVisual;
        el.Opacity = 1;
        if (!IsLoaded || !MotionEnabled) return;
        try
        {
            var vertical = _settings.VerticalTabs;
            var scale = new ScaleTransform(1, 1);
            var translate = new TranslateTransform(0, 0);
            var group = new TransformGroup();
            group.Children.Add(scale);
            group.Children.Add(translate);
            el.RenderTransformOrigin = vertical ? new Point(0, 0.5) : new Point(0.5, 1);
            el.RenderTransform = group;

            var duration = TimeSpan.FromMilliseconds(340);
            scale.BeginAnimation(ScaleTransform.ScaleXProperty, SplineAnim(0.94, 1, duration));
            scale.BeginAnimation(ScaleTransform.ScaleYProperty, SplineAnim(0.94, 1, duration));
            translate.BeginAnimation(TranslateTransform.XProperty, SplineAnim(vertical ? -12 : 0, 0, duration));
            translate.BeginAnimation(TranslateTransform.YProperty, SplineAnim(vertical ? 0 : 8, 0, duration));
            el.BeginAnimation(UIElement.OpacityProperty, SplineAnim(0, 1, TimeSpan.FromMilliseconds(240)));
        }
        catch
        {
            // появление вкладки не должно зависеть от анимации
        }
    }

    // ───────────────────────────── ширина колонок (боковые панели) ─────────────────────────────

    private sealed class ColumnTween
    {
        public ColumnDefinition Column = null!;
        public double From;
        public double To;
        public long StartMs;
        public int DurationMs;
        public Action? Done;
    }

    private readonly List<ColumnTween> _columnTweens = new();
    private bool _columnTweenHooked;

    /// <summary>
    /// Плавно меняет ширину колонки Grid по easeOutQuint (cubic-bezier(.22,1,.36,1)).
    /// Кадры считает общий CompositionTarget.Rendering, который подключается только
    /// на время анимации и сразу отключается в простое.
    /// </summary>
    private void AnimateColumnWidth(ColumnDefinition? column, double from, double to, int durationMs, Action? done = null)
    {
        if (column == null) { done?.Invoke(); return; }
        CancelColumnTweens(column);
        if (!MotionEnabled || !IsLoaded || durationMs <= 0 || Math.Abs(from - to) < 0.5)
        {
            column.Width = new GridLength(to);
            done?.Invoke();
            return;
        }
        column.Width = new GridLength(from);
        _columnTweens.Add(new ColumnTween
        {
            Column = column,
            From = from,
            To = to,
            StartMs = Environment.TickCount64,
            DurationMs = durationMs,
            Done = done
        });
        if (_columnTweenHooked) return;
        _columnTweenHooked = true;
        CompositionTarget.Rendering += OnColumnTweenFrame;
    }

    private void CancelColumnTweens(ColumnDefinition? column)
    {
        if (column == null) return;
        for (var i = _columnTweens.Count - 1; i >= 0; i--)
            if (ReferenceEquals(_columnTweens[i].Column, column)) _columnTweens.RemoveAt(i);
        UnhookColumnTweensIfIdle();
    }

    private void UnhookColumnTweensIfIdle()
    {
        if (_columnTweens.Count > 0 || !_columnTweenHooked) return;
        _columnTweenHooked = false;
        CompositionTarget.Rendering -= OnColumnTweenFrame;
    }

    private void OnColumnTweenFrame(object? sender, EventArgs e)
    {
        if (_columnTweens.Count == 0)
        {
            UnhookColumnTweensIfIdle();
            return;
        }
        var now = Environment.TickCount64;
        List<ColumnTween>? finished = null;
        for (var i = _columnTweens.Count - 1; i >= 0; i--)
        {
            var tw = _columnTweens[i];
            var t = Math.Clamp((now - tw.StartMs) / (double)tw.DurationMs, 0, 1);
            var eased = 1 - Math.Pow(1 - t, 5); // easeOutQuint = cubic-bezier(.22,1,.36,1)
            tw.Column.Width = new GridLength(t >= 1 ? tw.To : tw.From + (tw.To - tw.From) * eased);
            if (t < 1) continue;
            _columnTweens.RemoveAt(i);
            (finished ??= new List<ColumnTween>()).Add(tw);
        }
        UnhookColumnTweensIfIdle();
        if (finished == null) return;
        for (var i = finished.Count - 1; i >= 0; i--)
        {
            try { finished[i].Done?.Invoke(); } catch { }
        }
    }
}
