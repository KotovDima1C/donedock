using System.Text.Json;

namespace DoneDock;

/// <summary>Сессия, которая закончила работу и ждёт, пока её посмотрят.</summary>
public sealed record DoneEntry(string Id, string Title, string Link, DateTimeOffset FinishedAt, string FinishedRaw);

/// <summary>
/// Читает то, что пишет мод donedock в Claude Code (его $.store), и ведёт
/// свой список «просмотрено». В файл мода виджет не пишет никогда.
/// </summary>
public sealed class Store
{
    // DONEDOCK_STORE — подменить папку (для снимков с тестовыми данными).
    static readonly string StoreDir = Environment.GetEnvironmentVariable("DONEDOCK_STORE") is { Length: > 0 } dir ? dir
        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".claude", "plugins", "store");

    static readonly string OwnDir = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "donedock");

    static readonly string DismissedPath = Path.Combine(OwnDir, "dismissed.json");

    /// <summary>id → finishedAt (ISO), который уже просмотрен.</summary>
    Dictionary<string, string> _dismissed = new();
    string _signature = "";

    public Store()
    {
        try
        {
            if (File.Exists(DismissedPath))
                _dismissed = JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(DismissedPath)) ?? new();
        }
        catch { _dismissed = new(); }
    }

    /// <summary>Файлы мода: имя зависит от того, откуда мод установлен.</summary>
    static IEnumerable<string> ModFiles() =>
        Directory.Exists(StoreDir) ? Directory.GetFiles(StoreDir, "donedock_*.json") : [];

    /// <summary>true, если с прошлого раза что-то поменялось.</summary>
    public bool HasChanged()
    {
        var sig = string.Join("|", ModFiles().Select(f => f + File.GetLastWriteTimeUtc(f).Ticks));
        if (sig == _signature) return false;
        _signature = sig;
        return true;
    }

    public List<DoneEntry> Load()
    {
        var byId = new Dictionary<string, DoneEntry>();
        foreach (var file in ModFiles())
        {
            try
            {
                using var doc = JsonDocument.Parse(ReadShared(file));
                if (!doc.RootElement.TryGetProperty("entries", out var arr) || arr.ValueKind != JsonValueKind.Array) continue;
                foreach (var e in arr.EnumerateArray())
                {
                    var id = Str(e, "id");
                    var at = Str(e, "finishedAt");
                    if (id == "" || !DateTimeOffset.TryParse(at, out var when)) continue;
                    // Просмотрено, если закончила не позже отмеченного. Сравниваем время, а не строку:
                    // две копии мода пишут одну и ту же сессию с разницей в доли секунды.
                    if (_dismissed.TryGetValue(id, out var seen) &&
                        (seen == at || DateTimeOffset.TryParse(seen, out var seenAt) && when <= seenAt)) continue;
                    var entry = new DoneEntry(id, Str(e, "title") is { Length: > 0 } t ? t : id, Str(e, "link"), when, at);
                    if (!byId.TryGetValue(id, out var old) || old.FinishedAt < when) byId[id] = entry;
                }
            }
            catch { /* файл пишется прямо сейчас — прочтём в следующий раз */ }
        }
        return byId.Values.OrderBy(x => x.FinishedAt).ToList();
    }

    public void Dismiss(IEnumerable<DoneEntry> entries)
    {
        foreach (var e in entries) _dismissed[e.Id] = e.FinishedRaw;
        Directory.CreateDirectory(OwnDir);
        File.WriteAllText(DismissedPath, JsonSerializer.Serialize(_dismissed));
        _signature = "";
    }

    static string ReadShared(string path)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var sr = new StreamReader(fs);
        return sr.ReadToEnd();
    }

    static string Str(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
}
