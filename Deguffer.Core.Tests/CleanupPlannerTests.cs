using Deguffer.Core.Execution;
using Deguffer.Core.Providers;
using Deguffer.Core.Safety;
using Deguffer.Core.Scanning;
using Deguffer.Testing;

namespace Deguffer.Core.Tests;

public sealed class CleanupPlannerTests
{
    [Fact]
    public async Task SortsFindingsBySizeSoTheBiggestCauseLeads()
    {
        var planner = new CleanupPlanner(
        [
            new StubProvider("small", bytes: 1_000),
            new StubProvider("large", bytes: 9_000),
            new StubProvider("medium", bytes: 5_000),
        ]);

        var findings = await planner.PlanAllAsync(ct: TestContext.Current.CancellationToken);

        Assert.Equal(["large", "medium", "small"], findings.Select(f => f.Provider.Id));
    }

    /// <summary>
    /// §5.5: never block on a complete scan. Each finding reaches the caller as it is produced, so
    /// the preview fills in rather than staying blank until the slowest provider finishes. The slow
    /// provider here finishes only once the quick one's finding has reached the caller, which a pass
    /// that reported at its end would never do.
    /// </summary>
    [Fact]
    public async Task ReportsEachFindingAsItIsProducedRatherThanOnlyAtTheEnd()
    {
        using var quickReported = new ManualResetEventSlim();
        var slowSawIt = false;

        var slow = new FakeCleanupProvider("slow")
        {
            WhilePlanning = () => slowSawIt = quickReported.Wait(TimeSpan.FromSeconds(10)),
        };

        var found = new ProgressRecorder<Finding>();
        var reporting = new RecordThen<Finding>(found, finding =>
        {
            if (finding.Provider.Id == "quick")
            {
                quickReported.Set();
            }
        });

        await new CleanupPlanner([slow, new FakeCleanupProvider("quick")])
            .PlanAllAsync(MinimumAge.Off, status: null, reporting, ct: TestContext.Current.CancellationToken);

        Assert.True(slowSawIt, "The quick provider's finding was not reported until the slow one had finished.");
        Assert.Equal(["quick", "slow"], found.Reports.Select(f => f.Provider.Id));
    }

    /// <summary>
    /// The re-plan after a clean measures the rows the run changed and no others. A provider left out
    /// keeps its cached view as well as its finding, because nothing about its locations moved.
    /// </summary>
    [Fact]
    public async Task PlanningChosenProvidersTouchesNoOtherProvider()
    {
        var journal = new List<string>();
        var first = new StubProvider("first", bytes: 1_000, journal: journal);
        var second = new StubProvider("second", bytes: 9_000, journal: journal);
        var third = new StubProvider("third", bytes: 5_000, journal: journal);
        var planner = new CleanupPlanner([first, second, third]);

        var found = new ProgressRecorder<Finding>();

        var findings = await planner.PlanAsync([third, first], MinimumAge.Off, status: null, found, ct: TestContext.Current.CancellationToken);

        // Planned together, so in no fixed order, but each only once its cache had gone and was held,
        // and once every provider being planned had started what its plan waits on.
        Assert.Equal(
            ["invalidate:third", "invalidate:first", "hold:third", "hold:first", "begin:third", "begin:first"],
            journal.Take(6));
        Assert.Equal(["plan:first", "plan:third"], journal.Skip(6).Take(2).Order());
        Assert.Equal(["release:third", "release:first"], journal.Skip(8));
        Assert.Equal(["first", "third"], found.Reports.Select(f => f.Provider.Id).Order());
        Assert.Equal(["third", "first"], findings.Select(f => f.Provider.Id));
    }

    [Fact]
    public async Task AnAbsentToolchainYieldsAFindingWithNoPlanRatherThanBeingDropped()
    {
        var planner = new CleanupPlanner(
            [new StubProvider("absent", bytes: 0, present: false)]);

        var finding = Assert.Single(await planner.PlanAllAsync(ct: TestContext.Current.CancellationToken));

        Assert.False(finding.IsPresent);
        Assert.Null(finding.Plan);
        Assert.False(finding.HasSomethingToRemove);
    }

    /// <summary>
    /// Nothing to remove and nothing to prove is not part of the run, at any tier. Above Tier 1 that
    /// includes not demanding an answer for a deletion that is not going to happen.
    /// </summary>
    [Theory]
    [InlineData(SafetyTier.RegenerableCache)]
    [InlineData(SafetyTier.RegenerableWithCost)]
    [InlineData(SafetyTier.UserData)]
    [InlineData(SafetyTier.DoNotTouch)]
    public async Task ExecuteSkipsFindingsWithNothingToDo(SafetyTier tier)
    {
        var empty = new StubProvider("empty", bytes: 0, tier: tier);
        var planner = new CleanupPlanner([empty]);

        var results = await planner.ExecuteAsync(await planner.PlanAllAsync(ct: TestContext.Current.CancellationToken), ct: TestContext.Current.CancellationToken);

        Assert.Empty(results);
        Assert.False(empty.WasExecuted);
    }

    /// <summary>
    /// A plan whose every candidate was withheld has no steps and still makes a promise: the paths it
    /// protects will be standing afterwards. Dropping it from the run as having nothing to do left
    /// that promise with no evidence behind it, on the one run where the user's whole instruction
    /// was to leave something alone.
    /// </summary>
    [Fact]
    public async Task AStepFreePlanWithSomethingToProveIsStillVerified()
    {
        using var temp = new TempDirectory();
        var withheld = Directory.CreateDirectory(Path.Combine(temp.Path, "withheld")).FullName;

        var provider = new StubProvider("withheld", bytes: 0, protects: withheld);
        var planner = new CleanupPlanner([provider]);

        var result = Assert.Single(await planner.ExecuteAsync(await planner.PlanAllAsync(ct: TestContext.Current.CancellationToken), ct: TestContext.Current.CancellationToken));

        Assert.True(provider.WasExecuted);
        Assert.NotNull(result.Verification);
        Assert.Equal(VerificationOutcome.Survived, Assert.Single(result.Verification.Checks).Outcome);
        Assert.True(result.Verification.Passed, result.Verification.Summary);
    }

    /// <summary>
    /// The case above is evidence only if it can fail. A survivor an earlier plan in the run took is
    /// reported as the failure it is, not passed over.
    /// </summary>
    [Fact]
    public async Task AStepFreePlanStillFailsVerificationWhenItsSurvivorIsGone()
    {
        using var temp = new TempDirectory();
        var withheld = Directory.CreateDirectory(Path.Combine(temp.Path, "withheld")).FullName;

        var planner = new CleanupPlanner(
        [
            new StubProvider("taker", bytes: 1_000, onExecute: () => Directory.Delete(withheld)),
            new StubProvider("withheld", bytes: 0, protects: withheld),
        ]);
        var findings = await planner.PlanAllAsync(ct: TestContext.Current.CancellationToken);

        var result = (await planner.ExecuteAsync(findings, ct: TestContext.Current.CancellationToken)).Single(r => r.ProviderId == "withheld");

        Assert.False(result.Verification!.Passed);
        Assert.Equal(withheld, Assert.Single(result.Verification.Failures).Subject);
    }

    /// <summary>
    /// A protected path that was not there when the plan was made proves nothing by being absent
    /// afterwards, so a plan holding only those has nothing to prove and stays out of the run.
    /// </summary>
    [Fact]
    public async Task ASurvivorThatWasNeverThereIsNothingToProve()
    {
        using var temp = new TempDirectory();
        var provider = new StubProvider("absent", bytes: 0, protects: Path.Combine(temp.Path, "never-made"));
        var planner = new CleanupPlanner([provider]);

        var results = await planner.ExecuteAsync(await planner.PlanAllAsync(ct: TestContext.Current.CancellationToken), ct: TestContext.Current.CancellationToken);

        Assert.Empty(results);
        Assert.False(provider.WasExecuted);
    }

