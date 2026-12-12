using System;
using System.Linq;
using System.Threading.Tasks;
using Dalamud.Game.Addon.Lifecycle;
using Dalamud.Game.Command;
using Dalamud.Interface.Windowing;
using Dalamud.IoC;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using XivBisCheck.Services;
using XivBisCheck.Windows;

namespace XivBisCheck;

public sealed class Plugin : IDalamudPlugin
{
    private const string Command = "/bischeck";

    [PluginService] internal static IDalamudPluginInterface PluginInterface { get; private set; } = null!;
    [PluginService] internal static ICommandManager CommandManager { get; private set; } = null!;
    [PluginService] internal static IDataManager DataManager { get; private set; } = null!;
    [PluginService] internal static IClientState ClientState { get; private set; } = null!;
    [PluginService] internal static IFramework Framework { get; private set; } = null!;
    [PluginService] internal static IChatGui Chat { get; private set; } = null!;
    [PluginService] internal static IAddonLifecycle AddonLifecycle { get; private set; } = null!;
    [PluginService] internal static IPluginLog Log { get; private set; } = null!;

    public Configuration Config { get; }

    private readonly WindowSystem windows = new("XivBisCheck");
    private readonly XivgearClient client = new();
    private readonly InventoryScanner scanner = new();
    private readonly RetainerCache retainerCache;
    private readonly ItemSourceResolver sources;
    private readonly AltItemResolver alts;
    private readonly MainWindow mainWindow;

    public Plugin()
    {
        this.Config = PluginInterface.GetPluginConfig() as Configuration ?? new Configuration();
        this.retainerCache = new RetainerCache(PluginInterface.GetPluginConfigDirectory());
        this.sources = new ItemSourceResolver(DataManager);
        this.alts = new AltItemResolver(DataManager, this.sources);

        this.mainWindow = new MainWindow(this.Config, this.client, this.scanner, this.retainerCache, new BisChecker(this.alts, this.sources));
        this.windows.AddWindow(this.mainWindow);

        PluginInterface.UiBuilder.Draw += this.windows.Draw;
        PluginInterface.UiBuilder.OpenMainUi += this.mainWindow.Toggle;

        CommandManager.AddHandler(Command, new CommandInfo(this.OnCommand)
        {
            HelpMessage = "Otwiera okno. Debug alternatyw: /bischeck alt <slot> <sync> <itemId> [job]",
        });

        // Gra ładuje inventory retainera dopiero po jego otwarciu, więc zapisujemy je wtedy.
        AddonLifecycle.RegisterListener(AddonEvent.PostSetup, new[] { "InventoryRetainer", "InventoryRetainerLarge" }, this.OnRetainerOpened);
    }

    private void OnRetainerOpened(AddonEvent type, AddonArgs args)
    {
        Framework.RunOnTick(() =>
        {
            var retainer = this.scanner.ReadOpenRetainer();
            if (retainer is not { } r || ClientState.LocalContentId == 0) return;
            this.retainerCache.Set(ClientState.LocalContentId, r.Name, r.Ids);
            Log.Information($"Zapisano inventory retainera {r.Name} ({r.Ids.Count} itemów).");
        }, TimeSpan.FromSeconds(1));
    }

    private void OnCommand(string command, string args)
    {
        var parts = args.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length >= 4 && parts[0].Equals("alt", StringComparison.OrdinalIgnoreCase)
            && int.TryParse(parts[2], out var sync) && uint.TryParse(parts[3], out var itemId))
        {
            var slot = parts[1];
            var job = parts.Length > 4 ? parts[4].ToUpperInvariant() : "SMN";
            _ = Task.Run(() =>
            {
                var list = this.alts.Resolve(job, slot, itemId, refIsNq: true, sync);
                Chat.Print($"[BisCheck] {this.alts.NameOf(itemId)} ({slot}, sync {sync}, {job}): {list.Count} alternatyw (bez duplikatów NQ/HQ)");
                foreach (var a in list)
                    Chat.Print($"  {a.Ilvl} {a.Name} [{a.Source}]");
            });
            return;
        }

        this.mainWindow.Toggle();
    }

    public void Dispose()
    {
        AddonLifecycle.UnregisterListener(AddonEvent.PostSetup, new[] { "InventoryRetainer", "InventoryRetainerLarge" }, this.OnRetainerOpened);
        CommandManager.RemoveHandler(Command);
        PluginInterface.UiBuilder.Draw -= this.windows.Draw;
        PluginInterface.UiBuilder.OpenMainUi -= this.mainWindow.Toggle;
        this.windows.RemoveAllWindows();
        this.client.Dispose();
    }
}
