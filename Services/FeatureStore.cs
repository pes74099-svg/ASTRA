using System.Collections.Concurrent;
using System.IO;
using System.Text;
using System.Text.Json;

namespace Astra.Services;

/// <summary>Выключатели новых функций. Хранятся отдельно от settings.json (features/features.json).</summary>
public sealed class FeatureFlags
{
    public bool Orbit { get; set; } = true;
    public bool Comet { get; set; } = true;
    public bool BlackHole { get; set; } = true;
    public bool TimeCapsule { get; set; } = true;
    public bool ContinueReading { get; set; } = true;
    public bool MissionMode { get; set; } = true;
    public bool ChangeRadar { get; set; } = true;
    public bool StarMap { get; set; } = true;
    public bool Constellations { get; set; } = true;
    public bool MultiPartDownloads { get; set; } = true;
    public bool Peek { get; set; } = true;
    public bool Eraser { get; set; } = true;
    public bool Sticker { get; set; } = true;
    public bool TimeMachine { get; set; } = true;

    public bool AnyPageScript =>
        Orbit || Comet || ContinueReading || MissionMode || ChangeRadar || Peek || Eraser || Sticker;

    public FeatureFlags Clone() => (FeatureFlags)MemberwiseClone();
}

public sealed class BlackHoleEntry
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Url { get; set; } = "";
    public string Title { get; set; } = "";
    public string FaviconPng { get; set; } = "";
    public long SavedAt { get; set; }
}

public sealed class TimeCapsuleEntry
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Url { get; set; } = "";
    public string Title { get; set; } = "";
    public long DueAt { get; set; }
    public long CreatedAt { get; set; }
}

public sealed class EraserRule
{
    public string Site { get; set; } = "";
    public string Selector { get; set; } = "";
    public string Label { get; set; } = "";
    public long CreatedAt { get; set; }
}

public sealed class StickerNote
{
    public string Url { get; set; } = "";
    public string Text { get; set; } = "";
    public long UpdatedAt { get; set; }
}

public sealed class TimeMachineEntry
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Url { get; set; } = "";
    public string Title { get; set; } = "";
    public string Thumb { get; set; } = "";
    public long VisitedAt { get; set; }
}

public sealed class ReadingPosition
{
    public string Url { get; set; } = "";
    public string Title { get; set; } = "";
    public int ParagraphIndex { get; set; }
    public string ParagraphText { get; set; } = "";
    public long ScrollY { get; set; }
    public long UpdatedAt { get; set; }
}

public sealed class MissionState
{
    public bool Active { get; set; }
    public string Goal { get; set; } = "";
    public long EndsAt { get; set; }
    public long StartedAt { get; set; }
    public List<string> Sites { get; set; } = new();
}

public sealed class RadarWatch
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Url { get; set; } = "";
    public string Selector { get; set; } = "";
    public string Label { get; set; } = "";
    public int IntervalHours { get; set; } = 1;
    public string LastText { get; set; } = "";
    public string LastHash { get; set; } = "";
    public long LastCheckedAt { get; set; }
    public long NextAt { get; set; }
    public string LastError { get; set; } = "";
    public long CreatedAt { get; set; }
}

