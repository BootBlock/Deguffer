using Deguffer.Core.Configuration;
using Deguffer.Core.Execution;
using Deguffer.Core.Providers;
using Deguffer.Testing;

namespace Deguffer.Core.Tests;

/// <summary>
/// What the temporary files row and the test browser profiles row decided at Preview about the
/// entries of a temporary folder a program is using, asked again at Clean. A preview can sit on
/// screen indefinitely, and an installer unpacking into an old entry, or a test run starting a browser
/// on an old profile, makes the preview's answer wrong in the direction that deletes.
///
/// <para>Each test plans with nothing running, starts a program the way a user would between the two
/// presses, and then cleans. Everything runs against an invented profile and Windows directory
/// through <see cref="FakeUserEnvironment"/>, <see cref="FakeSystemDirectories"/> and
/// <see cref="FakeLiveTreeInspector"/>.</para>
///
/// <para>The rest have the inspector stop answering in full between the two presses, or answer in
/// part at both. A clean that cannot read what the preview read leaves the entries standing, and one
/// that reads what the preview read removes them as planned.</para>
/// </summary>
public sealed class ScratchFolderCleanRecheckTests : IDisposable
{
    private static readonly TimeSpan Old = TimeSpan.FromDays(30);

    private readonly TempDirectory _temp = new();
    private readonly FakeUserEnvironment _environment;
    private readonly FakeSystemDirectories _system;
    private readonly FakeLiveTreeInspector _liveTrees = FakeLiveTreeInspector.NothingLive;

    public ScratchFolderCleanRecheckTests()
    {
        _environment = new FakeUserEnvironment(_temp.Path);
        _system = new FakeSystemDirectories(_temp.Path);
    }

    public void Dispose() => _temp.Dispose();

    private string UserTemp => _environment.TempPath;

    private TempDirectoryProvider TemporaryFilesRow(params ITemporaryFolderTenant[] tenants) =>
        new(
            _environment,
            new FakeProcessRunner(),
            FakeProcessInspector.NothingRunning,
            system: _system,
            liveTrees: _liveTrees,
            preferences: new FakePreferences(AppPreferences.Default),
            tenants: tenants);

    private TestBrowserProfileProvider TestProfilesRow() =>
        new(
            _environment,
            new FakeProcessRunner(),
            FakeProcessInspector.NothingRunning,
            system: _system,
            liveTrees: _liveTrees,
            preferences: new FakePreferences(AppPreferences.Default));

    /// <summary>A file in this account's temporary folder old enough for either row to offer.</summary>
    private string Abandoned(int bytes, params string[] segments) =>
        TempDirectory.Age(_temp.CreateFile(bytes, ["temp", .. segments]), Old);

    /// <summary>A profile holding one old file, with its folders aged after their contents.</summary>
    private string AbandonedProfile(string name)
    {
        Abandoned(1024, name, "Default", "Preferences");
        TempDirectory.Age(Path.Combine(UserTemp, name, "Default"), Old);
        return TempDirectory.Age(Path.Combine(UserTemp, name), Old);
    }

    /// <summary>
    /// The case §5.3 was written about, arriving after the preview. An installer starts working in an
    /// entry nothing was using when the plan was made. The clean spares that entry whole, as the
    /// preview would have, and still empties the rest of the folder around it.
    /// </summary>
    [Fact]
    public async Task AnEntryAProgramStartedWorkingInAfterThePreviewIsSpared()
    {
        var taken = _temp.CreateDirectory("temp", "setup-unpack");
        var working = Abandoned(8192, "setup-unpack", "payload.cab");
        var abandonedFile = Abandoned(1024, "abandoned.tmp");
        var abandonedFolder = Abandoned(2048, "old-build", "obj.tmp");

        var provider = TemporaryFilesRow();
        var plan = await provider.PlanAsync(ct: TestContext.Current.CancellationToken);

        Assert.Empty(Assert.Single(plan.Steps.OfType<ClearDirectoryStep>(), s => s.Path == UserTemp).Spared);

        _liveTrees.WithProgram("setup", workingDirectory: taken).PassTheReadingLimit();

        var result = await provider.ExecuteAsync(plan, ct: TestContext.Current.CancellationToken);

        Assert.True(File.Exists(working), "an entry a program started working in after the preview was emptied");
        Assert.False(File.Exists(abandonedFile), "the rest of the folder was not emptied");
        Assert.False(File.Exists(abandonedFolder), "the rest of the folder was not emptied");
        AssertProvedStanding(result, taken);
    }

