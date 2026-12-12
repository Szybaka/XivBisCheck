using System.Collections.Generic;
using System.Linq;

namespace XivBisCheck.Services;

public enum SlotStatus { HaveBis, HaveAlt, Missing }

public sealed record AltHit(AltItem Item, IReadOnlyCollection<string> OwnedAt);

public sealed record SlotReport(
    string Slot,
    uint ItemId,
    string ItemName,
    SlotStatus Status,
    IReadOnlyCollection<string> OwnedAt,
    string Source,
    IReadOnlyList<AltHit> Alts);

public sealed class BisChecker
{
    // Kolejność slotów jak w grze.
    private static readonly string[] SlotOrder =
        { "Weapon", "OffHand", "Head", "Body", "Hand", "Legs", "Feet", "Ears", "Neck", "Wrist", "RingLeft", "RingRight" };

    private readonly AltItemResolver alts;
    private readonly ItemSourceResolver sources;

    public BisChecker(AltItemResolver alts, ItemSourceResolver sources)
    {
        this.alts = alts;
        this.sources = sources;
    }

    public List<SlotReport> Check(GearSet set, string job, int? ilvlSync, ScanResult scan)
    {
        var report = new List<SlotReport>();

        foreach (var slot in SlotOrder.Where(set.Items.ContainsKey))
        {
            var item = set.Items[slot];
            var owned = scan.Where(item.Id);

            var altHits = this.alts.Resolve(job, slot, item.Id, item.ForceNq, ilvlSync)
                              .Select(a => new AltHit(a, scan.Where(a.Id)))
                              .ToList();

            var status = owned.Count > 0 ? SlotStatus.HaveBis
                : altHits.Any(a => a.OwnedAt.Count > 0) ? SlotStatus.HaveAlt
                : SlotStatus.Missing;

            report.Add(new SlotReport(slot, item.Id, this.alts.NameOf(item.Id), status, owned, this.sources.Describe(item.Id), altHits));
        }

        return report;
    }
}