    /// <summary>
    /// A plan with no steps whose only protection is one a rule applies — a tool root, an
    /// unrecognised sibling — has nothing of its own to prove. That protection guards against the
    /// plan's own deletion, and there is none, so running it would name an already-clear location in
    /// the run's verdict as though it had been cleaned.
    /// </summary>
    [Fact]
    public async Task AStepFreePlanProtectingOnlyByRuleStaysOutOfTheRun()
    {
        using var temp = new TempDirectory();
        var provider = new StubProvider("clear", bytes: 0, protects: temp.Path, protectsByRule: true);
        var planner = new CleanupPlanner([provider]);

        var results = await planner.ExecuteAsync(await planner.PlanAllAsync(ct: TestContext.Current.CancellationToken), ct: TestContext.Current.CancellationToken);

        Assert.Empty(results);
        Assert.False(provider.WasExecuted);
    }

    /// <summary>
    /// A run holding nothing but verification still moves the bar, one share each. Giving them no share
    /// there would leave the bar with nothing to divide by.
    /// </summary>
    [Fact]
    public async Task ARunOfNothingButVerificationSharesTheBarBetweenThem()
    {
        using var temp = new TempDirectory();
        var planner = new CleanupPlanner(
        [
            new StubProvider("first", bytes: 0, protects: temp.CreateDirectory("first")),
            new StubProvider("second", bytes: 0, protects: temp.CreateDirectory("second")),
        ]);

        var findings = await planner.PlanAllAsync(ct: TestContext.Current.CancellationToken);
        var progress = new ProgressRecorder<double>();

        await planner.ExecuteAsync(findings, reporters: new() { Progress = progress }, ct: TestContext.Current.CancellationToken);

        Assert.Equal([0.5, 1.0], progress.Reports.Select(r => Math.Round(r, 6)));
    }

    /// <summary>
    /// A plan with no steps destroys nothing, so §7 has nothing to authorise. Demanding an answer
    /// would throw the whole run away over a check that only reads the disk. Tier 4 is included on
    /// purpose: what is refused there is a deletion, and this plan holds none.
    /// </summary>
    [Theory]
    [InlineData(SafetyTier.RegenerableWithCost)]
    [InlineData(SafetyTier.UserData)]
    [InlineData(SafetyTier.DoNotTouch)]
    public async Task AStepFreePlanNeedsNoConfirmationToBeVerified(SafetyTier tier)
    {
        using var temp = new TempDirectory();
        var provider = new StubProvider("withheld", bytes: 0, tier: tier, protects: temp.Path);
        var planner = new CleanupPlanner([provider]);

        var result = Assert.Single(await planner.ExecuteAsync(await planner.PlanAllAsync(ct: TestContext.Current.CancellationToken), ct: TestContext.Current.CancellationToken));

        Assert.True(provider.WasExecuted);
        Assert.True(result.Verification!.Passed, result.Verification.Summary);
    }

    /// <summary>
    /// A step-free plan is verified after every plan that deletes, whatever order the selection
    /// arrived in. Its promise is about what the whole run leaves standing, and proving it before a
    /// later plan has deleted anything would prove nothing about that plan. It takes no share of the
    /// bar either, because the part of a run that takes any time is the deleting.
    /// </summary>
    [Fact]
    public async Task AStepFreePlanIsVerifiedLastAndTakesNoShareOfTheBar()
    {
        using var temp = new TempDirectory();
        List<string> journal = [];
        var planner = new CleanupPlanner(
        [
            new StubProvider("withheld", bytes: 0, journal: journal, protects: temp.Path),
            new StubProvider("work", bytes: 1_000, journal: journal),
        ]);

        var findings = await planner.PlanAllAsync(ct: TestContext.Current.CancellationToken);
        journal.Clear();
        var progress = new ProgressRecorder<double>();

        // Reversed, so the plan with nothing to delete arrives first.
        await planner.ExecuteAsync([.. findings.OrderBy(f => f.EstimatedBytes)], reporters: new() { Progress = progress }, ct: TestContext.Current.CancellationToken);

        Assert.Equal(["execute:work", "execute:withheld"], journal);
        Assert.Equal([1.0, 1.0], progress.Reports.Select(r => Math.Round(r, 6)));
    }

    /// <summary>
    /// The share of nothing has to hold beside a plan carrying no estimate as well. Weighed together,
    /// the two have no figure between them and fall back to one share each, which would give the
    /// verification half the bar and leave it parked there for as long as the command runs.
    /// </summary>
    [Fact]
    public async Task AStepFreePlanTakesNoShareBesideAPlanWithNoEstimate()
    {
        using var temp = new TempDirectory();
        var planner = new CleanupPlanner(
        [
            new StubProvider("withheld", bytes: 0, protects: temp.Path),
            new StubProvider("command", bytes: 0, planStepWithoutEstimate: true),
        ]);

        var findings = await planner.PlanAllAsync(ct: TestContext.Current.CancellationToken);
        var progress = new ProgressRecorder<double>();

        await planner.ExecuteAsync(findings, reporters: new() { Progress = progress }, ct: TestContext.Current.CancellationToken);

        Assert.Equal([1.0, 1.0], progress.Reports.Select(r => Math.Round(r, 6)));
    }

    [Theory]
    [InlineData(SafetyTier.RegenerableWithCost)]
    [InlineData(SafetyTier.UserData)]
    [InlineData(SafetyTier.DoNotTouch)]
    public async Task RefusesToExecuteAboveTier1WithoutTheConfirmationSection7Requires(SafetyTier tier)
    {
        // The failure that matters is a caller that simply forgot to ask: it must fail closed.
        var provider = new StubProvider("risky", bytes: 5_000, tier: tier);
        var planner = new CleanupPlanner([provider]);

        var findings = await planner.PlanAllAsync(ct: TestContext.Current.CancellationToken);

        await Assert.ThrowsAsync<ConfirmationRequiredException>(() => planner.ExecuteAsync(findings, ct: TestContext.Current.CancellationToken));
        Assert.False(provider.WasExecuted);
    }

    [Fact]
    public async Task ExecutesTier2OnceAcknowledged()
    {
        var provider = new StubProvider("android", bytes: 5_000, tier: SafetyTier.RegenerableWithCost);
        var planner = new CleanupPlanner([provider]);
        var findings = await planner.PlanAllAsync(ct: TestContext.Current.CancellationToken);

        var results = await planner.ExecuteAsync(findings, [new Confirmation("android")], ct: TestContext.Current.CancellationToken);

        Assert.Single(results);
        Assert.True(provider.WasExecuted);
    }

    /// <summary>
    /// A confirmation names its subject. Acknowledging one provider must not authorise a different
    /// one that happened to be selected in the same pass.
    /// </summary>
    [Fact]
    public async Task AConfirmationForAnotherProviderDoesNotAuthoriseThisOne()
    {
        var provider = new StubProvider("android", bytes: 5_000, tier: SafetyTier.RegenerableWithCost);
        var planner = new CleanupPlanner([provider]);
        var findings = await planner.PlanAllAsync(ct: TestContext.Current.CancellationToken);

        await Assert.ThrowsAsync<ConfirmationRequiredException>(
            () => planner.ExecuteAsync(findings, [new Confirmation("platformio")], ct: TestContext.Current.CancellationToken));
        Assert.False(provider.WasExecuted);
    }

