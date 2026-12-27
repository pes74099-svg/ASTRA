using System.Diagnostics;
using Microsoft.Win32;

namespace Astra.Services;

/// <summary>
/// Регистрирует ASTRA в HKCU как браузер (Capabilities, ProgID для http/https и HTML-файлов)
/// и открывает системную страницу «Приложения по умолчанию». Сам выбор браузера по умолчанию
/// в Windows 10/11 делает только пользователь в Параметрах: UserChoice защищён системой.
/// </summary>
public static class DefaultBrowserService
{
    public const string AppKeyName = "ASTRA";
    public const string UrlProgId = "ASTRAURL";
    public const string HtmlProgId = "ASTRAHTML";
    private const string CapabilitiesSubKey = @"Software\Clients\StartMenuInternet\ASTRA\Capabilities";

    public static bool IsIsolated =>
        Environment.GetEnvironmentVariable("ASTRA_ISOLATED") == "1" ||
        Environment.GetEnvironmentVariable("ASTRA_QA_OFFSCREEN") == "1";

    public static bool Register()
    {
        if (IsIsolated) return false;
        try
        {
            var exe = Environment.ProcessPath;
            if (string.IsNullOrWhiteSpace(exe) || !System.IO.File.Exists(exe)) return false;
            var quotedExe = "\"" + exe + "\"";
            var icon = exe + ",0";
            var openCommand = quotedExe + " \"%1\"";

            // Повторный запуск не переписывает реестр синхронно, если всё уже указывает на этот exe.
            if (AlreadyRegistered(quotedExe, icon, openCommand)) return false;

            RegisterProgId(UrlProgId, "ASTRA URL", icon, openCommand, urlProtocol: true);
            RegisterProgId(HtmlProgId, "ASTRA HTML Document", icon, openCommand, urlProtocol: false);

            using (var cap = Registry.CurrentUser.CreateSubKey(CapabilitiesSubKey))
            {
                cap.SetValue("ApplicationName", "ASTRA");
                cap.SetValue("ApplicationDescription", "ASTRA — спокойный браузер для Windows с живой новой вкладкой");
                cap.SetValue("ApplicationIcon", icon);
            }
            using (var ua = Registry.CurrentUser.CreateSubKey(CapabilitiesSubKey + @"\URLAssociations"))
            {
                ua.SetValue("http", UrlProgId);
                ua.SetValue("https", UrlProgId);
            }
            using (var fa = Registry.CurrentUser.CreateSubKey(CapabilitiesSubKey + @"\FileAssociations"))
            {
                foreach (var ext in new[] { ".htm", ".html", ".shtml", ".xhtml" })
                    fa.SetValue(ext, HtmlProgId);
            }
            using (var sm = Registry.CurrentUser.CreateSubKey(CapabilitiesSubKey + @"\StartMenu"))
                sm.SetValue("StartMenuInternet", AppKeyName);

            using (var client = Registry.CurrentUser.CreateSubKey(@"Software\Clients\StartMenuInternet\ASTRA"))
                client.SetValue("", AppKeyName);
            using (var di = Registry.CurrentUser.CreateSubKey(@"Software\Clients\StartMenuInternet\ASTRA\DefaultIcon"))
                di.SetValue("", icon);
            using (var cmd = Registry.CurrentUser.CreateSubKey(@"Software\Clients\StartMenuInternet\ASTRA\shell\open\command"))
                cmd.SetValue("", quotedExe);

            using (var reg = Registry.CurrentUser.CreateSubKey(@"Software\RegisteredApplications"))
                reg.SetValue(AppKeyName, CapabilitiesSubKey);
            return true;
        }
        catch (Exception ex)
        {
            try { App.Log("DEFAULT BROWSER REGISTER ERROR: " + ex.Message); } catch { }
            return false;
        }
    }

