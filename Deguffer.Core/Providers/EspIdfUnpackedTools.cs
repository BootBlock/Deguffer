using Deguffer.Core.Safety;

namespace Deguffer.Core.Providers;

/// <summary>
/// The tools ESP-IDF's installers unpacked for one <c>dist</c>, which is how an archive in it is known to
/// be theirs.
///
/// <para><b>Asked only of a folder something names.</b> <c>.espressif</c> and <c>C:\Espressif</c> are
/// ESP-IDF's by where they are. A folder <c>IDF_TOOLS_PATH</c> or the Installation Manager's record
/// names is only a claim, and so is the <c>dist</c> beside one named <c>tools</c>. A <c>dist</c> of a
/// person's own release archives, beside a folder they call <c>tools</c>, has the same shape. The record
/// is in <c>C:\Espressif</c>, which on a default Windows any account may write to, so who wrote it cannot
/// be told from its access list, and what it names is judged by what is in that folder.</para>
///
/// <para><b>What counts.</b> Both installers unpack <c>&lt;tool&gt;\&lt;version&gt;</c>, under the names
/// <c>tools.json</c> gives the two, and leave the archive in <c>dist</c> under a name that usually repeats
/// both. So an archive is taken for ESP-IDF's where a tool of a name ESP-IDF uses is unpacked, each part of
/// that name and version is in the archive's name whole, and nothing else is there but the words for a
/// platform and a form of archive. The parts may come in another order (<c>esp-clang</c>
/// <c>esp-20.1.1_20250829</c> comes in <c>clang-esp-20.1.1_20250829-…</c>), and the vendor's own
/// <c>esp</c> may be left out.</para>
///
/// <para>An archive whose name says less is left alone: <c>ninja-win.zip</c>, which gives no version, and
/// early builds whose archive is named for another project or version than the tool.</para>
/// </summary>
internal sealed class EspIdfUnpackedTools
{
    /// <summary>
    /// The names <c>tools.json</c> has given a tool from ESP-IDF 4.0 on, and the two the older ESP-IDF Tools
    /// Installer added. A folder of any other name is no evidence, whatever is in it.
    /// </summary>
    private static readonly HashSet<string> ToolNames = new(
        [
            "ccache", "cmake", "dfu-util", "esp-clang", "esp-clang-libs", "esp-clangd", "esp-emu", "esp-idf-configdep",
            "esp-lld", "esp-rom-elfs", "esp32s2ulp-elf", "esp32ulp-elf", "idf-exe", "idf-git", "idf-python", "mconf", "ninja",
            "openocd-esp32", "qemu-riscv32", "qemu-xtensa", "riscv32-esp-elf", "riscv32-esp-elf-gdb", "xtensa-clang",
            "xtensa-esp-elf", "xtensa-esp-elf-gdb", "xtensa-esp32-elf", "xtensa-esp32s2-elf", "xtensa-esp32s3-elf",
        ],
        StringComparer.OrdinalIgnoreCase);

    /// <summary>What an archive's name holds beside the tool and its version: the platform, the build and the form.</summary>
    private static readonly HashSet<string> PlatformWords = new(
        [
            "win", "windows", "win32", "win64", "x86", "64", "x64", "w64", "mingw32", "arm64", "softmmu", "gcc", "esp", "v",
            "zip", "tar", "gz", "xz", "bz2", "tgz", "tmp",
        ],
        StringComparer.OrdinalIgnoreCase);

    private readonly IReadOnlyList<IReadOnlyList<string>> _tools;

    private EspIdfUnpackedTools(IReadOnlyList<IReadOnlyList<string>> tools) => _tools = tools;

    public bool IsEmpty => _tools.Count == 0;

    /// <summary>
    /// What is unpacked in <paramref name="toolFolders"/>, each a folder that would hold a folder per tool.
    /// One that is a link, is not there or will not be listed is evidence of nothing.
    /// </summary>
    public static EspIdfUnpackedTools In(params IEnumerable<string> toolFolders) => new(
    [
        .. toolFolders
            .SelectMany(Folders)
            .Where(tool => ToolNames.Contains(tool.Name))
            .SelectMany(tool => Folders(tool.FullName)
                .Where(version => version.Name.Any(char.IsAsciiDigit))
                .Select(version => PartsOf(tool.Name, version.Name))),
    ]);

