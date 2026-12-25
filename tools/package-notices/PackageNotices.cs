#:property PublishAot=false
using System.Diagnostics;
using System.IO.Compression;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Xml.Linq;

// Run from the checkout after locked restore. Only "stage" writes to the package.
if (args is not [("stage" or "check" or "test"), var root, var rustDocs])
{
    Console.Error.WriteLine("usage: PackageNotices.cs stage|check|test PACKAGE_ROOT RUST_DOCS");
    return 2;
}

const string notices = "THIRD-PARTY-NOTICES";
const string project = "tools/StrataLint.Scribe";
const string lib = "lib/scribe";
const string deps = lib + "/StrataLint.Scribe.deps.json";
const string framework = ".NETCoreApp,Version=v10.0";
const string analyzer = "Microsoft.CodeAnalysis.BannedApiAnalyzers";
const string yaml = notices + "/YamlDotNet/LICENSE.txt";

// Original signed NuGet archives, independently of NuGet's lock-file content hashes.
var packages = new Dictionary<string, string>
{
    ["YamlDotNet/18.1.2"] = "96eaebf79675b8a13e6c4add85e1fa1e327adae950aceedcc008fd46d70d33cf",
    ["Acornima/1.2.0"] = "783029c28260b163a609318f9fea36c697d9117ba9030d7ee359c206d0334dab",
    ["Dunet/1.16.2"] = "b2e5ec2ab2d9c3e00d3d7a27c53518d151dc93dfebfbdba9e15a4316314e3764",
    ["Jint/4.4.2"] = "4fcafb109ad37f37debc7c1f70e04649a711a519c8c919bf293c8c56c250f20a",
    ["Microsoft.CodeAnalysis.Common/5.0.0"] = "83800bbc148dc8712649bd65e5316d596ef31248919a1a8bc785d666ef6caf65",
    ["Microsoft.CodeAnalysis.CSharp/5.0.0"] = "72d042910185a47ff14f9ad1137c626eef58c4f0f5d3c46e0b86b8676e64a06f",
    [analyzer + "/5.6.0"] = "f2ef6b5cbd7ec027d87293e51a98c91a689fc96761fa803f7a85863f379c638c",
    ["Pidgin/3.5.1"] = "a759599964ef1be2a8d1b761513c2d1fed523d54e50394e631ae365e48d3c720",
    ["QuestPDF/2026.7.1"] = "654ad91891d018268c9a71b3fe79845867624dbfb163ac29bdb72696bd6c0751",
    ["Tomlyn/2.10.1"] = "0dc71e87e063a6906d0e848bc9dc3b2bcbf970423d1c6108cb6384b28b16da43",
};

