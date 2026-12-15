using System.Text.Json;

namespace Europalogy;

internal static class Comparison
{
    public static string Compare(string previous, string current)
    {
        var old = Read(previous);
        var next = Read(current);
        var changes = new List<object>();
        var before = Definitions(old);
        var after = Definitions(next);
        foreach (var key in before.Keys.Union(after.Keys).OrderBy(k => k.Package).ThenBy(k => k.Id))
        {
            var left = before.GetValueOrDefault(key, []);
            var right = after.GetValueOrDefault(key, []);
            if (left.Select(i => i.Hash).SequenceEqual(right.Select(i => i.Hash))) continue;
            changes.Add(new
            {
                key.Package, key.Id,
                Change = left.Length == 0 ? "added" : right.Length == 0 ? "removed" : "modified",
                Before = left.Select(i => new { i.File, i.Line, i.Hash }),
                After = right.Select(i => new { i.File, i.Line, i.Hash })
            });
        }
        return JsonSerializer.Serialize(new
        {
            PreviousProfile = Profile(old), CurrentProfile = Profile(next),
            PreviousNotices = old.Notices, CurrentNotices = next.Notices,
            ItemChanges = changes
        }, new JsonSerializerOptions { WriteIndented = true });
    }

    private static Snapshot Read(string file)
    {
        using var input = File.OpenRead(file);
        var s = JsonSerializer.Deserialize<Snapshot>(input);
        if (s is not { Schema: 1, Items: not null, Packages: not null, Notices: not null }
            || s.Items.Any(i => i is not { Id.Length: > 0, Package.Length: > 0, Hash.Length: 64 })
            || s.Packages.Any(p => p is not { Key.Length: > 0 }))
            throw new InvalidDataException("快照格式无效或版本暂不支持");
        return s;
    }

    private static Dictionary<(string Package, string Id), Item[]> Definitions(Snapshot snapshot) =>
        snapshot.Items.GroupBy(i => (i.Package, i.Id)).ToDictionary(g => g.Key, g => g.ToArray());

    private static object[] Profile(Snapshot snapshot) => snapshot.Packages
        .Where(p => p.Active).OrderBy(p => p.ProfileIndex)
        .Select(p => new { p.Key, p.Version, p.GameVersion }).ToArray();
}
