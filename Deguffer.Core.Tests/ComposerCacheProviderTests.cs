using Deguffer.Core.Execution;
using Deguffer.Core.Exploring.Acting;
using Deguffer.Core.Providers;
using Deguffer.Core.Safety;
using Deguffer.Testing;

namespace Deguffer.Core.Tests;

/// <summary>
/// §5.1 with a command that empties every folder its settings name. The replies are Composer 2.4.4's
/// as observed: one value per setting on stdout, with forward slashes.
/// </summary>
public sealed class ComposerCacheProviderTests : IDisposable
{
    private readonly TempDirectory _temp = new();
    private readonly FakeUserEnvironment _environment;
    private readonly FakeSystemDirectories _system;

    public ComposerCacheProviderTests()
    {
        _environment = new FakeUserEnvironment(_temp.Path);
        _system = new FakeSystemDirectories(Path.Combine(_temp.Path, "system"));
    }

    public void Dispose() => _temp.Dispose();

    private string Composer => _environment.FindExecutable("composer")!;

    private string Home => Path.Combine(_environment.RoamingAppData, "Composer");

    private string Cache => Path.Combine(_environment.LocalAppData, "Composer");

    private string WorkingDirectory => Path.Combine(_environment.LocalAppData, "Deguffer", "tool-working-directory");

    private ComposerCacheProvider CreateProvider(FakeProcessRunner runner) =>
        new(_environment, runner, FakeProcessInspector.NothingRunning, system: _system);

    /// <summary>
    /// Composer installed, answering each setting as <paramref name="overrides"/> says and otherwise as
    /// its defaults do, and emptying every cache folder when asked to clear, as <c>Cache::clear</c> does.
    /// </summary>
    private FakeProcessRunner ComposerAnswering(Dictionary<string, string>? overrides = null, int failing = -1)
    {
        _environment.WithExecutable("composer");

        var settings = new Dictionary<string, string>
        {
            ["home"] = Home,
            ["data-dir"] = Home,
            ["cache-dir"] = Cache,
            ["cache-files-dir"] = Path.Combine(Cache, "files"),
            ["cache-repo-dir"] = Path.Combine(Cache, "repo"),
            ["cache-vcs-dir"] = Path.Combine(Cache, "vcs"),
            ["cache-read-only"] = string.Empty,
        };

        foreach (var (key, value) in overrides ?? [])
        {
            settings[key] = value;
        }

        var asked = 0;

        return new FakeProcessRunner().Replying(Composer, arguments =>
        {
            if (arguments == $"clear-cache --no-interaction --working-dir \"{WorkingDirectory}\"")
            {
                foreach (var entry in new DirectoryInfo(Cache).EnumerateFileSystemInfos())
                {
                    if (entry is DirectoryInfo folder)
                    {
                        folder.Delete(recursive: true);
                    }
                    else
                    {
                        entry.Delete();
                    }
                }

                return new CommandOutcome(0, string.Empty, "Clearing cache (cache-dir): ...\nAll caches cleared.\n");
            }

            var prefix = $"config --global --absolute --no-interaction --working-dir \"{WorkingDirectory}\" ";
            Assert.StartsWith(prefix, arguments, StringComparison.Ordinal);

            var key = arguments[prefix.Length..];

            return asked++ == failing
                ? new CommandOutcome(1, string.Empty, "[RuntimeException] failed")
                : new CommandOutcome(0, settings[key].Replace('\\', '/') + "\n", string.Empty);
        });
    }

    private void PopulateCache()
    {
        _temp.CreateFile(4096, Path.GetRelativePath(_temp.Path, Path.Combine(Cache, "files", "vendor", "package", "abc.zip")));
        _temp.CreateFile(1024, Path.GetRelativePath(_temp.Path, Path.Combine(Cache, "repo", "https---repo.packagist.org", "packages.json")));
        File.WriteAllText(Path.Combine(Cache, ".htaccess"), "Deny from all");
        Directory.CreateDirectory(Home);
        File.WriteAllText(Path.Combine(Home, "auth.json"), "{\"github-oauth\": {\"github.com\": \"<YOUR_TOKEN>\"}}");
        File.WriteAllText(Path.Combine(Home, "config.json"), "{}");
    }

