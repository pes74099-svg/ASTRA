using System.IO;
using System.Text;

namespace Astra.Services;

/// <summary>
/// Надёжная запись небольших файлов данных ASTRA (JSON, заметки): пишем во временный файл
/// с flush на диск, затем подменяем основной и сохраняем предыдущую версию как .bak.
/// Чтение умеет восстановиться из .bak, если основной файл отсутствует или повреждён.
/// </summary>
public static class AtomicFile
{
    private static readonly UTF8Encoding Utf8NoBom = new(false);

    public static void WriteAllText(string path, string content, bool updateBackup = true)
    {
        var tmp = path + ".tmp";
        try
        {
            var dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            using (var fs = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None, 16 * 1024, FileOptions.WriteThrough))
            using (var sw = new StreamWriter(fs, Utf8NoBom))
            {
                sw.Write(content);
                sw.Flush();
                try { fs.Flush(true); } catch { }
            }
            if (File.Exists(path))
            {
                if (updateBackup)
                {
                    var bak = path + ".bak";
                    try
                    {
                        File.Replace(tmp, path, bak, ignoreMetadataErrors: true);
                    }
                    catch
                    {
                        // File.Replace недоступен на некоторых ФС/сетевых путях — безопасный фолбэк.
                        try { File.Copy(path, bak, true); } catch { }
                        File.Move(tmp, path, true);
                    }
                }
                else
                {
                    File.Move(tmp, path, true);
                }
            }
            else
            {
                File.Move(tmp, path, true);
            }
        }
        catch
        {
            // Последний шанс — прямая запись; ошибки записи данных не должны ронять браузер.
            try
            {
                var dir = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                File.WriteAllText(path, content, Utf8NoBom);
            }
            catch { }
        }
        finally
        {
            try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
        }
    }

    public static string? ReadAllTextOrNull(string path)
    {
        try
        {
            if (File.Exists(path)) return File.ReadAllText(path);
        }
        catch { }
        return null;
    }

    /// <summary>
    /// Читает JSON из основного файла; если его нет или он повреждён, пробует .bak и
    /// восстанавливает основной файл из резервной копии.
    /// </summary>
    public static T? ReadJson<T>(string path, Func<string, T?> parse) where T : class
    {
        var text = ReadAllTextOrNull(path);
        if (text != null)
        {
            var value = SafeParse(text, parse);
            if (value != null) return value;
        }
        var bak = ReadAllTextOrNull(path + ".bak");
        if (bak != null)
        {
            var value = SafeParse(bak, parse);
            if (value != null)
            {
                // Восстанавливаем основной файл, не затирая хороший .bak повреждённой версией.
                WriteAllText(path, bak, updateBackup: false);
                return value;
            }
        }
        return null;
    }

    /// <summary>Сохраняет копию повреждённого файла для диагностики (.corrupt).</summary>
    public static void Quarantine(string path)
    {
        try
        {
            if (!File.Exists(path)) return;
            var copy = path + ".corrupt";
            File.Copy(path, copy, true);
        }
        catch { }
    }

    private static T? SafeParse<T>(string text, Func<string, T?> parse) where T : class
    {
        try { return parse(text); }
        catch { return null; }
    }
}
