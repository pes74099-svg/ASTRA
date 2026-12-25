using System.IO;

namespace Astra.Services;

/// <summary>Файловые операции над загрузками: переименование, удаление файла, повтор.</summary>
public sealed partial class DownloadManager
{
    /// <summary>Переименовывает завершённый файл или возобновляемую Range-загрузку.</summary>
    public bool Rename(string id, string newName, out string error)
    {
        error = "";
        try
        {
            var item = _items.FirstOrDefault(x => x.Id == id);
            if (item == null) { error = "Загрузка не найдена"; return false; }
            if (item.State == "active" || item.State == "queued")
            {
                error = "Нельзя переименовать активную загрузку";
                return false;
            }
            // Если отменённый движок ещё дописывает состояние/файл, переименование
            // подождёт его завершения, иначе старые пути могли бы затереть новые.
            if (_rangeJobs.TryGetValue(item.Id, out var draining) && draining.Task != null && !draining.Task.IsCompleted)
            {
                error = "Дождитесь остановки загрузки";
                return false;
            }
            var raw = (newName ?? "").Trim();
            try { raw = Path.GetFileName(raw); } catch { }
            var safe = SanitizeFileName(raw);
            if (string.IsNullOrWhiteSpace(safe)) { error = "Недопустимое имя файла"; return false; }
            var oldPath = item.FilePath ?? "";
            if (string.IsNullOrWhiteSpace(oldPath)) { error = "У загрузки нет файла"; return false; }
            var dir = Path.GetDirectoryName(oldPath);
            if (string.IsNullOrWhiteSpace(dir)) dir = DownloadDir;
            Directory.CreateDirectory(dir);
            var target = Path.GetFullPath(Path.Combine(dir, safe));
            if (string.Equals(target, Path.GetFullPath(oldPath), StringComparison.OrdinalIgnoreCase))
            {
                if (string.Equals(item.FileName, safe, StringComparison.Ordinal)) return true;
                // Меняем только регистр имени (на Windows для этого нужен временный путь).
                if (item.State == "completed" && File.Exists(oldPath))
                {
                    var tmp = oldPath + ".renaming-" + Guid.NewGuid().ToString("N");
                    try
                    {
                        File.Move(oldPath, tmp);
                        File.Move(tmp, target);
                    }
                    catch (Exception ex)
                    {
                        try { if (!File.Exists(oldPath) && File.Exists(tmp)) File.Move(tmp, oldPath); } catch { }
                        error = "Не удалось переименовать: " + ex.Message;
                        return false;
                    }
                }
                item.FileName = Path.GetFileName(target);
                item.FilePath = target;
                SaveNow();
                Notify();
                return true;
            }
            if (File.Exists(target) || File.Exists(target + ".part") || _reservedPaths.Contains(target))
            {
                error = "Файл с таким именем уже существует";
                return false;
            }

            if (item.State == "completed")
            {
                if (!File.Exists(oldPath))
                {
                    error = "Файл не найден";
                    return false;
                }
                File.Move(oldPath, target);
                _reservedPaths.Remove(oldPath);
                _reservedPaths.Add(target);
                item.FileName = Path.GetFileName(target);
                item.FilePath = target;
            }
            else if (item.Engine == "range" && (item.State == "paused" || item.State == "interrupted"))
            {
                var state = DownloadJobStore.Load(item.Id);
                if (state == null) { error = "Состояние докачки не найдено"; return false; }
                var oldPart = state.PartPath;
                var newPart = target + ".part";
                if (!string.IsNullOrWhiteSpace(oldPart) && File.Exists(oldPart))
                {
                    File.Move(oldPart, newPart);
                }
                else
                {
                    error = "Временный файл не найден";
                    return false;
                }
                state.FilePath = target;
                state.PartPath = newPart;
                DownloadJobStore.Save(state);
                _reservedPaths.Remove(oldPath);
                _reservedPaths.Add(target);
                item.FileName = Path.GetFileName(target);
                item.FilePath = target;
                item.Error = "";
            }
            else
            {
                error = "Переименовать можно завершённый файл";
                return false;
            }
            SaveNow();
            Notify();
            return true;
        }
        catch (Exception ex)
        {
            error = "Не удалось переименовать: " + ex.Message;
            App.Log("DOWNLOAD RENAME: " + ex.Message);
            return false;
        }
    }

    /// <summary>Удаляет файл загрузки (и временный .part) и убирает запись из списка.</summary>
    public bool DeleteFile(string id, out string error)
    {
        error = "";
        try
        {
            var item = _items.FirstOrDefault(x => x.Id == id);
            if (item == null) { error = "Загрузка не найдена"; return false; }
            if (item.State != "completed")
            {
                // Активные/приостановленные/прерванные: отменяем и удаляем временный файл.
                Remove(id);
                return true;
            }
            if (!string.IsNullOrWhiteSpace(item.FilePath) && File.Exists(item.FilePath))
            {
                try { File.Delete(item.FilePath); }
                catch (Exception ex)
                {
                    error = "Не удалось удалить файл: " + ex.Message;
                    App.Log("DOWNLOAD DELETE FILE: " + ex.Message);
                    return false;
                }
            }
            DownloadJobStore.Delete(item.Id);
            Remove(id);
            return true;
        }
        catch (Exception ex)
        {
            error = "Не удалось удалить файл: " + ex.Message;
            App.Log("DOWNLOAD DELETE FILE: " + ex.Message);
            return false;
        }
    }
}
