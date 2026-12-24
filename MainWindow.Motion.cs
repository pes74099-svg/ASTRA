using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace Astra;

/// <summary>
/// Микроанимации WPF-интерфейса: попапы появляются с лёгким подъёмом и масштабом
/// (кривая cubic-bezier(.22,1,.36,1)). Анимация запускается только в момент открытия,
/// не создаёт фоновых таймеров и пропускается, если анимации отключены в Windows.
/// </summary>
public partial class MainWindow
{
    private const double PopupMotionMs = 200;
    private static readonly KeySpline PopupEase = CreatePopupEase();
    private readonly HashSet<FrameworkElement> _motionRoots = new();

    private static KeySpline CreatePopupEase()
    {
        var spline = new KeySpline(new Point(0.22, 1), new Point(0.36, 1));
        spline.Freeze();
        return spline;
    }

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

    private void BeginPopupEntrance(Popup popup)
    {
        // Уважаем системную настройку «Анимации в Windows» / «Затухание или скольжение меню».
        if (!SystemParameters.MenuAnimation) return;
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
            child.RenderTransformOrigin = fromMouse ? new Point(0, 0) : new Point(0.5, 0);
            child.RenderTransform = group;

            scale.BeginAnimation(ScaleTransform.ScaleXProperty, MotionSpline(fromScale, 1, PopupMotionMs));
            scale.BeginAnimation(ScaleTransform.ScaleYProperty, MotionSpline(fromScale, 1, PopupMotionMs));
            translate.BeginAnimation(TranslateTransform.YProperty, MotionSpline(fromY, 0, PopupMotionMs));
            child.BeginAnimation(UIElement.OpacityProperty, MotionSpline(0, 1, 140));
        }
        catch
        {
            // анимация — только украшение, сбой не должен мешать открытию попапа
        }
    }

    private static DoubleAnimationUsingKeyFrames MotionSpline(double from, double to, double ms)
    {
        var anim = new DoubleAnimationUsingKeyFrames { FillBehavior = FillBehavior.Stop };
        anim.KeyFrames.Add(new SplineDoubleKeyFrame(from, KeyTime.FromTimeSpan(TimeSpan.Zero)));
        anim.KeyFrames.Add(new SplineDoubleKeyFrame(to, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(ms)))
        {
            KeySpline = PopupEase
        });
        anim.Freeze();
        return anim;
    }
}