    /// <summary>Whether <paramref name="archive"/> is the download of one of these tools, by its name.</summary>
    public bool Include(string archive) => _tools.Any(parts => Agree(parts, archive));

    private static bool Agree(IReadOnlyList<string> parts, string archive)
    {
        var rest = archive;

        foreach (var part in parts)
        {
            var start = IndexOfWhole(part, rest);

            if (start < 0)
            {
                return false;
            }

            // Every time it is there: OpenOCD's archive has esp32 in its name and again in its version.
            for (; start >= 0; start = IndexOfWhole(part, rest))
            {
                rest = $"{rest[..start]}-{rest[(start + part.Length)..]}";
            }
        }

        return rest
            .Split(['-', '_', '.'], StringSplitOptions.RemoveEmptyEntries)
            .All(PlatformWords.Contains);
    }

    /// <summary>
    /// Where <paramref name="part"/> is in <paramref name="name"/> whole, or -1. <c>1.12</c> is not in
    /// <c>1.12.1</c>, nor <c>elf</c> in <c>elfs</c>, while <c>8.4.0</c> is in <c>gcc8_4_0</c>, because some
    /// archives write a version's dots as underscores.
    /// </summary>
    private static int IndexOfWhole(string part, string name)
    {
        for (var start = 0; start + part.Length <= name.Length; start++)
        {
            var end = start + part.Length;

            if (IsAt(part, name, start)
                && !(start > 0 && Continues(part[0], name[start - 1]))
                && !(start > 1 && char.IsAsciiDigit(part[0]) && name[start - 1] == '.' && char.IsAsciiDigit(name[start - 2]))
                && !(end < name.Length && Continues(part[^1], name[end]))
                && !(end + 1 < name.Length && char.IsAsciiDigit(part[^1]) && name[end] == '.' && char.IsAsciiDigit(name[end + 1])))
            {
                return start;
            }
        }

        return -1;
    }

    private static bool IsAt(string part, string name, int start)
    {
        for (var index = 0; index < part.Length; index++)
        {
            var found = name[start + index];

            if (char.ToLowerInvariant(found) != char.ToLowerInvariant(part[index]) && !(part[index] == '.' && found == '_'))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>Whether a neighbouring character makes a part longer than it is. A number may follow a word, as in <c>gcc8</c>.</summary>
    private static bool Continues(char edge, char neighbour) =>
        char.IsAsciiDigit(edge) ? char.IsAsciiDigit(neighbour) : char.IsAsciiLetterOrDigit(neighbour);

    /// <summary>Every real folder in <paramref name="folder"/>, which is itself not looked through where it is a link.</summary>
    private static IEnumerable<DirectoryInfo> Folders(string folder) =>
        LongPath.IsReparsePoint(folder)
            ? []
            : (FolderEntries.Of(folder) ?? [])
                .OfType<DirectoryInfo>()
                .Where(entry => !entry.Attributes.HasFlag(FileAttributes.ReparsePoint));

    /// <summary>
    /// The parts of a tool's name and version. A version is one part up to its next <c>-</c> or <c>_</c>, so its
    /// numbers are compared together and in order. The <c>v</c> some versions start with is left out, because
    /// the archive's name does not always repeat it.
    /// </summary>
    private static IReadOnlyList<string> PartsOf(string tool, string version) =>
    [
        .. $"{tool}-{(version is ['v' or 'V', >= '0' and <= '9', ..] ? version[1..] : version)}"
            .Split(['-', '_'], StringSplitOptions.RemoveEmptyEntries)
            .Where(part => !part.Equals("esp", StringComparison.OrdinalIgnoreCase))
            .Distinct(StringComparer.OrdinalIgnoreCase),
    ];
}
