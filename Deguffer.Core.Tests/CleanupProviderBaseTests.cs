using Deguffer.Core.Execution;
using Deguffer.Core.Providers;
using Deguffer.Core.Safety;
using Deguffer.Testing;

namespace Deguffer.Core.Tests;

/// <summary>
/// The shared parts of a provider, driven through <see cref="GradleCacheProvider"/> because it is
/// the reference §5.2 case rather than because the rules here are Gradle's.
///
/// Child enumeration used to be copied into each provider that classifies children, and the
/// reparse-point skip inside it — the difference between deleting a cache and deleting whatever a
/// junction points at — was carried by every copy and tested by none.
/// <see cref="DirectoryRemoverTests.DeletesALinkWithoutFollowingItIntoTheTargetTree"/> covers
/// the removal end. This covers the planning end, where a link wearing a recognised name must
/// never become a target in the first place.
/// </summary>
public sealed class CleanupProviderBaseTests : IDisposable
{
    private readonly TempDirectory _temp = new();
    private readonly FakeUserEnvironment _environment;

    public CleanupProviderBaseTests() => _environment = new FakeUserEnvironment(_temp.Path);

    public void Dispose() => _temp.Dispose();

    [Theory]
    [MemberData(nameof(DirectoryLink.Kinds), MemberType = typeof(DirectoryLink))]
    public async Task ALinkWearingARecognisedNameIsNeverATarget(DirectoryLinkKind kind)
    {
        var root = Path.Combine(_environment.UserProfile, ".gradle");
        Directory.CreateDirectory(root);

        var outside = Path.Combine(_temp.Path, "precious");
        Directory.CreateDirectory(outside);
        var bystander = Path.Combine(outside, "irreplaceable.bin");
        File.WriteAllBytes(bystander, new byte[4096]);

        // "caches" is a name the provider recognises. The reparse point is the only thing standing
        // between this plan and a deletion that escapes the profile entirely.
        var link = Path.Combine(root, "caches");
        DirectoryLink.Create(kind, link, outside);

        var provider = new GradleCacheProvider(_environment, new FakeProcessRunner(), FakeProcessInspector.NothingRunning);
        var plan = await provider.PlanAsync(ct: TestContext.Current.CancellationToken);

        Assert.Empty(plan.TargetedPaths);

        await provider.ExecuteAsync(plan, ct: TestContext.Current.CancellationToken);

        Assert.True(Directory.Exists(outside), "planning followed a link out of the tool root");
        Assert.True(File.Exists(bystander), "a file outside the tool root was destroyed");

        // Skipping it silently would leave a plan that disagrees with the folder the user can see:
        // a child named 'caches' is there, and nothing said why it was not offered.
        Assert.Contains(plan.Notes, n =>
            n.Message.Contains("caches", StringComparison.Ordinal) &&
            n.Message.Contains("link", StringComparison.Ordinal));
    }

    /// <summary>
    /// A step carries the Outlook mail stores its own measurement left out, for every provider, because
    /// the pairing of a target with what was measured inside it happens once, here, rather than per
    /// provider. Its figure already excludes them.
    /// </summary>
    [Fact]
    public async Task AStepCarriesTheOutlookDataFilesItsMeasurementLeftOut()
    {
        var caches = Path.Combine(_environment.UserProfile, ".gradle", "caches");
        Directory.CreateDirectory(Path.Combine(caches, "saved"));
        var archive = Path.Combine(caches, "saved", "archive.pst");
        File.WriteAllBytes(archive, new byte[1_000_000]);
        File.WriteAllBytes(Path.Combine(caches, "modules.bin"), new byte[4096]);

        var provider = new GradleCacheProvider(_environment, new FakeProcessRunner(), FakeProcessInspector.NothingRunning);
        var plan = await provider.PlanAsync(ct: TestContext.Current.CancellationToken);

        var step = Assert.Single(plan.Steps.OfType<DeleteStep>(), s => s.Path.Equals(caches, StringComparison.OrdinalIgnoreCase));

        Assert.Equal([archive], step.MailStores);
        Assert.Equal(4096, step.EstimatedBytes);
    }

