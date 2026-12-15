using System.Xml;
using System.Xml.Linq;

namespace Europalogy;

internal static class XmlData
{
    public static bool Is(this XElement node, string name) =>
        string.Equals(node.Name.LocalName, name, StringComparison.OrdinalIgnoreCase);

    public static string Attr(this XElement node, string name) =>
        node.Attributes().FirstOrDefault(a => a.Name.LocalName.Equals(name, StringComparison.OrdinalIgnoreCase))
            ?.Value.Trim() ?? "";

    public static string[] Csv(this XElement node, string key) =>
        node.Attr(key).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    public static XElement Read(string path)
    {
        using var reader = XmlReader.Create(path, new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null,
            MaxCharactersInDocument = 32 * 1024 * 1024, IgnoreComments = true
        });
        return XElement.Load(reader, LoadOptions.SetLineInfo);
    }

    public static string Normalize(string value) => value.Replace('\\', '/');

    // Content manifests are untrusted. Resolve only files within a selected root.
    public static string SafeXml(string root, string relative)
    {
        relative = Normalize(relative);
        var parts = relative.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (relative.StartsWith('/') || relative.Contains(':') ||
            !relative.EndsWith(".xml", StringComparison.OrdinalIgnoreCase) ||
            parts.Any(p => p is "." or ".." || p.EndsWith(' ') || p.EndsWith('.')))
            throw new InvalidDataException("Invalid content path");
        var current = root;
        foreach (var part in parts)
        {
            current = Path.Combine(current, part);
            if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                throw new InvalidDataException("Linked content path");
        }
        return current;
    }
}

internal record Dependency(string Id, string[] Names, string[] Ids, string[] Apps, bool Optional, string Order)
{
    public static Dependency From(XElement element) =>
        new(element.Attr("identifier"), element.Csv("names"), element.Csv("ids"),
            element.Csv("steamappids"), bool.TryParse(element.Attr("isoptional"), out var v) && v,
            element.Attr("order"));

    public bool NameMatches(Package p) => Names.Any(n => p.Names.Contains(n, StringComparer.OrdinalIgnoreCase));
    public bool Matches(Package p) => NameMatches(p) || Ids.Contains(p.WorkshopId) || Apps.Contains(p.AppId);
}

internal record Package(string Key, string Name, string[] Names, string WorkshopId, string AppId,
    string Version, string GameVersion, int? ProfileIndex, Dependency[] Dependencies)
{
    public bool Active => ProfileIndex.HasValue;
}

internal record Source(Package Package, string Folder, XElement Manifest);
internal record Notice(string Code, string Package, string Detail);

internal class Catalog(string game, string workshop, string? staged)
{
    public List<Notice> Notices { get; } = [];
    public List<Source> Sources { get; } = [];
    private readonly List<string> profile = [];
    public IEnumerable<Package> Packages => Sources.Select(s => s.Package);

    public void Load()
    {
        var config = XmlData.Read(XmlData.SafeXml(game, "config_player.xml"));
        var sections = config.Elements().Where(e => e.Is("contentpackages")).ToArray();
        if (sections.Length != 1) throw new InvalidDataException("config_player.xml 应包含一个 contentpackages");
        var content = sections[0];
        foreach (var node in content.Elements().Where(e => e.Is("corepackage"))
                     .Concat(content.Elements().Where(e => e.Is("regularpackages"))
                         .SelectMany(e => e.Elements().Where(x => x.Is("package")))))
        {
            var path = XmlData.Normalize(node.Attr("path"));
            profile.Add(Path.GetFullPath(path, game));
        }
        if (profile.Count == 0) throw new InvalidDataException("配置没有列出内容包");
        Add(game, "Content/ContentPackages/Vanilla.xml", "base", "Vanilla");
        Discover(Path.Combine(game, "DLC"), "dlc");
        Discover(Path.Combine(game, "LocalMods"), "local");
        Discover(workshop, "workshop");
        // Only inspect staged copies explicitly selected in the profile.
        if (staged != null) Discover(staged, "staged", true);
        for (int i = 0; i < profile.Count; i++)
            if (!Packages.Any(p => p.ProfileIndex == i))
                Notices.Add(new("unresolved-profile", "profile", $"第 {i + 1} 个配置条目未定位或重复，不能确认其内容"));
        Validate();
    }

