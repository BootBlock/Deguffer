using Deguffer.Core.Safety;

namespace Deguffer.Core.Providers;

/// <summary>
/// What one path a tool reads held when it was looked at: whether it was there, its kind, its size,
/// and its creation and last-write times, all from one attribute read. A stamp <see cref="Identified"/>
/// makes also says which file it is, which takes handles of its own.
///
/// <para><b>Both times, not the last-write time alone.</b> A configuration file replaced by a copy
/// can keep the copied file's last-write time, and the copy is a new file with a new creation time.
/// A folder whose entries are listed is compared by those entries instead (<see cref="ToolInputs"/>),
/// since its own last-write time also moves when a tool leaves and removes an entry in it.</para>
/// </summary>
/// <param name="Path">The path as the declaration named it.</param>
/// <param name="Presence">
/// Whether Windows described it. <see cref="PathPresence.Refused"/> makes the fingerprint holding it
/// incomplete: a file nobody could read may hold anything.
/// </param>
/// <param name="IsDirectory">Whether it is a folder, false where it is not there.</param>
/// <param name="Length">Its size in bytes, zero for a folder or where it is not there.</param>
/// <param name="Created">Its creation time as a FILETIME, zero where it is not there.</param>
/// <param name="Written">Its last-write time as a FILETIME, zero where it is not there.</param>
internal readonly record struct InputStamp(
    string Path,
    PathPresence Presence,
    bool IsDirectory,
    long Length,
    long Created,
    long Written)
{
    /// <summary>Which file it is, for a stamp <see cref="Identified"/> made, and nothing for any other.</summary>
    public FileIdentity? Identity { get; init; }

    /// <summary>
    /// When its content, its name or its attributes last changed, as a FILETIME, for a stamp
    /// <see cref="Identified"/> made. Windows sets it itself, so a program that sets a file's other times
    /// back moves this one.
    /// </summary>
    public long Changed { get; init; }

    /// <summary>
    /// The path as it stands now, with which file it is. Unreadable where Windows would not identify a file
    /// that is there.
    /// </summary>
    public static InputStamp Identified(string path)
    {
        var stamp = Of(path);

        if (stamp.Presence is not PathPresence.Present)
        {
            return stamp;
        }

        return System.IO.Path.GetDirectoryName(path) is { } folder
            && FileInformation.Default.IdentityRouteOf(folder) is { } route
            && FileInformation.Default.Describe(path, route).Description is { } file
                ? stamp with { Identity = file.Identity, Changed = file.Changed.ToFileTimeUtc() }
                : Unreadable(path);
    }

    /// <summary>The path as it stands now.</summary>
    public static InputStamp Of(string path)
    {
        // A relative path would be read against Deguffer's own directory, which the tool never runs
        // in, so it says nothing about what the tool read.
        if (!System.IO.Path.IsPathFullyQualified(path))
        {
            return Unreadable(path);
        }

        var error = FileAttributeRead.Read(LongPath.Extended(path), out var attributes, out var length, out var created, out var written);

        if (error != 0)
        {
            return LongPath.OpenSaysNothingIsThere(error) ? new(path, PathPresence.Absent, false, 0, 0, 0) : Unreadable(path);
        }

        var isDirectory = (attributes & FileAttributes.Directory) != 0;

        return new(path, PathPresence.Present, isDirectory, isDirectory ? 0 : length, created, written);
    }

    /// <summary>A path whose content nobody could read.</summary>
    public static InputStamp Unreadable(string path) => new(path, PathPresence.Refused, false, 0, 0, 0);

    /// <summary>The latest of its times, zero where it is not there.</summary>
    public long Newest => Math.Max(Changed, Math.Max(Created, Written));
}