    /// <summary>
    /// §7: under the typed phrase, which execution applies unless told otherwise, Tier 3 requires
    /// *typed* confirmation — a bare acknowledgement is not enough.
    /// </summary>
    [Fact]
    public async Task Tier3NeedsTheTypedPhraseNotMerelyAnAcknowledgement()
    {
        var provider = new StubProvider("workspace-state", bytes: 5_000, tier: SafetyTier.UserData);
        var planner = new CleanupPlanner([provider]);
        var findings = await planner.PlanAllAsync(ct: TestContext.Current.CancellationToken);

        await Assert.ThrowsAsync<ConfirmationRequiredException>(
            () => planner.ExecuteAsync(findings, [new Confirmation("workspace-state")], ct: TestContext.Current.CancellationToken));
        Assert.False(provider.WasExecuted);

        // The StubProvider's Name is its id, so that is the phrase the requirement asks for.
        var results = await planner.ExecuteAsync(
            findings, [new Confirmation("workspace-state", "workspace-state")], ct: TestContext.Current.CancellationToken);

        Assert.Single(results);
        Assert.True(provider.WasExecuted);
    }

    /// <summary>
    /// §3 excludes Tier 4 from the UI entirely, so no answer authorises it — including a correctly
    /// typed phrase, which is the route by which a Tier 4 row offered in error would get executed.
    /// </summary>
    [Fact]
    public async Task NoConfirmationAuthorisesTier4()
    {
        var provider = new StubProvider("credentials", bytes: 5_000, tier: SafetyTier.DoNotTouch);
        var planner = new CleanupPlanner([provider]);
        var findings = await planner.PlanAllAsync(ct: TestContext.Current.CancellationToken);

        await Assert.ThrowsAsync<ConfirmationRequiredException>(
            () => planner.ExecuteAsync(findings, [new Confirmation("credentials", "credentials")], ct: TestContext.Current.CancellationToken));
        Assert.False(provider.WasExecuted);
    }

    /// <summary>Tier 1 is unaffected: selecting the row remains the whole decision.</summary>
    [Fact]
    public async Task Tier1StillExecutesWithNoConfirmationAtAll()
    {
        var provider = new StubProvider("npm", bytes: 5_000);
        var planner = new CleanupPlanner([provider]);

        var results = await planner.ExecuteAsync(await planner.PlanAllAsync(ct: TestContext.Current.CancellationToken), ct: TestContext.Current.CancellationToken);

        Assert.Single(results);
        Assert.True(provider.WasExecuted);
    }

    /// <summary>
    /// Every provider above Tier 1 is named here individually, in both directions.
    ///
    /// This replaced a blanket assertion that nothing above Tier 2 shipped, which the Recycle Bin
    /// provider retired. Widening that to <c>&lt;= UserData</c> would have left the gate asserting
    /// almost nothing, so what it checks now is membership: a provider that changes tier fails,
    /// and so does a new one that arrives at Tier 3 without anybody deciding it should. Tier 3 is
    /// irreversible loss of user data, so arriving there is a decision, never a default.
    /// </summary>
    /// <summary>
    /// Every row that owns entries of a temporary folder is handed to the temporary-folder row. One
    /// left out has its entries counted twice, and a file it keeps — Blender's unsaved work — taken
    /// there on its age.
    /// </summary>
    [Fact]
    public void TheTemporaryFolderRowLeavesEveryTenantsEntriesToIt()
    {
        using var shipped = new ShippedProviders();
        var planner = shipped.Planner;
        var temporary = Assert.Single(planner.Providers.OfType<TempDirectoryProvider>());
        var tenants = planner.Providers.OfType<ITemporaryFolderTenant>().ToList();

        Assert.NotEmpty(tenants);
        Assert.Equal(
            tenants.Select(t => t.Name).Order(StringComparer.Ordinal),
            temporary.Tenants.Select(t => t.Name).Order(StringComparer.Ordinal));
        Assert.All(temporary.Tenants, t => Assert.Contains(t, tenants));
    }

    /// <summary>
    /// Every tenant is listed ahead of the temporary-folder row (#1060). The row waits on each tenant's
    /// claim before it walks anything, and a tenant listed after it either computes its survey in the
    /// row's own slot or starts it only once the row is already waiting.
    /// </summary>
    [Fact]
    public void EveryTenantIsListedAheadOfTheTemporaryFolderRow()
    {
        using var shipped = new ShippedProviders();
        var providers = shipped.Planner.Providers.ToList();
        var temporary = Assert.Single(providers.OfType<TempDirectoryProvider>());
        var row = providers.IndexOf(temporary);

        Assert.All(temporary.Tenants, tenant => Assert.True(
            providers.IndexOf((ICleanupProvider)tenant) is >= 0 and var at && at < row,
            $"{tenant.Name} is listed after the {temporary.Name} row."));
    }

    /// <summary>
    /// A row that walks a folder leaves out of its survivors what another row's table offers there,
    /// and it learns the other rows from the declarations the planner admitted. A row holding a set of
    /// its own would assert every other row's removals in a folder they share, and report each run
    /// that ticked both as a §5.6 failure.
    /// </summary>
    [Fact]
    public void EveryRowThatConsultsDeclarationsConsultsThePlannersOwn()
    {
        using var shipped = new ShippedProviders();
        var planner = shipped.Planner;
        var declarations = planner.Declarations;

        Assert.NotNull(declarations);

        var consulting = planner.Providers
            .Select(provider => (provider, Held: HeldDeclarations(provider)))
            .Where(row => row.Held is not null)
            .ToList();

        Assert.True(consulting.Count >= 8, $"only {consulting.Count} rows consult declarations");
        Assert.All(consulting, row => Assert.True(
            ReferenceEquals(declarations, row.Held),
            $"'{row.provider.Id}' consults declarations the planner did not admit."));

        static RowDeclarations? HeldDeclarations(ICleanupProvider provider)
        {
            for (var type = provider.GetType(); type is not null; type = type.BaseType)
            {
                var field = type
                    .GetFields(System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)
                    .FirstOrDefault(f => f.FieldType == typeof(RowDeclarations));

                if (field is not null)
                {
                    return (RowDeclarations?)field.GetValue(provider);
                }
            }

            return null;
        }
    }

