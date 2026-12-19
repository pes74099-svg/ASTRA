using System.Windows;
using System.Windows.Input;
using Microsoft.Web.WebView2.Core;

namespace Astra;

public partial class AboutWindow : Window
{
    public AboutWindow()
    {
        InitializeComponent();
        var runtime = "не найден";
        try
        {
            var v = CoreWebView2Environment.GetAvailableBrowserVersionString();
            if (!string.IsNullOrWhiteSpace(v))
            {
                var parts = v.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                runtime = parts.Length > 0 ? parts[0] : v;
            }
        }
        catch { }

        DetailsText.Text =
            "Версия 1.1 · C# / .NET 8 · WPF · WebView2\n" +
            $"WebView2 Runtime: {runtime}\n" +
            "Профиль: %APPDATA%\\ASTRA\n" +
            "Звёздное поле и ASCII-глаз работают локально, без внешних библиотек и CDN.";
        Loaded += (_, _) => Activate();
    }

    private void Root_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState == MouseButtonState.Pressed)
        {
            try { DragMove(); } catch { }
        }
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();
}
