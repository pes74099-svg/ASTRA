using System.IO;
using System.Text.Json;

namespace Astra.Services;

/// <summary>Один диапазон байтов файла, который качается отдельным потоком.</summary>
public sealed class DownloadSegment
{
    public long Start { get; set; }
    public long End { get; set; } // включительно
    public long Pos { get; set; } // следующий непрочитанный байт
    public bool Done => Pos > End;
}

/// <summary>Состояние многопоточной загрузки (отдельный файл downloads-state\&lt;id&gt;.json).</summary>
public sealed class DownloadJobState
{
    public string Id { get; set; } = "";
    public string Url { get; set; } = "";        // окончательный URL после редиректов
    public string OriginalUrl { get; set; } = "";
    public string Referer { get; set; } = "";
    public string ContainerId { get; set; } = ""; // профиль/контейнер, из которого начата загрузка
    public string FilePath { get; set; } = "";   // итоговый путь
    public string PartPath { get; set; } = "";   // временный .part
    public long TotalBytes { get; set; } = -1;
    public bool UseRange { get; set; }
    public int Threads { get; set; } = 1;
    public string UserAgent { get; set; } = "";
    public string? ETag { get; set; }
    public string? LastModified { get; set; }
    public string? ContentType { get; set; }
    public List<DownloadSegment> Segments { get; set; } = new();
    public long UpdatedAt { get; set; }
}

/// <summary>Хранение состояний докачки в downloads-state/ (формат старых данных не меняется).</summary>
public static class DownloadJobStore
{
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        WriteIndented = false
    };

    public static string Dir
    {
        get
        {
            var dir = Path.Combine(SettingsStore.DataDir, "downloads-state");
            try { Directory.CreateDirectory(dir); } catch { }
            return dir;
        }
    }

    public static string PathFor(string id)
    {
        var safe = new System.Text.StringBuilder();
        foreach (var c in id ?? "")
            if (char.IsLetterOrDigit(c) || c == '-' || c == '_') safe.Append(c);
        if (safe.Length == 0) safe.Append("job");
        return Path.Combine(Dir, safe + ".json");
    }

    public static void Save(DownloadJobState state)
    {
        try
        {
            state.UpdatedAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            AtomicFile.WriteAllText(PathFor(state.Id), JsonSerializer.Serialize(state, JsonOpts), updateBackup: false);
        }
        catch (Exception ex) { App.Log("DOWNLOAD STATE SAVE: " + ex.Message); }
    }

    public static void SaveAsync(DownloadJobState state)
    {
        try
        {
            var json = JsonSerializer.Serialize(state, JsonOpts);
            var path = PathFor(state.Id);
            _ = Task.Run(() =>
            {
                try { AtomicFile.WriteAllText(path, json, updateBackup: false); }
                catch (Exception ex) { App.Log("DOWNLOAD STATE SAVE: " + ex.Message); }
            });
        }
        catch (Exception ex) { App.Log("DOWNLOAD STATE SAVE: " + ex.Message); }
    }

    public static DownloadJobState? Load(string id)
    {
        try
        {
            var path = PathFor(id);
            if (!File.Exists(path)) return null;
            var text = File.ReadAllText(path);
            var st = JsonSerializer.Deserialize<DownloadJobState>(text, JsonOpts);
            if (st == null) return null;
            st.Segments ??= new List<DownloadSegment>();
            return st;
        }
        catch (Exception ex)
        {
            App.Log("DOWNLOAD STATE LOAD: " + ex.Message);
            return null;
        }
    }

    public static bool Exists(string id) => File.Exists(PathFor(id));

    public static void Delete(string id)
    {
        try
        {
            var path = PathFor(id);
            if (File.Exists(path)) File.Delete(path);
            if (File.Exists(path + ".bak")) File.Delete(path + ".bak");
        }
        catch { }
    }
}