/// <summary>
/// Отдельное хранилище новых функций: каталог features/ внутри профиля.
/// Старые форматы (settings.json, session.json, workspaces.json, downloads.json, history.json)
/// не меняются. Запись отложенная, в фоновом потоке, атомарная (AtomicFile), с общим Flush при выходе.
/// </summary>
public static class FeatureStore
{
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        WriteIndented = true,
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull
    };

    private static readonly object Gate = new();
    private static readonly Dictionary<string, string> Pending = new(StringComparer.OrdinalIgnoreCase);
    // Номер версии данных по имени файла: предохраняет от записи устаревшего снимка
    // поверх более нового (таймер и SaveNow/FlushAll работают параллельно).
    private static readonly Dictionary<string, long> Versions = new(StringComparer.OrdinalIgnoreCase);
    private static readonly ConcurrentDictionary<string, object> FileLocks = new(StringComparer.OrdinalIgnoreCase);

    private static long BumpVersionLocked(string name)
    {
        var next = (Versions.TryGetValue(name, out var cur) ? cur : 0) + 1;
        Versions[name] = next;
        return next;
    }
    private static System.Threading.Timer? _timer;
    private static int _timerArmed;
    private const int DebounceMs = 700;

    public static string StoreDir
    {
        get
        {
            var dir = Path.Combine(SettingsStore.DataDir, "features");
            try { Directory.CreateDirectory(dir); } catch { }
            return dir;
        }
    }

    public static string PathFor(string name)
    {
        var safe = new StringBuilder();
        foreach (var c in name ?? "")
        {
            if (char.IsLetterOrDigit(c) || c == '-' || c == '_') safe.Append(c);
        }
        if (safe.Length == 0) safe.Append("data");
        return Path.Combine(StoreDir, safe + ".json");
    }

    private static T LoadOrDefault<T>(string name, Func<T> factory) where T : class
    {
        try
        {
            var loaded = AtomicFile.ReadJson(PathFor(name), text =>
            {
                try { return JsonSerializer.Deserialize<T>(text, JsonOpts); }
                catch { return null; }
            });
            if (loaded != null) return loaded;
        }
        catch (Exception ex)
        {
            try { Astra.App.Log("FEATURES LOAD " + name + ": " + ex.Message); } catch { }
        }
        return factory();
    }

    public static FeatureFlags LoadFlags() => LoadOrDefault("features", () => new FeatureFlags());

    public static List<BlackHoleEntry> LoadBlackHole() => LoadOrDefault("blackhole", () => new List<BlackHoleEntry>());

    public static List<TimeCapsuleEntry> LoadTimeCapsules() => LoadOrDefault("timecapsule", () => new List<TimeCapsuleEntry>());

    public static List<ReadingPosition> LoadReading() => LoadOrDefault("reading", () => new List<ReadingPosition>());

    public static MissionState LoadMission() => LoadOrDefault("mission", () => new MissionState());

    public static List<RadarWatch> LoadRadar() => LoadOrDefault("radar", () => new List<RadarWatch>());

    public static List<EraserRule> LoadEraserRules() => LoadOrDefault("eraser", () => new List<EraserRule>());

    public static List<StickerNote> LoadStickers() => LoadOrDefault("stickers", () => new List<StickerNote>());

    public static List<TimeMachineEntry> LoadTimeMachine() => LoadOrDefault("timemachine", () => new List<TimeMachineEntry>());

    /// <summary>Ставит JSON в очередь на запись (не блокирует UI-поток).</summary>
    public static void SaveDeferred<T>(string name, T value)
    {
        try
        {
            var json = JsonSerializer.Serialize(value, JsonOpts);
            lock (Gate)
            {
                Pending[name] = json;
                BumpVersionLocked(name);
                if (Interlocked.Exchange(ref _timerArmed, 1) == 0)
                {
                    _timer ??= new System.Threading.Timer(_ => FlushFromTimer(), null,
                        System.Threading.Timeout.Infinite, System.Threading.Timeout.Infinite);
                    _timer.Change(DebounceMs, System.Threading.Timeout.Infinite);
                }
            }
        }
        catch (Exception ex)
        {
            try { Astra.App.Log("FEATURES SERIALIZE " + name + ": " + ex.Message); } catch { }
        }
    }

    private static void FlushFromTimer()
    {
        Interlocked.Exchange(ref _timerArmed, 0);
        try
        {
            Dictionary<string, (string Json, long Version)> batch;
            lock (Gate)
            {
                if (Pending.Count == 0) return;
                batch = new Dictionary<string, (string, long)>(StringComparer.OrdinalIgnoreCase);
                foreach (var kv in Pending)
                    batch[kv.Key] = (kv.Value, Versions.TryGetValue(kv.Key, out var v) ? v : 0);
                Pending.Clear();
            }
            foreach (var kv in batch) WriteNow(kv.Key, kv.Value.Json, kv.Value.Version);
        }
        catch (Exception ex)
        {
            try { Astra.App.Log("FEATURES FLUSH: " + ex.Message); } catch { }
        }
        // Если во время записи пришли новые данные, взводим таймер ещё раз.
        lock (Gate)
        {
            if (Pending.Count > 0 && Interlocked.CompareExchange(ref _timerArmed, 1, 0) == 0)
                _timer?.Change(DebounceMs, System.Threading.Timeout.Infinite);
        }
    }

    private static void WriteNow(string name, string json, long version)
    {
        var fileLock = FileLocks.GetOrAdd(name, _ => new object());
        lock (fileLock)
        {
            // Пока снимок ждал своей очереди, данные могли обновиться (SaveNow/новый SaveDeferred):
            // устаревшую версию не пишем, актуальную запишет следующая операция.
            lock (Gate)
            {
                if (!Versions.TryGetValue(name, out var current) || current != version) return;
            }
            try { AtomicFile.WriteAllText(PathFor(name), json); }
            catch (Exception ex) { try { Astra.App.Log("FEATURES WRITE " + name + ": " + ex.Message); } catch { } }
        }
    }

    /// <summary>Немедленная запись (используется для важных операций и при закрытии окна).</summary>
    public static void SaveNow<T>(string name, T value)
    {
        try
        {
            var json = JsonSerializer.Serialize(value, JsonOpts);
            long version;
            lock (Gate)
            {
                version = BumpVersionLocked(name);
                Pending.Remove(name);
            }
            WriteNow(name, json, version);
        }
        catch (Exception ex)
        {
            try { Astra.App.Log("FEATURES SAVE " + name + ": " + ex.Message); } catch { }
        }
    }

    /// <summary>Сбрасывает все отложенные записи новых функций на диск (вызывается при закрытии окна).</summary>
    public static void FlushAll()
    {
        try
        {
            Dictionary<string, (string Json, long Version)> batch;
            lock (Gate)
            {
                batch = new Dictionary<string, (string, long)>(StringComparer.OrdinalIgnoreCase);
                foreach (var kv in Pending)
                    batch[kv.Key] = (kv.Value, Versions.TryGetValue(kv.Key, out var v) ? v : 0);
                Pending.Clear();
            }
            foreach (var kv in batch) WriteNow(kv.Key, kv.Value.Json, kv.Value.Version);
        }
        catch (Exception ex)
        {
            try { Astra.App.Log("FEATURES FLUSH ALL: " + ex.Message); } catch { }
        }
    }

    /// <summary>Есть ли что-то в очереди (для диагностики и тестов).</summary>
    public static bool HasPending
    {
        get { lock (Gate) return Pending.Count > 0; }
    }
}
