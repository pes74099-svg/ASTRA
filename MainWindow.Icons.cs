using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media.Imaging;
using Astra.Services;

namespace Astra;

/// <summary>
/// Варианты иконки ASTRA: меняют значок окна/панели задач и знак на новой вкладке.
/// Сами .ico лежат в Assets/Icons и копируются рядом с exe; classic — исходный Assets/astra.ico.
/// </summary>
public partial class MainWindow
{
    private const uint WmSetIcon = 0x0080;
    private const uint ImageIcon = 1;
    private const uint LrLoadFromFile = 0x0010;

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr LoadImage(IntPtr hInst, string name, uint type, int cx, int cy, uint flags);

    [DllImport("user32.dll")]
    private static extern IntPtr SendMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool DestroyIcon(IntPtr hIcon);

    private IntPtr _appIconSmall;
    private IntPtr _appIconBig;
    private string _appIconWpfApplied = "";
    private string _appIconNativeApplied = "";

    private static string? ResolveAppIconPath(string id)
    {
        var baseDir = AppContext.BaseDirectory;
        var safeId = SettingsStore.NormalizeAppIcon(id);
        var rel = safeId == "classic"
            ? Path.Combine("Assets", "astra.ico")
            : Path.Combine("Assets", "Icons", "astra-" + safeId + ".ico");
        var full = Path.Combine(baseDir, rel);
        if (File.Exists(full)) return full;
        var fallback = Path.Combine(baseDir, "Assets", "astra.ico");
        return File.Exists(fallback) ? fallback : null;
    }

    private void ApplyAppIcon()
    {
        try
        {
            var id = SettingsStore.NormalizeAppIcon(_settings.AppIcon);
            var path = ResolveAppIconPath(id);
            if (path == null) return;

            if (_appIconWpfApplied != id)
            {
                var frame = BitmapFrame.Create(new Uri(path, UriKind.Absolute), BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
                Icon = frame;
                _appIconWpfApplied = id;
            }

            var hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd == IntPtr.Zero)
            {
                _appIconNativeApplied = "";
                return;
            }
            if (_appIconNativeApplied == id) return;

            var small = LoadImage(IntPtr.Zero, path, ImageIcon, 16, 16, LrLoadFromFile);
            var big = LoadImage(IntPtr.Zero, path, ImageIcon, 32, 32, LrLoadFromFile);
            var oldSmall = _appIconSmall;
            var oldBig = _appIconBig;
            if (small != IntPtr.Zero)
            {
                SendMessage(hwnd, WmSetIcon, IntPtr.Zero, small);
                _appIconSmall = small;
            }
            if (big != IntPtr.Zero)
            {
                SendMessage(hwnd, WmSetIcon, new IntPtr(1), big);
                _appIconBig = big;
            }
            if (_appIconSmall != oldSmall && oldSmall != IntPtr.Zero) { try { DestroyIcon(oldSmall); } catch { } }
            if (_appIconBig != oldBig && oldBig != IntPtr.Zero) { try { DestroyIcon(oldBig); } catch { } }
            _appIconNativeApplied = (small != IntPtr.Zero || big != IntPtr.Zero) ? id : "";
            App.Log("APP ICON set=" + id + " file=" + Path.GetFileName(path));
        }
        catch (Exception ex)
        {
            App.Log("APP ICON ERROR: " + ex.Message);
        }
    }
}