// Source files at the repository commits in the nuspecs. Roslyn shares one license.
var expected = new Dictionary<string, string?>
{
    [yaml] = "daea8b7f1b2bab48ea12ad50b0ce91634669d99d7dd0cb64aed8dffeeef69ed3",
    [notices + "/YamlDotNet/LICENSE-libyaml"] = "cb65f46df0d9125ba60862117200ec6631fef3a8169cd0b4513ffcad4ef5cb9b",
    [notices + "/Acornima/LICENSE"] = "4182d3e7ce42f69b01f35c6ed27d075d26794a3c2f0b0182aa475be6ca565bab",
    [notices + "/Acornima/NOTICE"] = "ce40912ef50520cc04e14c2f9cd85c6e0572dc14cc85ef7f5685517e1a092482",
    [notices + "/Dunet/License.txt"] = "057e0a9edf3d39051a6f5e6b88972d3e867fe7a3cdf436f39688aac67d81cf8f",
    [notices + "/Jint/LICENSE.txt"] = "7fd0f56c1bc3ac00b50e44fc9b93eeeaeb6905b62a272eb310590b68d4a5c3ff",
    [notices + "/Pidgin/LICENSE"] = "d7fb8de275d36fac4124693177c5c48b738fbee30a6f65288b8437bf7d4a64a7",
    [notices + "/Tomlyn/license.txt"] = "48466291c29a20294cbc70944ded1c6c623640bef82c563026e6e86f620ddddb",
    [notices + "/Roslyn/License.txt"] = "ae48df11a335dc1a615f4f938b69cba73bcf4485c4f97af49b38efb0f216353b",
    [project + "/Vendor/Katex/LICENSE"] = "766ccc1f306c885aa45542a9846bbd0a505b27a0374f146778171c2254ce18e3",
    [project + "/Vendor/Katex/katex.min.js"] = "e8d885505949f3a5f4abdd5dd0d53696bd1371ad26ffbf4f310dcd77c8cdae89",
    [project + "/packages.lock.json"] = HashFile(project + "/packages.lock.json"),
};
var runtime = new Dictionary<string, string>();
var index = new StringBuilder("# Third-party notices\n\nNuGet packages distributed with Scribe fetch\n\n");
try
{
    var assets = Json(project + "/obj/project.assets.json");
    var cache = assets.GetProperty("packageFolders").EnumerateObject().Single().Name;
    var locked = Json(project + "/packages.lock.json").GetProperty("dependencies").GetProperty("net10.0");
    foreach (var (key, sha256) in packages)
    {
        var id = key.Split('/')[0];
        var version = locked.GetProperty(id);
        string hash = version.GetProperty("contentHash").GetString()!;
        if (key != $"{id}/{version.GetProperty("resolved")}" ||
            assets.GetProperty("libraries").GetProperty(key).GetProperty("sha512").GetString() != hash)
            throw new InvalidDataException($"Lock/restore mismatch: {key}");
        if (id != analyzer) runtime.Add(key, "sha512-" + hash);
        var folder = key.ToLowerInvariant();
        var file = Path.Combine(cache, folder, folder.Replace('/', '.') + ".nupkg");
        if (HashFile(file) != sha256) throw new InvalidDataException($"Unexpected NuGet archive: {key}");
        using var zip = ZipFile.OpenRead(file);
        AddPackage(zip, id, key, assets.GetProperty("targets").GetProperty("net10.0").GetProperty(key));
    }

    foreach (var name in new[] { "COPYRIGHT-library.html", "licenses/MIT.txt", "licenses/Apache-2.0.txt" })
        Notice("Rust/" + name, File.ReadAllBytes(Path.Combine(rustDocs, name)));
    index.AppendLine("\n[KaTeX 0.16.22](../tools/StrataLint.Scribe/Vendor/Katex/LICENSE) is embedded in Scribe.")
         .AppendLine("[Lato fonts](../lib/scribe/LatoFont/OFL.txt) ship with QuestPDF.")
         .AppendLine("[Rust standard library 1.95.0](Rust/COPYRIGHT-library.html) is linked into resource-fetch.");
    Notice("README.md", Encoding.UTF8.GetBytes(index.ToString()));

    // Check first-party output names here. Referenced DLL versions also bind the runtime graph.
    foreach (var assembly in new[] { "StrataLint.Engine", "StrataLint.Engineering", "StrataLint.Runtime",
                                      "StrataLint.Scribe", "Trureturing.Truth" })
    {
        expected.Add($"{lib}/{assembly}.dll", null);
        expected.Add($"{lib}/{assembly}.pdb", null);
    }
    expected.Add("libexec/resource-fetch", null);
    expected.Add(deps, null);
    expected.Add(lib + "/StrataLint.Scribe.runtimeconfig.json", null);
    foreach (var path in Directory.GetFiles("tools/Architecture", "BannedSymbols*.txt")
                 .Append("tools/Architecture/ScribeScriptAllowlist.txt"))
        expected.Add($"{lib}/Scripting/{Path.GetFileName(path)}", HashFile(path));

    Verify(root, assets);
    if (args[0] == "test") TestRejections(assets);
    Console.WriteLine($"Scribe notices: {packages.Count} NuGet packages, {expected.Keys.Count(p => p.StartsWith(lib + "/"))} published files verified.");
    return 0;
}
catch (Exception error) when (error is IOException or InvalidDataException or JsonException or KeyNotFoundException
                              or InvalidOperationException or BadImageFormatException)
{
    Console.Error.WriteLine($"Scribe notices: {error.Message}");
    return 1;
}

