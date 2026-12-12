using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace XivBisCheck.Services;

/// <summary>Jeden item w slocie seta (ID z gry; ForceNq = wersja NQ).</summary>
public sealed record SlotItem(uint Id, bool ForceNq);

public sealed class GearSet
{
    public string Name { get; init; } = "";
    public string? Job { get; init; }

    /// <summary>Klucze slotów xivgear: Weapon, OffHand, Head, Body, Hand, Legs, Feet, Ears, Neck, Wrist, RingLeft, RingRight.</summary>
    public Dictionary<string, SlotItem> Items { get; init; } = new();
}

public sealed class SheetData
{
    public string Name { get; init; } = "";
    public string Job { get; init; } = "";

    /// <summary>Ilvl sync arkusza (np. 375 dla UWU). Null = brak syncu.</summary>
    public int? IlvlSync { get; init; }

    public List<GearSet> Sets { get; init; } = new();
}

public sealed class XivgearClient : IDisposable
{
    private readonly HttpClient http = new() { Timeout = TimeSpan.FromSeconds(20) };

    public XivgearClient()
    {
        this.http.DefaultRequestHeaders.UserAgent.ParseAdd("XivBisCheck-DalamudPlugin/0.1");
    }

    /// <summary>Przyjmuje dokładnie to, co użytkownik wkleił (np. https://xivgear.app/bis/smn/ultimate/uwu).</summary>
    public async Task<SheetData> FetchAsync(string userUrl, CancellationToken ct = default)
    {
        var url = "https://api.xivgear.app/basedata?url=" + Uri.EscapeDataString(userUrl.Trim());
        using var resp = await this.http.GetAsync(url, ct).ConfigureAwait(false);
        resp.EnsureSuccessStatusCode();
        var json = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        return Parse(json);
    }

    // Parser jest celowo tolerancyjny: dokumentacja opisuje SheetExport/SetExport, ale nie testowałem
    // odpowiedzi na żywo. Obsługuje arkusz ("sets": [...]) i pojedynczy set (items na górze).
    public static SheetData Parse(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;

        // Na wypadek opakowania w TopLevelExport { "type": ..., "data": {...} }
        if (root.ValueKind == JsonValueKind.Object
            && root.TryGetProperty("data", out var data)
            && data.ValueKind == JsonValueKind.Object
            && !root.TryGetProperty("sets", out _)
            && !root.TryGetProperty("items", out _))
        {
            root = data;
        }

        var sets = new List<GearSet>();
        if (root.TryGetProperty("sets", out var setsEl) && setsEl.ValueKind == JsonValueKind.Array)
        {
            foreach (var s in setsEl.EnumerateArray())
            {
                var set = ParseSet(s);
                if (set != null)
                    sets.Add(set);
            }
        }
        else
        {
            var single = ParseSet(root);
            if (single != null)
                sets.Add(single);
        }

        return new SheetData
        {
            Name = Str(root, "name") ?? "",
            Job = Str(root, "job") ?? sets.FirstOrDefault()?.Job ?? "",
            IlvlSync = Int(root, "ilvlSync"),
            Sets = sets,
        };
    }

    private static GearSet? ParseSet(JsonElement el)
    {
        if (el.ValueKind != JsonValueKind.Object)
            return null;
        if (el.TryGetProperty("isSeparator", out var sep) && sep.ValueKind == JsonValueKind.True)
            return null;
        if (!el.TryGetProperty("items", out var itemsEl) || itemsEl.ValueKind != JsonValueKind.Object)
            return null;

        var items = new Dictionary<string, SlotItem>();
        foreach (var prop in itemsEl.EnumerateObject())
        {
            if (prop.Value.ValueKind != JsonValueKind.Object) continue;
            var id = Int(prop.Value, "id");
            if (id is null or <= 0) continue;
            var nq = prop.Value.TryGetProperty("forceNq", out var f) && f.ValueKind == JsonValueKind.True;
            items[prop.Name] = new SlotItem((uint)id.Value, nq);
        }

        return new GearSet { Name = Str(el, "name") ?? "(bez nazwy)", Job = Str(el, "jobOverride"), Items = items };
    }

    private static string? Str(JsonElement el, string name) =>
        el.ValueKind == JsonValueKind.Object && el.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String
            ? v.GetString() : null;

    private static int? Int(JsonElement el, string name) =>
        el.ValueKind == JsonValueKind.Object && el.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var i)
            ? i : null;

    public void Dispose() => this.http.Dispose();
}
