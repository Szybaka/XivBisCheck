using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
using Dalamud.Bindings.ImGui; // w starszym API Dalamud: using ImGuiNET;
using Dalamud.Interface.Windowing;
using XivBisCheck.Services;

namespace XivBisCheck.Windows;

public sealed class MainWindow : Window
{
    private static readonly Vector4 Green = new(0.3f, 0.9f, 0.3f, 1f);
    private static readonly Vector4 Yellow = new(1f, 0.85f, 0.2f, 1f);
    private static readonly Vector4 Red = new(1f, 0.35f, 0.35f, 1f);

    private readonly Configuration config;
    private readonly XivgearClient client;
    private readonly InventoryScanner scanner;
    private readonly RetainerCache retainerCache;
    private readonly BisChecker checker;

    private string url;
    private string status = "";
    private bool busy;
    private SheetData? sheet;
    private int setIndex;
    private List<SlotReport> report = new();

    public MainWindow(Configuration config, XivgearClient client, InventoryScanner scanner, RetainerCache retainerCache, BisChecker checker)
        : base("BiS Check")
    {
        this.config = config;
        this.client = client;
        this.scanner = scanner;
        this.retainerCache = retainerCache;
        this.checker = checker;
        this.url = config.LastUrl;
        this.Size = new Vector2(900, 520);
        this.SizeCondition = ImGuiCond.FirstUseEver;
    }

    public override void Draw()
    {
        ImGui.SetNextItemWidth(-130);
        ImGui.InputText("##url", ref this.url, 512);
        ImGui.SameLine();
        ImGui.BeginDisabled(this.busy || string.IsNullOrWhiteSpace(this.url));
        if (ImGui.Button("Wczytaj i skanuj")) this.Run();
        ImGui.EndDisabled();

        if (!string.IsNullOrEmpty(this.status)) ImGui.TextWrapped(this.status);

        var known = this.retainerCache.KnownRetainers(Plugin.ClientState.LocalContentId);
        ImGui.TextDisabled(known.Count == 0
            ? "Retainerzy: brak danych. Otwórz każdego retainera raz (okno jego inventory), żeby plugin go zapamiętał."
            : $"Retainerzy w pamięci: {string.Join(", ", known)}");

        if (this.sheet is { Sets.Count: > 1 })
        {
            var names = this.sheet.Sets.Select(s => s.Name).ToArray();
            ImGui.SetNextItemWidth(320);
            if (ImGui.Combo("Set", ref this.setIndex, names, names.Length) && !this.busy) this.Run(refetch: false);
        }

        if (this.report.Count == 0) return;

        if (ImGui.BeginTable("report", 4, ImGuiTableFlags.Borders | ImGuiTableFlags.RowBg | ImGuiTableFlags.ScrollY))
        {
            ImGui.TableSetupColumn("Slot", ImGuiTableColumnFlags.WidthFixed, 80);
            ImGui.TableSetupColumn("Item (BiS)");
            ImGui.TableSetupColumn("Status");
            ImGui.TableSetupColumn("Gdzie / skąd zdobyć");
            ImGui.TableHeadersRow();

            foreach (var r in this.report)
            {
                ImGui.TableNextRow();
                ImGui.TableNextColumn(); ImGui.TextUnformatted(r.Slot);
                ImGui.TableNextColumn(); ImGui.TextUnformatted($"{r.ItemName} ({r.ItemId})");
                ImGui.TableNextColumn();
                switch (r.Status)
                {
                    case SlotStatus.HaveBis: ImGui.TextColored(Green, "Masz"); break;
                    case SlotStatus.HaveAlt: ImGui.TextColored(Yellow, "Masz alternatywę"); break;
                    default: ImGui.TextColored(Red, "Brak"); break;
                }

                ImGui.TableNextColumn();
                ImGui.TextWrapped(r.Status == SlotStatus.HaveBis
                    ? string.Join(", ", r.OwnedAt)
                    : $"Zdobycie: {r.Source}");

                if (r.Alts.Count > 0 && ImGui.TreeNode($"Alt items ({r.Alts.Count})##{r.Slot}"))
                {
                    foreach (var a in r.Alts)
                    {
                        var owned = a.OwnedAt.Count > 0;
                        ImGui.TextColored(owned ? Green : new Vector4(1f, 1f, 1f, 1f),
                            $"{a.Item.Ilvl}  {a.Item.Name}  [{a.Item.Source}]" + (owned ? $"  <- {string.Join(", ", a.OwnedAt)}" : ""));
                    }

                    ImGui.TreePop();
                }
            }

            ImGui.EndTable();
        }
    }

    private void Run(bool refetch = true)
    {
        this.busy = true;
        this.status = "Pracuję...";
        this.config.LastUrl = this.url;
        this.config.Save();

        _ = Task.Run(async () =>
        {
            try
            {
                if (refetch || this.sheet == null)
                {
                    this.sheet = await this.client.FetchAsync(this.url).ConfigureAwait(false);
                    this.setIndex = 0;
                }

                var sheetLocal = this.sheet!;
                if (sheetLocal.Sets.Count == 0) throw new InvalidOperationException("Arkusz nie zawiera żadnych setów.");
                var set = sheetLocal.Sets[Math.Min(this.setIndex, sheetLocal.Sets.Count - 1)];
                var job = set.Job ?? sheetLocal.Job;

                // Skan musi iść na wątku gry.
                var charId = Plugin.ClientState.LocalContentId;
                var scan = await Plugin.Framework.RunOnFrameworkThread(this.scanner.ScanOwn).ConfigureAwait(false);
                this.retainerCache.MergeInto(charId, scan);

                this.report = this.checker.Check(set, job, sheetLocal.IlvlSync, scan);
                this.status = $"{sheetLocal.Name}: {set.Name} (job {job}, ilvl sync {sheetLocal.IlvlSync?.ToString() ?? "brak"})";
            }
            catch (Exception ex)
            {
                Plugin.Log.Error(ex, "BiS check failed");
                this.status = "Błąd: " + ex.Message;
            }
            finally
            {
                this.busy = false;
            }
        });
    }
}