    /// <summary>
    /// An entry another row offers is that row's to ask about. This row leaves it alone already, so
    /// the clean neither spares it nor asserts it survived: a run with both rows ticked removes it
    /// legitimately, and §5.6 must not read that as a failure.
    /// </summary>
    [Fact]
    public async Task AnEntryAnotherRowOwnsIsNotSparedByThisRowsQuestion()
    {
        var owned = _temp.CreateDirectory("temp", "tool-cache");
        var compiled = Abandoned(8192, "tool-cache", "compiled.bin");
        var abandonedFile = Abandoned(1024, "abandoned.tmp");

        var provider = TemporaryFilesRow(new FakeTemporaryFolderTenant("Tool cache", "tool-cache"));
        var plan = await provider.PlanAsync(ct: TestContext.Current.CancellationToken);

        _liveTrees.WithProgram("tool", workingDirectory: owned).PassTheReadingLimit();

        var result = await provider.ExecuteAsync(plan, ct: TestContext.Current.CancellationToken);

        Assert.True(File.Exists(compiled), "the temporary files row took another row's entry");
        Assert.False(File.Exists(abandonedFile));
        Assert.Equal(0, result.Steps.Sum(step => step.Spared));
        Assert.DoesNotContain(result.Verification!.Checks, c => c.Subject.Equals(owned, StringComparison.OrdinalIgnoreCase));
        Assert.True(result.Verification.Passed, result.Verification.Summary);
    }

    /// <summary>
    /// A test run starts a browser on a profile nothing was using when the plan was made. The browser
    /// names its profile only on its command line, and the clean asks the same question the plan did,
    /// so that profile stays whole. A profile nothing started with still goes.
    /// </summary>
    [Fact]
    public async Task AProfileABrowserWasStartedWithAfterThePreviewIsNotRemoved()
    {
        var live = AbandonedProfile("playwright_chromiumdev_profile-a1B2c3");
        var abandoned = AbandonedProfile("puppeteer_dev_chrome_profile-g7H8i9");

        var provider = TestProfilesRow();
        var plan = await provider.PlanAsync(ct: TestContext.Current.CancellationToken);

        Assert.Contains(live, plan.TargetedPaths, StringComparer.OrdinalIgnoreCase);
        Assert.Contains(abandoned, plan.TargetedPaths, StringComparer.OrdinalIgnoreCase);

        _liveTrees.WithProgram("chrome-headless-shell", arguments: [live]).PassTheReadingLimit();

        var result = await provider.ExecuteAsync(plan, ct: TestContext.Current.CancellationToken);

        Assert.True(
            File.Exists(Path.Combine(live, "Default", "Preferences")),
            "a profile a browser was started with after the preview was removed");
        Assert.False(Directory.Exists(abandoned), "a profile nothing was using was kept");
        Assert.Contains(result.Steps, step => step.Message == "Nothing was removed: chrome-headless-shell was started with it.");
        AssertProvedStanding(result, live);
    }

    /// <summary>
    /// A preview that read every program, followed by a clean that cannot. No entry can be spared on
    /// an answer that names none, so the folder is left as it was, and the step says why. The age floor
    /// alone is not enough, because the user can set it to nothing.
    /// </summary>
    [Fact]
    public async Task AFolderIsLeftAloneWhenTheCleanCannotReadWhatThePreviewRead()
    {
        var abandonedFile = Abandoned(1024, "abandoned.tmp");
        var abandonedFolder = Abandoned(2048, "old-build", "obj.tmp");

        var provider = TemporaryFilesRow();
        var plan = await provider.PlanAsync(ct: TestContext.Current.CancellationToken);

        Assert.Empty(Assert.Single(plan.Steps.OfType<ClearDirectoryStep>(), s => s.Path == UserTemp).Spared);

        _liveTrees.CannotTellFromNow().PassTheReadingLimit();

        var result = await provider.ExecuteAsync(plan, ct: TestContext.Current.CancellationToken);

        Assert.True(File.Exists(abandonedFile), "a temporary folder was emptied on an answer the preview never gave");
        Assert.True(File.Exists(abandonedFolder), "a temporary folder was emptied on an answer the preview never gave");
        Assert.Contains(
            result.Steps,
            step => step.Message == "Nothing was removed: Deguffer could not tell whether a running program is using this.");

        // Twice: once as the folder the plan empties in place, and once as the step the clean held back.
        var checks = result.Verification!.Checks
            .Where(c => c.Subject.Equals(UserTemp, StringComparison.OrdinalIgnoreCase))
            .ToList();

        Assert.Equal(2, checks.Count);
        Assert.All(checks, check => Assert.Equal(VerificationOutcome.Survived, check.Outcome));
        Assert.True(result.Verification.Passed, result.Verification.Summary);
    }

