using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Xml;
using Europalogy;

Console.OutputEncoding = new UTF8Encoding(false);
const string usage = "europa scan --game <游戏目录> [--workshop <602960 目录>] [--staged <Installed 目录>] [--output <新目录>]\neuropa diff <旧 snapshot.json> <新 snapshot.json>";
if (args is ["--help"] or ["-h"] or []) { Console.WriteLine(usage); return 0; }
try
{
    if (args is ["diff", var previous, var current])
    {
        Console.WriteLine(Comparison.Compare(previous, current));
        return 0;
    }
    var options = new Dictionary<string, string>();
    if (args[0] != "scan" || args.Length % 2 == 0) throw new ArgumentException(usage);
    for (int i = 1; i < args.Length; i += 2)
    {
        if (args[i] is not ("--game" or "--workshop" or "--staged" or "--output") ||
            !options.TryAdd(args[i], Path.GetFullPath(args[i + 1]))) throw new ArgumentException(usage);
    }
    if (!options.TryGetValue("--game", out var game)) throw new ArgumentException(usage);
    var workshop = options.GetValueOrDefault("--workshop",
        Path.GetFullPath("../../workshop/content/602960", game));
    var staged = options.GetValueOrDefault("--staged");
    var output = options.GetValueOrDefault("--output", Path.GetFullPath($"artifacts/scan-{DateTime.Now:yyyyMMdd-HHmmss-fff}"));
    foreach (var root in new[] { game, workshop, staged }.OfType<string>())
    {
        if (!Directory.Exists(root)) throw new DirectoryNotFoundException(root);
        if (Path.GetRelativePath(root, output).Split(Path.DirectorySeparatorChar)[0] != ".." &&
            !Path.IsPathRooted(Path.GetRelativePath(root, output)))
            throw new ArgumentException("报告目录不能位于输入目录内");
    }
    if (Directory.Exists(output) || File.Exists(output)) throw new IOException("输出目录已存在，请指定新目录");
    var catalog = new Catalog(game, workshop, staged);
    catalog.Load();
    var items = new ItemIndex(catalog).Read().ToList();
    var snapshot = new Snapshot(1, catalog.Packages.ToArray(), items, catalog.Notices);
    var report = Report.Render(snapshot);
    Directory.CreateDirectory(output);
    using (var stream = new FileStream(Path.Combine(output, "snapshot.json"), FileMode.CreateNew))
        JsonSerializer.Serialize(stream, snapshot, new JsonSerializerOptions
        {
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
            Encoder = JavaScriptEncoder.Create(System.Text.Unicode.UnicodeRanges.All),
            WriteIndented = true
        });
    using (var stream = new FileStream(Path.Combine(output, "report.md"), FileMode.CreateNew))
    using (var writer = new StreamWriter(stream)) writer.Write(report);
    Console.WriteLine($"{snapshot.Packages.Length} 个内容包，{items.Count} 条物品定义，{catalog.Notices.Count} 条提示。");
    Console.WriteLine(Path.Combine(output, "report.md"));
    return catalog.Notices.Any(n => n.Code is "unresolved-profile" or "manifest-error" or "item-file"
        or "unknown-condition" or "no-manifest") ? 2 : 0;
}
catch (Exception e) when (e is IOException or XmlException or JsonException or InvalidDataException or ArgumentException or UnauthorizedAccessException)
{
    Console.Error.WriteLine(e.Message);
    return 1;
}