    private void Discover(string root, string kind, bool activeOnly = false)
    {
        if (!Directory.Exists(root)) return;
        foreach (var dir in Directory.EnumerateDirectories(root).Order(StringComparer.Ordinal))
        {
            var name = Path.GetFileName(dir);
            var file = Path.Combine(dir, "filelist.xml");
            if (activeOnly && !profile.Contains(file, StringComparer.OrdinalIgnoreCase)) continue;
            if (kind is "workshop" or "staged" && !ulong.TryParse(name, out _)) continue;
            if ((File.GetAttributes(dir) & FileAttributes.ReparsePoint) != 0 || !File.Exists(file))
            {
                Notices.Add(new("no-manifest", $"{kind}/{name}", "清单缺失或目录为链接"));
                continue;
            }
            Add(dir, "filelist.xml", kind, name);
        }
    }

    private void Add(string root, string file, string kind, string label)
    {
        try
        {
            var path = XmlData.SafeXml(root, file);
            var manifest = XmlData.Read(path);
            if (!manifest.Is("contentpackage")) throw new InvalidDataException();
            var index = profile.FindIndex(p => p.Equals(path, StringComparison.OrdinalIgnoreCase));
            var name = manifest.Attr("name");
            var wid = manifest.Attr("steamworkshopid");
            if (kind is "workshop" or "staged")
            {
                if (wid != "" && wid != label)
                    Notices.Add(new("id-mismatch", $"{kind}/{label}", $"清单 ID 为 {wid}"));
                wid = label;
            }
            var pkg = new Package($"{kind}/{label}", name, [name, ..manifest.Csv("altnames")],
                wid, manifest.Attr("steamappid"), manifest.Attr("modversion"), manifest.Attr("gameversion"),
                index < 0 ? null : index,
                manifest.Elements().Where(e => e.Is("dependency")).Select(Dependency.From).ToArray());
            Sources.Add(new(pkg, root, manifest));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or XmlException or InvalidDataException)
        {
            Notices.Add(new("manifest-error", $"{kind}/{label}", e.GetType().Name));
        }
    }

    private void Validate()
    {
        var order = Packages.Where(p => p.Active).ToDictionary(p => p.Key, _ => new HashSet<string>());
        foreach (var p in Packages)
        foreach (var dep in p.Dependencies)
        {
            // The game accepts names OR IDs. Divergent targets deserve review, not a load failure.
            var byName = Packages.Where(dep.NameMatches).ToArray();
            var byId = Packages.Where(x => dep.Ids.Contains(x.WorkshopId)).ToArray();
            if (byName.Length > 0 && byId.Length > 0 && !byId.Any(dep.NameMatches))
                Notices.Add(new("dependency-identity", p.Key,
                    $"{dep.Id} 的名称匹配 {byName[0].Name} ({byName[0].WorkshopId})，ID 匹配 {byId[0].Name} ({byId[0].WorkshopId})"));
            if (!p.Active) continue;
            var matches = Packages.Where(x => x.Active && x != p && dep.Matches(x)).ToArray();
            string target = string.Join(", ", dep.Names.Concat(dep.Ids).Concat(dep.Apps));
            if (matches.Length == 0 && !dep.Optional)
                Notices.Add(new("required-not-found", p.Key, $"当前已解析的启用列表中缺少 {target}"));
            foreach (var other in matches)
            {
                if (dep.Order.Equals("Above", StringComparison.OrdinalIgnoreCase)) order[p.Key].Add(other.Key);
                if (dep.Order.Equals("Below", StringComparison.OrdinalIgnoreCase)) order[other.Key].Add(p.Key);
                if ((dep.Order.Equals("Above", StringComparison.OrdinalIgnoreCase) && p.ProfileIndex > other.ProfileIndex) ||
                    (dep.Order.Equals("Below", StringComparison.OrdinalIgnoreCase) && p.ProfileIndex < other.ProfileIndex))
                    Notices.Add(new("order", p.Key, $"声明 {dep.Order} {other.Name}，请核对配置顺序"));
            }
        }
        var path = new List<string>();
        var visited = new HashSet<string>();
        void Visit(string key)
        {
            int start = path.IndexOf(key);
            if (start >= 0)
            {
                Notices.Add(new("order-cycle", key, string.Join(" → ", path.Skip(start).Append(key))));
                return;
            }
            if (!visited.Add(key)) return;
            path.Add(key);
            foreach (var target in order[key]) Visit(target);
            path.RemoveAt(path.Count - 1);
        }
        foreach (var key in order.Keys) Visit(key);
    }
}
