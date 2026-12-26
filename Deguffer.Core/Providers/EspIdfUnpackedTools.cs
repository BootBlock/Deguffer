using System.Text.RegularExpressions;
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
/// <c>tools.json</c> gives the two, and leave the archive in <c>dist</c> under the file name of its
/// download, which repeats both. So an archive is taken for ESP-IDF's where a tool of a name ESP-IDF
/// uses is unpacked, and every word and number of that tool's name and version is in the archive's name.
/// Order and separators differ between the two (<c>esp-clang</c> <c>esp-20.1.1_20250829</c> comes in
/// <c>clang-esp-20.1.1_20250829-…</c>), so neither is compared.</para>
///
/// <para>Checked against <c>tools.json</c> of ESP-IDF 4.2 to 5.5 and its master branch: 77 of the 83
/// Windows archives agree. The rest are early builds of optional tools, whose archives give another
/// version or name than the tool, and are left alone.</para>
/// </summary>
internal sealed partial class EspIdfUnpackedTools
{
    /// <summary>
    /// The names <c>tools.json</c> has given a tool, and the two the older ESP-IDF Tools Installer added. A
    /// folder of any other name is no evidence, whatever is in it.
    /// </summary>
    private static readonly HashSet<string> ToolNames = new(
        [
            "ccache", "cmake", "dfu-util", "esp-clang", "esp-clang-libs", "esp-clangd", "esp-emu", "esp-idf-configdep",
            "esp-lld", "esp-rom-elfs", "esp32s2ulp-elf", "esp32ulp-elf", "idf-exe", "idf-git", "idf-python", "ninja",
            "openocd-esp32", "qemu-riscv32", "qemu-xtensa", "riscv32-esp-elf", "riscv32-esp-elf-gdb", "xtensa-clang",
            "xtensa-esp-elf", "xtensa-esp-elf-gdb", "xtensa-esp32-elf", "xtensa-esp32s2-elf", "xtensa-esp32s3-elf",
        ],
        StringComparer.OrdinalIgnoreCase);

    private readonly IReadOnlyList<IReadOnlySet<string>> _tools;

    private EspIdfUnpackedTools(IReadOnlyList<IReadOnlySet<string>> tools) => _tools = tools;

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
                .Select(version => Words($"{tool.Name}-{version.Name}"))),
    ]);

    /// <summary>Whether <paramref name="archive"/> is the download of one of these tools, by its name.</summary>
    public bool Include(string archive)
    {
        var words = Words(archive);

        return _tools.Any(tool => tool.IsSubsetOf(words));
    }

    /// <summary>Every real folder in <paramref name="folder"/>, which is itself not looked through where it is a link.</summary>
    private static IEnumerable<DirectoryInfo> Folders(string folder) =>
        LongPath.IsReparsePoint(folder)
            ? []
            : (FolderEntries.Of(folder) ?? [])
                .OfType<DirectoryInfo>()
                .Where(entry => !entry.Attributes.HasFlag(FileAttributes.ReparsePoint));

    /// <summary>
    /// The words and the numbers of a name, each once. The <c>v</c> some versions start with is left out,
    /// because the archive's name does not always repeat it.
    /// </summary>
    private static HashSet<string> Words(string name) =>
        WordOrNumber()
            .Matches(name)
            .Select(match => match.Value)
            .Where(word => !word.Equals("v", StringComparison.OrdinalIgnoreCase))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

    [GeneratedRegex("[A-Za-z]+|[0-9]+", RegexOptions.CultureInvariant)]
    private static partial Regex WordOrNumber();
}
