using System.Windows;
using System.Windows.Controls;
using Astra.Services;

namespace Astra;

/// <summary>
/// Кнопки панели инструментов справа от адресной строки (в духе Firefox): перевод, режим чтения,
/// закладки, список для чтения, заметки «Мой поток», разделённый экран и снимок страницы.
/// </summary>
public partial class MainWindow
{
    private void BookmarksToolbarBtn_Click(object sender, RoutedEventArgs e) =>
        _ = CreateTabAsync(InternalUrl("bookmarks"), activate: true);

    private void ReadingToolbarBtn_Click(object sender, RoutedEventArgs e) => OpenReadingList();

    private void NotesToolbarBtn_Click(object sender, RoutedEventArgs e) => ToggleNotesPanel();

    private void SplitToolbarBtn_Click(object sender, RoutedEventArgs e) => ToggleSplitScreen();

    private void ScreenshotToolbarBtn_Click(object sender, RoutedEventArgs e) => _ = CapturePageScreenshotAsync();

    /// <summary>Подсветка активных переключателей на панели (заметки, разделённый экран).</summary>
    private void UpdateToolbarButtons()
    {
        try
        {
            var accent = "AccentInkBrush";
            var idle = "MutedBrush";
            if (NotesToolbarBtn != null)
                NotesToolbarBtn.SetResourceReference(Control.ForegroundProperty, _settings.NotesOpen && NotesColumn != null && NotesColumn.Width.Value > 0 ? accent : idle);
            if (SplitToolbarBtn != null)
                SplitToolbarBtn.SetResourceReference(Control.ForegroundProperty, IsSplitActive ? accent : idle);
            if (ReadingToolbarBtn != null)
            {
                var t = _activeTab;
                var saved = t != null && !t.IsClosed && !t.IsNewTab && !t.IsInternal && ReadingListStore.Contains(t.Url);
                ReadingToolbarBtn.SetResourceReference(Control.ForegroundProperty, saved ? accent : idle);
                ReadingToolbarBtn.ToolTip = saved
                    ? "Список для чтения · страница сохранена (Ctrl+Shift+L — убрать)"
                    : "Список для чтения (Ctrl+Shift+L — добавить страницу)";
            }
        }
        catch { }
    }
}
