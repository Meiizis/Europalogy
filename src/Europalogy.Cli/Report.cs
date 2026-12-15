using System.Text;
using System.Text.RegularExpressions;

namespace Europalogy;

internal record Snapshot(int Schema, Package[] Packages, List<Item> Items, List<Notice> Notices);

internal static class Report
{
    private static string Text(string value) => Regex.Replace(value, @"[\p{C}\s]+", " ")
        .Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;")
        .Replace("|", "&#124;").Replace("[", "&#91;").Replace("]", "&#93;").Replace("`", "&#96;");

    public static string Render(Snapshot data)
    {
        var b = new StringBuilder();
        void Line(string s = "") => b.AppendLine(s);
        var map = data.Packages.ToDictionary(p => p.Key);
        var active = data.Packages.Where(p => p.Active).OrderBy(p => p.ProfileIndex).ToArray();
        var groups = data.Items.GroupBy(i => i.Id).ToDictionary(g => g.Key, g => g.ToArray());
        bool Active(Item i) => map[i.Package].Active;
        string Location(Item i) => $"{Text(map[i.Package].Name)} · {Text(i.File)} L{i.Line}";
        int Count(string kind) => map.Keys.Count(k => k.StartsWith(kind + "/"));
        var repeated = groups.Where(g => g.Value.Count(Active) > 1).OrderBy(g => g.Key).ToArray();
        bool BaseAndDlc(Item[] items)
        {
            var definitions = items.Where(Active).ToArray();
            return definitions.Length == 2 && definitions.Any(i => i.Package == "base/Vanilla" && !i.Override)
                && definitions.Any(i => i.Override && i.Package.StartsWith("dlc/") && map[i.Package].AppId == "3714450");
        }
        int official = repeated.Count(pair => BaseAndDlc(pair.Value));
        Line("# Europalogy · 哨站与模组检查");
        Line();
        Line($"客户端选择了 **{active.Length}** 个已识别内容包。发现 {Count("workshop")} 个 Steam 创意工坊包、{Count("local")} 个本地包。");
        Line($"已索引 {data.Items.Count(Active)} 条选中物品定义，{repeated.Length} 个标识符有多处定义。");
        Line($"其中 {official} 个是原版定义加 Home & Harbor 显式覆盖，另有 {repeated.Length - official} 个需复核。");
        Line();
        Line("依据 config_player.xml 和各包清单。服务器、存档和其他玩家的实际启用列表可能不同。未运行任何游戏代码。");
        Line();
        foreach (var p in active)
            Line($"- {Text(p.Name)} · {Text(p.Version == "" ? p.GameVersion : p.Version)} · {Text(p.Key)}");
        Line();
        Line("## 读取和依赖检查");
        Line();
        if (data.Notices.Count == 0) Line("本次检查没有发现清单或读取问题。");
        foreach (var n in data.Notices)
        {
            var state = map.TryGetValue(n.Package, out var p) ? (p.Active ? "已选择" : "未选择") : "未确认";
            Line($"- **{state}** · {Text(n.Package)} · {n.Code} · {Text(n.Detail)}");
        }
        Line();
        Line("## 哨站相关物品");
        Line();
        Line("右栏只列出未选中包的候选定义。相同 ID 可能是有意覆盖，不能据此断言发生故障。");
        Line();
        Line("| 标识符 | 已选来源 | 未选包中也有定义 |");
        Line("| --- | --- | --- |");
        foreach (var id in ItemIndex.Focus)
        {
            Item[] defs = groups.GetValueOrDefault(id, []);
            var on = defs.Where(Active).Select(Location);
            var off = defs.Where(i => !Active(i)).Select(i => Text(map[i.Package].Name)).Distinct();
            Line($"| `{id}` | {string.Join("、", on.DefaultIfEmpty("未找到"))} | {string.Join("、", off.DefaultIfEmpty("—"))} |");
        }
        Line();
        Line("## 岗位条件摘录");
        Line();
        Line("下列字段直接来自所选包。实际任务、寻路、库存与离站结算需要另行验证。配方仅展示前两条，完整转换列表见 snapshot.json。");
        Line();
        string[] keys = ["OrdersToAssign", "OrdersRequireIdle", "ItemsToCarry", "ItemsToDrop",
            "ItemsRequiredForResourceGeneration", "ItemsToEquipOptional", "ItemsToCarryOptional",
            "MaximumRecipesPerTick"];
        foreach (var i in data.Items.Where(i => Active(i) && i.Workstation != null && ItemIndex.Focus.Contains(i.Id)))
        {
            Line($"### {i.Id} · {Text(map[i.Package].Name)}");
            Line();
            foreach (var (key, value) in i.Workstation!.Where(kv => keys.Contains(kv.Key, StringComparer.OrdinalIgnoreCase)))
                Line($"- {Text(key)} = `{Text(value)}`");
            foreach (var recipe in i.Recipes?.Take(2) ?? []) Line($"- {Text(recipe)}");
            Line();
        }
        Line("部分原版工作站只有装饰和容器功能。若 DLC 用 Override 增加 WorkstationComponent，应保留这一层覆盖。");
        Line();
        Line("## 已选内容包中的多处定义");
        Line();
        if (repeated.Length == 0) Line("在本次成功读取的物品文件里未发现重复定义。");
        foreach (var pair in repeated.Take(40))
            Line($"- {Text(pair.Key)} · {string.Join("、", pair.Value.Where(Active).Select(i => Location(i) + (i.Override ? " (Override)" : "")))}");
        if (repeated.Length > 40) Line("仅列前 40 项，全量数据见 snapshot.json。");
        Line();
        Line("## 本机清单");
        Line();
        Line("| 选中 | 内容包 | 来源 | 包版本 | 声明的游戏版本 |");
        Line("| --- | --- | --- | --- | --- |");
        foreach (var p in data.Packages)
            Line($"| {(p.Active ? "是" : "—")} | {Text(p.Name)} | {Text(p.Key)} | {Text(p.Version)} | {Text(p.GameVersion)} |");
        return b.ToString();
    }
}
