using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using FFXIVClientStructs.FFXIV.Client.Game;

namespace XivBisCheck.Services;

/// <summary>Wynik skanu: ItemId (bazowy, bez flagi HQ) -> gdzie leży.</summary>
public sealed class ScanResult
{
    public Dictionary<uint, HashSet<string>> Locations { get; } = new();

    public void Add(uint id, string where)
    {
        if (!this.Locations.TryGetValue(id, out var set))
            this.Locations[id] = set = new HashSet<string>();
        set.Add(where);
    }

    public IReadOnlyCollection<string> Where(uint id) =>
        this.Locations.TryGetValue(id, out var s) ? s : Array.Empty<string>();
}

public sealed unsafe class InventoryScanner
{
    private static readonly (InventoryType Type, string Label)[] Own =
    {
        (InventoryType.EquippedItems, "Założone"),
        (InventoryType.Inventory1, "Ekwipunek"), (InventoryType.Inventory2, "Ekwipunek"),
        (InventoryType.Inventory3, "Ekwipunek"), (InventoryType.Inventory4, "Ekwipunek"),
        (InventoryType.ArmoryMainHand, "Armory"), (InventoryType.ArmoryOffHand, "Armory"),
        (InventoryType.ArmoryHead, "Armory"), (InventoryType.ArmoryBody, "Armory"),
        (InventoryType.ArmoryHands, "Armory"), (InventoryType.ArmoryLegs, "Armory"),
        (InventoryType.ArmoryFeets, "Armory"), (InventoryType.ArmoryEar, "Armory"),
        (InventoryType.ArmoryNeck, "Armory"), (InventoryType.ArmoryWrist, "Armory"),
        (InventoryType.ArmoryRings, "Armory"),
        (InventoryType.SaddleBag1, "Saddlebag"), (InventoryType.SaddleBag2, "Saddlebag"),
    };

    private static readonly InventoryType[] RetainerPages =
    {
        InventoryType.RetainerPage1, InventoryType.RetainerPage2, InventoryType.RetainerPage3,
        InventoryType.RetainerPage4, InventoryType.RetainerPage5, InventoryType.RetainerPage6,
        InventoryType.RetainerPage7, InventoryType.RetainerEquippedItems,
    };

    /// <summary>Wywołuj wyłącznie z wątku frameworka (IFramework.RunOnFrameworkThread).</summary>
    public ScanResult ScanOwn()
    {
        var result = new ScanResult();
        var mgr = InventoryManager.Instance();
        if (mgr == null) return result;

        foreach (var (type, label) in Own)
            foreach (var id in ReadContainer(mgr, type))
                result.Add(id, label);

        return result;
    }

    /// <summary>
    /// Zwraca nazwę i zawartość retainera, którego inventory jest teraz załadowane (okno retainera otwarte).
    /// Null, jeśli żaden retainer nie jest aktywny.
    /// </summary>
    public (string Name, List<uint> Ids)? ReadOpenRetainer()
    {
        var rm = RetainerManager.Instance();
        var mgr = InventoryManager.Instance();
        if (rm == null || mgr == null) return null;

        var active = rm->GetActiveRetainer();
        if (active == null) return null;

        var ids = new List<uint>();
        foreach (var type in RetainerPages)
            ids.AddRange(ReadContainer(mgr, type));

        return (active->NameString, ids);
    }

    private static IEnumerable<uint> ReadContainer(InventoryManager* mgr, InventoryType type)
    {
        var container = mgr->GetInventoryContainer(type);
        if (container == null || !container->IsLoaded) yield break;

        for (var i = 0; i < container->Size; i++)
        {
            var slot = container->GetInventorySlot(i);
            if (slot == null || slot->ItemId == 0) continue;
            yield return BaseId(slot->ItemId);
        }
    }

    // HQ = +1 000 000, collectable = +500 000. Dla porównań potrzebujemy bazowego ID.
    public static uint BaseId(uint raw) => raw >= 1_000_000 ? raw - 1_000_000 : raw >= 500_000 ? raw - 500_000 : raw;
}

/// <summary>Zapisuje zawartość retainerów na dysku (gra ładuje ją dopiero po otwarciu retainera).</summary>
public sealed class RetainerCache
{
    private readonly string path;
    private Dictionary<ulong, Dictionary<string, HashSet<uint>>> data = new();

    public RetainerCache(string configDir)
    {
        this.path = Path.Combine(configDir, "retainer_cache.json");
        try
        {
            if (File.Exists(this.path))
                this.data = JsonSerializer.Deserialize<Dictionary<ulong, Dictionary<string, HashSet<uint>>>>(File.ReadAllText(this.path)) ?? new();
        }
        catch
        {
            this.data = new();
        }
    }

    public void Set(ulong characterId, string retainer, IEnumerable<uint> ids)
    {
        if (!this.data.TryGetValue(characterId, out var perChar))
            this.data[characterId] = perChar = new();
        perChar[retainer] = ids.Select(InventoryScanner.BaseId).ToHashSet();
        File.WriteAllText(this.path, JsonSerializer.Serialize(this.data));
    }

    public void MergeInto(ulong characterId, ScanResult result)
    {
        if (!this.data.TryGetValue(characterId, out var perChar)) return;
        foreach (var (retainer, ids) in perChar)
            foreach (var id in ids)
                result.Add(id, $"Retainer: {retainer}");
    }

    public IReadOnlyCollection<string> KnownRetainers(ulong characterId) =>
        this.data.TryGetValue(characterId, out var p) ? p.Keys : Array.Empty<string>();
}