static JsonElement Json(string path) => JsonSerializer.Deserialize<JsonElement>(File.ReadAllBytes(path));

static string HashFile(string path)
{
    using var file = File.OpenRead(path);
    return Convert.ToHexStringLower(SHA256.HashData(file));
}

void Notice(string name, byte[] bytes)
{
    var path = $"{notices}/{name}";
    if (bytes.Length == 0) throw new InvalidDataException($"Empty notice: {name}");
    expected.Add(path, Convert.ToHexStringLower(SHA256.HashData(bytes)));
    if (args[0] != "stage") return;
    var destination = Path.Combine(root, path);
    Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
    File.WriteAllBytes(destination, bytes);
}

void AddPackage(ZipArchive zip, string id, string key, JsonElement assets)
{
    using var spec = zip.GetEntry(id + ".nuspec")!.Open();
    var metadata = XElement.Load(spec).Elements().Single();
    XElement? Field(string name) => metadata.Elements().SingleOrDefault(e => e.Name.LocalName == name);
    var repo = Field("repository")!;
    var directory = id.StartsWith("Microsoft.CodeAnalysis.", StringComparison.Ordinal) ? "Roslyn" : id;
    index.AppendLine($"* [{key}](https://www.nuget.org/packages/{key}) " +
        $"[source]({repo.Attribute("url")!.Value}/tree/{repo.Attribute("commit")!.Value}) " +
        $"[{Field("license")!.Value}]({directory}/) — {Field("copyright")?.Value ?? Field("authors")!.Value}");

    void Payload(string source, string destination)
    {
        using var stream = zip.GetEntry(source)!.Open();
        expected.Add($"{lib}/{destination}", Convert.ToHexStringLower(SHA256.HashData(stream)));
    }
    foreach (var group in new[] { "runtime", "resource", "runtimeTargets" })
        if (assets.TryGetProperty(group, out var files))
            foreach (var item in files.EnumerateObject())
                Payload(item.Name, group switch
                {
                    "resource" => $"{item.Value.GetProperty("locale")}/{Path.GetFileName(item.Name)}",
                    "runtimeTargets" => item.Name,
                    _ => Path.GetFileName(item.Name),
                });
    if (id == analyzer)
        foreach (var file in new[] { analyzer + ".dll", "Microsoft.CodeAnalysis.CSharp.BannedApiAnalyzers.dll" })
            Payload("analyzers/dotnet/cs/" + file, "Scripting/" + file);

    foreach (var entry in zip.Entries)
    {
        var name = entry.FullName;
        if (name.StartsWith("LatoFont/", StringComparison.Ordinal)) Payload(name, name);
        if (name is "LICENSE.md" or "ThirdPartyNotices.rtf" or "ThirdPartyNotices.txt" ||
            name.StartsWith("ExternalDependencyLicenses/", StringComparison.Ordinal))
        {
            using var stream = entry.Open();
            var file = name.StartsWith("ThirdPartyNotices", StringComparison.Ordinal)
                ? $"{id}/{name}" : name.Replace("//", "/");
            var bytes = new byte[entry.Length];
            stream.ReadExactly(bytes);
            Notice($"{directory}/{file}", bytes);
        }
    }
}

