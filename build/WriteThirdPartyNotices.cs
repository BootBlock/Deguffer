#nullable enable

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Microsoft.Build.Framework;

/// <summary>
/// Writes the licences and notices of every package a build resolved: the text file that ships beside
/// the app, and the source of the component list About shows. Both come from one reading of the
/// packages, so neither can name a component the other lacks.
///
/// <para>A package whose licence text is not known fails the build, because the licences ask for the
/// text in each copy (#1113). build/ThirdPartyNotices.targets holds what a package cannot say.</para>
///
/// <para>Compiled by MSBuild's RoslynCodeTaskFactory, and by Deguffer.Core.Tests, which tests
/// <see cref="NoticeReader"/> and <see cref="NoticeText"/>. So it depends on nothing but
/// .NET Standard 2.0 and Microsoft.Build.Framework, and is one file, which is all the factory takes.</para>
/// </summary>
public sealed class WriteThirdPartyNotices : ITask
{
    /// <summary>The packages the restore resolved, as the SDK's ResolvePackageDependencies task lists them.</summary>
    [Required]
    public ITaskItem[] Packages { get; set; } = Array.Empty<ITaskItem>();

    /// <summary>The runtime packs the SDK resolved, ASP.NET's and Windows Forms' among them, which the app does not use.</summary>
    [Required]
    public ITaskItem[] RuntimePacks { get; set; } = Array.Empty<ITaskItem>();

    /// <summary>The files a self-contained build copies in from the packs, which is what says which packs ship.</summary>
    [Required]
    public ITaskItem[] RuntimePackFiles { get; set; } = Array.Empty<ITaskItem>();

    /// <summary>Packages that only build the app, and put nothing in it.</summary>
    public ITaskItem[] BuildOnly { get; set; } = Array.Empty<ITaskItem>();

    /// <summary>Component names, each with the Packages it covers. A trailing * covers every id that starts so.</summary>
    public ITaskItem[] Components { get; set; } = Array.Empty<ITaskItem>();

    /// <summary>Licence names, each with a Phrase that only that licence's text has.</summary>
    [Required]
    public ITaskItem[] Licences { get; set; } = Array.Empty<ITaskItem>();

    /// <summary>Licence texts for packages with none: a package id, the File, its Source, and what the package Declares.</summary>
    public ITaskItem[] Supplements { get; set; } = Array.Empty<ITaskItem>();

    [Required]
    public string NoticesFile { get; set; } = string.Empty;

    [Required]
    public string SourceFile { get; set; } = string.Empty;

    public IBuildEngine BuildEngine { get; set; } = null!;

    public ITaskHost HostObject { get; set; } = null!;

    public bool Execute()
    {
        try
        {
            var shippingPacks = new HashSet<string>(
                RuntimePackFiles.Select(file => file.GetMetadata("NuGetPackageId")), StringComparer.OrdinalIgnoreCase);

            var packages = Packages
                .Where(package => package.GetMetadata("Type") != "project")
                .Select(package => new NoticePackage(package.GetMetadata("Name"), package.GetMetadata("Version"), package.GetMetadata("ResolvedPath")))
                .Concat(RuntimePacks
                    .Where(pack => shippingPacks.Contains(pack.GetMetadata("NuGetPackageId")))
                    .Select(pack => new NoticePackage(
                        pack.GetMetadata("NuGetPackageId"), pack.GetMetadata("NuGetPackageVersion"), pack.GetMetadata("PackageDirectory"))));

            var reader = new NoticeReader(
                BuildOnly.Select(item => item.ItemSpec),
                Components.Select(item => new NoticeName(item.ItemSpec, item.GetMetadata("Packages").Split(';').Select(id => id.Trim()))),
                Licences.Select(item => new LicencePhrase(item.ItemSpec, item.GetMetadata("Phrase"))),
                Supplements.Select(item => new LicenceSupplement(
                    item.ItemSpec, item.GetMetadata("Declares"), item.GetMetadata("Source"), item.GetMetadata("File"))));

            var notices = reader.Read(packages);

            WriteWhenDifferent(NoticesFile, NoticeText.Document(notices));
            WriteWhenDifferent(SourceFile, NoticeText.Source(notices));
            return true;
        }

        // A build that cannot say whose licence it ships must not ship, so each is an error and not a warning.
        catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException or System.Xml.XmlException)
        {
            BuildEngine.LogErrorEvent(new BuildErrorEventArgs(
                null, "DEGUFFER0002", "build/ThirdPartyNotices.targets", 0, 0, 0, 0, ex.Message, null, nameof(WriteThirdPartyNotices)));
            return false;
        }
    }

    /// <summary>Left alone when it says the same already, so a build with nothing new compiles nothing again.</summary>
    private static void WriteWhenDifferent(string path, string text)
    {
        if (File.Exists(path) && File.ReadAllText(path) == text)
        {
            return;
        }

        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);

        // With the mark, because the reader opens the file in a program of their own choice.
        File.WriteAllText(path, text, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
    }
}