    /// <summary>
    /// §9's store becomes a protection on every provider's plan, stamped where the guard is, so the
    /// run proves it survived. Both halves of §5.6: a clean leaves it and passes, and a store that
    /// went anyway fails the run — which is what an over-broad removal would look like.
    /// </summary>
    [Fact]
    public async Task EveryPlanProtectsTheStoresItFoundAndARunThatLostOneFailsVerification()
    {
        var caches = Path.Combine(_environment.UserProfile, ".gradle", "caches");
        Directory.CreateDirectory(Path.Combine(caches, "saved"));
        var archive = Path.Combine(caches, "saved", "archive.pst");
        File.WriteAllBytes(archive, new byte[4096]);
        File.WriteAllBytes(Path.Combine(caches, "modules.bin"), new byte[4096]);

        var provider = new GradleCacheProvider(_environment, new FakeProcessRunner(), FakeProcessInspector.NothingRunning);
        var plan = await provider.PlanAsync(ct: TestContext.Current.CancellationToken);

        var protection = Assert.Single(plan.ProtectedPaths, p => p.Withheld == Withholding.MailStore);
        Assert.Equal(archive, protection.Path);
        Assert.True(plan.HoldsMailStores);

        var result = await provider.ExecuteAsync(plan, ct: TestContext.Current.CancellationToken);

        Assert.True(File.Exists(archive), "an Outlook data file was deleted");
        Assert.True(result.Verification!.Passed);

        // The same promise, broken from outside the removal: the check has to see it.
        File.Delete(archive);
        var verification = await provider.VerifyAsync(plan, ct: TestContext.Current.CancellationToken);

        Assert.Contains(verification.Failures, f => f.Subject.Equals(archive, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// A tool's own command cannot be told to leave one file, so a store inside its cache withholds
    /// it — and no provider has to remember to say so. The stores a plan's measurements met are
    /// collected here, beside the guard, and given to every command whose reach holds them.
    /// </summary>
    [Fact]
    public async Task AToolsOwnCommandIsWithheldWhenItsCacheHoldsAStore()
    {
        var cache = Path.Combine(_environment.LocalAppData, "npm-cache");
        Directory.CreateDirectory(Path.Combine(cache, "_cacache", "content-v2"));
        File.WriteAllBytes(Path.Combine(cache, "_cacache", "content-v2", "blob"), new byte[4096]);
        var archive = Path.Combine(cache, "_cacache", "archive.pst");
        File.WriteAllBytes(archive, new byte[4096]);

        _environment.WithExecutable("npm");
        var runner = new FakeProcessRunner().Responding(Npm, "config get cache", cache);
        var provider = new NpmCacheProvider(_environment, runner, FakeProcessInspector.NothingRunning);

        var plan = await provider.PlanAsync(ct: TestContext.Current.CancellationToken);

        Assert.DoesNotContain(plan.Steps, s => s is RunCommandStep);
        Assert.Contains(plan.ProtectedPaths, p => p.Path.Equals(archive, StringComparison.OrdinalIgnoreCase)
            && p.Withheld == Withholding.MailStore);
        Assert.Contains(plan.Notes, n => n.Message.Contains("archive.pst", StringComparison.Ordinal));

        await provider.ExecuteAsync(plan, ct: TestContext.Current.CancellationToken);

        Assert.DoesNotContain(runner.Invocations, i => i.Arguments.Contains("cache clean", StringComparison.Ordinal));
        Assert.True(File.Exists(archive));
    }

    /// <summary>
    /// The guard is stamped onto whatever a provider hands back, rather than by each provider.
    ///
    /// There are fifty places a provider constructs a plan, and a plan that reached the executor
    /// without <see cref="CleanupPlan.Keep"/> would be carried out as though no guard existed. That
    /// is a deletion the preview said would not happen, so it must not be something a new provider
    /// can forget.
    /// </summary>
    [Fact]
    public async Task EveryPlanCarriesTheGuardItWasBuiltUnder()
    {
        var caches = Path.Combine(_environment.UserProfile, ".gradle", "caches");
        Directory.CreateDirectory(caches);
        TempDirectory.Age(_temp.CreateFile(4096, ".gradle", "caches", "a.bin"), TimeSpan.FromDays(30));

        var keep = MinimumAge.WithinHours(8, DateTime.UtcNow);
        var plan = await Provider().PlanAsync(keep, ct: TestContext.Current.CancellationToken);

        Assert.Equal(keep, plan.Keep);
        Assert.Contains(plan.Notes, n => n.Message.Contains("8 hours", StringComparison.Ordinal));

        // And an unguarded plan says nothing about a setting the user did not turn on.
        var unguarded = await Provider().PlanAsync(ct: TestContext.Current.CancellationToken);

        Assert.False(unguarded.Keep.IsOn);
        Assert.DoesNotContain(unguarded.Notes, n => n.Message.Contains("hours", StringComparison.Ordinal));
    }

    /// <summary>
    /// §5.1 keeps a tool's own eviction command as the preferred route, and that command decides for
    /// itself what it removes — so the guard does not reach it. The alternative is to stop using the
    /// command, which would replace the tool's knowledge of its own cache with ours: NuGet's own
    /// clear reached two locations that were not under <c>.nuget</c> at all.
    ///
    /// <para>Saying so is then the whole of what can be done, and it has to be a warning rather than
    /// a remark. A guard whose gap is unstated is worse than no guard.</para>
    /// </summary>
    [Fact]
    public async Task WarnsThatAToolsOwnCleanIsNotCoveredByTheGuard()
    {
        var cache = Path.Combine(_environment.LocalAppData, "npm-cache");
        Directory.CreateDirectory(Path.Combine(cache, "_cacache", "content-v2"));
        File.WriteAllBytes(Path.Combine(cache, "_cacache", "content-v2", "blob"), new byte[4096]);

        _environment.WithExecutable("npm");
        var runner = new FakeProcessRunner().Responding(Npm, "config get cache", cache);
        var provider = new NpmCacheProvider(_environment, runner, FakeProcessInspector.NothingRunning);
        var plan = await provider.PlanAsync(MinimumAge.WithinHours(8, DateTime.UtcNow), ct: TestContext.Current.CancellationToken);

        Assert.Contains(plan.Steps, s => s is RunCommandStep);
        Assert.Contains(plan.Notes, n =>
            n.Severity == PlanNoteSeverity.Warning &&
            n.Message.Contains("its own tool", StringComparison.Ordinal));
    }

    /// <summary>
    /// What Windows refused a clean is left out of the next preview for every provider, not only
    /// the temporary folder where issue #117 was found. It is stamped here, beside the guard, for the
    /// reason the guard is: no provider held the defect, and none may forget the fix.
    ///
    /// <para>Driven through a whole-directory deletion rather than a clear, so the seam is shown
    /// reaching a step kind the temporary folder never plans. The refused entry is the one under the
    /// cache, and the rest of the cache is still offered.</para>
    /// </summary>
    [Fact]
    public async Task EveryProviderLeavesOutWhatWindowsStillRefusedItsLastClean()
    {
        var caches = Path.Combine(_environment.UserProfile, ".gradle", "caches");
        var held = Path.Combine(caches, "modules-2", "files-2.1", "held.jar");
        Directory.CreateDirectory(Path.GetDirectoryName(held)!);
        File.WriteAllBytes(held, new byte[4096]);

        var provider = Provider();
        var first = await provider.PlanAsync(ct: TestContext.Current.CancellationToken);
        var step = Assert.Single(first.Steps.OfType<DeleteDirectoryStep>(), s => s.Path == caches);

        using (new FileStream(held, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            var result = await provider.ExecuteAsync(first, ct: TestContext.Current.CancellationToken);

            Assert.Equal(new RefusalTally(1, 4096), result.Refused.InUse);
            Assert.True(File.Exists(held));

            File.WriteAllBytes(Path.Combine(caches, "arrived-since.bin"), new byte[1024]);

            var next = await provider.PlanAsync(ct: TestContext.Current.CancellationToken);
            var again = Assert.Single(next.Steps.OfType<DeleteDirectoryStep>(), s => s.Path == step.Path);

            Assert.Equal(1024, again.EstimatedBytes);
            Assert.Equal(new RefusalTally(1, 4096), again.Refused.InUse);
        }
    }

    private GradleCacheProvider Provider() =>
        new(_environment, new FakeProcessRunner(), FakeProcessInspector.NothingRunning);

    /// <summary>The npm the fake environment resolves, which the npm-driven cases answer for.</summary>
    private string Npm => _environment.FindExecutable("npm")!;

    /// <summary>
    /// A §5.1 command step's estimate is never guard-filtered, however the guard is set.
    ///
    /// <para>The step is cleared by the tool's own command, which decides for itself what it
    /// removes — the plan says so in as many words. A figure that withheld recent files would then
    /// describe a deletion nobody is going to perform, and it is also the figure
    /// <see cref="PlanExecutor"/> subtracts an unguarded after-measure from to report what the
    /// command reclaimed. Guarded, that subtraction mixes two bases: it reports short, and where the
    /// command frees less than was withheld it goes negative and tells the user the cache grew.</para>
    /// </summary>
    [Fact]
    public async Task MeasuresACommandStepAgainstTheWholeCacheHoweverTheGuardIsSet()
    {
        var content = Path.Combine(_environment.LocalAppData, "npm-cache", "_cacache", "content-v2");
        Directory.CreateDirectory(content);

        var stale = Path.Combine(content, "stale");
        File.WriteAllBytes(stale, new byte[4096]);
        TempDirectory.Age(stale, TimeSpan.FromDays(30));

        File.WriteAllBytes(Path.Combine(content, "written-just-now"), new byte[1024]);

        var cache = Path.Combine(_environment.LocalAppData, "npm-cache");

        _environment.WithExecutable("npm");
        var runner = new FakeProcessRunner().Responding(Npm, "config get cache", cache);
        var provider = new NpmCacheProvider(_environment, runner, FakeProcessInspector.NothingRunning);

        var unguarded = await provider.PlanAsync(ct: TestContext.Current.CancellationToken);
        var guarded = await provider.PlanAsync(MinimumAge.WithinHours(8, DateTime.UtcNow), ct: TestContext.Current.CancellationToken);

        Assert.Equal(5120, unguarded.EstimatedBytes);
        Assert.Equal(unguarded.EstimatedBytes, guarded.EstimatedBytes);
    }

    /// <summary>
    /// A plan with no steps has no sizes, so the note that qualifies them says nothing true about
    /// it. Every plan comes through the same stamp, including the empty one a provider returns for a
    /// toolchain that is not installed — which on an ordinary machine is most of the rows.
    /// </summary>
    [Fact]
    public async Task SaysNothingAboutTheGuardOnAPlanWithNoSizesToQualify()
    {
        var provider = new GradleCacheProvider(
            _environment, new FakeProcessRunner(), FakeProcessInspector.NothingRunning);

        var plan = await provider.PlanAsync(MinimumAge.WithinHours(8, DateTime.UtcNow), ct: TestContext.Current.CancellationToken);

        Assert.True(plan.IsEmpty);
        Assert.DoesNotContain(plan.Notes, n => n.Message.Contains("8 hours", StringComparison.Ordinal));

        // The guard is still on the plan: nothing about an empty plan makes it untrue, and the
        // stamp is what the executor reads.
        Assert.True(plan.Keep.IsOn);
    }

    /// <summary>
    /// The plan carries which kind of zero a row has, so the shell never has to guess from the
    /// setting. Deriving it from the guard being on puts "nothing old enough" on every empty row.
    /// </summary>
    [Fact]
    public async Task SaysWhetherAZeroRowIsEmptyOrWhollyTooRecent()
    {
        var caches = Path.Combine(_environment.UserProfile, ".gradle", "caches");
        Directory.CreateDirectory(caches);
        File.WriteAllBytes(Path.Combine(caches, "written-just-now.bin"), new byte[4096]);

        var guard = MinimumAge.WithinHours(8, DateTime.UtcNow);
        var wholesaleRecent = await Provider().PlanAsync(guard, ct: TestContext.Current.CancellationToken);

        Assert.Equal(0, wholesaleRecent.EstimatedBytes);
        Assert.True(wholesaleRecent.HasRecentContentHeldBack);

        // The same provider with an empty cache measures the same zero and claims nothing.
        File.Delete(Path.Combine(caches, "written-just-now.bin"));
        var genuinelyEmpty = await Provider().PlanAsync(guard, ct: TestContext.Current.CancellationToken);

        Assert.Equal(0, genuinelyEmpty.EstimatedBytes);
        Assert.False(genuinelyEmpty.HasRecentContentHeldBack);
    }
}