    [Fact]
    public void TheDefaultSetIsTheVerifiedSourcesAndEveryTierAboveOneIsNamed()
    {
        using var shipped = new ShippedProviders();
        var planner = shipped.Planner;

        Assert.Equal(
            [
                "dotnet-obj", "visual-studio-solution-cache", "unity-library", "unreal-intermediate", "unreal-project-ddc", "cargo-target", "cargo-incremental", "godot-imported", "godot-shader-cache", "godot3-imported", "node-modules", "python-venv",
                "pytest-cache", "mypy-cache", "ruff-cache", "tox-environments", "nox-environments", "dart-tool", "nx-workspace-cache", "git-lfs-objects",
                "nuget", "gradle", "coursier", "ivy", "npm", "pnpm", "yarn", "bun", "composer", "arduino", "esp-idf-archives", "scoop-cache", "vscode-cpptools", "dart-analysis-server", "roslyn-cache", "jetbrains-superseded-system", "temp-tool-caches",
                "uv", "pip", "poetry", "pipenv", "conda", "pre-commit", "cargo", "go", "zig", "deno", "electron", "typescript-typings", "nx-shared-cache", "ccache", "sccache", "debugger-symbols", "debugger-symbols-other-servers", "maven", "vcpkg", "conan", "restic-cache", "kopia-cache", "gpu-shader-cache",
                "chromium-app-cache", "chromium-service-worker-storage", "vscode-cache", "firefox", "thunderbird", "epic-launcher-webcache",
                "epic-launcher-content-cache", "battle-net-cache", "steam", "steam-library-artwork", "steam-shader-cache", "emulator-shader-cache", "retroarch-downloads", "retroarch-thumbnails", "unreal-ddc", "unity-gi-cache", "spotify",
                "plex-transcode", "jellyfin-transcode", "emby-transcode", "affinity-model-cache", "topaz-models", "capture-one-cache", "davinci-resolve-render-cache", "after-effects-disk-cache", "adobe-media-cache", "redshift-cache", "capcut-cache",
                "squirrel-staging",
                "platformio", "stm32cube-firmware-zips", "yarn-berry", "playwright", "puppeteer", "vscode-extension-browsers", "vscode-extension-leftovers", "lmstudio-runtimes", "huggingface-hub", "vagrant-boxes", "pulumi-plugins", "test-browser-profiles", "squirrel-superseded-versions", "capcut-superseded-builds", "azure-functions-tools",
                "graphics-driver-installers", "autodesk-installers", "claude-code-leftovers", "claude-code-command-snapshots", "recycle-bin", "file-history", "cloud-local-copies", "dropbox-cache", "temp-installer-downloads",
                "temp-tool-logs", "temp-directories", "delivery-optimization", "previous-windows-installation", "upgrade-discarded-files", "windows-update-leftovers",
                "driver-store", "component-store", "component-store-reset-base", "restore-points", "other-account-profiles", "crash-dumps",
                "windows-servicing-logs", "epic-launcher-logs", "battle-net-logs", "vscode-logs", "claude-code-mcp-logs",
                "claude-code-file-history", "claude-code-conversations", "virtual-disks", "hyper-v-disks", "vmware-disks", "virtualbox-disks", "mod-manager-downloads",
            ],
            planner.Providers.Select(p => p.Id));

        Assert.Equal(
            [
                "unity-library", "unreal-intermediate", "unreal-project-ddc", "cargo-target", "godot-imported", "godot3-imported", "node-modules", "python-venv",
                "tox-environments", "nox-environments", "dart-tool", "git-lfs-objects",
                "conda", "debugger-symbols-other-servers", "maven", "vcpkg", "chromium-service-worker-storage", "steam-library-artwork", "steam-shader-cache", "emulator-shader-cache", "retroarch-downloads", "unreal-ddc", "unity-gi-cache", "affinity-model-cache", "topaz-models", "capture-one-cache", "davinci-resolve-render-cache", "after-effects-disk-cache", "adobe-media-cache", "platformio", "stm32cube-firmware-zips", "yarn-berry", "playwright", "puppeteer", "lmstudio-runtimes", "vagrant-boxes",
                "squirrel-superseded-versions", "capcut-superseded-builds", "azure-functions-tools", "graphics-driver-installers", "autodesk-installers",
                "cloud-local-copies", "dropbox-cache", "temp-installer-downloads", "temp-directories", "previous-windows-installation",
                "windows-update-leftovers", "driver-store", "component-store",
            ],
            planner.Providers.Where(p => p.Tier == SafetyTier.RegenerableWithCost).Select(p => p.Id));

        Assert.Equal(
            [
                "retroarch-thumbnails", "huggingface-hub", "recycle-bin", "file-history", "temp-tool-logs", "upgrade-discarded-files", "component-store-reset-base", "restore-points", "other-account-profiles", "crash-dumps", "windows-servicing-logs",
                "epic-launcher-logs", "battle-net-logs", "vscode-logs", "claude-code-mcp-logs", "claude-code-file-history",
                "claude-code-conversations", "virtual-disks", "hyper-v-disks", "vmware-disks", "virtualbox-disks", "mod-manager-downloads",
            ],
            planner.Providers.Where(p => p.Tier == SafetyTier.UserData).Select(p => p.Id));

        // §3 excludes Tier 4 from the UI entirely, so a provider declaring it could only ever
        // produce a row no confirmation can authorise.
        Assert.DoesNotContain(planner.Providers, p => p.Tier == SafetyTier.DoNotTouch);
    }

    [Fact]
    public async Task InvalidatesEveryProviderBeforeAnyOfThemPlans()
    {
        // Ordering matters: invalidating inside the planning loop would throw away the machine
        // snapshot the previous provider just paid for, since providers share collaborators.
        List<string> journal = [];
        var planner = new CleanupPlanner(
            [new StubProvider("a", 1, journal: journal), new StubProvider("b", 2, journal: journal)]);

        await planner.PlanAllAsync(ct: TestContext.Current.CancellationToken);

        Assert.Equal(["invalidate:a", "invalidate:b", "hold:a", "hold:b", "begin:a", "begin:b"], journal.Take(6));
        Assert.Equal(["plan:a", "plan:b"], journal.Skip(6).Take(2).Order());
        Assert.Equal(["release:a", "release:b"], journal.Skip(8));
    }

    /// <summary>
    /// What a pass builds is given back when the pass fails, as when it finishes. A volume index runs
    /// to over a hundred megabytes, and a preview that failed would otherwise keep it while the app
    /// sits idle.
    /// </summary>
    [Fact]
    public async Task APassThatFailsGivesBackWhatItHeld()
    {
        List<string> journal = [];
        var planner = new CleanupPlanner(
        [
            new StubProvider("a", 1, journal: journal),
            new StubProvider("broken", 2, journal: journal, planFails: new InvalidOperationException("The plan failed.")),
        ]);

        await Assert.ThrowsAsync<InvalidOperationException>(() => planner.PlanAllAsync(ct: TestContext.Current.CancellationToken));

        Assert.Equal(["release:a", "release:broken"], journal.Where(entry => entry.StartsWith("release:", StringComparison.Ordinal)));
    }

    /// <summary>The same for a pass cancelled before any provider planned.</summary>
    [Fact]
    public async Task APassThatIsCancelledGivesBackWhatItHeld()
    {
        List<string> journal = [];
        var planner = new CleanupPlanner([new StubProvider("a", 1, journal: journal), new StubProvider("b", 2, journal: journal)]);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => planner.PlanAllAsync(ct: new CancellationToken(canceled: true)));

