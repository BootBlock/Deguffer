using Deguffer.Core.Safety;

namespace Deguffer.Core.Providers;

/// <summary>
/// Everything a tool reads to give one answer about where it keeps something, as a provider declares
/// it: files, folders whose listing matters, and (always) the environment the tool is started with.
///
/// <para><b>A declaration must be complete for its tool.</b> A path left out is a change nobody
/// notices, and the remembered answer then names a folder the tool has stopped using. Each adopting
/// provider lists its tool's documented configuration sources in <c>docs/cache-locations.md</c>, and
/// <c>docs/todo/done/tool-location-memory.md</c> holds the inventories they were drawn from.</para>
///
/// <para><b>A file named by another file's content needs no entry of its own.</b> Where a setting in
/// one file moves another (npm's <c>prefix</c> moves its global configuration), the file holding the
/// setting is stamped, so editing it asks again. Where the tool names such a file in its answer, the
/// declaration is built from the answer, and the new file is stamped from then on.</para>
/// </summary>
internal sealed record ToolInputs
{
    /// <summary>Files or folders whose presence, size and times are read.</summary>
    public IReadOnlyList<string> Files { get; init; } = [];

    /// <summary>Folders whose entries are read as well as the folder itself.</summary>
    public IReadOnlyList<ListedFolder> Folders { get; init; } = [];

    /// <summary>
    /// Files the tool names after their own content and marks as used when it reads them. A change to one
    /// is a new name, and the last-write time moves with every ask, so each is read without that time.
    /// </summary>
    public IReadOnlyList<string> NamedAfterContent { get; init; } = [];

    /// <summary>
    /// Files that decide the answer alone, so each is also compared by which file it is and by when
    /// anything about it last changed: a file with its times set back, or another put in its place, reads
    /// the same by size and times. Each costs two handles, where an entry in <see cref="Files"/> costs one
    /// attribute read.
    /// </summary>
    public IReadOnlyList<string> Identified { get; init; } = [];

    /// <summary>These inputs and <paramref name="more"/>'s.</summary>
    public ToolInputs And(ToolInputs more) => new()
    {
        Files = [.. Files, .. more.Files],
        Folders = [.. Folders, .. more.Folders],
        NamedAfterContent = [.. NamedAfterContent, .. more.NamedAfterContent],
        Identified = [.. Identified, .. more.Identified],
    };

    /// <summary>
    /// Each of <paramref name="names"/> in <paramref name="start"/> and in every folder above it, up to
    /// the drive root: where a tool looks for a project's configuration from the folder it runs in.
    /// </summary>
    public static IReadOnlyList<string> InEachFolderUp(string start, params IReadOnlyList<string> names)
    {
        var paths = new List<string>();

        for (var folder = start; !string.IsNullOrEmpty(folder); folder = Path.GetDirectoryName(folder))
        {
            foreach (var name in names)
            {
                paths.Add(Path.Combine(folder, name));
            }
        }

        return paths;
    }

    /// <summary>
    /// The folder every tool Deguffer starts runs in (<see cref="ProcessRunner"/>), from which a tool
    /// looks for project configuration.
    /// </summary>
    public static string WorkingDirectory(IUserEnvironment environment) => ProcessRunner.WorkingDirectoryFor(environment);

    /// <summary>
    /// The path a tool opens for <paramref name="value"/>, a setting or a variable naming a file or a
    /// folder, or null where no path can be made of it, which the tool cannot open either.
    ///
    /// <para>A tool opens a relative value from the folder it runs in, as every process does, so that
    /// is what a declaration stamps. Read against Deguffer's own folder, or dropped for a default, the
    /// stamp would watch a path the tool never reads.</para>
    /// </summary>
    /// <param name="value">The value as the tool reads it, after any expansion of its own such as a leading <c>~</c>.</param>
    public static string? Opened(string value, IUserEnvironment environment)
    {
        // An empty value names no file, and the tool's own open of it fails.
        if (value.Length == 0)
        {
            return null;
        }

        try
        {
            return LongPath.Configured(Path.GetFullPath(value, WorkingDirectory(environment)));
        }
        catch (ArgumentException)
        {
            // A NUL, which no path can hold, so the tool's own open of it fails too.
            return null;
        }
    }