// Derive the active graph independently of the shipped .deps.json. Restore includes
// build-only analyzers, version ranges and placeholder paths for project references.
(JsonElement Targets, JsonElement Libraries) RuntimeGraph(JsonElement assets, string package)
{
    var restored = assets.GetProperty("targets").GetProperty("net10.0").EnumerateObject()
        .Where(item => item.Value.TryGetProperty("runtime", out _)).ToArray();
    var runtimeKeys = restored.Where(p => p.Value.GetProperty("type").GetString() == "package");
    if (!runtime.Keys.ToHashSet().SetEquals(runtimeKeys.Select(p => p.Name)))
        throw new InvalidDataException("Restored runtime packages differ from the reviewed package set.");
    var versions = restored.Select(p => p.Name.Split('/')).ToDictionary(key => key[0], key => key[1]);
    var graph = new JsonObject();
    var libraries = new JsonObject();

    JsonObject Node(string key, IEnumerable<string> references)
    {
        var node = new JsonObject();
        var edges = new JsonObject();
        foreach (var id in references)
            if (versions.TryGetValue(id, out var version)) edges.Add(id, version);
        if (edges.Count != 0) node.Add("dependencies", edges);
        graph.Add(key, node);

        // Emit both expected tables from the same versioned key, including the entry project.
        var isPackage = runtime.TryGetValue(key, out var hash);
        var library = new JsonObject
        {
            ["type"] = isPackage ? "package" : "project",
            ["serviceable"] = isPackage,
            ["sha512"] = hash ?? "",
        };
        if (isPackage)
        {
            var path = key.ToLowerInvariant();
            library["path"] = path;
            library["hashPath"] = path.Replace('/', '.') + ".nupkg.sha512";
        }
        libraries.Add(key, library);
        return node;
    }

    var app = assets.GetProperty("project");
    var direct = app.GetProperty("frameworks").GetProperty("net10.0")
        .GetProperty("dependencies").EnumerateObject().Select(p => p.Name);
    var projects = app.GetProperty("restore").GetProperty("frameworks").GetProperty("net10.0")
        .GetProperty("projectReferences").EnumerateObject().Select(p => Path.GetFileNameWithoutExtension(p.Name));
    var entry = Node($"StrataLint.Scribe/{app.GetProperty("version")}", direct.Concat(projects));
    entry["runtime"] = new JsonObject { ["StrataLint.Scribe.dll"] = new JsonObject() };

    foreach (var (key, item) in restored.Select(p => (p.Name, p.Value)))
    {
        var isProject = item.GetProperty("type").GetString() == "project";
        var node = Node(key, item.TryGetProperty("dependencies", out var references)
            ? references.EnumerateObject().Select(p => p.Name) : []);
        var assemblies = new JsonObject();
        foreach (var file in item.GetProperty("runtime").EnumerateObject())
        {
            var name = Path.GetFileName(file.Name);
            var path = Path.Combine(package, lib, name);
            var info = FileVersionInfo.GetVersionInfo(path);
            assemblies.Add(isProject ? name : file.Name, new JsonObject
            {
                ["assemblyVersion"] = AssemblyName.GetAssemblyName(path).Version!.ToString(),
                ["fileVersion"] = $"{info.FileMajorPart}.{info.FileMinorPart}.{info.FileBuildPart}.{info.FilePrivatePart}",
            });
        }
        node.Add("runtime", assemblies);
        if (item.TryGetProperty("resource", out var resources))
            node.Add("resources", JsonNode.Parse(resources.GetRawText()));
        if (item.TryGetProperty("runtimeTargets", out var native))
        {
            var files = JsonNode.Parse(native.GetRawText())!.AsObject();
            // The SDK records a zero file version for these non-managed QuestPDF libraries.
            foreach (var file in files) file.Value!["fileVersion"] = "0.0.0.0";
            node.Add("runtimeTargets", files);
        }
    }
    return (JsonSerializer.SerializeToElement(graph), JsonSerializer.SerializeToElement(libraries));
}

