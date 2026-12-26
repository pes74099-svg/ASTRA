using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using Astra.Services;

namespace Astra;

/// <summary>
/// QR-код адреса текущей страницы: показ в попапе у меню, копирование ссылки
/// и сохранение PNG в папку загрузок.
/// </summary>
public partial class MainWindow
{
    private const int QrBitmapScale = 8;

    private BrowserTab? _qrTab;
    private string _qrUrl = "";

    private void InitQrShare()
    {
        // Состояние попапа живёт в полях; инициализация нужна для единообразия с другими фичами.
    }

    private void MenuQrCode_Click(object sender, RoutedEventArgs e)
    {
        MenuPopup.IsOpen = false;
        OpenQrPopup();
    }

    private void OpenQrPopup()
    {
        if (QrPopup == null || QrBorder == null) return;
        if (QrPopup.IsOpen) { QrPopup.IsOpen = false; return; }
        var tab = _activeTab;
        if (tab == null || tab.IsClosed) return;
        var url = tab.Url ?? "";
        if (!IsWebPageUrl(url) ||
            !(url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
              url.StartsWith("https://", StringComparison.OrdinalIgnoreCase)))
        {
            ShowPageToast(tab, "QR-код доступен только для веб-страниц");
            return;
        }
        if (!Uri.TryCreate(url, UriKind.Absolute, out _))
        {
            ShowPageToast(tab, "Не удалось построить QR-код для этого адреса");
            return;
        }

        BitmapSource bitmap;
        try
        {
            bitmap = QrCode.RenderBitmap(url, QrBitmapScale, 4);
        }
        catch (ArgumentException)
        {
            ShowPageToast(tab, "Ссылка слишком длинная для QR-кода");
            return;
        }
        catch (Exception ex)
        {
            App.Log("QR OPEN: " + ex.Message);
            ShowPageToast(tab, "Не удалось построить QR-код");
            return;
        }

        CloseOmnibox();
        HideLinkPreview();
        _qrTab = tab;
        _qrUrl = url;
        var host = HostOf(url);
        if (QrHostText != null)
        {
            QrHostText.Text = host.Length > 0 ? host : "Страница";
            QrHostText.ToolTip = host;
        }
        if (QrUrlText != null)
        {
            QrUrlText.Text = url;
            QrUrlText.ToolTip = url;
        }
        if (QrImage != null) QrImage.Source = bitmap;
        QrPopup.IsOpen = true;
        FocusPopupElementSoon(QrBorder);
    }

    private void HideQrPopup()
    {
        if (QrPopup != null && QrPopup.IsOpen) QrPopup.IsOpen = false;
        _qrTab = null;
        _qrUrl = "";
    }

    private void QrPopup_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape) return;
        e.Handled = true;
        HideQrPopup();
        FocusActiveContent();
    }

    private void QrCopyBtn_Click(object sender, RoutedEventArgs e)
    {
        var tab = _qrTab;
        var url = _qrUrl;
        if (tab == null || tab.IsClosed || string.IsNullOrWhiteSpace(url)) return;
        try
        {
            Clipboard.SetText(url);
            ShowPageToast(tab, "Ссылка скопирована");
        }
        catch (Exception ex)
        {
            App.Log("QR COPY: " + ex.Message);
            ShowPageToast(tab, "Не удалось скопировать ссылку");
        }
    }

    private void QrSaveBtn_Click(object sender, RoutedEventArgs e)
    {
        var tab = _qrTab;
        var url = _qrUrl;
        if (tab == null || tab.IsClosed || string.IsNullOrWhiteSpace(url)) return;
        try
        {
            var bitmap = QrCode.RenderBitmap(url, QrBitmapScale, 4);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            var file = DownloadManager.NextFilePath(SafeFileStem(tab) + "-qr.png");
            using (var fs = File.Create(file))
                encoder.Save(fs);
            _downloads.AddLocalFile(file, url, tab.IsPrivate || IsEphemeralFeatureTab(tab));
            if (!tab.IsClosed) ShowPageToast(tab, "QR-код сохранён в Загрузки (PNG)");
        }
        catch (ArgumentException)
        {
            if (!tab.IsClosed) ShowPageToast(tab, "Ссылка слишком длинная для QR-кода");
        }
        catch (Exception ex)
        {
            App.Log("QR SAVE: " + ex.Message);
            if (!tab.IsClosed) ShowPageToast(tab, "Не удалось сохранить QR-код");
        }
    }
}
