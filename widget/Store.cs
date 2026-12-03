using System.Text.Json;

namespace DoneDock;

/// <summary>Отметка сессии — как в боковой панели Claude.</summary>
public enum LiveState { Working, NeedsInput, Failed, Unread }

/// <summary>Сессия в виджете. Since — с какого момента у неё эта отметка.</summary>
public sealed record LiveEntry(string Id, string Title, string Link, LiveState State, DateTimeOffset Since, string SinceRaw);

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

    /// <summary>
    /// Мод не писал дольше этого — Claude, видимо, закрыт: «в работе» уже
    /// неправда, такие строки не показываем.
    /// </summary>
    static readonly TimeSpan Stale = TimeSpan.FromSeconds(60);

    /// <summary>id → «отметка|since» (до 0.5 — просто finishedAt), что уже просмотрено.</summary>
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

    public List<LiveEntry> Load()
    {
        // Мод 0.5+ пишет «sessions»; копий мода может быть две — берём свежий список.
        // Старый мод пишет только «entries» (закончившие) — тогда по-старому.
        List<LiveEntry>? live = null;
        DateTimeOffset liveAt = DateTimeOffset.MinValue;
        var done = new Dictionary<string, LiveEntry>();
        foreach (var file in ModFiles())
        {
            try
            {
                using var doc = JsonDocument.Parse(ReadShared(file));
                var root = doc.RootElement;
                if (root.TryGetProperty("sessions", out var arr) && arr.ValueKind == JsonValueKind.Array &&
                    DateTimeOffset.TryParse(Str(root, "sessionsAt"), out var at) && at > liveAt)
                {
                    liveAt = at;
                    live = arr.EnumerateArray().Select(ParseLive).OfType<LiveEntry>().ToList();
                }
                if (root.TryGetProperty("entries", out var old) && old.ValueKind == JsonValueKind.Array)
                    foreach (var e in old.EnumerateArray())
                    {
                        var raw = Str(e, "finishedAt");
                        if (Str(e, "id") is not { Length: > 0 } id || !DateTimeOffset.TryParse(raw, out var when)) continue;
                        if (!done.TryGetValue(id, out var was) || was.Since < when)
                            done[id] = new LiveEntry(id, Title(e, id), Str(e, "link"), LiveState.Unread, when, raw);
                    }
            }
            catch { /* файл пишется прямо сейчас — прочтём в следующий раз */ }
        }

        var list = live ?? done.Values.ToList();
        if (live != null && DateTimeOffset.UtcNow - liveAt > Stale)
            list = list.Where(x => x.State != LiveState.Working).ToList();
        return list.Where(x => !IsDismissed(x)).OrderBy(x => x.Since).ToList();
    }

    static LiveEntry? ParseLive(JsonElement e)
    {
        var id = Str(e, "id");
        var raw = Str(e, "since");
        if (id == "" || !DateTimeOffset.TryParse(raw, out var since)) return null;
        LiveState? state = Str(e, "state") switch
        {
            "working" => LiveState.Working,
            "needs_input" => LiveState.NeedsInput,
            "failed" => LiveState.Failed,
            "unread" => LiveState.Unread,
            _ => null,
        };
        return state is { } s ? new LiveEntry(id, Title(e, id), Str(e, "link"), s, since, raw) : null;
    }

    /// <summary>
    /// Просмотрено, если отметка та же и началась не позже отмеченного.
    /// Сравниваем время, а не строку: две копии мода пишут одну сессию с разницей в доли секунды.
    /// </summary>
    bool IsDismissed(LiveEntry e)
    {
        if (!_dismissed.TryGetValue(e.Id, out var seen)) return false;
        var bar = seen.IndexOf('|');
        var state = bar < 0 ? nameof(LiveState.Unread) : seen[..bar];
        var at = bar < 0 ? seen : seen[(bar + 1)..];
        if (state != e.State.ToString()) return false;
        return at == e.SinceRaw || DateTimeOffset.TryParse(at, out var seenAt) && e.Since <= seenAt;
    }

    public void Dismiss(IEnumerable<LiveEntry> entries)
    {
        foreach (var e in entries) _dismissed[e.Id] = e.State + "|" + e.SinceRaw;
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

    static string Title(JsonElement e, string id) => Str(e, "title") is { Length: > 0 } t ? t : id;

    static string Str(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
}