    [Fact]
    public async Task ReportsNotPresentWhenComposerIsNotInstalled()
    {
        var provider = CreateProvider(new FakeProcessRunner());

        Assert.False(await provider.IsPresentAsync(TestContext.Current.CancellationToken));
        Assert.True((await provider.PlanAsync(ct: TestContext.Current.CancellationToken)).IsEmpty);
    }

    /// <summary>#450: Composer is asked for every setting as the pass begins, and the plan awaits those answers.</summary>
    [Fact]
    public async Task AsksComposerForItsSettingsAsThePassBegins()
    {
        PopulateCache();
        var runner = ComposerAnswering();

        await EarlyStartProof.StartsBeforeItPlansAsync(
            CreateProvider(runner),
            runner,
            "\" home",
            "\" data-dir",
            "\" cache-dir",
            "cache-files-dir",
            "cache-repo-dir",
            "cache-vcs-dir",
            "cache-read-only");
    }

    [Fact]
    public async Task StartsNothingAsThePassBeginsWhenComposerIsNotInstalled()
    {
        var runner = new FakeProcessRunner();

        await EarlyStartProof.StartsNothingAsync(CreateProvider(runner), runner);
    }

    /// <summary>The plan refuses a <c>COMPOSER</c> project before it asks, so the pass asks nothing either.</summary>
    [Fact]
    public async Task StartsNothingAsThePassBeginsWhereComposerNamesAProject()
    {
        _environment.WithToolEnvironmentVariable("COMPOSER", @"C:\Users\testuser\Projects\app\composer.json");
        var runner = ComposerAnswering();

        await EarlyStartProof.StartsNothingAsync(CreateProvider(runner), runner);
    }

    [Fact]
    public async Task PlansComposersClearCacheFromDeguffersOwnFolder()
    {
        PopulateCache();
        var runner = ComposerAnswering();

        var plan = await CreateProvider(runner).PlanAsync(ct: TestContext.Current.CancellationToken);

        Assert.Empty(plan.TargetedPaths);
        var command = Assert.IsType<RunCommandStep>(Assert.Single(plan.Steps));
        Assert.Equal(Composer, command.FileName);
        Assert.Equal($"clear-cache --no-interaction --working-dir \"{WorkingDirectory}\"", command.Arguments);
        Assert.Equal([Cache], command.MeasuredPaths);
        Assert.True(command.EstimatedBytes >= 5120);
        Assert.Equal(CancelledCommand.Finishes, command.WhenCancelled);
        Assert.All(runner.Invocations, call => Assert.Contains($"--working-dir \"{WorkingDirectory}\"", call.Arguments, StringComparison.Ordinal));
    }

    [Fact]
    public async Task OffersNothingWhereComposerDoesNotAnswerEverySetting()
    {
        PopulateCache();

        for (var failing = 0; failing < 7; failing++)
        {
            var plan = await CreateProvider(ComposerAnswering(failing: failing)).PlanAsync(ct: TestContext.Current.CancellationToken);

            Assert.True(plan.WasNotExamined, $"Query {failing} failed and the plan was examined anyway.");
            Assert.Empty(plan.Steps);
        }
    }

    /// <summary>
    /// clear-cache empties every folder a cache setting names. One moved outside the cache folder could
    /// hold anything, and the command cannot be told to leave it.
    /// </summary>
    [Theory]
    [InlineData("cache-files-dir")]
    [InlineData("cache-repo-dir")]
    [InlineData("cache-vcs-dir")]
    public async Task LeavesTheCacheAloneWhereASettingSendsTheClearOutsideIt(string setting)
    {
        PopulateCache();
        var elsewhere = _temp.CreateDirectory("Projects");
        var runner = ComposerAnswering(new() { [setting] = elsewhere });

        var plan = await CreateProvider(runner).PlanAsync(ct: TestContext.Current.CancellationToken);

        Assert.Empty(plan.Steps);
        Assert.Contains(plan.Notes, n => n.Message.Contains(setting, StringComparison.Ordinal));
    }

