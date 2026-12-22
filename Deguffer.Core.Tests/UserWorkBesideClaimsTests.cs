using Deguffer.Core.Configuration;
using Deguffer.Core.Execution;
using Deguffer.Core.Providers;
using Deguffer.Testing;

namespace Deguffer.Core.Tests;

/// <summary>
/// A claim may wait on a tool, and the search of the temporary folders for unsaved work needs nothing
/// from it, so the row's plan runs the two side by side.
/// </summary>
public sealed class UserWorkBesideClaimsTests : IDisposable
{
    private const string UnsavedSketch = ".arduinoIDE-unsaved2022615-21100-iahybb.yyvh";

    private readonly TempDirectory _temp = new();
    private readonly FakeUserEnvironment _environment;

    public UserWorkBesideClaimsTests() => _environment = new FakeUserEnvironment(_temp.Path);

    public void Dispose() => _temp.Dispose();

    /// <summary>
    /// Whichever of the two begins first is held until the other has begun, so a plan that finishes one
    /// before it starts the other never has both under way. Each answer still reaches the plan: the
    /// sketch is kept as unsaved work, and the claimed entry is left to its own row.
    /// </summary>
    [Fact]
    public async Task ThePlanSearchesForUnsavedWorkWhileAClaimIsStillUnderWay()
    {
        var sketch = _temp.CreateDirectory("temp", UnsavedSketch);
        var claimed = _temp.CreateDirectory("temp", "tool-cache");
        var overlap = new HeldOverlap();

        var provider = new TempDirectoryProvider(
            _environment,
            new FakeProcessRunner(),
            FakeProcessInspector.NothingRunning,
            system: new FakeSystemDirectories(_temp.Path),
            liveTrees: FakeLiveTreeInspector.NothingLive,
            preferences: new FakePreferences(AppPreferences.Default),
            tenants: [new HeldTenant(overlap, new FakeTemporaryFolderTenant("Tool cache", "tool-cache"))],
            volumes: new FakeVolumeInventory())
        {
            FindUserWork = folders =>
            {
                overlap.Begin();
                var found = TemporaryUserWork.InEach(folders);
                overlap.End();
                return found;
            },
        };

        var plan = await provider.PlanAsync(ct: TestContext.Current.CancellationToken);

        Assert.Equal(2, overlap.MostAtOnce);
        var step = Assert.Single(plan.Steps.OfType<ClearDirectoryStep>(), s => s.Path == _environment.TempPath);
        Assert.Equal([sketch], step.UserWork);
        Assert.Equal([claimed], step.OwnedElsewhere);
    }

    /// <summary>A tenant whose claim is counted as under way from its start to its answer.</summary>
    private sealed class HeldTenant(HeldOverlap overlap, FakeTemporaryFolderTenant inner) : ITemporaryFolderTenant
    {
        public string Name => inner.Name;

        public void InvalidateCaches() => inner.InvalidateCaches();

        public async Task<IReadOnlyList<string>> ClaimedEntriesAsync(IReadOnlyList<string> folders, CancellationToken ct = default)
        {
            overlap.Begin();
            var claimed = await inner.ClaimedEntriesAsync(folders, ct);
            overlap.End();
            return claimed;
        }
    }
}
