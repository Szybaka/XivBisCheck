using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Dalamud.Plugin.Services;
using Lumina.Excel;
using Lumina.Excel.Sheets;

namespace XivBisCheck.Services;

public sealed record AltItem(uint Id, string Name, uint Ilvl, string Source);

/// <summary>
/// Odtwarza listę "alt items" ze strony xivgear: itemy tego samego slotu i joba, które po ilvl sync
/// mają te same staty co item z seta (substaty obcięte do limitu syncu).
/// </summary>
public sealed class AltItemResolver
{
    // ID BaseParam substatów w FFXIV.
    private static readonly HashSet<uint> SubstatParams = new() { 6 /*Piety*/, 19 /*Ten*/, 22 /*DH*/, 27 /*Crit*/, 44 /*Det*/, 45 /*SkS*/, 46 /*SpS*/ };

    // Limity substatów przy sync 375 odczytane ze strony (zrzut ekranu z UWU, SMN).
    // Dla innych syncow jest fallback na heurystykę (sync + 120 ilvl). Broń: brak danych -> fallback.
    private static readonly Dictionary<int, Dictionary<string, int>> KnownCaps = new()
    {
        [375] = new()
        {
            ["Head"] = 82, ["Hand"] = 82, ["Feet"] = 82,
            ["Body"] = 131, ["Legs"] = 131,
            ["Ears"] = 65, ["Neck"] = 65, ["Wrist"] = 65, ["RingLeft"] = 65, ["RingRight"] = 65,
        },
    };

    private sealed record ItemInfo(uint Id, string Name, uint Ilvl, Dictionary<uint, int> StatsNq, Dictionary<uint, int> StatsHq);

    private readonly ExcelSheet<Item> items;
    private readonly ItemSourceResolver sources;
    private readonly Dictionary<uint, ItemInfo> byId = new();
    private readonly Dictionary<string, List<ItemInfo>> candidates = new();

    public AltItemResolver(IDataManager data, ItemSourceResolver sources)
    {
        this.items = data.GetExcelSheet<Item>();
        this.sources = sources;
    }

    public string NameOf(uint itemId) => this.Info(itemId)?.Name ?? $"#{itemId}";

    public IReadOnlyList<AltItem> Resolve(string job, string slot, uint refItemId, bool refIsNq, int? ilvlSync)
    {
        if (ilvlSync is null) return Array.Empty<AltItem>();

        var r = this.Info(refItemId);
        if (r == null) return Array.Empty<AltItem>();

        var refStats = refIsNq ? r.StatsNq : r.StatsHq;
        KnownCaps.TryGetValue(ilvlSync.Value, out var capsForSync);
        int? cap = null;
        if (capsForSync != null && capsForSync.TryGetValue(slot, out var c)) cap = c;

        var result = new List<AltItem>();
        foreach (var cand in this.Candidates(job, slot))
        {
            if (cand.Id == refItemId) continue;
            // Dla kandydata bierzemy najlepszą wersję (HQ, jeśli istnieje).
            if (!SameSynced(refStats, cand.StatsHq, cap, ilvlSync.Value, cand.Ilvl)) continue;
            result.Add(new AltItem(cand.Id, cand.Name, cand.Ilvl, this.sources.Describe(cand.Id)));
        }

        return result.OrderBy(a => a.Ilvl).ThenBy(a => a.Name).ToList();
    }

    private static bool SameSynced(Dictionary<uint, int> reference, Dictionary<uint, int> cand, int? cap, int sync, uint candIlvl)
    {
        if (!reference.Keys.ToHashSet().SetEquals(cand.Keys)) return false;
        if (reference.Count == 0) return false;

        if (cap is { } c)
        {
            // Dokładna reguła: po obcięciu do limitu staty muszą być identyczne.
            foreach (var (param, rv) in reference)
                if (Math.Min(cand[param], c) != Math.Min(rv, c)) return false;
            return true;
        }

        // Fallback: ~120 ilvl powyżej syncu oba substaty są obcięte (wiki FFXIV).
        return candIlvl >= sync + 120;
    }

    private IEnumerable<ItemInfo> Candidates(string job, string slot)
    {
        var key = job + "|" + slot;
        if (this.candidates.TryGetValue(key, out var cached)) return cached;

        var list = new List<ItemInfo>();
        foreach (var item in this.items)
        {
            if (item.EquipSlotCategory.RowId == 0 || !item.EquipSlotCategory.IsValid) continue;
            if (!OccupiesSlot(item.EquipSlotCategory.Value, slot)) continue;
            if (!item.ClassJobCategory.IsValid || !CategoryAllows(item.ClassJobCategory.Value, job)) continue;

            var info = Build(item);
            if (info.StatsHq.Count > 0) list.Add(info);
        }

        this.candidates[key] = list;
        return list;
    }

    private ItemInfo? Info(uint id)
    {
        if (this.byId.TryGetValue(id, out var cached)) return cached;
        if (!this.items.TryGetRow(id, out var item)) return null;
        var info = Build(item);
        this.byId[id] = info;
        return info;
    }

    private static ItemInfo Build(Item item)
    {
        var nq = new Dictionary<uint, int>();
        for (var i = 0; i < 6; i++)
        {
            var p = item.BaseParam[i].RowId;
            if (SubstatParams.Contains(p)) nq[p] = item.BaseParamValue[i];
        }

        var hq = new Dictionary<uint, int>(nq);
        if (item.CanBeHq)
        {
            // Zakładam, że *Special to bonus HQ dodawany do tego samego parametru. Do potwierdzenia komendą /bischeck alt.
            for (var i = 0; i < 6; i++)
            {
                var p = item.BaseParamSpecial[i].RowId;
                if (SubstatParams.Contains(p)) hq[p] = hq.GetValueOrDefault(p) + item.BaseParamValueSpecial[i];
            }
        }

        return new ItemInfo(item.RowId, item.Name.ExtractText(), item.LevelItem.RowId, nq, hq);
    }

    private static bool OccupiesSlot(EquipSlotCategory c, string slot) => slot switch
    {
        "Weapon" => c.MainHand == 1,
        "OffHand" => c.OffHand == 1,
        "Head" => c.Head == 1,
        "Body" => c.Body == 1,
        "Hand" => c.Gloves == 1,
        "Legs" => c.Legs == 1,
        "Feet" => c.Feet == 1,
        "Ears" => c.Ears == 1,
        "Neck" => c.Neck == 1,
        "Wrist" => c.Wrists == 1,
        "RingLeft" or "RingRight" => c.FingerL == 1 || c.FingerR == 1,
        _ => false,
    };

    // ClassJobCategory ma po jednej fladze na job (SMN, BLM...). Czytamy po nazwie przez refleksję.
    private static bool CategoryAllows(ClassJobCategory cat, string job)
    {
        object boxed = cat;
        var t = typeof(ClassJobCategory);
        var prop = t.GetProperty(job, BindingFlags.Public | BindingFlags.Instance);
        if (prop?.PropertyType == typeof(bool)) return (bool)prop.GetValue(boxed)!;
        var field = t.GetField(job, BindingFlags.Public | BindingFlags.Instance);
        return field?.FieldType == typeof(bool) && (bool)field.GetValue(boxed)!;
    }
}