    /// <summary>
    /// The preview keeps the clean's rule: a partial answer is not permission there either. A plan
    /// made on one does not offer the folder, so the run that follows it leaves every entry standing.
    /// </summary>
    [Fact]
    public async Task AFolderIsNotOfferedOnAPartialAnswerAndKeepsItsEntriesThroughTheRun()
    {
        var abandonedFile = Abandoned(1024, "abandoned.tmp");

        _liveTrees.CannotTellFromNow();

        var provider = TemporaryFilesRow();
        var plan = await provider.PlanAsync(ct: TestContext.Current.CancellationToken);

        Assert.DoesNotContain(plan.Steps.OfType<ClearDirectoryStep>(), s => s.Path == UserTemp);

        var result = await provider.ExecuteAsync(plan, ct: TestContext.Current.CancellationToken);

        Assert.True(File.Exists(abandonedFile), "an entry of a folder nothing could check was removed");
        AssertProvedStanding(result, UserTemp);
    }

    /// <summary>
    /// The same for a test browser's profile, which is removed on its own rather than spared inside a
    /// folder emptied in place.
    /// </summary>
    [Fact]
    public async Task AProfileIsNotRemovedWhenTheCleanCannotReadWhatThePreviewRead()
    {
        var profile = AbandonedProfile("playwright_chromiumdev_profile-a1B2c3");

        var provider = TestProfilesRow();
        var plan = await provider.PlanAsync(ct: TestContext.Current.CancellationToken);

        Assert.Contains(profile, plan.TargetedPaths, StringComparer.OrdinalIgnoreCase);

        _liveTrees.CannotTellFromNow().PassTheReadingLimit();

        var result = await provider.ExecuteAsync(plan, ct: TestContext.Current.CancellationToken);

        Assert.True(
            File.Exists(Path.Combine(profile, "Default", "Preferences")),
            "a profile was removed on an answer the preview never gave");
        Assert.Contains(
            result.Steps,
            step => step.Message == "Nothing was removed: Deguffer could not tell whether a running program is using this.");
        AssertProvedStanding(result, profile);
    }

    /// <summary>
    /// The same for a test browser's profile: a plan made on a partial answer does not offer it, and
    /// the run that follows leaves it standing.
    /// </summary>
    [Fact]
    public async Task AProfileIsNotOfferedOnAPartialAnswerAndSurvivesTheRun()
    {
        var profile = AbandonedProfile("playwright_chromiumdev_profile-a1B2c3");

        _liveTrees.CannotTellFromNow();

        var provider = TestProfilesRow();
        var plan = await provider.PlanAsync(ct: TestContext.Current.CancellationToken);

        Assert.DoesNotContain(profile, plan.TargetedPaths, StringComparer.OrdinalIgnoreCase);

        var result = await provider.ExecuteAsync(plan, ct: TestContext.Current.CancellationToken);

        Assert.True(Directory.Exists(profile), "a profile nothing could check was removed");
        Assert.True(result.Verification!.Passed, result.Verification.Summary);
    }

    private static void AssertProvedStanding(CleanupResult result, string path)
    {
        var check = Assert.Single(result.Verification!.Checks, c => c.Subject.Equals(path, StringComparison.OrdinalIgnoreCase));

        Assert.Equal(VerificationOutcome.Survived, check.Outcome);
        Assert.True(result.Verification.Passed, result.Verification.Summary);
    }
}
