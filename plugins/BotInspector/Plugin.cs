using Barotrauma;
using Barotrauma.Plugins;

namespace Europalogy.BotInspector;

// No Update() or patch. Take a bounded local snapshot only when the operator asks for it.
public sealed class Plugin : IBarotraumaPlugin
{
    private IDebugConsole console = null!;
    private const int MaxLines = 40;
    private static readonly Identifier Oxygen = new("oxygensource");
    private static readonly Identifier Extinguisher = new("fireextinguisher");
    private static readonly Identifier Fuel = new("reactorfuel");

    public void Init() => RegisterCommands(PluginServiceProvider.GetService<IDebugConsole>());

    internal void RegisterCommands(IDebugConsole service)
    {
        console = service;
        Register("ep_bots", "ep_bots [character ID] - local AI objective snapshot", ShowBots);
        Register("ep_supplies", "ep_supplies [hull ID] - local supply counts, grouped by hull", ShowSupplies);
    }

    private void Register(string name, string help, IDebugConsole.OnCommandExecutedDelegate action)
    {
#if CLIENT
        console.RegisterCommand(name, help, CommandFlags.DoNotRelayToServer, action);
#else
        console.RegisterCommand(name, help, CommandFlags.DoNotRelayToServer, action, (_, _, _) => { });
#endif
    }

    private bool TryFilter(string[] args, out ushort? filter)
    {
        filter = null;
#if CLIENT
        if (GameMain.Client != null)
        {
            console.NewMessage("Use the server console in multiplayer.");
            return false;
        }
#endif
        if (args.Length == 0) return true;
        if (args.Length == 1 && ushort.TryParse(args[0], out var id))
        {
            filter = id;
            return true;
        }
        console.NewMessage("Expected a single numeric ID or no arguments.");
        return false;
    }

    private void ShowBots(string[] args)
    {
        if (!TryFilter(args, out var filter)) return;
        int count = 0;
        foreach (var c in Character.CharacterList)
        {
            if (c.IsDead || !c.IsBot || c.AIController is not HumanAIController ai ||
                (filter.HasValue && c.ID != filter)) continue;
            if (++count > MaxLines) continue;
            var manager = ai.ObjectiveManager;
            var current = manager.CurrentObjective;
            var chain = new List<string>();
            for (int i = 0; i < 6 && current != null; i++, current = current.CurrentSubObjective)
                chain.Add($"{current.GetType().Name}({current.Priority:F1})");
            console.NewMessage($"bot={c.ID} hull={c.CurrentHull?.ID.ToString() ?? "outside"} " +
                $"pos=({c.Position.X:F0},{c.Position.Y:F0}) climb={c.AnimController.IsClimbing} " +
                $"fires={c.CurrentHull?.FireSources.Count ?? 0} wait={manager.WaitTimer:F1} " +
                $"order={manager.CurrentOrder?.GetType().Name ?? "-"} jobs={string.Join(" > ", chain)}");
        }
        console.NewMessage($"Human bots shown: {Math.Min(count, MaxLines)}/{count}. Filter with ep_bots <id>.");
    }

    private void ShowSupplies(string[] args)
    {
        if (!TryFilter(args, out var filter)) return;
        var supplies = new Dictionary<(ushort? Hull, string Tag), Counts>();
        foreach (var item in Item.ItemList)
        {
            if (item.Removed || (filter.HasValue && item.CurrentHull?.ID != filter)) continue;
            string? tag = item.HasTag(Oxygen) ? "O2" :
                item.HasTag(Extinguisher) ? "extinguisher" :
                item.HasTag(Fuel) ? "fuel" : null;
            if (tag == null) continue;
            var key = (item.CurrentHull?.ID, tag);
            if (!supplies.TryGetValue(key, out var info)) supplies[key] = info = new Counts();
            info.Total++;
            if (item.Condition > 0) info.Nonempty++;
            if (item.ConditionPercentage >= 100) info.Full++;
            if (item.Condition >= 100) info.Raw100++;
            if (item.GetRootInventoryOwner() is Character) info.Held++;
        }
        foreach (var (key, s) in supplies.OrderBy(pair => pair.Key.Hull).ThenBy(pair => pair.Key.Tag).Take(MaxLines))
            console.NewMessage($"hull={key.Hull?.ToString() ?? "outside"} {key.Tag} total={s.Total} " +
                $"nonempty={s.Nonempty} full={s.Full} raw>=100={s.Raw100} held={s.Held}");
        console.NewMessage($"Groups shown: {Math.Min(supplies.Count, MaxLines)}/{supplies.Count}. " +
            "Counts overlap and do not imply reachability. Filter with ep_supplies <hull id>.");
    }

    private sealed class Counts
    {
        public int Total, Nonempty, Full, Raw100, Held;
    }

    public void OnContentLoaded() { }
    public void Dispose() { }
}
