using System.Windows;
using Microsoft.Web.WebView2.Wpf;

namespace Astra;

/// <summary>
/// WebView2 для WPF с защитой от падений в финализаторе HwndHost.
/// Известная проблема WebView2 WPF: если контрол не освобождён на UI-потоке или Dispose бросил
/// COM-исключение, финализатор на фоновом потоке повторно вызывает Dispose(false) и любое
/// исключение оттуда завершает процесс (FailFast / 0xe0434352). Здесь такие исключения
/// перехватываются, а после сбоя явного Dispose финализация подавляется.
/// </summary>
public sealed class SafeWebView2 : WebView2
{
    protected override void Dispose(bool disposing)
    {
        if (!disposing)
        {
            // Финализатор: исключение из него .NET превращает в немедленное падение процесса.
            try { base.Dispose(false); } catch { }
            return;
        }

        try
        {
            base.Dispose(true);
        }
        catch (Exception ex)
        {
            try { App.Log("WEBVIEW2 DISPOSE: " + ex.GetType().Name + ": " + ex.Message); } catch { }
            try { base.Dispose(false); } catch { }
            try { GC.SuppressFinalize(this); } catch { }
        }
    }
}
