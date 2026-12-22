using Deguffer.App.ViewModels;
using Deguffer.Core.Configuration;
using Deguffer.Core.Exploring;
using Deguffer.Core.Exploring.History;
using Deguffer.Core.Exploring.Rendering;

namespace Deguffer.App.Tests;

/// <summary>
/// How the Explore page wires what grew since the last scan (#260): which scans are recorded and
/// compared, what the panel says, where a row leads, and what a removal in Settings does to a
/// comparison on screen. What is compared and how it is worded is Core's, and tested there.
/// </summary>
public sealed class ExploreGrowthTests : IDisposable
{
    private const string Volume = @"\\?\Volume{0b6f5c1e-3a7d-4c2b-9e10-6d2f1a4b8c33}\";

    private const long Megabyte = 1024L * 1024;

    private readonly ExploreFixture _explore = new();

    public void Dispose() => _explore.Dispose();

    /// <summary>
    /// The first scan of a drive has nothing to compare with and says so. The second is compared with
    /// it, lists the folder that grew with its growth and the one removed as removed, and colours the
    /// map by it.
    /// </summary>
    [Fact]
    public void ASecondScanOfTheDriveIsComparedWithTheFirst() => UiThread.Run(async () =>
    {
        _explore.Volumes.With(@"C:\", totalBytes: 1000 * Megabyte, freeBytes: 400 * Megabyte, volumeName: Volume);
        var page = _explore.Page();
        page.SelectedColouring = ExploreColouring.Growth;

        await _explore.ScanAsync(page, ExploreScan.Fast(Drive(("Logs", 10), ("Old", 30))));

        Assert.True(page.ShowsGrowth);
        Assert.Null(page.Growth.Comparison);
        Assert.Equal(GrowthText.NothingEarlier, page.Growth.Note);
        Assert.Empty(page.Growth.Rows);
        Assert.Single(page.Growth.UsedSpace);

        _explore.Time.Advance(TimeSpan.FromDays(7));
        var second = Drive(("Logs", 250));
        await _explore.ScanAsync(page, ExploreScan.Fast(second));

        Assert.NotNull(page.Growth.Comparison);
        Assert.Same(second, page.Growth.Comparison.Tree);
        Assert.NotEmpty(page.Growth.Since);
        Assert.False(page.Growth.HasNote);

        var logs = page.Growth.Rows.First(row => row.Path == @"C:\Logs");
        Assert.Equal("+240 MB", logs.Change);
        Assert.Equal("Logs", logs.Name);
        Assert.Equal(@"C:\", logs.Parent);

        var old = page.Growth.Rows[^1];
        Assert.Equal(@"C:\Old", old.Path);
        Assert.Equal("Removed, held 30.0 MB", old.Change);
        Assert.False(page.Growth.Opens(page.Tree, old));
        Assert.True(page.Growth.Opens(page.Tree, logs));

        Assert.Equal(2, page.Growth.UsedSpace.Count);
        Assert.Equal(60, page.Growth.UsedSpace[^1].Share, precision: 6);
        Assert.Equal(GrowthPalette.Bands.Select(band => band.Label), page.Legend.Select(band => band.Label));
    });

    /// <summary>A walk compared with a file-table scan says, in the panel, that the comparison is approximate.</summary>
    [Fact]
    public void AComparisonAcrossRoutesSaysItIsApproximate() => UiThread.Run(async () =>
    {
        _explore.Volumes.With(@"C:\", totalBytes: 1000 * Megabyte, freeBytes: 400 * Megabyte, volumeName: Volume);
        var page = _explore.Page();

        await _explore.ScanAsync(page, ExploreScan.Walked(Drive(("Logs", 10)), Core.Scanning.FallbackReason.NotElevated));
        _explore.Time.Advance(TimeSpan.FromDays(1));
        await _explore.ScanAsync(page, ExploreScan.Fast(Drive(("Logs", 20))));

        Assert.Equal(GrowthText.Approximate(GrowthApproximation.RouteChanged), page.Growth.Note);
    });

    /// <summary>A folder's scan is neither kept nor compared, and the panel says why.</summary>
    [Fact]
    public void AScanOfAFolderIsNotCompared() => UiThread.Run(async () =>
    {
        _explore.Volumes.With(@"C:\", totalBytes: 1000 * Megabyte, freeBytes: 400 * Megabyte, volumeName: Volume);
        var page = _explore.Page();
        page.Targeting.ScopeTo(@"C:\Users\testuser");

        await _explore.ScanAsync(page, ExploreScan.Fast(Drive(("Logs", 10))));

        Assert.Null(page.Growth.Comparison);
        Assert.Equal(GrowthText.NotWholeDrive, page.Growth.Note);
        Assert.Empty(_explore.History.Kept(Volume));
    });

    /// <summary>A drive Windows did not name by GUID cannot be told from another one, so its scans are not kept.</summary>
    [Fact]
    public void ADriveWithoutAVolumeNameIsNotKept() => UiThread.Run(async () =>
    {
        _explore.Volumes.With(@"C:\", totalBytes: 1000 * Megabyte, freeBytes: 400 * Megabyte);
        var page = _explore.Page();

        await _explore.ScanAsync(page, ExploreScan.Fast(Drive(("Logs", 10))));

        Assert.Equal(GrowthText.NoVolumeName, page.Growth.Note);
        Assert.Empty(_explore.History.All());
    });

    /// <summary>A row opens its folder, and the readout under the map states the shape's own change.</summary>
    [Fact]
    public void ARowOpensItsFolderAndTheReadoutStatesTheChange() => UiThread.Run(async () =>
    {
        _explore.Volumes.With(@"C:\", totalBytes: 1000 * Megabyte, freeBytes: 400 * Megabyte, volumeName: Volume);
        var page = _explore.Page();
        page.SelectedColouring = ExploreColouring.Growth;

        await _explore.ScanAsync(page, ExploreScan.Fast(Drive(("Logs", 10))));
        _explore.Time.Advance(TimeSpan.FromDays(1));
        var second = Drive(("Logs", 250));
        await _explore.ScanAsync(page, ExploreScan.Fast(second));

        var logs = page.Growth.Rows.First(row => row.Path == @"C:\Logs");
        page.ShowFolder(logs);

        Assert.Equal(logs.Node, page.CurrentNode);

        page.Hover(new ExploreHit(logs.Node, second.SizeOf(logs.Node)));

        Assert.EndsWith(", +240 MB since the last scan", page.Readout.Figures);
    });

    /// <summary>
    /// A row an earlier comparison listed opens nothing once a later comparison is on
    /// screen, though its folder is still there: it states a change that comparison does not, and the
    /// page answers only for the rows it shows (§7.1).
    /// </summary>
    [Fact]
    public void ARowOfAnEarlierComparisonOpensNothing() => UiThread.Run(async () =>
    {
        _explore.Volumes.With(@"C:\", totalBytes: 1000 * Megabyte, freeBytes: 400 * Megabyte, volumeName: Volume);
        var page = _explore.Page();
        page.SelectedColouring = ExploreColouring.Growth;

        await _explore.ScanAsync(page, ExploreScan.Fast(Drive(("Logs", 10))));
        _explore.Time.Advance(TimeSpan.FromDays(1));
        await _explore.ScanAsync(page, ExploreScan.Fast(Drive(("Logs", 250))));

        var earlier = page.Growth.Rows.First(row => row.Path == @"C:\Logs");

        _explore.Time.Advance(TimeSpan.FromDays(1));
        await _explore.ScanAsync(page, ExploreScan.Fast(Drive(("Logs", 500))));

        var root = page.CurrentNode;

        Assert.True(page.Tree!.Holds(earlier.Node));
        Assert.True(page.Growth.Opens(page.Tree, page.Growth.Rows.First(row => row.Path == @"C:\Logs")));
        Assert.False(page.Growth.Opens(page.Tree, earlier));

        page.ShowFolder(earlier);

        Assert.Equal(root, page.CurrentNode);
    });

    /// <summary>
    /// Removing the summary a comparison is against, in Settings, stops the comparison on screen: the
    /// user asked for it to be gone.
    /// </summary>
    [Fact]
    public void RemovingTheComparedSummaryStopsTheComparison() => UiThread.Run(async () =>
    {
        _explore.Volumes.With(@"C:\", totalBytes: 1000 * Megabyte, freeBytes: 400 * Megabyte, volumeName: Volume);
        var page = _explore.Page();

        await _explore.ScanAsync(page, ExploreScan.Fast(Drive(("Logs", 10))));
        _explore.Time.Advance(TimeSpan.FromDays(1));
        await _explore.ScanAsync(page, ExploreScan.Fast(Drive(("Logs", 250))));

        var redrawn = 0;
        page.ViewChanged += (_, _) => redrawn++;

        var settings = new ScanHistorySettingsViewModel(_explore.History);
        await settings.RefreshAsync(TestContext.Current.CancellationToken);
        settings.Remove(settings.Kept[^1]);

        Assert.Null(page.Growth.Comparison);
        Assert.Equal(GrowthText.NothingEarlier, page.Growth.Note);
        Assert.Empty(page.Growth.Rows);
        Assert.Single(page.Growth.UsedSpace);
        Assert.True(redrawn > 0);
        Assert.False(settings.RemoveFailed);

        settings.RemoveAll();

        Assert.True(settings.HasNoKept);
        Assert.Empty(page.Growth.UsedSpace);
    });

    /// <summary>
    /// The card forecasts from the drive's kept scans (#358): too few at first, and once three scans a
    /// week apart show used space rising, when the drive fills at that rate. Removing the kept scans
    /// in Settings takes the forecast with them.
    /// </summary>
    [Fact]
    public void TheCardForecastsWhenTheDriveFillsFromTheKeptScans() => UiThread.Run(async () =>
    {
        _explore.Volumes.With(@"C:\", totalBytes: 1000 * Megabyte, freeBytes: 400 * Megabyte, volumeName: Volume);
        var page = _explore.Page();

        async Task ScanWithUsed(long usedMegabytes)
        {
            _explore.Volumes.Without(@"C:\").With(
                @"C:\", totalBytes: 1000 * Megabyte, freeBytes: (1000 - usedMegabytes) * Megabyte, volumeName: Volume);
            await _explore.ScanAsync(page, ExploreScan.Fast(Drive(("Logs", usedMegabytes))));
        }

        await ScanWithUsed(600);

        Assert.StartsWith("Too few scans of this drive", page.Growth.Forecast, StringComparison.Ordinal);

        _explore.Time.Advance(TimeSpan.FromDays(7));
        await ScanWithUsed(700);
        _explore.Time.Advance(TimeSpan.FromDays(7));
        await ScanWithUsed(800);

        Assert.StartsWith("Used space rose about 100 MB a week over the 3 scans since ", page.Growth.Forecast, StringComparison.Ordinal);
        Assert.EndsWith(". At that rate this drive fills in about 2 weeks.", page.Growth.Forecast, StringComparison.Ordinal);

        var settings = new ScanHistorySettingsViewModel(_explore.History);
        await settings.RefreshAsync(TestContext.Current.CancellationToken);
        settings.RemoveAll();

        Assert.Empty(page.Growth.Forecast);
    });

    /// <summary>A new scan starting takes the comparison off screen, because it describes the tree being replaced.</summary>
    [Fact]
    public void AScanStartingClearsTheComparison() => UiThread.Run(async () =>
    {
        _explore.Volumes.With(@"C:\", totalBytes: 1000 * Megabyte, freeBytes: 400 * Megabyte, volumeName: Volume);
        var page = _explore.Page();

        await _explore.ScanAsync(page, ExploreScan.Fast(Drive(("Logs", 10))));
        _explore.Time.Advance(TimeSpan.FromDays(1));
        await _explore.ScanAsync(page, ExploreScan.Fast(Drive(("Logs", 250))));

        var running = page.ScanCommand.ExecuteAsync(null);

        Assert.Null(page.Growth.Comparison);
        Assert.Empty(page.Growth.Rows);

        page.ScanCancelCommand.Execute(null);
        await running;
    });

    /// <summary>A drive of top-level folders, each holding one file of the given number of megabytes.</summary>
    private static ExploreTree Drive(params (string Name, long Megabytes)[] folders)
    {
        var builder = new ExploreTreeBuilder(@"C:\");
        var first = builder.AddChildren(ExploreTreeBuilder.RootNode, [.. folders.Select(folder => ExploreFixture.Folder(folder.Name))]);

        for (var i = 0; i < folders.Length; i++)
        {
            builder.AddChildren(first + i, [ExploreFixture.File("data.bin", folders[i].Megabytes * Megabyte)]);
        }

        return builder.Build(ExploreChildOrder.BySize);
    }
}
