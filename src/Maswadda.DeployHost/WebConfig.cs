using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using Maswadda.Application.Deploy;

namespace Maswadda.DeployHost;

/// <summary>
/// The web.config of an installed copy. One that the project brings stays as it is; only for ASP.NET Core what the output, the
/// process and the place in IIS need is set in it. Ours is in a location that is not handed down to applications below, and
/// takes back what an application above may have handed down to it.
/// </summary>
internal static partial class WebConfig
{
    internal const string FileName = "web.config";
    private const string Mark = " Written by Maswadda ";
    private const string OutOfProcess = "outofprocess";
    private const string RewriteDownload = "https://www.iis.net/downloads/microsoft/url-rewrite";

    /// <summary>File types that some versions of IIS do not know, and so do not give out.</summary>
    private static readonly (string Extension, string Type)[] Types =
    [
        (".webmanifest", "application/manifest+json"), (".wasm", "application/wasm"), (".avif", "image/avif"), (".webp", "image/webp"),
        (".woff", "font/woff"), (".woff2", "font/woff2"), (".mjs", "text/javascript"), (".json", "application/json")
    ];

    /// <param name="logs">Where the module writes what the app prints.</param>
    public static void PrepareAspNetCore(string folder, string logs, string applicationPath, bool hasRewrite)
    {
        string path = Path.Combine(folder, FileName);
        XDocument document = File.Exists(path) ? Load(path) : new XDocument(new XElement("configuration"));
        CheckRewrite(document, hasRewrite);
        XElement root = document.Root!;
        XElement? module = Module(document);
        if (module is null)
        {
            (string process, string arguments) = StartOf(folder);
            module = new XElement("aspNetCore", new XAttribute("processPath", process), new XAttribute("arguments", arguments));
            Server(root).Add(module);
        }

        KeepFromChildren(root);
        XElement server = module.Parent!;
        XElement handlers = ChildOf(server, "handlers");
        XElement[] adds = [.. handlers.Elements("add")];
        if (!adds.Any(a => a.Attribute("modules")?.Value.StartsWith("AspNetCoreModule", StringComparison.OrdinalIgnoreCase) == true))
        {
            var add = new XElement("add", new XAttribute("name", "aspNetCore"), new XAttribute("path", "*"), new XAttribute("verb", "*"), new XAttribute("modules", "AspNetCoreModuleV2"), new XAttribute("resourceType", "Unspecified"));
            handlers.Add(add);
            adds = [.. adds, add];
        }

        bool isBelow = applicationPath != "/";
        foreach (XElement add in adds.Where(_ => isBelow))
        {
            // An app above with a handler of the same name would stop this one with error 500.19.
            string name = add.Attribute("name")?.Value ?? string.Empty;
            if (!handlers.Elements().Any(e => e.Name == "clear" || (e.Name == "remove" && Names.Same(e.Attribute("name")?.Value ?? string.Empty, name))))
            {
                add.AddBeforeSelf(new XElement("remove", new XAttribute("name", name)));
            }
        }

        if (module.Attribute("processPath")?.Value.Contains("%LAUNCHER_", StringComparison.OrdinalIgnoreCase) == true)
        {
            (string process, string arguments) = StartOf(folder);
            module.SetAttributeValue("processPath", process);
            module.SetAttributeValue("arguments", arguments);
        }

        // In IIS' own process the module writes the output down only when the app ends, so a running app would have an empty log.
        // And of several apps in one pool only one could run there.
        module.SetAttributeValue("hostingModel", OutOfProcess);
        module.SetAttributeValue("stdoutLogEnabled", "true");

        // The name of the version is in the name of the file: a file of this name shows that IIS started this version and no other.
        module.SetAttributeValue("stdoutLogFile", Path.Combine(logs, "stdout-" + Path.GetFileName(folder)));
        ForgetRewriteRules(server, hasRewrite && isBelow);
        Save(document, path);
    }

    /// <summary>Sets the address of the app in index.html, and writes a web.config when the project brings none.</summary>
    /// <returns>What the user should know about the project's own web.config.</returns>
    public static IReadOnlyList<string> PrepareStatic(string folder, string applicationPath, bool hasRewrite)
    {
        string baseHref = Href(applicationPath);
        string index = Path.Combine(folder, "index.html");
        bool hasIndex = File.Exists(index);
        if (hasIndex)
        {
            SetBase(folder, index, baseHref);
        }

        string path = Path.Combine(folder, FileName);
        if (File.Exists(path))
        {
            XDocument own = Load(path);
            CheckRewrite(own, hasRewrite);
            return RulesToTheRoot(own, applicationPath);
        }

        var server = new XElement("system.webServer",
            new XElement("handlers", new XElement("remove", new XAttribute("name", "aspNetCore"))),
            new XElement("staticContent", Types.SelectMany(t => new[]
            {
                new XElement("remove", new XAttribute("fileExtension", t.Extension)),
                new XElement("mimeMap", new XAttribute("fileExtension", t.Extension), new XAttribute("mimeType", t.Type))
            })));
        if (hasIndex)
        {
            server.Add(
                new XElement("defaultDocument", new XAttribute("enabled", "true"), new XElement("files", new XElement("clear"), new XElement("add", new XAttribute("value", "index.html")))),
                // An address of the app itself is no file. IIS runs index.html for it instead, and answers with its 200.
                new XElement("httpErrors", new XAttribute("errorMode", "Custom"),
                    new XElement("remove", new XAttribute("statusCode", "404")),
                    new XElement("error", new XAttribute("statusCode", "404"), new XAttribute("path", baseHref + "index.html"), new XAttribute("responseMode", "ExecuteURL"))));
        }

        ForgetRewriteRules(server, hasRewrite);
        new XDocument(new XComment(Mark), new XElement("configuration", new XElement("location", new XAttribute("path", "."), new XAttribute("inheritInChildApplications", "false"), server))).Save(path);
        return [];
    }

