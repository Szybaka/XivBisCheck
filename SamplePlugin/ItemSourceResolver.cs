using System.Collections.Generic;
using System.Linq;
using Dalamud.Plugin.Services;
using Lumina.Excel.Sheets;

namespace XivBisCheck.Services;

/// <summary>
/// Opisuje skąd wziąć item. Wersja startowa wykrywa tylko craft (Recipe).
/// Do dodania w następnym kroku: sklepy za tomestony (SpecialShop), dungeony/raidy (statyczny JSON), itemy "Aug.".
/// </summary>
public sealed class ItemSourceResolver
{
    private readonly HashSet<uint> crafted;

    public ItemSourceResolver(IDataManager data)
    {
        this.crafted = data.GetExcelSheet<Recipe>()
                           .Where(r => r.ItemResult.RowId != 0)
                           .Select(r => r.ItemResult.RowId)
                           .ToHashSet();
    }

    public string Describe(uint itemId) => this.crafted.Contains(itemId) ? "Crafted" : "Źródło nieznane";
}
