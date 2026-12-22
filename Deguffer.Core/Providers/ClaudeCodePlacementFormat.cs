using System.Buffers.Binary;
using System.IO.Hashing;
using System.Text;

namespace Deguffer.Core.Providers;

/// <summary>A transcript's placement, with the state the transcript was in when it was read.</summary>
/// <param name="Path">The transcript, in display form.</param>
/// <param name="Length">Its length when it was listed.</param>
/// <param name="LastWrittenUtc">When it was last written, when it was listed.</param>
/// <param name="Placement">Where and when its session was held.</param>
internal sealed record ClaudeCodeStoredPlacement(
    string Path, long Length, DateTime LastWrittenUtc, ClaudeCodePlacement Placement);

/// <summary>
/// The layout of <see cref="ClaudeCodePlacementStore"/>'s file.
///
/// <para>A header (<c>DGCP</c> and the format's version), the folders and the projects the entries
/// name, each once, then each entry: its folder, its file name, its length and last-write time, its
/// project, and its start where it has one. Last, an XXH64 of everything before it. Thousands of
/// transcripts share a few dozen folders and projects, so naming each once keeps the file, and the
/// strings read back from it, small.</para>
///
/// <para><b>Anything unexpected reads as no store at all</b>, never as part of one. A placement decides
/// which project a running session occupies, so one read wrongly could offer a conversation that is in
/// use (§5.6). Text that still parses after damage is why the file ends in a checksum.</para>
/// </summary>
internal static class ClaudeCodePlacementFormat
{
    internal const int Version = 1;

    private const int TrailerBytes = sizeof(ulong);

    private static ReadOnlySpan<byte> Magic => "DGCP"u8;

    private static readonly TimeSpan WidestOffset = TimeSpan.FromHours(14);

    public static void Write(Stream stream, IReadOnlyCollection<ClaudeCodeStoredPlacement> entries)
    {
        var folders = new Names();
        var projects = new Names();
        using var listed = new MemoryStream();

        using (var writer = new BinaryWriter(listed, Encoding.UTF8, leaveOpen: true))
        {
            foreach (var entry in entries)
            {
                writer.Write(folders.IndexOf(Path.GetDirectoryName(entry.Path) ?? string.Empty));
                writer.Write(Path.GetFileName(entry.Path));
                writer.Write(entry.Length);
                writer.Write(entry.LastWrittenUtc.Ticks);
                writer.Write(projects.IndexOf(entry.Placement.Project));
                writer.Write(entry.Placement.Started is not null);

                if (entry.Placement.Started is { } started)
                {
                    writer.Write(started.Ticks);
                    writer.Write((short)started.Offset.TotalMinutes);
                }
            }
        }

        using var whole = new MemoryStream();

        using (var writer = new BinaryWriter(whole, Encoding.UTF8, leaveOpen: true))
        {
            writer.Write(Magic);
            writer.Write(Version);
            folders.WriteTo(writer);
            projects.WriteTo(writer);
            writer.Write(entries.Count);
            writer.Write(Written(listed));
        }

        Span<byte> trailer = stackalloc byte[TrailerBytes];
        BinaryPrimitives.WriteUInt64LittleEndian(trailer, XxHash64.HashToUInt64(Written(whole)));
        whole.Write(trailer);
        stream.Write(Written(whole));
    }

    /// <summary>Every entry <paramref name="bytes"/> holds, or null where they are not a whole store of this format.</summary>
    public static IReadOnlyList<ClaudeCodeStoredPlacement>? Read(byte[] bytes)
    {
        var bodyLength = bytes.Length - TrailerBytes;

        if (bodyLength < Magic.Length
            || !bytes.AsSpan().StartsWith(Magic)
            || XxHash64.HashToUInt64(bytes.AsSpan(0, bodyLength)) != BinaryPrimitives.ReadUInt64LittleEndian(bytes.AsSpan(bodyLength)))
        {
            return null;
        }

        using var body = new MemoryStream(bytes, Magic.Length, bodyLength - Magic.Length, writable: false);
        using var reader = new BinaryReader(body, Encoding.UTF8);

        try
        {
            return reader.ReadInt32() == Version ? Entries(reader) : null;
        }
        catch (Exception ex) when (ex is EndOfStreamException or FormatException)
        {
            // Whole by its checksum and still not laid out as this build writes it.
            return null;
        }
    }

    private static List<ClaudeCodeStoredPlacement>? Entries(BinaryReader reader)
    {
        if (ReadNames(reader) is not { } folders || ReadNames(reader) is not { } projects || ReadCount(reader) is not { } count)
        {
            return null;
        }

        var entries = new List<ClaudeCodeStoredPlacement>(count);

        for (var index = 0; index < count; index++)
        {
            var folder = reader.ReadInt32();
            var name = reader.ReadString();
            var length = reader.ReadInt64();
            var written = reader.ReadInt64();
            var project = reader.ReadInt32();
            DateTimeOffset? started = null;

            if (reader.ReadBoolean())
            {
                if (Moment(reader.ReadInt64(), TimeSpan.FromMinutes(reader.ReadInt16())) is not { } moment)
                {
                    return null;
                }

                started = moment;
            }

            if ((uint)folder >= folders.Length
                || (uint)project >= projects.Length
                || projects[project].Length == 0
                || name.Length == 0
                || length < 0
                || !IsTicks(written))
            {
                return null;
            }

            entries.Add(new ClaudeCodeStoredPlacement(
                Path.Combine(folders[folder], name),
                length,
                new DateTime(written, DateTimeKind.Utc),
                new ClaudeCodePlacement(projects[project], started)));
        }

        return reader.BaseStream.Position == reader.BaseStream.Length ? entries : null;
    }

    private static string[]? ReadNames(BinaryReader reader)
    {
        if (ReadCount(reader) is not { } count)
        {
            return null;
        }

        var names = new string[count];

        for (var index = 0; index < count; index++)
        {
            names[index] = reader.ReadString();
        }

        return names;
    }

    /// <summary>A count of things that each take at least a byte, or null where the rest of the file could not hold them.</summary>
    private static int? ReadCount(BinaryReader reader)
    {
        var count = reader.ReadInt32();

        return count >= 0 && count <= reader.BaseStream.Length - reader.BaseStream.Position ? count : null;
    }

    private static DateTimeOffset? Moment(long ticks, TimeSpan offset) =>
        IsTicks(ticks) && offset.Duration() <= WidestOffset && IsTicks(ticks - offset.Ticks)
            ? new DateTimeOffset(ticks, offset)
            : null;

    private static bool IsTicks(long ticks) => ticks >= DateTime.MinValue.Ticks && ticks <= DateTime.MaxValue.Ticks;

    private static ReadOnlySpan<byte> Written(MemoryStream stream) => stream.GetBuffer().AsSpan(0, (int)stream.Length);

    /// <summary>Names in the order they were first met, each written once and referred to by its place.</summary>
    private sealed class Names
    {
        private readonly Dictionary<string, int> _places = new(StringComparer.Ordinal);
        private readonly List<string> _names = [];

        public int IndexOf(string name)
        {
            if (!_places.TryGetValue(name, out var place))
            {
                _places[name] = place = _names.Count;
                _names.Add(name);
            }

            return place;
        }

        public void WriteTo(BinaryWriter writer)
        {
            writer.Write(_names.Count);

            foreach (var name in _names)
            {
                writer.Write(name);
            }
        }
    }
}