void Verify(string package, JsonElement assets)
{
    foreach (var (name, hash) in expected)
    {
        var path = Path.Combine(package, name);
        if (!File.Exists(path) || File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))
            throw new InvalidDataException($"Missing regular file: {name}");
        if (hash != null && HashFile(path) != hash)
            throw new InvalidDataException($"Content mismatch: {name}");
    }
    foreach (var folder in new[] { "lib", "libexec", notices })
        foreach (var path in Directory.EnumerateFiles(Path.Combine(package, folder), "*", SearchOption.AllDirectories))
            if (!expected.ContainsKey(Path.GetRelativePath(package, path)))
                throw new InvalidDataException($"Unaccounted file: {Path.GetRelativePath(package, path)}");

    var document = JsonSerializer.Deserialize<JsonElement>(File.ReadAllBytes(Path.Combine(package, deps)),
        new JsonSerializerOptions { AllowDuplicateProperties = false });
    var graph = RuntimeGraph(assets, package);
    if (!document.TryGetProperty("libraries", out var libraries) ||
        !JsonElement.DeepEquals(libraries, graph.Libraries))
        throw new InvalidDataException("Runtime packages differ from the reviewed versions and hashes.");

    var target = document.GetProperty("runtimeTarget").GetProperty("name").GetString();
    if (target != framework || !document.GetProperty("targets").TryGetProperty(target, out var active) ||
        !JsonElement.DeepEquals(active, graph.Targets))
        throw new InvalidDataException("Active runtime target differs from the locked dependency graph.");
}