    /// <summary>
    /// The first script or style that index.html asks for at the root of the website although it is a file of this project. Under
    /// a path it is not found there and the page stays empty; a base address changes nothing for such an address.
    /// </summary>
    public static string? RootFileOf(string folder, string applicationPath)
    {
        string index = Path.Combine(folder, "index.html");
        if (applicationPath == "/" || !File.Exists(index))
        {
            return null;
        }

        string own = Href(applicationPath);
        foreach (Match match in FileAddress().Matches(File.ReadAllText(index)))
        {
            string address = match.Groups["address"].Value.Trim('"', '\'').Split('?', '#')[0];
            string file = Path.GetFullPath(Path.Combine(folder, Uri.UnescapeDataString(address).TrimStart('/').Replace('/', '\\')));
            if (!address.StartsWith("//", StringComparison.Ordinal) && !address.StartsWith(own, StringComparison.OrdinalIgnoreCase) && Names.IsIn(file, folder) && File.Exists(file))
            {
                return address;
            }
        }

        return null;
    }

    /// <returns>"inprocess" or "outofprocess"; null when the folder holds no ASP.NET Core app.</returns>
    public static string? HostingModelOf(string folder)
    {
        string path = Path.Combine(folder, FileName);
        try
        {
            return File.Exists(path) && Module(Load(path)) is { } module ? (module.Attribute("hostingModel")?.Value.ToLowerInvariant() ?? OutOfProcess) : null;
        }
        catch (DeployException)
        {
            return null; // a broken one of somebody else starts no app
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>Written by <see cref="PrepareStatic"/>, not by the project.</summary>
    public static bool IsOurs(string folder)
    {
        string path = Path.Combine(folder, FileName);
        return File.Exists(path) && Load(path).Nodes().OfType<XComment>().Any(c => c.Value == Mark);
    }

    /// <summary>What the names of the output files of this version begin with.</summary>
    public static string? OutputOf(string folder)
    {
        string path = Path.Combine(folder, FileName);
        return File.Exists(path) && Module(Load(path))?.Attribute("stdoutLogFile")?.Value is { } output ? Path.GetFileName(output) + "_" : null;
    }

    /// <summary>The same version in another folder: its output shows which of the two IIS started.</summary>
    public static void RenameOutput(string folder, string name)
    {
        string path = Path.Combine(folder, FileName);
        if (File.Exists(path) && Load(path) is var document && Module(document)?.Attribute("stdoutLogFile") is { } output && Path.GetDirectoryName(output.Value) is { } logs)
        {
            output.Value = Path.Combine(logs, "stdout-" + name);
            Save(document, path);
        }
    }

    /// <summary>"/shop/app/", as it is written in an address.</summary>
    public static string Href(string applicationPath) =>
        applicationPath == "/" ? "/" : string.Join('/', applicationPath.Split('/').Select(Uri.EscapeDataString)) + "/";

    private static XDocument Load(string path)
    {
        try
        {
            using var reader = XmlReader.Create(path, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
            XDocument document = XDocument.Load(reader, LoadOptions.PreserveWhitespace);
            return document.Root?.Name == "configuration" ? document : throw new DeployException("The web.config of the project is not one for IIS.");
        }
        catch (XmlException)
        {
            throw new DeployException("The web.config of the project cannot be read: it is not correct XML.");
        }
    }

    private static void Save(XDocument document, string path) => document.Save(path, SaveOptions.DisableFormatting);

    /// <summary>Without its module IIS answers every page with error 500.19, so such a version never goes live.</summary>
    private static void CheckRewrite(XDocument document, bool hasRewrite)
    {
        if (!hasRewrite && document.Descendants("rewrite").Any(r => r.Parent?.Name == "system.webServer"))
        {
            throw new DeployException($"Its web.config needs Microsoft's URL Rewrite module, which is not installed on this server. Install it from {RewriteDownload} and deploy again, or publish without that web.config.");
        }
    }

    /// <summary>Under a path "/" is the website above, so a rule that leads there shows the wrong pages.</summary>
    private static List<string> RulesToTheRoot(XDocument document, string applicationPath) => applicationPath == "/" ? [] :
    [
        .. document.Descendants("rule").Select(r => (Name: r.Attribute("name")?.Value ?? "without a name", Url: r.Element("action")?.Attribute("url")?.Value ?? string.Empty))
            .Where(r => r.Url.StartsWith('/') && !r.Url.StartsWith("//", StringComparison.Ordinal) && !(r.Url + "/").StartsWith(applicationPath + "/", StringComparison.OrdinalIgnoreCase))
            .Select(r => $"Warning: the rule “{r.Name}” in its web.config leads to {r.Url}, which is the website above {applicationPath} and not this project.")
    ];

    private static XElement? Module(XDocument document) => document.Descendants("aspNetCore").FirstOrDefault(e => e.Parent?.Name == "system.webServer");

    private static XElement ChildOf(XElement parent, string name)
    {
        if (parent.Element(name) is { } there)
        {
            return there;
        }

        var made = new XElement(name);
        parent.AddFirst(made);
        return made;
    }

    private static XElement Server(XElement root)
    {
        if (root.Element("system.webServer") is { } there)
        {
            return there;
        }

        var made = new XElement("system.webServer");
        root.Add(new XElement("location", new XAttribute("path", "."), new XAttribute("inheritInChildApplications", "false"), made));
        return made;
    }

    private static void KeepFromChildren(XElement root)
    {
        foreach (XElement server in root.Elements("system.webServer").ToArray())
        {
            server.Remove();
            root.Add(new XElement("location", new XAttribute("path", "."), new XAttribute("inheritInChildApplications", "false"), server));
        }

        foreach (XElement location in root.Elements("location").Where(l => l.Attribute("path")?.Value is null or "" or "."))
        {
            location.SetAttributeValue("inheritInChildApplications", "false");
        }
    }

    private static void ForgetRewriteRules(XElement server, bool hasRewrite)
    {
        // Without the module IIS refuses the setting itself.
        if (hasRewrite && server.Element("rewrite") is null)
        {
            server.Add(new XElement("rewrite", new XElement("rules", new XElement("clear"))));
        }
    }

    /// <summary>For a published app without a web.config: its own program when it brings .NET, or dotnet.</summary>
    private static (string Process, string Arguments) StartOf(string folder)
    {
        const string End = ".runtimeconfig.json";
        string[] apps = [.. Directory.EnumerateFiles(folder, "*" + End).Select(f => Path.GetFileName(f)[..^End.Length])];
        if (apps is not [var app])
        {
            throw new DeployException("This folder holds no published ASP.NET Core app: there is no web.config, and it is not clear which program is the app.");
        }

        if (File.Exists(Path.Combine(folder, app + ".exe")) && BringsDotNet(Path.Combine(folder, app + End)))
        {
            return ($@".\{app}.exe", string.Empty);
        }

        return File.Exists(Path.Combine(folder, app + ".dll")) ? ("dotnet", $@".\{app}.dll") : throw new DeployException($"This folder holds no published ASP.NET Core app: {app}.dll is missing.");
    }

    private static bool BringsDotNet(string runtimeConfig)
    {
        try
        {
            using JsonDocument document = JsonDocument.Parse(File.ReadAllBytes(runtimeConfig));
            return document.RootElement.TryGetProperty("runtimeOptions", out JsonElement options) && options.TryGetProperty("includedFrameworks", out _);
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static void SetBase(string folder, string index, string href)
    {
        // As Latin-1 every byte stays what it was, whatever the page is written in.
        byte[] before = File.ReadAllBytes(index);
        string page = Encoding.Latin1.GetString(before);
        string set = Base().Replace(page, m => $"{m.Groups["before"].Value}\"{href}\"", 1);
        if (set == page)
        {
            return;
        }

        byte[] after = Encoding.Latin1.GetBytes(set);
        File.WriteAllBytes(index, after);

        // Angular's service worker knows the page by its hash and would refuse the changed one.
        string worker = Path.Combine(folder, "ngsw.json");
        if (File.Exists(worker))
        {
#pragma warning disable CA5350 // The hash that Angular uses.
            string old = Convert.ToHexStringLower(SHA1.HashData(before)), now = Convert.ToHexStringLower(SHA1.HashData(after));
#pragma warning restore CA5350
            File.WriteAllText(worker, File.ReadAllText(worker).Replace(old, now, StringComparison.Ordinal));
        }
    }

    [GeneratedRegex("""<(script|link)\b[^>]*?\b(src|href)\s*=\s*(?<address>"/[^"]*"|'/[^']*'|/[^\s>]*)""", RegexOptions.IgnoreCase)]
    private static partial Regex FileAddress();

    [GeneratedRegex("""(?<before><base\b[^>]*?\bhref\s*=\s*)("[^"]*"|'[^']*'|[^\s>]+)""", RegexOptions.IgnoreCase)]
    private static partial Regex Base();
}
