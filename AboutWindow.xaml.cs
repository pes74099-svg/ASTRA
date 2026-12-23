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

        var version = "1.2.4";
        try
        {
            var v = System.Reflection.Assembly.GetExecutingAssembly().GetName().Version;
            if (v != null) version = $"{v.Major}.{v.Minor}.{Math.Max(0, v.Build)}";
        }
        catch { }
        VersionText.Text = "ASTRA " + version;
        var profile = Astra.Services.SettingsStore.IsPortable
            ? "Профиль: портативный (ASTRA-Data рядом с ASTRA.exe)"
            : "Профиль: %APPDATA%\\ASTRA";
        DetailsText.Text =
            $"Версия {version} · C# / .NET 8 · WPF · WebView2\n" +
            $"WebView2 Runtime: {runtime}\n" +
            profile + "\n" +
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
