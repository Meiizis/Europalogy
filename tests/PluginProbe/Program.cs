using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using HarmonyLib;

if (args is not [var directory, var dll]) throw new ArgumentException("PluginProbe <game-dir> <plugin-dll>");
var game = Path.GetFullPath(directory);
AssemblyLoadContext.Default.Resolving += (context, assembly) =>
{
    var candidate = Path.Combine(game, assembly.Name + ".dll");
    return File.Exists(candidate) ? context.LoadFromAssemblyPath(candidate) : null;
};
Verify(Path.GetFullPath(dll), game);

[MethodImpl(MethodImplOptions.NoInlining)]
static void Verify(string file, string gameDir)
{
    // Game assemblies use Immutable v9 while the .NET 8 host already loaded v8.
    // Isolate these dependencies, but keep the probe and both plugins on one HarmonyX.
    var context = new GameContext(gameDir);
    var plugin = context.LoadFromAssemblyPath(file);
    var gameRef = plugin.GetReferencedAssemblies().Single(a => a.Name is "Barotrauma" or "DedicatedServer");
    var game = context.LoadFromAssemblyName(gameRef);
    if (game.GetName().Version != new Version(1, 15, 38, 1)) throw new NotSupportedException(game.FullName);
    if (plugin.GetType("Europalogy.BotInspector.Plugin") is Type inspector)
    {
        var instance = Activator.CreateInstance(inspector)!;
        var service = DispatchProxy.Create(game.GetType("Barotrauma.Plugins.IDebugConsole", true)!, typeof(ProbeConsole));
        inspector.GetMethod("RegisterCommands", BindingFlags.NonPublic | BindingFlags.Instance)!
            .Invoke(instance, [service]);
        var probe = (ProbeConsole)service;
        if (!probe.Commands.Keys.ToHashSet().SetEquals(["ep_bots", "ep_supplies"]))
            throw new Exception("Wrong commands registered");
        foreach (var command in probe.Commands.Values)
            command.DynamicInvoke([new string[] { "invalid" }]);
        if (probe.Messages.Count != 2 || !probe.Messages.All(m => m.Contains("numeric ID")))
            throw new Exception("Filter validation failed");
        Console.WriteLine($"{gameRef.Name} | BotInspector command registration and invalid filters passed");
        return;
    }
    var objective = game.GetType("Barotrauma.AIObjectiveExtinguishFire", true)!;
    var target = objective.GetMethod("GetPriority", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.DeclaredOnly)!;
    var fix = plugin.GetType("Europalogy.FireDistance.DistanceFix", true)!;
    var apply = fix.GetMethod("ReplaceAxis")!.CreateDelegate<Func<IEnumerable<CodeInstruction>, IEnumerable<CodeInstruction>>>();
    var original = PatchProcessor.GetOriginalInstructions(target).ToArray();
    var updated = apply(original).ToArray();
    if (updated.Length != original.Length) throw new Exception("Instruction count changed");
    var changed = Enumerable.Range(0, original.Length).Single(i => !ReferenceEquals(original[i], updated[i]));
    if (original[changed].operand is not FieldInfo { Name: "Y" } ||
        updated[changed].operand is not FieldInfo { Name: "X" } ||
        original[changed].opcode != updated[changed].opcode) throw new Exception("Wrong field");
    if (!apply(updated).SequenceEqual(updated)) throw new Exception("Second application changed the result");
    var duplicate = original.Concat(original).ToArray();
    if (!apply(duplicate).SequenceEqual(duplicate)) throw new Exception("Ambiguous method was modified");
    if (apply([]).Any()) throw new Exception("Empty method was modified");

    // Run the game's distance helper in isolation. Do not start a game or connect to a server.
    var factor = (MethodInfo)original[changed + 10].operand;
    var vector = factor.GetParameters()[0].ParameterType;
    object Point(float x, float y) => Activator.CreateInstance(vector, x, y)!;
    float Score(float from, float to) => (float)factor.Invoke(null,
        [Point(from, 0), Point(to, 0), 0.1f, 3f, 5000f, 1f])!;
    float wrongNear = Score(0, 4100), wrongFar = Score(0, 500);
    float rightNear = Score(4000, 4100), rightFar = Score(4000, 500);
    if (wrongNear >= wrongFar || rightNear <= rightFar) throw new Exception("Unexpected distance ranking");
    Console.WriteLine($"{game.GetName().Name} {game.GetName().Version} | one field Y -> X | unchanged on repeat, ambiguous and empty input");
    Console.WriteLine($"Distance factor near/far {wrongNear:F3}/{wrongFar:F3} -> {rightNear:F3}/{rightFar:F3} (synthetic positions)");
    // Exercise the actual HarmonyX rebuild and unload cycle only in this short-lived test process.
    var owner = new Harmony("Europalogy.OfflineProbe");
    try
    {
        owner.Patch(target, transpiler: new HarmonyMethod(fix, "ReplaceAxis"));
        var modified = PatchProcessor.GetCurrentInstructions(target);
        if (modified[changed].operand is not FieldInfo { Name: "X" }) throw new Exception("Patch was not applied");
    }
    finally
    {
        owner.UnpatchSelf();
    }
    if (PatchProcessor.GetCurrentInstructions(target)[changed].operand is not FieldInfo { Name: "Y" })
        throw new Exception("Patch was not removed");
    Console.WriteLine("Isolated HarmonyX apply and removal passed");
}

public class ProbeConsole : DispatchProxy
{
    public readonly Dictionary<string, Delegate> Commands = [];
    public readonly List<string> Messages = [];
    protected override object? Invoke(MethodInfo? method, object?[]? args)
    {
        if (method?.Name == "RegisterCommand" && args is [string command, _, object flags, Delegate callback, ..]
            && flags.ToString() == "DoNotRelayToServer")
            Commands.Add(command, callback);
        else if (method?.Name == "NewMessage" && args?[0] is string message)
            Messages.Add(message);
        else throw new Exception("Unexpected service call or command flags");
        return null;
    }
}

internal sealed class GameContext(string directory) : AssemblyLoadContext
{
    protected override Assembly? Load(AssemblyName name)
    {
        if (name.Name == "0Harmony") return typeof(Harmony).Assembly;
        if (name.Name is null or "mscorlib" or "netstandard" or "System.Private.CoreLib") return null;
        if (name.Name.StartsWith("System.") && name.Version?.Major <= 8) return null;
        var file = Path.Combine(directory, name.Name + ".dll");
        return File.Exists(file) ? LoadFromAssemblyPath(file) : null;
    }
}