    private static bool AlreadyRegistered(string quotedExe, string icon, string openCommand)
    {
        return ValueEquals(CapabilitiesSubKey, "ApplicationName", "ASTRA")
            && ValueEquals(CapabilitiesSubKey, "ApplicationDescription", "ASTRA — спокойный браузер для Windows с живой новой вкладкой")
            && ValueEquals(CapabilitiesSubKey, "ApplicationIcon", icon)
            && ValueEquals(CapabilitiesSubKey + @"\URLAssociations", "http", UrlProgId)
            && ValueEquals(CapabilitiesSubKey + @"\URLAssociations", "https", UrlProgId)
            && ValueEquals(CapabilitiesSubKey + @"\FileAssociations", ".htm", HtmlProgId)
            && ValueEquals(CapabilitiesSubKey + @"\FileAssociations", ".html", HtmlProgId)
            && ValueEquals(CapabilitiesSubKey + @"\FileAssociations", ".shtml", HtmlProgId)
            && ValueEquals(CapabilitiesSubKey + @"\FileAssociations", ".xhtml", HtmlProgId)
            && ValueEquals(CapabilitiesSubKey + @"\StartMenu", "StartMenuInternet", AppKeyName)
            && ValueEquals(@"Software\RegisteredApplications", AppKeyName, CapabilitiesSubKey)
            && ValueEquals(@"Software\Clients\StartMenuInternet\ASTRA", "", AppKeyName)
            && ValueEquals(@"Software\Clients\StartMenuInternet\ASTRA\DefaultIcon", "", icon)
            && ValueEquals(@"Software\Clients\StartMenuInternet\ASTRA\shell\open\command", "", quotedExe)
            && ValueEquals(@"Software\Classes\" + UrlProgId, "", "ASTRA URL")
            && ValueEquals(@"Software\Classes\" + UrlProgId, "FriendlyTypeName", "ASTRA URL")
            && ValueEquals(@"Software\Classes\" + UrlProgId, "URL Protocol", "")
            && ValueEquals(@"Software\Classes\" + UrlProgId + @"\DefaultIcon", "", icon)
            && ValueEquals(@"Software\Classes\" + UrlProgId + @"\shell", "", "open")
            && ValueEquals(@"Software\Classes\" + UrlProgId + @"\shell\open\command", "", openCommand)
            && ValueEquals(@"Software\Classes\" + HtmlProgId, "", "ASTRA HTML Document")
            && ValueEquals(@"Software\Classes\" + HtmlProgId, "FriendlyTypeName", "ASTRA HTML Document")
            && ValueEquals(@"Software\Classes\" + HtmlProgId + @"\DefaultIcon", "", icon)
            && ValueEquals(@"Software\Classes\" + HtmlProgId + @"\shell", "", "open")
            && ValueEquals(@"Software\Classes\" + HtmlProgId + @"\shell\open\command", "", openCommand);
    }

    private static bool ValueEquals(string subKey, string valueName, string expected)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(subKey, writable: false);
            return key != null && string.Equals(key.GetValue(valueName) as string, expected, StringComparison.Ordinal);
        }
        catch
        {
            return false;
        }
    }

    private static void RegisterProgId(string progId, string friendlyName, string icon, string openCommand, bool urlProtocol)
    {
        var baseKey = @"Software\Classes\" + progId;
        using (var k = Registry.CurrentUser.CreateSubKey(baseKey))
        {
            k.SetValue("", friendlyName);
            k.SetValue("FriendlyTypeName", friendlyName);
            if (urlProtocol) k.SetValue("URL Protocol", "");
        }
        using (var k = Registry.CurrentUser.CreateSubKey(baseKey + @"\DefaultIcon"))
            k.SetValue("", icon);
        using (var k = Registry.CurrentUser.CreateSubKey(baseKey + @"\shell"))
            k.SetValue("", "open");
        using (var k = Registry.CurrentUser.CreateSubKey(baseKey + @"\shell\open\command"))
            k.SetValue("", openCommand);
    }

    public static void OpenDefaultAppsSettings()
    {
        if (IsIsolated) return;
        try
        {
            Register();
            Process.Start(new ProcessStartInfo("ms-settings:defaultapps") { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            try { App.Log("DEFAULT APPS SETTINGS ERROR: " + ex.Message); } catch { }
        }
    }
}