        Assert.Equal(["invalidate:a", "invalidate:b", "hold:a", "hold:b", "begin:a", "begin:b", "release:a", "release:b"], journal);
    }

    /// <summary>
    /// What a provider starts at the top of a pass ends with the pass, however it ends: finished,
    /// failed or cancelled. A tool started early and left running would run beside the next pass's own.
    /// </summary>
    [Theory]
    [InlineData(PassEnding.Finished)]
    [InlineData(PassEnding.Failed)]
    [InlineData(PassEnding.Cancelled)]
    public async Task WhatAProviderStartsEarlyEndsWithThePass(PassEnding ending)
    {
        using var cts = new CancellationTokenSource();
        var early = new StubProvider("early", 1);
        var other = ending == PassEnding.Failed
            ? new StubProvider("other", 2, planFails: new InvalidOperationException("The plan failed."))
            : new StubProvider("other", 2);
        var planner = new CleanupPlanner([early, other]);

        if (ending == PassEnding.Cancelled)
        {
            await cts.CancelAsync();
        }

        var pass = planner.PlanAllAsync(ct: cts.Token);

        if (ending == PassEnding.Finished)
        {
            await pass;
        }
        else
        {
            await Assert.ThrowsAnyAsync<Exception>(() => pass);
        }

        Assert.True(early.PassToken!.Value.IsCancellationRequested, $"a pass that ended {ending} left the early start's token live");
    }

    /// <summary>How a pass ended.</summary>
    public enum PassEnding
    {
        Finished,
        Failed,
        Cancelled,
    }

    /// <summary>
    /// Every default provider reads the machine through the environment the planner is built over.
    ///
    /// <para>Explore builds each policy over a fresh environment, so where a command is on
    /// <c>PATH</c> is looked up at the build rather than remembered by the shared one since the last
    /// Storage pass (issue #120). A provider constructed without it falls back to
    /// <see cref="UserEnvironment.Current"/>, and Explore then answers for that one provider from the
    /// old lookup. Observed through invalidation, because
    /// <see cref="CleanupProviderBase.InvalidateCaches"/> clears exactly the environment a provider
    /// resolves commands through, and every default provider derives from it.</para>
    /// </summary>
    [Fact]
    public void EveryDefaultProviderReadsTheMachineThroughTheEnvironmentItIsGiven()
    {
        using var temp = new TempDirectory();
        var environment = new FakeUserEnvironment(temp.Path);
        var planner = CleanupPlanner.CreateDefault(
            liveTrees: FakeLiveTreeInspector.NothingLive,
            environment: environment);

        foreach (var provider in planner.Providers)
        {
            var before = environment.InvalidateCount;

            provider.InvalidateCaches();

            Assert.True(
                environment.InvalidateCount > before,
                $"'{provider.Id}' reads the machine through an environment other than the one it was given.");
        }
    }

    /// <summary>
    /// Every default provider measures the volumes of the environment the planner is built over, and
    /// remembers what it measured in that environment's application data, with the user's tuning and
    /// without it. A scanner of this machine's volumes, run elevated, reads the real disk's table under
    /// a test's fixture, and one of this machine's estimates writes the fixture's paths into the real
    /// account's. Asked of each provider's own scanner, because the one a provider was built with is
    /// what its plan measures with. The hard-link scanner only walks, and never asks for a table.
    ///
    /// <para>The environment's tables count what they were asked, so no real volume can stand in for
    /// them. Each scanner is asked once: a shared one has its answer for the volume by its second
    /// provider.</para>
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task EveryDefaultProviderMeasuresTheVolumesOfTheEnvironmentItIsGiven(bool tuned)
    {
        using var temp = new TempDirectory();
        var measured = temp.CreateDirectory("measured");
        var tables = FakeMftSourceFactory.Unavailable(FallbackReason.NotNtfsVolume);
        var environment = new FakeUserEnvironment(temp.Path) { VolumeTables = tables };
        var estimates = Path.Combine(environment.LocalAppData, "Deguffer", "scan-estimates.json");
        var planner = CleanupPlanner.CreateDefault(
            liveTrees: FakeLiveTreeInspector.NothingLive,
            environment: environment,
            tuning: tuned ? RouteTuners.Table : null);

        var scanners = planner.Providers
            .Select(provider => (provider.Id, Scanner: ScannerOf(provider)))
            .Where(row => row.Scanner is not HardLinkAwareScanner)
            .ToList();

        Assert.True(scanners.Count >= 70, $"only {scanners.Count} providers measure with a table");

        foreach (var (id, scanner) in scanners.DistinctBy(row => row.Scanner, ReferenceEqualityComparer.Instance))
        {
            var opened = tables.OpenCount;
            if (File.Exists(estimates))
            {
                File.Delete(estimates);
            }

            var result = await scanner.MeasureAsync(measured, ct: TestContext.Current.CancellationToken);

            Assert.True(tables.OpenCount > opened, $"'{id}' measured without asking the environment's tables.");
            Assert.True(
                result.Fallback == FallbackReason.NotNtfsVolume,
                $"'{id}' measured with tables other than the environment's ({result.Fallback}).");
            Assert.True(File.Exists(estimates), $"'{id}' remembered its measurement outside the environment.");
        }
    }

    /// <summary>
    /// #1066: every store measured by its sole-linked files (pnpm's, Bun's, the driver store) reads the
    /// volume indexes of the one scanner every other row shares, so an elevated pass answers the stores
    /// from the index those rows build rather than walking each store file by file.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void EveryStoreRowReadsTheIndexTheOtherRowsBuild(bool tuned)
    {
        using var temp = new TempDirectory();
        var environment = new FakeUserEnvironment(temp.Path) { VolumeTables = FakeMftSourceFactory.Unavailable(FallbackReason.NotNtfsVolume) };
        var planner = CleanupPlanner.CreateDefault(
            liveTrees: FakeLiveTreeInspector.NothingLive,
            environment: environment,
            tuning: tuned ? RouteTuners.Table : null);

        var scanners = planner.Providers.Select(ScannerOf).ToList();
        var shared = Assert.Single(scanners.OfType<DirectoryScanner>().DistinctBy(scanner => scanner, ReferenceEqualityComparer.Instance));
        var stores = scanners.OfType<HardLinkAwareScanner>().ToList();

        Assert.True(stores.Count >= 3, $"only {stores.Count} rows measure sole-linked files");
        Assert.All(stores, store => Assert.Same(shared.HardLinks, store));
    }

    private static IDirectoryScanner ScannerOf(ICleanupProvider provider) =>
        (IDirectoryScanner)typeof(CleanupProviderBase)
            .GetProperty("Scanner", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
            .GetValue(provider)!;

    /// <summary>
    /// Every default row that examines the temporary folders reads them through one listing, so a pass
    /// lists each folder once rather than once per row. Asked of each row's own listing, because the one
    /// a row was built with is what it examines with.
    /// </summary>
    [Fact]
    public void TheDefaultTemporaryFolderRowsShareOneListing()
    {
        using var temp = new TempDirectory();
        var planner = CleanupPlanner.CreateDefault(
            liveTrees: FakeLiveTreeInspector.NothingLive,
            environment: new FakeUserEnvironment(temp.Path));

        var listings = planner.Providers
            .OfType<TempMarkerProviderBase>()
            .Select(provider => typeof(TempMarkerProviderBase)
                .GetField("_listings", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
                .GetValue(provider))
            .ToList();

        Assert.Equal(4, listings.Count);
        Assert.Single(listings.Distinct(ReferenceEqualityComparer.Instance));
    }

    /// <summary>
    /// The default is §7's strict rule, so a caller that never mentions the preference still gets
    /// the typed phrase demanded of it. Forgetting to pass it has to fail closed, not open.
    /// </summary>
    [Fact]
    public async Task Tier3DemandsTheTypedPhraseWhenTheCallerSaysNothingAboutThePreference()
    {
        var provider = new StubProvider("workspace-state", bytes: 5_000, tier: SafetyTier.UserData);
        var planner = new CleanupPlanner([provider]);
        var findings = await planner.PlanAllAsync(ct: TestContext.Current.CancellationToken);

        await Assert.ThrowsAsync<ConfirmationRequiredException>(() => planner.ExecuteAsync(findings, ct: TestContext.Current.CancellationToken));
        Assert.False(provider.WasExecuted);
    }

    /// <summary>
    /// With the typed phrase switched off, the planner accepts a Tier 3 plan with no answer at all.
    /// Both halves have to move together: a shell that stops asking against a planner that still
    /// demands an answer turns the preference into a refusal to clean.
    /// </summary>
    [Fact]
    public async Task Tier3ExecutesWithNoAnswerWhenTheTypedPhraseIsSwitchedOff()
    {
        var provider = new StubProvider("workspace-state", bytes: 5_000, tier: SafetyTier.UserData);
        var planner = new CleanupPlanner([provider]);
        var findings = await planner.PlanAllAsync(ct: TestContext.Current.CancellationToken);

        var results = await planner.ExecuteAsync(findings, requireTypedPhrase: false, ct: TestContext.Current.CancellationToken);

        Assert.Single(results);
        Assert.True(provider.WasExecuted);
    }

    /// <summary>
    /// §3 keeps Tier 4 out of the UI however the user has set the preference. A setting about how
    /// hard Tier 3 is to authorise must never become an authorisation for the tier above it.
    /// </summary>
    [Fact]
    public async Task NoConfirmationAuthorisesTier4EvenWithTheTypedPhraseSwitchedOff()
    {
        var provider = new StubProvider("credentials", bytes: 5_000, tier: SafetyTier.DoNotTouch);
        var planner = new CleanupPlanner([provider]);
        var findings = await planner.PlanAllAsync(ct: TestContext.Current.CancellationToken);

        await Assert.ThrowsAsync<ConfirmationRequiredException>(
            () => planner.ExecuteAsync(
                findings, [new Confirmation("credentials", "credentials")], requireTypedPhrase: false, ct: TestContext.Current.CancellationToken));
        Assert.False(provider.WasExecuted);
    }

    /// <summary>Tier 2 keeps its acknowledgement: the preference is about typing, not about asking.</summary>
    [Fact]
    public async Task Tier2StillNeedsItsAcknowledgementWhenTheTypedPhraseIsSwitchedOff()
    {
        var provider = new StubProvider("android", bytes: 5_000, tier: SafetyTier.RegenerableWithCost);
        var planner = new CleanupPlanner([provider]);
        var findings = await planner.PlanAllAsync(ct: TestContext.Current.CancellationToken);

        await Assert.ThrowsAsync<ConfirmationRequiredException>(
            () => planner.ExecuteAsync(findings, requireTypedPhrase: false, ct: TestContext.Current.CancellationToken));
        Assert.False(provider.WasExecuted);
    }

    /// <summary>
    /// A provider absent only for want of an approved folder is still asked for its plan, because
    /// that plan is the only place it says which folder to add. It was not, and the sentence was
    /// unreachable: presence and "nothing approved yet" were the same answer, so the guidance sat
    /// behind a branch that ran only when the guidance was not needed.
    ///
    /// <see cref="Finding.IsPresent"/> still reports the truth. It is the plan that is now asked
    /// for regardless, not the presence that is faked.
    /// </summary>
    [Fact]
    public async Task AsksAProviderAwaitingSourceFoldersForItsPlanEvenThoughItIsAbsent()
    {
        var journal = new List<string>();
        var planner = new CleanupPlanner(
            [new StubProvider("build-output", bytes: 0, present: false, journal: journal, awaitingSourceFolders: true)]);

        var findings = await planner.PlanAllAsync(ct: TestContext.Current.CancellationToken);

        Assert.Contains("plan:build-output", journal);

        var finding = Assert.Single(findings);
        Assert.False(finding.IsPresent);
        Assert.NotNull(finding.Plan);
    }

    /// <summary>
    /// The negative of the case above, and the one that keeps the short circuit worth having: a
    /// toolchain that is simply not installed is never asked to plan, so a machine without it pays
    /// nothing for the provider being registered.
    /// </summary>
    [Fact]
    public async Task DoesNotPlanForAToolchainThatIsSimplyAbsent()
    {
        var journal = new List<string>();
        var planner = new CleanupPlanner([new StubProvider("gone", bytes: 0, present: false, journal: journal)]);

        var findings = await planner.PlanAllAsync(ct: TestContext.Current.CancellationToken);

        Assert.DoesNotContain("plan:gone", journal);
        Assert.Null(Assert.Single(findings).Plan);
    }

    /// <summary>
    /// The bar is weighted by what each plan will free, not by how many plans there are. A 40 GB
    /// cache and a 5 MB one are one plan each, so an equal split would park the bar half way
    /// through for the whole of the part that takes any time.
    /// </summary>
    [Fact]
    public async Task WeightsTheBarByWhatEachPlanFreesRatherThanByHowManyThereAre()
    {
        var planner = new CleanupPlanner(
        [
            new StubProvider("large", bytes: 9_000),
            new StubProvider("small", bytes: 1_000),
        ]);

        var findings = await planner.PlanAllAsync(ct: TestContext.Current.CancellationToken);
        var progress = new ProgressRecorder<double>();

        await planner.ExecuteAsync(findings, reporters: new() { Progress = progress }, ct: TestContext.Current.CancellationToken);

        Assert.Equal([0.9, 1.0], progress.Reports.Select(r => Math.Round(r, 6)));
    }

    /// <summary>
    /// A provider reporting about itself reports 0 to 1, and what reaches the caller is that
    /// provider's share. Without the offset the first plan would drive the bar to the end and
    /// every plan after it would drive it there again.
    /// </summary>
    [Fact]
    public async Task AProvidersOwnFractionArrivesAsItsShareOfTheWholeRun()
    {
        var planner = new CleanupPlanner(
        [
            new StubProvider("large", bytes: 9_000, reports: [0.5]),
            new StubProvider("small", bytes: 1_000, reports: [0.5]),
        ]);

        var findings = await planner.PlanAllAsync(ct: TestContext.Current.CancellationToken);
        var progress = new ProgressRecorder<double>();

        await planner.ExecuteAsync(findings, reporters: new() { Progress = progress }, ct: TestContext.Current.CancellationToken);

        // Half way through nine tenths of the run is 45%; half way through the last tenth is 95%.
        Assert.Equal([0.45, 0.9, 0.95, 1.0], progress.Reports.Select(r => Math.Round(r, 6)));
    }

    /// <summary>
    /// A selected row with nothing to remove is not part of the run and takes no share of the bar.
    /// Counting it would give half the bar to a finding that completes instantly, which is the
    /// same misdescription weighting by size exists to avoid.
    /// </summary>
    [Fact]
    public async Task APlanWithNothingToRemoveTakesNoShareOfTheBar()
    {
        var planner = new CleanupPlanner(
        [
            new StubProvider("has-work", bytes: 1_000),
            new StubProvider("already-clear", bytes: 0),
        ]);

        var findings = await planner.PlanAllAsync(ct: TestContext.Current.CancellationToken);
        var progress = new ProgressRecorder<double>();

        await planner.ExecuteAsync(findings, reporters: new() { Progress = progress }, ct: TestContext.Current.CancellationToken);

        Assert.Equal([1.0], progress.Reports.Select(r => Math.Round(r, 6)));
    }

    /// <summary>
    /// The run made entirely of command steps whose own tool reports no figure. There is nothing to
    /// weight by, so the count is the best answer available — and it is a real answer rather than a
    /// division by zero.
    /// </summary>
    [Fact]
    public async Task SharesTheBarEquallyWhenNoPlanCarriesAnEstimate()
    {
        var planner = new CleanupPlanner(
        [
            new StubProvider("first", bytes: 0, planStepWithoutEstimate: true),
            new StubProvider("second", bytes: 0, planStepWithoutEstimate: true),
        ]);

        var findings = await planner.PlanAllAsync(ct: TestContext.Current.CancellationToken);
        var progress = new ProgressRecorder<double>();

        await planner.ExecuteAsync(findings, reporters: new() { Progress = progress }, ct: TestContext.Current.CancellationToken);

        Assert.Equal([0.5, 1.0], progress.Reports.Select(r => Math.Round(r, 6)));
    }

    /// <summary>
    /// Nothing selected is the one input whose weights sum to zero, so it is the one that would
    /// divide by it. The reason it does not is structural rather than guarded: every division sits
    /// inside the loop over those same parts, which an empty selection never enters. This pins that
    /// structure, because a NaN reaching the bar leaves it unpaintable rather than merely wrong.
    /// </summary>
    [Fact]
    public async Task AnEmptySelectionReportsNothingRatherThanDividingByZero()
    {
        var progress = new ProgressRecorder<double>();

        var results = await new CleanupPlanner([]).ExecuteAsync([], reporters: new() { Progress = progress }, ct: TestContext.Current.CancellationToken);

        Assert.Empty(results);
        Assert.Empty(progress.Reports);
    }

    /// <summary>
    /// The space a clean gives back is counted as each plan finishes, so each plan's result arrives
    /// before the next plan starts. Reported only at the end, the count would sit at nothing for the
    /// whole run and then jump.
    /// </summary>
    [Fact]
    public async Task EachPlansResultArrivesBeforeTheNextPlanStarts()
    {
        var journal = new List<string>();
        var planner = new CleanupPlanner(
        [
            new StubProvider("large", bytes: 9_000, journal: journal),
            new StubProvider("small", bytes: 1_000, journal: journal),
        ]);

        var findings = await planner.PlanAllAsync(ct: TestContext.Current.CancellationToken);
        journal.Clear();

        var reported = new List<CleanupResult>();
        var results = await planner.ExecuteAsync(
            findings,
            reporters: new()
            {
                Finished = new CallbackProgress<CleanupResult>(result =>
                {
                    reported.Add(result);
                    journal.Add($"finished:{result.ProviderId}");
                }),
            }, ct: TestContext.Current.CancellationToken);

        Assert.Equal(["execute:large", "finished:large", "execute:small", "finished:small"], journal);
        Assert.Equal(results, reported);
    }

    /// <summary>
    /// A plan the clean was cancelled before starting is still part of the run's results, so it is
    /// reported as well. A count summed from the reports then lands on the figure summed from the
    /// results, which is the figure the page states once the run is over.
    /// </summary>
    [Fact]
    public async Task APlanCancelledBeforeItStartedIsReportedToo()
    {
        var planner = new CleanupPlanner(
        [
            new StubProvider("first", bytes: 9_000),
            new StubProvider("second", bytes: 1_000),
        ]);

        var findings = await planner.PlanAllAsync(ct: TestContext.Current.CancellationToken);
        var reported = new ProgressRecorder<CleanupResult>();

        var results = await planner.ExecuteAsync(findings, reporters: new() { Finished = reported }, ct: new CancellationToken(canceled: true));

        Assert.Equal(2, results.Count);
        Assert.All(results, result => Assert.True(result.Interrupted));
        Assert.Equal(results, reported.Reports);
    }

    /// <summary>
    /// §5.6's negative asks whether Deguffer took a protected path that has gone missing, and a run
    /// is many plans. A provider handed only its own targets would find the folder the provider
    /// beside it deleted indistinguishable from a folder a stranger deleted, and report Deguffer's
    /// own deletion as somebody else's — the one direction that check must never fail in. So each
    /// provider is told what the whole run will destroy, not what it will destroy itself.
    /// </summary>
    [Fact]
    public async Task EveryProviderIsToldWhatTheWholeRunMayDestroy()
    {
        var deleter = new StubProvider("obj", bytes: 4_000, deletes: @"C:\Users\testuser\src\project\obj");
        var evictor = new StubProvider("nuget", bytes: 9_000);
        var planner = new CleanupPlanner([deleter, evictor]);

        await planner.ExecuteAsync(await planner.PlanAllAsync(ct: TestContext.Current.CancellationToken), ct: TestContext.Current.CancellationToken);

        // The delete-only provider learns both halves from the run rather than from its own plan:
        // the other provider's paths, and that §5.1's eviction command makes the reach unbounded.
        Assert.NotNull(deleter.ReachHandedOver);
        Assert.True(deleter.ReachHandedOver.Unbounded);
        Assert.Equal(deleter.ReachHandedOver, evictor.ReachHandedOver);
        Assert.Contains(@"C:\Users\testuser\src\project\obj", deleter.ReachHandedOver.TargetedPaths);
    }

    /// <summary>
    /// What one plan's removal left standing is evidence for every plan verified after it. A folder one
    /// provider's removal went into may be a folder another provider promised to leave, so every
    /// provider is handed the one record the whole run writes to — and the plan proving its survivors
    /// last reads what the plan before it left inside one.
    /// </summary>
    [Fact]
    public async Task APlanVerifiedLaterSeesWhatAnEarlierPlansRemovalLeftInsideItsFolder()
    {
        using var temp = new TempDirectory();
        var scratch = temp.CreateDirectory("scratch");
        var kept = temp.CreateDirectory("scratch", "kept");
        var working = temp.CreateDirectory("scratch", "kept", "work");

        var clearing = new StubProvider("clear", bytes: 1_000, deletes: scratch, leavesStanding: [working]);
        var keeping = new StubProvider("keep", bytes: 0, protects: kept);
        var planner = new CleanupPlanner([clearing, keeping]);

        var results = await planner.ExecuteAsync(await planner.PlanAllAsync(ct: TestContext.Current.CancellationToken), ct: TestContext.Current.CancellationToken);

        Assert.NotNull(clearing.ResidueHandedOver);
        Assert.Same(clearing.ResidueHandedOver, keeping.ResidueHandedOver);

        var check = Assert.Single(results.Single(r => r.ProviderId == "keep").Verification!.Checks);

        Assert.Equal(kept, check.Subject);
        Assert.Equal(VerificationOutcome.Entered, check.Outcome);
    }

    /// <summary>
    /// A tool's reading one plan took may stand for the next plan's only where no step of any plan acted
    /// between them, so every plan in a clean is handed the one record of what the clean set acting, and
    /// a second clean starts a record of its own: the time between two cleans is time Windows can change
    /// its component store in.
    /// </summary>
    [Fact]
    public async Task EveryPlanInACleanIsHandedOneRecordOfWhatTheCleanSetActing()
    {
        var first = new StubProvider("first", bytes: 1_000);
        var second = new StubProvider("second", bytes: 1_000);
        var planner = new CleanupPlanner([first, second]);
        var plans = await planner.PlanAllAsync(ct: TestContext.Current.CancellationToken);

        await planner.ExecuteAsync(plans, ct: TestContext.Current.CancellationToken);
        var firstClean = first.ActivityHandedOver;

        Assert.NotNull(firstClean);
        Assert.Same(firstClean, second.ActivityHandedOver);

        await planner.ExecuteAsync(plans, ct: TestContext.Current.CancellationToken);

        Assert.NotNull(first.ActivityHandedOver);
        Assert.NotSame(firstClean, first.ActivityHandedOver);
    }

    /// <summary>
    /// A survivor that had gone before the clean began is somebody else's doing, whichever plan in the
    /// run was working in the folder around it. The run reads what has gone before its first deletion.
    /// </summary>
    [Fact]
    public async Task ASurvivorGoneBeforeTheRunBeganWasRemovedFromOutside()
    {
        using var temp = new TempDirectory();
        var scratch = temp.CreateDirectory("scratch");
        var kept = temp.CreateDirectory("scratch", "kept");

        var clearing = new StubProvider("clear", bytes: 1_000, deletes: scratch);
        var keeping = new StubProvider("keep", bytes: 0, protects: kept);
        var planner = new CleanupPlanner([clearing, keeping]);
        var plans = await planner.PlanAllAsync(ct: TestContext.Current.CancellationToken);

        Directory.Delete(kept);

        var results = await planner.ExecuteAsync(plans, ct: TestContext.Current.CancellationToken);

        var check = Assert.Single(results.Single(r => r.ProviderId == "keep").Verification!.Checks);

        Assert.Equal(VerificationOutcome.RemovedFromOutside, check.Outcome);
    }

    /// <summary>
    /// The run reads what has gone before its <em>first</em> deletion, not before each plan's. A
    /// survivor an earlier plan in the run took was standing when the run began, so it is the alarm
    /// for the plan verified after it, never somebody else's doing.
    /// </summary>
    [Fact]
    public async Task ASurvivorAnEarlierPlanInTheRunTookIsStillAFailure()
    {
        using var temp = new TempDirectory();
        var scratch = temp.CreateDirectory("scratch");
        var kept = temp.CreateDirectory("scratch", "kept");

        // Stands in for an over-reach: the first plan's removal takes the folder the second protects.
        var clearing = new StubProvider("clear", bytes: 1_000, deletes: scratch, onExecute: () => Directory.Delete(kept));
        var keeping = new StubProvider("keep", bytes: 0, protects: kept);
        var planner = new CleanupPlanner([clearing, keeping]);

        var results = await planner.ExecuteAsync(await planner.PlanAllAsync(ct: TestContext.Current.CancellationToken), ct: TestContext.Current.CancellationToken);

        var check = Assert.Single(results.Single(r => r.ProviderId == "keep").Verification!.Checks);

        Assert.Equal(VerificationOutcome.Failed, check.Outcome);
    }

    /// <summary>Records each report, then acts on it, as a caller's handler would.</summary>
    private sealed class RecordThen<T>(ProgressRecorder<T> recorder, Action<T> then) : IProgress<T>
    {
        public void Report(T value)
        {
            recorder.Report(value);
            then(value);
        }
    }

    private sealed class StubProvider(
        string id,
        long bytes,
        bool present = true,
        SafetyTier tier = SafetyTier.RegenerableCache,
        List<string>? journal = null,
        bool awaitingSourceFolders = false,
        IReadOnlyList<double>? reports = null,
        bool planStepWithoutEstimate = false,
        string? deletes = null,
        string? protects = null,
        bool protectsByRule = false,
        IReadOnlyList<string>? leavesStanding = null,
        Action? onExecute = null,
        Exception? planFails = null) : ICleanupProvider
    {
        public Task<IReadOnlyList<CleanedPlace>> CleanedPlacesAsync(CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<CleanedPlace>>([]);

        public bool IsAwaitingSourceFolders => awaitingSourceFolders;

        public IReadOnlyList<ToolRoot> ToolRoots => [];

        public ToolRootScope ToolRootScope => ToolRootScope.None;

        public Task<IReadOnlyList<ToolRoot>> DiscoverToolRootsAsync(CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<ToolRoot>>([]);

        public bool WasExecuted { get; private set; }

        /// <summary>What the planner said the whole run may destroy, for §5.6's negative.</summary>
        public RunReach? ReachHandedOver { get; private set; }

        /// <summary>The record of what the run's removals left standing, as the planner handed it over.</summary>
        public RunResidue? ResidueHandedOver { get; private set; }

        /// <summary>The record of what the run set acting on the machine, as the planner handed it over.</summary>
        public RunActivity? ActivityHandedOver { get; private set; }

        public void InvalidateCaches() => Note($"invalidate:{id}");

        public PassHold HoldCaches()
        {
            Note($"hold:{id}");

            return new PassHold(() => Note($"release:{id}"));
        }

        /// <summary>The token the planner started this provider's early work under, once it has.</summary>
        public CancellationToken? PassToken { get; private set; }

        public Task BeginPass(PassStart start)
        {
            Note($"begin:{id}");
            PassToken = start.Token;
            return Task.CompletedTask;
        }

        public string Id => id;

        public string Name => id;

        public SafetyTier Tier => tier;

        public StepGrain Grain => StepGrain.Parts;

        public string WhatHappensOnNextUse => "Nothing.";

        public ProviderBasis Basis => ProviderBasis.Observed;

        public ProviderDescription Description { get; } = new()
        {
            Category = ProviderCategory.TemporaryFiles,
            Application = "A stub, standing in for a real toolchain.",
            Publisher = "Nobody.",
            Purpose = "Nothing. This provider exists only for this test.",
            Recommendation = "Nothing to recommend.",
        };

        public Task<bool> IsPresentAsync(CancellationToken ct = default) => Task.FromResult(present);

        /// <summary>Locked, because a pass plans several providers at once and they share one journal.</summary>
        private void Note(string entry)
        {
            if (journal is null)
            {
                return;
            }

            lock (journal)
            {
                journal.Add(entry);
            }
        }

        public Task<CleanupPlan> PlanAsync(MinimumAge keep = default, IProgress<ScanSize>? counted = null, CancellationToken ct = default)
        {
            Note($"plan:{id}");
            return planFails is null ? Task.FromResult(NewPlan()) : Task.FromException<CleanupPlan>(planFails);
        }

        private CleanupPlan NewPlan() => new()
        {
            ProviderId = id,
            ProviderName = id,
            Tier = Tier,
            WhatHappensOnNextUse = WhatHappensOnNextUse,
            Steps = (bytes, planStepWithoutEstimate, deletes) switch
            {
                (0, false, null) => [],

                // A path rather than a command, for the run-reach assertions: §5.1's command step
                // contributes no target and makes the whole run unbounded, so a plan built from one
                // cannot show what a delete-only provider is told about the run around it.
                (_, _, { } path) =>
                    [new DeleteDirectoryStep(path, "Output") { Estimated = new ScanSize(bytes, bytes) }],

                _ => [new RunCommandStep("tool", "clear", "Clear") { WhenCancelled = CancelledCommand.Ended, Estimated = new ScanSize(bytes, bytes) }],
            },
            ProtectedPaths = protects is null
                ? []
                :
                [
                    new ProtectedPath(
                        protects,
                        "Withheld from this plan.",
                        PresenceBefore: LongPath.ProbeDirectory(protects),
                        Withheld: protectsByRule ? Withholding.None : Withholding.TooRecent),
                ],
        };

        public Task<CleanupResult> ExecuteAsync(
            CleanupPlan plan,
            RunReach? runReach = null,
            RunResidue? residue = null,
            RunActivity? activity = null,
            IProgress<double>? progress = null,
            IProgress<CommandUnderway?>? underway = null,
            CancellationToken ct = default)
        {
            WasExecuted = true;
            ReachHandedOver = runReach;
            ResidueHandedOver = residue;
            ActivityHandedOver = activity;
            Note($"execute:{id}");

            // Stands in for what a plan's own removal does to the disk, for a test of what a later plan
            // in the run finds.
            onExecute?.Invoke();

            // Stands in for what a real removal records about the folders it could not take.
            if (deletes is not null && leavesStanding is not null)
            {
                residue?.Record(deletes, leavesStanding);
            }

            // Stands in for the fractions a real removal emits as it works through a tree.
            foreach (var fraction in reports ?? [])
            {
                progress?.Report(fraction);
            }

            // The real verifier rather than an empty result, so a test can tell a plan that was
            // verified from one that was merely handed over.
            return Task.FromResult(new CleanupResult
            {
                ProviderId = id,
                ProviderName = id,
                Verification = PlanVerifier.Verify(plan, runReach, residue, ct, new VerificationSources(Volumes: new FakeVolumeInventory())),
            });
        }

        public Task<VerificationResult> VerifyAsync(
            CleanupPlan plan, RunReach? runReach = null, RunResidue? residue = null, CancellationToken ct = default) =>
            Task.FromResult(new VerificationResult());
    }
}
