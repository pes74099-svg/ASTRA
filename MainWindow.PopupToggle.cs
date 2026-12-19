using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Input;

namespace Astra;

/// <summary>
/// Переключатели попапов (меню, загрузки, рабочие пространства, сведения о сайте,
/// перевод, быстрые вкладки). WPF при StaysOpen="False" закрывает попап на mouse-down
/// вне его, поэтому к моменту Click по кнопке-триггеру IsOpen уже false и обработчик
/// открывал попап заново. Событие Closed приходит с задержкой анимации (150 мс),
/// поэтому ловим синхронное изменение IsOpen и «съедаем» этот Click.
/// </summary>
public partial class MainWindow
{
    private readonly Dictionary<Popup, long> _popupTriggerClosedAt = new();

    private void InitPopupToggles()
    {
        TrackTogglePopup(MenuPopup, MenuBtn);
        TrackTogglePopup(DownloadsPopup, DownloadsBtn);
        TrackTogglePopup(WorkspacePopup, WorkspaceBtn, SidebarWorkspaceBtn);
        TrackTogglePopup(SiteInfoPopup, LockBtn);
        TrackTogglePopup(TranslatePopup, TranslateBtn);
        TrackTogglePopup(TabSearchPopup, QuickTabsBtn);
    }

    private void TrackTogglePopup(Popup? popup, params FrameworkElement?[] triggers)
    {
        if (popup == null) return;
        try
        {
            var descriptor = DependencyPropertyDescriptor.FromProperty(Popup.IsOpenProperty, typeof(Popup));
            if (descriptor == null) return;
            descriptor.AddValueChanged(popup, (_, _) =>
            {
                try
                {
                    if (popup.IsOpen) return;
                    if (Mouse.LeftButton != MouseButtonState.Pressed) return;
                    if (IsPointerOverAny(triggers))
                        _popupTriggerClosedAt[popup] = Environment.TickCount64;
                }
                catch { }
            });
        }
        catch { }
    }

    private bool ConsumeTriggerToggleClose(Popup? popup)
    {
        if (popup == null) return false;
        if (!_popupTriggerClosedAt.TryGetValue(popup, out var at)) return false;
        _popupTriggerClosedAt.Remove(popup);
        return Environment.TickCount64 - at <= 1500;
    }

    private static bool IsPointerOverAny(FrameworkElement?[] triggers)
    {
        foreach (var el in triggers)
        {
            if (el == null || !el.IsVisible || el.ActualWidth <= 0 || el.ActualHeight <= 0) continue;
            try
            {
                var p = Mouse.GetPosition(el);
                if (p.X >= 0 && p.Y >= 0 && p.X <= el.ActualWidth && p.Y <= el.ActualHeight) return true;
            }
            catch { }
        }
        return false;
    }
}
