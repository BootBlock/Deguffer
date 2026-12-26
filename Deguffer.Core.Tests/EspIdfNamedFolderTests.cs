using System.Text.Json;
using Deguffer.Core.Exploring.Acting;
using Deguffer.Core.Providers;
using Deguffer.Core.Safety;
using Deguffer.Testing;

namespace Deguffer.Core.Tests;

/// <summary>
/// A folder that <c>IDF_TOOLS_PATH</c> or the Installation Manager's record names is only a claim: any account
/// may write the record on a default Windows. So its <c>dist</c> is ESP-IDF's only as far as the tools unpacked
/// for it say, and a person's own archives there are never offered.
/// </summary>
public sealed class EspIdfNamedFolderTests : IDisposable
{
    private const string Toolchain = "xtensa-esp-elf-14.2.0_20241119-x86_64-w64-mingw32.zip";

    private readonly TempDirectory _temp = new();
    private readonly FakeUserEnvironment _environment;
    private readonly FakeSystemDirectories _system;
    private readonly FakeVolumeInventory _volumes = new();

    public EspIdfNamedFolderTests()
    {
        _environment = new FakeUserEnvironment(_temp.Path);
        _system = new FakeSystemDirectories(Path.Combine(_temp.Path, "system"));
        _volumes.With(_temp.Path);
    }

    public void Dispose() => _temp.Dispose();

    private string Project => Path.Combine(_temp.Path, "work", "project");

    private EspIdfArchiveProvider CreateProvider() =>
        new(_environment, new FakeProcessRunner(), FakeProcessInspector.NothingRunning, system: _system, volumes: _volumes);