/// <summary>A package a build resolved, and the folder it was unpacked to.</summary>
public sealed class NoticePackage
{
    public NoticePackage(string id, string version, string folder)
    {
        Id = id;
        Version = version;
        Folder = folder;
    }

    public string Id { get; }

    public string Version { get; }

    public string Folder { get; }
}

/// <summary>The name a component is credited under, and the packages it is made of.</summary>
public sealed class NoticeName
{
    private readonly string[] _packages;

    public NoticeName(string name, IEnumerable<string> packages)
    {
        Name = name;
        _packages = packages.Where(id => id.Length > 0).ToArray();
    }

    public string Name { get; }

    public bool Covers(string id) => _packages.Any(pattern => pattern.EndsWith("*", StringComparison.Ordinal)
        ? id.StartsWith(pattern.Substring(0, pattern.Length - 1), StringComparison.OrdinalIgnoreCase)
        : string.Equals(id, pattern, StringComparison.OrdinalIgnoreCase));
}

/// <summary>A licence's name, and words that only its text has.</summary>
public sealed class LicencePhrase
{
    public LicencePhrase(string name, string phrase)
    {
        Name = name;
        Phrase = NoticeText.Flat(phrase);
    }

    public string Name { get; }

    public string Phrase { get; }
}

/// <summary>
/// The licence text of a package that has none. It stands only while the package declares the licence
/// it was found for, so a new version under other terms stops the build.
/// </summary>
public sealed class LicenceSupplement
{
    public LicenceSupplement(string package, string declares, string source, string path)
    {
        Package = package;
        Declares = declares;
        Source = source;
        Path = path;
    }

    public string Package { get; }

    public string Declares { get; }

    public string Source { get; }

    public string Path { get; }
}

/// <summary>One licence or notice text, and the packages of its component that it came with.</summary>
public sealed class NoticePart
{
    public NoticePart(string text, string? source)
    {
        Text = text;
        Source = source;
    }

    public string Text { get; }

    /// <summary>Where the text came from, for one that is not in the package.</summary>
    public string? Source { get; }

    public List<string> Packages { get; } = new();
}

/// <summary>A component as it is credited: its packages, its licences, and the notices it passes on.</summary>
public sealed class NoticeComponent
{
    public NoticeComponent(string name) => Name = name;

    public string Name { get; }

    public List<NoticePackage> Packages { get; } = new();

    public SortedSet<string> LicenceNames { get; } = new(StringComparer.Ordinal);

    public List<NoticePart> Licences { get; } = new();

    public List<NoticePart> Notices { get; } = new();

    public string Licence => string.Join(" and ", LicenceNames);
}

/// <summary>Reads the licence of each package, and refuses a package whose licence it cannot find or name.</summary>
public sealed class NoticeReader
{
    private readonly HashSet<string> _buildOnly;
    private readonly NoticeName[] _names;
    private readonly LicencePhrase[] _licences;
    private readonly LicenceSupplement[] _supplements;

    public NoticeReader(
        IEnumerable<string> buildOnly,
        IEnumerable<NoticeName> names,
        IEnumerable<LicencePhrase> licences,
        IEnumerable<LicenceSupplement> supplements)
    {
        _buildOnly = new HashSet<string>(buildOnly, StringComparer.OrdinalIgnoreCase);
        _names = names.ToArray();
        _licences = licences.ToArray();
        _supplements = supplements.ToArray();
    }

