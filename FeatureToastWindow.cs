using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace Astra;

/// <summary>
/// Небольшое независимое уведомление ASTRA (капсула времени, радар изменений, завершение загрузки).
/// Показывается поверх остальных окон, не забирает фокус и не мешает работе; исчезает само.
/// Анимация — только opacity, 150 мс, отключается при системном «уменьшить движение».
/// </summary>
public sealed class FeatureToastWindow : Window
{
    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static extern IntPtr GetWindowLongPtr(IntPtr hWnd, int nIndex);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
    private static extern IntPtr SetWindowLongPtr(IntPtr hWnd, int nIndex, IntPtr dwNewLong);

    private readonly DispatcherTimer _life = new();
    private bool _closing;

    public FeatureToastWindow(string title, string message, Action? onClick = null, int seconds = 7)
    {
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        Topmost = true;
        ShowInTaskbar = false;
        ShowActivated = false;
        ResizeMode = ResizeMode.NoResize;
        SizeToContent = SizeToContent.Height;
        Width = 368;
        Left = SystemParameters.WorkArea.Right - Width - 14;
        Top = SystemParameters.WorkArea.Bottom - 92;
        Focusable = false;

        var border = new Border
        {
            Background = new SolidColorBrush(Color.FromRgb(0x16, 0x15, 0x12)),
            BorderBrush = new SolidColorBrush(Color.FromRgb(0x3a, 0x35, 0x2b)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(14, 11, 14, 12),
            Margin = new Thickness(6, 6, 6, 6),
            Cursor = onClick != null ? Cursors.Hand : Cursors.Arrow,
            Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 20, ShadowDepth = 3, Direction = 270, Opacity = 0.35, Color = Colors.Black }
        };
        var stack = new StackPanel();
        var titleRow = new StackPanel { Orientation = Orientation.Horizontal };
        var dot = new Border
        {
            Width = 7, Height = 7, CornerRadius = new CornerRadius(4),
            Background = new SolidColorBrush(Color.FromRgb(0xC7, 0xA7, 0x6B)),
            VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0)
        };
        titleRow.Children.Add(dot);
        titleRow.Children.Add(new TextBlock
        {
            Text = title,
            FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI"),
            FontSize = 12.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = new SolidColorBrush(Color.FromRgb(0xE6, 0xC9, 0x8A)),
            TextTrimming = TextTrimming.CharacterEllipsis
        });
        stack.Children.Add(titleRow);
        stack.Children.Add(new TextBlock
        {
            Text = message ?? "",
            FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI"),
            FontSize = 12,
            Foreground = new SolidColorBrush(Color.FromRgb(0xE9, 0xE5, 0xDC)),
            TextWrapping = TextWrapping.Wrap,
            LineHeight = 17,
            Margin = new Thickness(0, 5, 0, 0),
            MaxHeight = 86,
            TextTrimming = TextTrimming.CharacterEllipsis
        });
        border.Child = stack;
        Content = border;

        border.MouseLeftButtonUp += (_, e) =>
        {
            e.Handled = true;
            try { onClick?.Invoke(); } catch { }
            BeginClose();
        };

        _life.Interval = TimeSpan.FromSeconds(Math.Clamp(seconds, 2, 30));
        _life.Tick += (_, _) => BeginClose();

        // Уведомление не должно активироваться по клику и попадать в Alt+Tab.
        SourceInitialized += (_, _) =>
        {
            try
            {
                var hwnd = new System.Windows.Interop.WindowInteropHelper(this).Handle;
                if (hwnd == IntPtr.Zero) return;
                var ex = GetWindowLongPtr(hwnd, -20).ToInt64();
                ex |= 0x08000000L /* WS_EX_NOACTIVATE */ | 0x00000080L /* WS_EX_TOOLWINDOW */;
                SetWindowLongPtr(hwnd, -20, new IntPtr(ex));
            }
            catch { }
        };

        Loaded += (_, _) =>
        {
            try
            {
                var work = SystemParameters.WorkArea;
                Left = work.Right - ActualWidth - 10;
                Top = work.Bottom - ActualHeight - 10;
            }
            catch { }
            var animate = true;
            try { animate = SystemParameters.ClientAreaAnimation && SystemParameters.MenuAnimation; } catch { }
            if (animate)
            {
                Opacity = 0;
                BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(150))
                {
                    EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut }
                });
            }
            else Opacity = 1;
            _life.Start();
        };
        Closed += (_, _) => { try { _life.Stop(); } catch { } };
    }

    private void BeginClose()
    {
        if (_closing) return;
        _closing = true;
        try { _life.Stop(); } catch { }
        var animate = false;
        try { animate = SystemParameters.ClientAreaAnimation && SystemParameters.MenuAnimation; } catch { }
        if (!animate) { try { Close(); } catch { } return; }
        var fade = new DoubleAnimation(Opacity, 0, TimeSpan.FromMilliseconds(130))
        {
            EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseIn }
        };
        fade.Completed += (_, _) => { try { Close(); } catch { } };
        try { BeginAnimation(OpacityProperty, fade); } catch { try { Close(); } catch { } }
    }
}