void TestRejections(JsonElement assets)
{
    // Exercise the same verifier on disposable copies, leaving the candidate and cache intact.
    var temp = Directory.CreateTempSubdirectory();
    try
    {
        foreach (var name in expected.Keys)
        {
            var copy = Path.Combine(temp.FullName, name);
            Directory.CreateDirectory(Path.GetDirectoryName(copy)!);
            File.Copy(Path.Combine(root, name), copy);
        }
        Verify(temp.FullName, assets);
        var rejected = 0;
        void Reject(string name, Action<string> change, string reason)
        {
            var path = Path.Combine(temp.FullName, name);
            change(path);
            try { Verify(temp.FullName, assets); }
            catch (InvalidDataException e) when (e.Message == reason)
            {
                rejected++;
                File.Delete(path);
                if (expected.ContainsKey(name)) File.Copy(Path.Combine(root, name), path);
                return;
            }
            throw new InvalidDataException($"Accepted invalid package: {name}");
        }

        Reject(yaml, File.Delete, $"Missing regular file: {yaml}");
        foreach (var path in new[] { yaml, notices + "/QuestPDF/ExternalDependencyLicenses/qpdf.txt",
            lib + "/YamlDotNet.dll", lib + "/Scripting/" + analyzer + ".dll", lib + "/LatoFont/OFL.txt" })
            Reject(path, p => File.AppendAllText(p, "!"), $"Content mismatch: {path}");
        Reject(deps, p => File.WriteAllText(p, File.ReadAllText(p).Replace("YamlDotNet/18.1.2", "YamlDotNet/18.1.3")),
            "Runtime packages differ from the reviewed versions and hashes.");
        Reject(deps, p =>
        {
            var document = JsonNode.Parse(File.ReadAllBytes(p))!;
            document["runtimeTarget"]!["name"] = "unavailable";
            File.WriteAllText(p, document.ToJsonString());
        }, "Active runtime target differs from the locked dependency graph.");

        // Isolate the active target. The libraries table and every DLL stay unchanged.
        void RejectTarget(Action<JsonObject> change)
        {
            Reject(deps, p =>
            {
                var document = JsonNode.Parse(File.ReadAllBytes(p))!;
                var name = document["runtimeTarget"]!["name"]!.GetValue<string>();
                change(document["targets"]![name]!.AsObject());
                File.WriteAllText(p, document.ToJsonString());
            }, "Active runtime target differs from the locked dependency graph.");
        }

        const string yamlKey = "YamlDotNet/18.1.2";
        RejectTarget(t =>
        {
            t.Add("YamlDotNet/18.1.3", t[yamlKey]!.DeepClone());
            t.Remove(yamlKey);
        });
        RejectTarget(t => t.Remove(yamlKey));
        RejectTarget(t => t.Add("Other/1.0.0", new JsonObject()));
        RejectTarget(t => t["StrataLint.Engine/1.0.0"]!["dependencies"]!["YamlDotNet"] = "18.1.3");
        RejectTarget(t => t["StrataLint.Scribe/1.0.0"]!["dependencies"]!.AsObject().Remove("QuestPDF"));
        RejectTarget(t => t["Jint/4.4.2"]!["dependencies"]!.AsObject().Remove("Acornima"));
        RejectTarget(t => t[yamlKey]!["runtime"]!.AsObject().Remove("lib/net10.0/YamlDotNet.dll"));
        RejectTarget(t => t[yamlKey]!["runtime"]!["lib/net10.0/YamlDotNet.dll"]!["fileVersion"] = "18.1.3.0");
        RejectTarget(t => t["Microsoft.CodeAnalysis.Common/5.0.0"]!["resources"]!
            ["lib/net9.0/cs/Microsoft.CodeAnalysis.resources.dll"]!["locale"] = "fr");
        RejectTarget(t => t["QuestPDF/2026.7.1"]!["runtimeTargets"]!
            ["runtimes/linux-arm64/native/libqpdf.so"]!["rid"] = "linux-x64");

        // A missing project can pass a fetch smoke test until the CLR loads that assembly.
        void RejectLibrary(Action<JsonObject> change)
        {
            Reject(deps, p =>
            {
                var document = JsonNode.Parse(File.ReadAllBytes(p))!;
                change(document["libraries"]!.AsObject());
                File.WriteAllText(p, document.ToJsonString());
            }, "Runtime packages differ from the reviewed versions and hashes.");
        }

        const string truth = "Trureturing.Truth/0.1.0";
        foreach (var key in new[] { truth, "StrataLint.Runtime/1.0.0", "StrataLint.Engineering/1.0.0",
                                     "StrataLint.Engine/1.0.0", "StrataLint.Scribe/1.0.0", yamlKey })
            RejectLibrary(rows => rows.Remove(key));
        RejectLibrary(rows => rows.Add("Extra/1.0.0", rows[truth]!.DeepClone()));
        foreach (var replacement in new[] { "Other/0.1.0", "Trureturing.Truth/0.1.1" })
            RejectLibrary(rows =>
            {
                rows.Add(replacement, rows[truth]!.DeepClone());
                rows.Remove(truth);
            });
        RejectLibrary(rows => rows[truth]!["type"] = "package");
        RejectLibrary(rows => rows[truth]!["type"] = "other");
        RejectLibrary(rows => rows[truth]!["sha512"] = "unexpected");
        RejectLibrary(rows => rows[yamlKey]!["type"] = "project");
        RejectLibrary(rows => rows[yamlKey]!["sha512"] = "sha512-wrong");
        RejectLibrary(rows => rows[yamlKey]!["path"] = "yamldotnet/18.1.3");
        RejectLibrary(rows => rows[yamlKey]!["hashPath"] = "yamldotnet.18.1.3.nupkg.sha512");
        RejectLibrary(rows => rows[yamlKey]!["serviceable"] = false);
        Reject(deps, p => File.WriteAllText(p, File.ReadAllText(p).Replace(truth, "Trureturing.Truth/0.1.1")),
            "Runtime packages differ from the reviewed versions and hashes.");

        Reject(project + "/packages.lock.json", p => File.AppendAllText(p, " "),
            $"Content mismatch: {project}/packages.lock.json");
        const string extra = lib + "/Unlisted.dll";
        Reject(extra, p => File.WriteAllText(p, "extra"), $"Unaccounted file: {extra}");
        Verify(temp.FullName, assets);
        // Property order and whitespace in the runtime graph carry no meaning.
        var manifestPath = Path.Combine(temp.FullName, deps);
        var reordered = JsonNode.Parse(File.ReadAllBytes(manifestPath))!;
        var target = reordered["targets"]![framework]!.AsObject();
        var moved = target[yamlKey]!;
        target.Remove(yamlKey);
        target.Insert(0, yamlKey, moved);
        var libraries = reordered["libraries"]!.AsObject();
        var projectRow = libraries[truth]!;
        libraries.Remove(truth);
        libraries.Insert(0, truth, projectRow);
        File.WriteAllText(manifestPath, reordered.ToJsonString());
        Verify(temp.FullName, assets);
        Console.WriteLine($"Scribe notices: {rejected} invalid packages rejected. Recovery and reordered JSON passed.");
    }
    finally { temp.Delete(recursive: true); }
}
