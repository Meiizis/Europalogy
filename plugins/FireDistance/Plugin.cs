using System.Reflection;
using System.Reflection.Emit;
using Barotrauma;
using Barotrauma.Plugins;
using HarmonyLib;
using Microsoft.Xna.Framework;

namespace Europalogy.FireDistance;

// Deliberately narrow. No content changes, events, external state or network traffic.
public sealed class Plugin : IBarotraumaPlugin
{
    private const BindingFlags Instance = BindingFlags.Public | BindingFlags.NonPublic |
                                          BindingFlags.Instance | BindingFlags.DeclaredOnly;

    public void Init()
    {
        var log = PluginServiceProvider.GetService<IDebugConsole>();
        try
        {
            var type = typeof(AIObjectiveExtinguishFire);
            var target = type.GetMethod("GetPriority", Instance, Type.EmptyTypes);
            if (type.Assembly.GetName().Version != new Version(1, 15, 38, 1) ||
                target == null || target.ReturnType != typeof(float))
            {
                log.NewMessage("FireDistance skipped. Unsupported game version or method.");
                return;
            }
            if (Harmony.GetPatchInfo(target)?.Transpilers.Count > 0 ||
                DistanceFix.Match(PatchProcessor.GetOriginalInstructions(target)) < 0)
            {
                log.NewMessage("FireDistance skipped. Modified or unrecognized method.");
                return;
            }
            var harmony = PluginServiceProvider.GetService<IHarmonyProvider>().GetHarmony();
            harmony.Patch(target, transpiler: new HarmonyMethod(typeof(DistanceFix), nameof(DistanceFix.ReplaceAxis)));
            log.NewMessage("FireDistance enabled for out-of-sight fire priorities.");
        }
        catch (Exception error)
        {
            log.NewMessage($"FireDistance initialization failed ({error.GetType().Name}).");
        }
    }

    public void OnContentLoaded() { }

    // The provider removes its own patches on unload.
    public void Dispose() { }
}

public static class DistanceFix
{
    public static int Match(IReadOnlyList<CodeInstruction> code)
    {
        int found = -1;
        for (int i = 3; i + 10 < code.Count; i++)
        {
            if (code[i - 3].opcode != OpCodes.Ldarg_0 ||
                code[i - 2].operand is not FieldInfo { Name: "character" } ||
                code[i - 1].operand is not MethodInfo { Name: "get_WorldPosition" } ||
                !code[i].LoadsField(typeof(Vector2).GetField(nameof(Vector2.Y))) ||
                code[i + 1].opcode != OpCodes.Ldloc_3 ||
                code[i + 2].opcode != OpCodes.Newobj ||
                !Equals(code[i + 2].operand, typeof(Vector2).GetConstructor([typeof(float), typeof(float)])) ||
                code[i + 3].opcode != OpCodes.Ldarg_0 ||
                code[i + 4].operand is not FieldInfo { Name: "targetHull" } ||
                code[i + 5].operand is not MethodInfo { Name: "get_WorldPosition" } ||
                !Equals(code[i + 6].operand, 0.1f) || !Equals(code[i + 7].operand, 3f) ||
                !Equals(code[i + 8].operand, 5000f) || !Equals(code[i + 9].operand, 1f) ||
                code[i + 10].operand is not MethodInfo { IsStatic: true, Name: "GetDistanceFactor" } method ||
                method.DeclaringType != typeof(AIObjective)) continue;
            if (found >= 0) return -1;
            found = i;
        }
        return found;
    }

    public static IEnumerable<CodeInstruction> ReplaceAxis(IEnumerable<CodeInstruction> instructions)
    {
        var code = instructions.ToList();
        int index = Match(code);
        if (index >= 0)
        {
            // Copy the instruction including its labels and exception blocks, changing only the field.
            code[index] = new CodeInstruction(code[index]) { operand = typeof(Vector2).GetField(nameof(Vector2.X)) };
        }
        return code;
    }
}
