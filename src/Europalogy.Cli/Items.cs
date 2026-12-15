using System.Security.Cryptography;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace Europalogy;

internal record Item(string Id, string Package, string File, int Line, bool Override,
    string Variant, string Hash, string[]? Tags, Dictionary<string, string>? Workstation, string[]? Recipes);

internal class ItemIndex(Catalog catalog)
{
    public static readonly string[] Focus =
    [
        "oxygentank", "divergathererworkstation", "fisherworkstation", "minerworkstation",
        "extinguisher", "singularityreactor", "electriciansworkstation", "farmerworkstation", "chefsworkstation"
    ];

    public IEnumerable<Item> Read()
    {
        foreach (var source in catalog.Sources)
        foreach (var entry in source.Manifest.Descendants().Where(x => x.Is("item") && x.Attr("file") != ""))
        {
            if (!Include(source.Package, entry)) continue;
            var file = XmlData.Normalize(entry.Attr("file"));
            Item[] items;
            try
            {
                var path = Resolve(source, file);
                var root = XmlData.Read(path);
                items = Definitions(root).Select(node => Describe(node, source.Package, file)).ToArray();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or XmlException
                                              or InvalidDataException or ArgumentException)
            {
                var detail = ex is XmlException xe ? $"XML 第 {xe.LineNumber} 行" : ex.GetType().Name;
                catalog.Notices.Add(new("item-file", source.Package.Key, $"{file} ({detail})"));
                continue;
            }
            foreach (var item in items) yield return item;
        }
    }

    private bool Include(Package pkg, XElement entry)
    {
        foreach (var group in entry.Ancestors().Where(e => e.Is("FileGroup")))
        {
            var conditions = group.Elements().Where(e => e.Is("Conditional")).ToArray();
            if (conditions.Length != 1 || conditions[0].Attr("dependencies") == "")
                return Unknown();
            var tests = new List<bool>();
            foreach (var spec in conditions[0].Csv("dependencies"))
            {
                var terms = spec.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                bool negative = terms.Length == 2 && terms[0].ToLowerInvariant() is "ne" or "neq";
                if (!negative && terms.Length != 1) return Unknown();
                var dep = pkg.Dependencies.FirstOrDefault(d => d.Id.Equals(terms[^1], StringComparison.OrdinalIgnoreCase));
                if (dep == null) return Unknown();
                tests.Add(negative != catalog.Packages.Any(p => p.Active && dep.Matches(p)));
            }
            var op = conditions[0].Attr("operator").ToLowerInvariant();
            if (op is not ("" or "or" or "and")) return Unknown();
            if (!(op == "and" ? tests.All(b => b) : tests.Any(b => b))) return false;
        }
        return true;

        bool Unknown()
        {
            catalog.Notices.Add(new("unknown-condition", pkg.Key, $"跳过条件无法判断的 {entry.Attr("file")}"));
            return false;
        }
    }

    private string Resolve(Source source, string file)
    {
        const string prefix = "%ModDir%/";
        if (file.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            return XmlData.SafeXml(source.Folder, file[prefix.Length..]);
        if (!file.StartsWith("%ModDir:", StringComparison.OrdinalIgnoreCase))
            return XmlData.SafeXml(source.Folder, file);
        int end = file.IndexOf("%/", StringComparison.Ordinal);
        if (end < 9) throw new InvalidDataException();
        var key = file[8..end];
        var dep = source.Package.Dependencies.FirstOrDefault(d => d.Id.Equals(key, StringComparison.OrdinalIgnoreCase));
        var targets = catalog.Sources.Where(s =>
            (s.Package.Active || (!source.Package.Active && !s.Package.Key.StartsWith("staged/"))) &&
            (dep?.Matches(s.Package) ?? (s.Package.WorkshopId == key ||
              s.Package.Names.Contains(key, StringComparer.OrdinalIgnoreCase)))).ToArray();
        if (targets.Length != 1) throw new InvalidDataException();
        return XmlData.SafeXml(targets[0].Folder, file[(end + 2)..]);
    }

    private static IEnumerable<XElement> Definitions(XElement root)
    {
        // Only top-level Item definitions count. Nested recipes, inventory contents and spawns are references.
        return root.DescendantsAndSelf().Where(e => e.Is("item") && e.Attr("identifier") != ""
            && e.Ancestors().All(a => a.Is("items") || a.Is("override")));
    }

    private static Item Describe(XElement node, Package package, string file)
    {
        var id = node.Attr("identifier").ToLowerInvariant();
        var xml = node.ToString(SaveOptions.DisableFormatting);
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(xml)));
        var focus = Focus.Contains(id);
        var station = node.Elements().FirstOrDefault(x => x.Is("WorkstationComponent"));
        var fields = station?.Attributes().ToDictionary(a => a.Name.LocalName, a => a.Value);
        var generator = station?.Elements().FirstOrDefault(e => e.Is("ResourceGenerator"));
        if (fields != null && generator != null && generator.Attr("MaximumRecipesPerTick") != "")
            fields["MaximumRecipesPerTick"] = generator.Attr("MaximumRecipesPerTick");
        var recipes = generator?.Elements().Where(e => e.Is("ConvertItem"))
            .Select(e => $"{Parts(e, "ConsumedItem")} → {Parts(e, "ProducedItem")}").ToArray();
        return new(id, package.Key, file, ((IXmlLineInfo)node).LineNumber,
            node.Ancestors().Any(e => e.Is("override")), node.Attr("variantof"), hash,
            focus ? node.Csv("tags") : null, fields, recipes);
    }

    private static string Parts(XElement recipe, string tag) =>
        string.Join(" + ", recipe.Elements().Where(e => e.Is(tag)).Select(e => $"{e.Attr("item")} ×{e.Attr("Amount")}"));
}
