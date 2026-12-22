using Deguffer.Core.Execution;
using Deguffer.Core.Safety;
using Deguffer.Core.Scanning;
using Deguffer.Testing;

namespace Deguffer.Core.Tests;

/// <summary>
/// The order a clean runs its rows in, asked of the planner. A row an update holds can wait minutes for
/// the servicing stack Deguffer woke to stop, and a DISM row wakes that stack again, so no row that need
/// not wait may stand behind the first, and the first may not stand behind the second.
/// </summary>
public sealed class CleanupPlannerRunOrderTests : IDisposable
{
    private static readonly OwnServicingCalls Calls = new(FakeWindowsServicing.Settled);

    private readonly TempDirectory _temp = new();

    public void Dispose() => _temp.Dispose();

    [Fact]
    public async Task ARowThatNeedNotWaitRunsBeforeAHeldRowThePagePutsFirst()
    {
        Assert.Equal(["npm", "windows-old"], await OrderRunAsync(Row("windows-old", Held()), Row("npm", Ordinary("npm"))));
    }

    [Fact]
    public async Task ADismRowRunsAfterEveryRowThatWaitsForTheStackItWakes()
    {
        Assert.Equal(
            ["windows-old", "driver-store", "component-store"],
            await OrderRunAsync(Row("component-store", Dism()), Row("windows-old", Held()), Row("driver-store", PnpUtil())));
    }

    /// <summary>One step that waits makes the whole row wait, wherever in the row it stands.</summary>
    [Fact]
    public async Task ARowWithOneHeldStepAmongOthersIsAHeldRow()
    {
        Assert.Equal(
            ["npm", "leftovers"],
            await OrderRunAsync(Row("leftovers", Ordinary("leftovers"), Held()), Row("npm", Ordinary("npm"))));
    }

    [Fact]
    public async Task EachGroupKeepsTheOrderOfThePage()
    {
        Assert.Equal(
            ["b", "a", "held-b", "held-a", "dism-b", "dism-a"],
            await OrderRunAsync(
                Row("dism-b", Dism()),
                Row("held-b", Held()),
                Row("b", Ordinary("b")),
                Row("held-a", Held()),
                Row("dism-a", Dism()),
                Row("a", Ordinary("a"))));
    }

    /// <summary>
    /// §5.6: a row with only something to prove is checked after every row that deletes, a DISM row
    /// included, so a folder the last of them took is reported missing.
    /// </summary>
    [Fact]
    public async Task ARowThatOnlyProvesStaysLastAndSeesWhatEveryRowTook()
    {
        var survivor = _temp.CreateDirectory("survivor");
        var taken = _temp.CreateDirectory("taken");

        var proof = new FakeCleanupProvider("proof")
        {
            ProtectedPaths = [Protected(survivor), Protected(taken)],
        };
        var dism = Row("component-store", Dism());
        dism.AfterCleaning = () => Directory.Delete(taken);

        var results = await RunAsync(proof, dism, Row("windows-old", Held()));

        Assert.Equal(["windows-old", "component-store", "proof"], results.Select(result => result.ProviderId));
        Assert.False(results[^1].Verification!.Passed);
        Assert.True(Directory.Exists(survivor));
    }

    private static async Task<IEnumerable<string>> OrderRunAsync(params FakeCleanupProvider[] page) =>
        (await RunAsync(page)).Select(result => result.ProviderId);

    private static async Task<IReadOnlyList<CleanupResult>> RunAsync(params FakeCleanupProvider[] page)
    {
        var planner = new CleanupPlanner(page);
        var findings = await planner.PlanAllAsync();

        // In the page's order, which is the order the planner is handed the selection in.
        return await planner.ExecuteAsync([.. page.Select(row => findings.Single(finding => finding.Provider == row))]);
    }

    private static FakeCleanupProvider Row(string id, params CleanupStep[] steps) => new(id) { Steps = steps };

    private DeleteDirectoryStep Ordinary(string name) =>
        new(_temp.CreateDirectory(name), "Cache") { Estimated = new ScanSize(1, 1) };

    private DiskCleanupStep Held() => new(Path.Combine(_temp.Path, "Windows.old"), "Previous installation")
    {
        Handler = "Previous Installations",
        Volume = _temp.Path,
        Estimated = new ScanSize(4096, 4096),
        HeldWhileUpdating = true,
    };

    private static RunCommandStep PnpUtil() => new("pnputil.exe", "/delete-driver oem1.inf", "Remove a driver")
    {
        WhenCancelled = CancelledCommand.Finishes,
        Estimated = new ScanSize(1, 1),
        HeldWhileUpdating = true,
    };

    private static RunCommandStep Dism() => new("dism.exe", "/Online /Cleanup-Image /StartComponentCleanup", "Clean the store")
    {
        WhenCancelled = CancelledCommand.Finishes,
        Estimated = new ScanSize(1, 1),
        HeldWhileUpdating = true,
        ServicingCalls = Calls,
    };

    private static ProtectedPath Protected(string path) =>
        new(path, "On the keep list.", PathPresence.Present, Withheld: Withholding.OnKeepList);
}