    /// <exception cref="InvalidDataException">A package has no licence text, or one with no known name, or a name covers no package.</exception>
    public IReadOnlyList<NoticeComponent> Read(IEnumerable<NoticePackage> packages)
    {
        var components = new SortedDictionary<string, NoticeComponent>(StringComparer.OrdinalIgnoreCase);

        foreach (var package in packages
            .Where(package => !_buildOnly.Contains(package.Id))
            .OrderBy(package => package.Id, StringComparer.OrdinalIgnoreCase))
        {
            var name = _names.FirstOrDefault(candidate => candidate.Covers(package.Id))?.Name ?? package.Id;

            if (!components.TryGetValue(name, out var component))
            {
                components.Add(name, component = new NoticeComponent(name));
            }

            component.Packages.Add(package);
            Add(component, package);
        }

        // A name with no package is one the build no longer has, or a runtime pack that was not resolved.
        var unused = _names.FirstOrDefault(name => !components.ContainsKey(name.Name));

        return unused is null
            ? components.Values.ToArray()
            : throw new InvalidDataException(
                $"The build resolved no package of the component \"{unused.Name}\". Remove its NoticeComponent if the app does not include it any more.");
    }

    private void Add(NoticeComponent component, NoticePackage package)
    {
        if (!Directory.Exists(package.Folder))
        {
            throw new InvalidDataException($"{package.Id} {package.Version} is not in the package cache. Restore the project again.");
        }

        var declared = Declared(package);
        var files = Directory.GetFiles(package.Folder).OrderBy(path => path, StringComparer.OrdinalIgnoreCase).ToArray();

        var licences = files
            .Where(path => IsNamed(path, "licen") || IsNamed(path, "copying"))
            .Concat(declared.File is { } file ? new[] { Path.Combine(package.Folder, file) } : Array.Empty<string>())
            .Where(path => path.EndsWith(".txt", StringComparison.OrdinalIgnoreCase)
                || path.EndsWith(".md", StringComparison.OrdinalIgnoreCase)
                || Path.GetExtension(path).Length == 0)
            .Select(Path.GetFullPath)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Select(path => new NoticePart(NoticeText.Read(path), source: null))
            .ToList();

        if (licences.Count == 0)
        {
            var supplement = _supplements.FirstOrDefault(candidate =>
                string.Equals(candidate.Package, package.Id, StringComparison.OrdinalIgnoreCase) && candidate.Declares == declared.Licence);

            if (supplement is null)
            {
                throw new InvalidDataException(
                    $"{package.Id} {package.Version} ships in the app and holds no licence text. It declares the licence \"{declared.Licence}\". "
                    + "Find the text that this names, and add it as a NoticeSupplement.");
            }

            licences.Add(new NoticePart(NoticeText.Read(supplement.Path), supplement.Source));
        }

        foreach (var licence in licences)
        {
            if (licence.Text.Length == 0)
            {
                throw new InvalidDataException($"A licence text of {package.Id} {package.Version} is empty.");
            }

            component.LicenceNames.Add(NameOf(licence.Text, package));
            Merge(component.Licences, licence, package);
        }

        foreach (var notice in files.Where(path => IsNamed(path, "notice")).Select(NoticeText.Read).Where(text => text.Length > 0))
        {
            Merge(component.Notices, new NoticePart(notice, source: null), package);
        }
    }

    private string NameOf(string text, NoticePackage package)
    {
        var flat = NoticeText.Flat(text);
        var names = _licences
            .Where(licence => flat.IndexOf(licence.Phrase, StringComparison.OrdinalIgnoreCase) >= 0)
            .Select(licence => licence.Name)
            .ToArray();

        return names.Length == 1
            ? names[0]
            : throw new InvalidDataException(
                $"The licence text of {package.Id} {package.Version} matches {names.Length} of the known licences, and must match one. "
                + "Read the text, and add a NoticeLicence that names it.");
    }

    /// <summary>What the package's own description says its licence is: an expression, a file in it, or an address.</summary>
    private static (string Licence, string? File) Declared(NoticePackage package)
    {
        var description = Directory.GetFiles(package.Folder, "*.nuspec").FirstOrDefault()
            ?? throw new InvalidDataException($"{package.Id} {package.Version} has no .nuspec file, so its licence cannot be read.");
        var elements = XDocument.Load(description).Descendants().ToArray();
        var licence = elements.FirstOrDefault(element => element.Name.LocalName == "license");

        if (licence is null)
        {
            return (elements.FirstOrDefault(element => element.Name.LocalName == "licenseUrl")?.Value.Trim() ?? string.Empty, null);
        }

        var value = licence.Value.Trim();
        return (value, (string?)licence.Attribute("type") == "file" ? value : null);
    }