    [Fact]
    public async Task ReadsADisabledSettingAsOneTheClearSkips()
    {
        PopulateCache();

        var plan = await CreateProvider(ComposerAnswering(new() { ["cache-vcs-dir"] = "nul" })).PlanAsync(ct: TestContext.Current.CancellationToken);

        Assert.IsType<RunCommandStep>(Assert.Single(plan.Steps));
    }

    [Fact]
    public async Task OffersNothingWhereTheCacheIsTurnedOff()
    {
        var plan = await CreateProvider(ComposerAnswering(new() { ["cache-dir"] = "nul" })).PlanAsync(ct: TestContext.Current.CancellationToken);

        Assert.True(plan.IsEmpty);
        Assert.Empty(plan.Steps);
        Assert.Contains(plan.Notes, n => n.Message.Contains("turned off", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("1")]
    [InlineData("true")]
    public async Task OffersNothingWhereTheCacheIsReadOnly(string answer)
    {
        PopulateCache();

        var plan = await CreateProvider(ComposerAnswering(new() { ["cache-read-only"] = answer })).PlanAsync(ct: TestContext.Current.CancellationToken);

        Assert.Empty(plan.Steps);
    }

    /// <summary>The cache set to Composer's home would have clear-cache empty auth.json with it.</summary>
    [Fact]
    public async Task LeavesACacheThatHoldsComposersHomeAlone()
    {
        PopulateCache();
        var runner = ComposerAnswering(new()
        {
            ["home"] = Path.Combine(Cache, "home"),
            ["data-dir"] = Path.Combine(Cache, "home"),
        });

        var plan = await CreateProvider(runner).PlanAsync(ct: TestContext.Current.CancellationToken);

        Assert.Empty(plan.Steps);
        Assert.Contains(plan.Notes, n => n.Message.Contains("credentials", StringComparison.Ordinal));
    }

    /// <summary>
    /// A cache that is the account's temporary folder holds what other rows remove. It holds only
    /// Composer's own folders here, so nothing but the folder check can decline it.
    /// </summary>
    [Fact]
    public async Task LeavesACacheThatIsATemporaryFolderAlone()
    {
        var temp = Path.Combine(_environment.LocalAppData, "Temp");
        PopulateCache();
        Directory.Move(Cache, temp);
        var runner = ComposerAnswering(new()
        {
            ["cache-dir"] = temp,
            ["cache-files-dir"] = Path.Combine(temp, "files"),
            ["cache-repo-dir"] = Path.Combine(temp, "repo"),
            ["cache-vcs-dir"] = Path.Combine(temp, "vcs"),
        });

        var plan = await CreateProvider(runner).PlanAsync(ct: TestContext.Current.CancellationToken);

        Assert.Empty(plan.Steps);
        Assert.Contains(plan.Notes, n => n.Message.Contains("temporary", StringComparison.Ordinal));
    }

    /// <summary>
    /// Composer's clear-cache takes the cache settings of the project COMPOSER names, which no global
    /// setting shows, so the clear is not offered at all.
    /// </summary>
    [Fact]
    public async Task LeavesTheCacheAloneWhereComposerNamesAProject()
    {
        PopulateCache();

        // Only in the block Deguffer started with: the machine has since dropped it, and the clear
        // would still inherit it.
        _environment.WithToolEnvironmentVariable("COMPOSER", @"C:\Users\testuser\Projects\app\composer.json");

        var plan = await CreateProvider(ComposerAnswering()).PlanAsync(ct: TestContext.Current.CancellationToken);

        Assert.Empty(plan.Steps);
        Assert.Contains(plan.Notes, n => n.Message.Contains("COMPOSER", StringComparison.Ordinal));
    }

    /// <summary>§5.2: clear-cache would remove an entry Composer never makes along with the rest.</summary>
    [Theory]
    [InlineData("notes.txt", false)]
    [InlineData("backups", true)]
    public async Task LeavesTheCacheAloneWhereItHoldsSomethingComposerDoesNotMake(string name, bool isFolder)
    {
        PopulateCache();
        var stranger = Path.Combine(Cache, name);

        if (isFolder)
        {
            Directory.CreateDirectory(stranger);
        }
        else
        {
            File.WriteAllText(stranger, "mine");
        }

        var plan = await CreateProvider(ComposerAnswering()).PlanAsync(ct: TestContext.Current.CancellationToken);

        Assert.Empty(plan.Steps);
        Assert.Contains(plan.Notes, n => n.Message.Contains(name, StringComparison.Ordinal));
    }

    /// <summary>clear-cache empties the folder a link points at, which could be anything.</summary>
    [Fact]
    public async Task LeavesTheCacheAloneWhereOneOfItsFoldersIsALink()
    {
        PopulateCache();
        var elsewhere = _temp.CreateDirectory("elsewhere");
        Junction.ToDirectory(Path.Combine(Cache, "vcs"), elsewhere);

        var plan = await CreateProvider(ComposerAnswering()).PlanAsync(ct: TestContext.Current.CancellationToken);

        Assert.Empty(plan.Steps);
    }

    /// <summary>§5.6: run as Composer runs it, the clear empties the cache, and the home and credentials outlive it.</summary>
    [Fact]
    public async Task VerifiesTheHomeAndCredentialsSurvivedTheClear()
    {
        PopulateCache();
        var provider = CreateProvider(ComposerAnswering());
        var auth = Path.Combine(Home, "auth.json");

        var plan = await provider.PlanAsync(ct: TestContext.Current.CancellationToken);

        Assert.Contains(plan.ProtectedPaths, p => p.Path.Equals(auth, StringComparison.OrdinalIgnoreCase) && p.PresenceBefore is PathPresence.Present);
        Assert.Contains(plan.ProtectedPaths, p => p.Path.Equals(Home, StringComparison.OrdinalIgnoreCase));
        Assert.Contains(plan.ProtectedPaths, p => p.Path.Equals(Cache, StringComparison.OrdinalIgnoreCase));

        var result = await provider.ExecuteAsync(plan, ct: TestContext.Current.CancellationToken);
        var verification = await provider.VerifyAsync(plan, ct: TestContext.Current.CancellationToken);

        Assert.True(result.BytesReclaimed >= 5120);
        Assert.True(verification.Passed);
        Assert.True(File.Exists(auth));
        Assert.Empty(Directory.EnumerateFileSystemEntries(Cache));
    }

    [Fact]
    public void ExploreRefusesComposersHomeAndAllowsOnlyTheCachesOwnFolders()
    {
        var policy = new ExploreActionPolicy([], CreateProvider(new FakeProcessRunner()).ToolRoots, new FakeVolumeInventory());

        Assert.False(policy.MayRemove(Home).IsAllowed);
        Assert.False(policy.MayRemove(Path.Combine(Home, "auth.json")).IsAllowed);
        Assert.False(policy.MayRemove(Cache).IsAllowed);
        Assert.False(policy.MayRemove(Path.Combine(Cache, "backups")).IsAllowed);
        Assert.True(policy.MayRemove(Path.Combine(Cache, "files")).IsAllowed);
    }

    [Fact]
    public async Task CleanedPlacesCoverTheCacheTheClearIsSentTo()
    {
        PopulateCache();

        Assert.Empty(await CleanedPlaceCoverage.UncoveredAsync(CreateProvider(ComposerAnswering())));
    }
}