    private static string Write(params string[] parts)
    {
        var path = Path.Combine(parts);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, new byte[4096]);
        return path;
    }

    private void Record(string toolsFolder)
    {
        var record = Write(_system.SystemDrive, "Espressif", "tools", "eim_idf.json");
        File.WriteAllText(record, JsonSerializer.Serialize(new { idfInstalled = new[] { new { idfToolsPath = toolsFolder } } }));
    }

    private void Name(bool byVariable, string folder)
    {
        if (byVariable)
        {
            _environment.WithEnvironmentVariable(EspIdfLayout.ToolsPathVariable, folder);
        }
        else
        {
            Record(folder);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AProjectFolderSomethingNamesIsLeftAlone(bool byVariable)
    {
        string[] mine =
        [
            Write(Project, "dist", "project-1.4.0.zip"),
            Write(Project, "dist", Toolchain),
            Write(Project, "src", "2024", "main.c"),
        ];
        Name(byVariable, Project);

        var provider = CreateProvider();
        var plan = await provider.PlanAsync(ct: TestContext.Current.CancellationToken);

        Assert.Empty(plan.Steps);
        Assert.True(plan.WasNotExamined);
        Assert.Contains(plan.Notes, n =>
            n.Message.Contains(Project, StringComparison.Ordinal) && n.Message.Contains("found no tool", StringComparison.Ordinal));

        await provider.ExecuteAsync(plan, ct: TestContext.Current.CancellationToken);

        Assert.All(mine, path => Assert.True(File.Exists(path), $"{path} went."));
    }

    /// <summary>A real tools folder, with a person's own releases in the <c>dist</c> beside it.</summary>
    [Fact]
    public async Task OnlyTheArchivesOfUnpackedToolsAreTakenFromADistBesideARealToolsFolder()
    {
        var work = Path.Combine(_temp.Path, "work");
        var mine = Write(work, "dist", "project-1.4.0.zip");
        var older = Write(work, "dist", "xtensa-esp-elf-13.2.0_20230928-x86_64-w64-mingw32.zip");
        var downloaded = Write(work, "dist", Toolchain);
        Write(work, "tools", "xtensa-esp-elf", "esp-14.2.0_20241119", "bin", "gcc.exe");
        Write(work, "project", "1.4.0", "readme.txt");

        // A checkout of a tool ESP-IDF also uses, beside the tools folder rather than in it, proves nothing.
        var built = Write(work, "dist", "ninja-1.12.1.zip");
        Write(work, "ninja", "1.12.1", "build.ninja");
        Record(Path.Combine(work, "tools"));

        var provider = CreateProvider();
        var plan = await provider.PlanAsync(ct: TestContext.Current.CancellationToken);

        Assert.Equal([downloaded], plan.TargetedPaths);
        Assert.Contains(plan.ProtectedPaths, p => p.Path.Equals(mine, StringComparison.OrdinalIgnoreCase));
        Assert.Contains(plan.Notes, n => n.Message.Contains("Leaving 3 archives", StringComparison.Ordinal));

        var policy = new ExploreActionPolicy(
            [], [], new FakeVolumeInventory(), probedRoots: await provider.DiscoverToolRootsAsync(TestContext.Current.CancellationToken));

        Assert.True(policy.MayRemove(downloaded).IsAllowed, policy.MayRemove(downloaded).Reason);
        Assert.False(policy.MayRemove(mine).IsAllowed);

        var result = await provider.ExecuteAsync(plan, ct: TestContext.Current.CancellationToken);

        Assert.True(result.Verification!.Passed, result.Verification.Summary);
        Assert.False(File.Exists(downloaded));
        Assert.True(File.Exists(mine));
        Assert.True(File.Exists(older));
        Assert.True(File.Exists(built));
    }

    /// <summary>A folder reached through a link says nothing about the folder that was named.</summary>
    [Theory]
    [InlineData("tools")]
    [InlineData(@"tools\xtensa-esp-elf")]
    [InlineData(@"tools\xtensa-esp-elf\esp-14.2.0_20241119")]
    public async Task AnUnpackedToolBehindALinkIsNoEvidence(string link)
    {
        var mine = Write(Project, "dist", Toolchain);
        var elsewhere = Path.Combine(_temp.Path, "elsewhere");
        Write(elsewhere, "tools", "xtensa-esp-elf", "esp-14.2.0_20241119", "bin", "gcc.exe");
        Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(Project, link))!);
        Junction.ToDirectory(Path.Combine(Project, link), Path.Combine(elsewhere, link));
        Record(Project);

        var plan = await CreateProvider().PlanAsync(ct: TestContext.Current.CancellationToken);

        Assert.Empty(plan.Steps);
        Assert.True(File.Exists(mine));
    }

    /// <summary>Names from <c>tools.json</c>, whose archives order and separate the same words in their own ways.</summary>
    [Theory]
    [InlineData("esp-clang", "esp-20.1.1_20250829", "clang-esp-20.1.1_20250829-x86_64-w64-mingw32.tar.xz", true)]
    [InlineData("openocd-esp32", "v0.12.0-esp32-20241016", "openocd-esp32-win64-0.12.0-esp32-20241016.zip", true)]
    [InlineData("ninja", "1.12.1", "ninja-win-v1.12.1.zip", true)]
    [InlineData("xtensa-esp32-elf", "esp-2021r2-patch5-8.4.0", "xtensa-esp32-elf-gcc8_4_0-esp-2021r2-patch5-win64.zip", true)]
    [InlineData("xtensa-esp32-elf", "esp-2021r2-patch5-8.4.0", "XTENSA-ESP32-ELF-GCC8_4_0-ESP-2021R2-PATCH5-WIN64.ZIP", true)]
    [InlineData("cmake", "3.30.2", "cmake-3.24.0-windows-x86_64.zip", false)]
    [InlineData("cmake", "3.30.2", "project-3.30.2.zip", false)]
    [InlineData("cmake", "3.30.3", "cmake-3.30.2-windows-x86_64.zip", false)]
    [InlineData("cmake", "3.30", "cmake-3.30.2-windows-x86_64.zip", false)]
    [InlineData("cmake", "30.2", "cmake-3.30.2-windows-x86_64.zip", false)]
    [InlineData("cmake", "3.30", "cmake-3.30.64.zip", false)]
    [InlineData("cmake", "30.2", "cmake-64.30.2.zip", false)]
    [InlineData("ninja", "1.12.1", "ninja-1.0.12.zip", false)]
    [InlineData("ninja", "1.12.1", "ninja-game-1.12.1.zip", false)]
    [InlineData("ninja", "1.12.1", "ninja-win.zip", false)]
    [InlineData("esp-clang", "esp-20.1.1_20250829", "libs-clang-esp-20.1.1_20250829-x86_64-w64-mingw32.tar.xz", false)]
    [InlineData("qemu-xtensa", "esp_develop_9.2.2_20260417", "qemu-xtensa-softmmu-esp_develop_9.2.2_20260417-x86_64-w64-mingw32.tar.xz", true)]
    [InlineData("xtensa-esp32-elf", "esp-12.2.0_20250801", "xtensa-esp32-elf-12.2.0_20250801-x86_64-w64-mingw32.zip", true)]
    [InlineData("cmake", "current", "cmake-current.zip", false)]
    [InlineData("project", "3.30.2", "project-3.30.2.zip", false)]
    public void AnArchiveIsMatchedByTheToolAndTheVersionInItsName(string tool, string version, string archive, bool included)
    {
        Write(Project, "tools", tool, version, "tool.exe");

        Assert.Equal(included, EspIdfUnpackedTools.In(Path.Combine(Project, "tools")).Include(archive));
    }
}