    private static bool IsNamed(string path, string word) =>
        Path.GetFileName(path).IndexOf(word, StringComparison.OrdinalIgnoreCase) >= 0;

    /// <summary>One text once: the parts of the Windows App SDK each hold a copy of the same licence.</summary>
    private static void Merge(List<NoticePart> parts, NoticePart part, NoticePackage package)
    {
        var known = parts.FirstOrDefault(candidate => candidate.Text == part.Text && candidate.Source == part.Source);

        if (known is null)
        {
            parts.Add(known = part);
        }

        known.Packages.Add(package.Id);
    }
}

/// <summary>The two files, as text.</summary>
public static class NoticeText
{
    private const string MicrosoftTerms = "Microsoft Software License Terms";

    private static readonly string Rule = new('=', 80);

    /// <summary>The file that ships beside the app.</summary>
    public static string Document(IReadOnlyList<NoticeComponent> components)
    {
        var text = new StringBuilder();
        var microsoft = components.Where(component => component.LicenceNames.Contains(MicrosoftTerms)).Select(component => component.Name).ToArray();

        text.Append("THIRD-PARTY NOTICES FOR DEGUFFER\n\n");
        text.Append("The MIT licence covers the code of Deguffer. LICENSE.txt in this folder has its text.\n");

        if (microsoft.Length > 0)
        {
            text.Append("The Microsoft files listed here are used under the Microsoft terms in this file:\n")
                .Append(Listed(microsoft)).Append(".\n");
        }

        text.Append("\nDeguffer includes these components. Each one has its own licence:\n\n");

        for (var index = 0; index < components.Count; index++)
        {
            text.Append($"{index + 1,3}. {components[index].Name}: {components[index].Licence}\n");
        }

        for (var index = 0; index < components.Count; index++)
        {
            var component = components[index];

            text.Append($"\n{Rule}\n{index + 1}. {component.Name}\n{Rule}\n\nPackages:\n");

            foreach (var package in component.Packages)
            {
                text.Append($"  {package.Id} {package.Version}\n");
            }

            Append(text, "Licence", component, component.Licences);
            Append(text, "Notices", component, component.Notices);
        }

        return text.ToString().Replace("\n", "\r\n");
    }

    /// <summary>The component list About shows, as the other half of the ThirdPartyNotices class.</summary>
    public static string Source(IReadOnlyList<NoticeComponent> components)
    {
        var source = new StringBuilder();

        source.Append("// <auto-generated/>\n");
        source.Append("#nullable enable\n\n");
        source.Append("namespace Deguffer.App.Shell;\n\n");
        source.Append("public static partial class ThirdPartyNotices\n{\n");
        source.Append("    /// <summary>Every component this build includes, in name order.</summary>\n");
        source.Append("    public static readonly global::System.Collections.Generic.IReadOnlyList<ThirdPartyComponent> Components =\n");
        source.Append("    (ThirdPartyComponent[])[\n");

        foreach (var component in components)
        {
            source.Append($"        new({Literal(component.Name)}, {Literal(component.Licence)}),\n");
        }

        return source.Append("    ];\n}\n").ToString();
    }

    /// <summary>A text file with one kind of line end, and nothing before or after its words.</summary>
    public static string Read(string path) =>
        File.ReadAllText(path).Replace("\r\n", "\n").Replace('\r', '\n').Trim('\n', ' ', '\t', '\uFEFF');

    /// <summary>The words with one space between each two, so a phrase is found however the text wraps.</summary>
    public static string Flat(string text) => Regex.Replace(text, @"\s+", " ").Trim();

    private static void Append(StringBuilder text, string heading, NoticeComponent component, List<NoticePart> parts)
    {
        foreach (var part in parts)
        {
            var whose = parts.Count == 1 ? component.Name : string.Join(", ", part.Packages);

            text.Append($"\n---- {heading} of {whose} ----\n");

            if (part.Source is not null)
            {
                text.Append($"The package does not hold this text. Source: {part.Source}\n");
            }

            text.Append('\n').Append(part.Text).Append('\n');
        }
    }

    private static string Listed(string[] names) => names.Length == 1
        ? names[0]
        : $"{string.Join(", ", names.Take(names.Length - 1))} and {names[names.Length - 1]}";

    private static string Literal(string value) => $"\"{value.Replace("\\", "\\\\").Replace("\"", "\\\"")}\"";
}