    /// <summary>
    /// The path <paramref name="variable"/> names in the block the tool is started with, as the tool opens
    /// it, or nothing where it is unset, empty or no path.
    /// </summary>
    public static IEnumerable<string> Named(
        string variable, IUserEnvironment environment, IReadOnlyDictionary<string, string> variables) =>
        variables.TryGetValue(variable, out var value) && Opened(value, environment) is { } path ? [path] : [];

    /// <summary>
    /// The account's own folder and the one <paramref name="variable"/> names where that is another. A tool
    /// reads the variable it is started with, and what it falls back to without one is often undocumented,
    /// so both are declared: a path declared in vain costs one attribute read.
    /// </summary>
    /// <param name="own">The account's folder, as Windows gives it.</param>
    public static IEnumerable<string> FoldersFor(
        string own, string variable, IUserEnvironment environment, IReadOnlyDictionary<string, string> variables) =>
        Named(variable, environment, variables).Prepend(own).Distinct(StringComparer.OrdinalIgnoreCase);

    /// <summary>What every declared input holds now, and what <paramref name="environment"/> holds.</summary>
    /// <param name="environment">Every variable the tool is started with.</param>
    public ToolFingerprint Read(IReadOnlyDictionary<string, string> environment)
    {
        var stamps = new List<InputStamp>(Files.Count + Folders.Count + NamedAfterContent.Count + Identified.Count);

        foreach (var file in Files)
        {
            stamps.Add(InputStamp.Of(file));
        }

        foreach (var file in NamedAfterContent)
        {
            stamps.Add(InputStamp.Of(file) with { Written = 0 });
        }

        foreach (var file in Identified)
        {
            stamps.Add(InputStamp.Identified(file));
        }

        foreach (var folder in Folders)
        {
            // A folder is stamped as there, without its times: its entries are read in full below, so its
            // own last-write time says nothing more, and moves whenever a tool leaves and removes an
            // entry in it as it answers. A file at the path keeps its times, as nothing else reads it.
            var self = InputStamp.Of(folder.Path);
            stamps.Add(self.IsDirectory ? self with { Created = 0, Written = 0 } : self);

            if (self is { Presence: PathPresence.Present, IsDirectory: true })
            {
                List(folder.Path, folder.Depth, stamps);
            }
        }

        return new ToolFingerprint(stamps, environment);
    }

    /// <summary>
    /// The entries of <paramref name="folder"/>, in name order so two readings of an unchanged folder
    /// compare equal, and those of each folder in it to <paramref name="depth"/> levels.
    ///
    /// <para><b>Each entry is read for itself, and the listing gives only its name.</b> The size and
    /// times a listing reports are NTFS's copy in the parent folder's index, which it brings up to
    /// date some time after the entry changes: a folder that just gained an entry, or a file still
    /// open for writing, lists with its old values. Stamped from the listing, a change could go
    /// unseen until the index caught up and an unchanged folder could read differently a moment
    /// later. One attribute read per entry, a few hundred a pass, is what an exact answer costs.</para>
    /// </summary>
    private static void List(string folder, int depth, List<InputStamp> stamps)
    {
        var names = FolderEntries.Of(folder, static (ref System.IO.Enumeration.FileSystemEntry entry) => entry.ToFullPath());

        if (names is null)
        {
            stamps.Add(InputStamp.Unreadable(folder));
            return;
        }

        foreach (var name in names.Order(StringComparer.Ordinal))
        {
            var entry = InputStamp.Of(name);
            stamps.Add(entry);

            if (entry.IsDirectory && depth > 1)
            {
                List(entry.Path, depth - 1, stamps);
            }
        }
    }
}

/// <summary>A folder whose entries a tool's answer depends on, read to <paramref name="Depth"/> levels.</summary>
/// <param name="Path">The folder.</param>
/// <param name="Depth">One for its own entries, two for those and the entries of each folder in it, and so on.</param>
internal readonly record struct ListedFolder(string Path, int Depth = 1);
