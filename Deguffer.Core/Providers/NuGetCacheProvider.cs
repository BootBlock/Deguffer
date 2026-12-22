using System.Collections.Frozen;
using Deguffer.Core.Execution;
using Deguffer.Core.Safety;
using Deguffer.Core.Scanning;

namespace Deguffer.Core.Providers;

/// <summary>
/// NuGet's global packages folder and HTTP cache (~10 GB on the audited machine).
///
/// §5.1 in its purest form: <c>dotnet nuget locals all --clear</c> cleared four separate
/// locations, two of which were not under <c>.nuget</c> at all. A path-based cleaner would have
/// missed ~3 GB, so the plan calls the tool and lets it decide what to remove. The locations are
/// read back from <c>--list</c> purely so the reclaim can be measured and reported.
/// </summary>
public sealed class NuGetCacheProvider : CleanupProviderBase, ITemporaryFolderTenant
{
    /// <summary>
    /// NuGet's locations for the plan, Explore and the duplicate search: the memory's where it trusts
    /// its answer, and otherwise the pass's one ask of NuGet (<see cref="_askedLocals"/>).
    /// </summary>
    private readonly PassMemo<Task<NuGetLocals>> _resolvedLocals = new();

    /// <summary>
    /// NuGet's locations asked of NuGet now, for the temporary-folder row's claim, and for the plan
    /// where the memory cannot answer, so one start of <c>dotnet</c> serves both.
    /// </summary>
    private readonly PassMemo<Task<NuGetLocals>> _askedLocals = new();

    private readonly ISystemDirectories _systemDirectories;
    private readonly ToolAnswerMemory _memory;

    /// <param name="environment">The profile, the PATH and the variables <c>dotnet</c> is started with.</param>
    /// <param name="runner">Starts <c>dotnet</c>.</param>
    /// <param name="inspector">Tells whether Visual Studio, MSBuild or the compiler server is running.</param>
    /// <param name="scanner">Measures the caches.</param>
    /// <param name="volumes">The volumes a location NuGet reports may be reached through.</param>
    /// <param name="systemDirectories">Where the machine-wide NuGet configuration is.</param>
    /// <param name="memory">
    /// Where NuGet's answer about its locations is kept while nothing it read has changed: the memory
    /// for <paramref name="runner"/> when null, which is the process-wide one for the real runner.
    /// </param>
    public NuGetCacheProvider(
        IUserEnvironment? environment = null,
        IProcessRunner? runner = null,
        IProcessInspector? inspector = null,
        IDirectoryScanner? scanner = null,
        IVolumeInventory? volumes = null,
        ISystemDirectories? systemDirectories = null,
        ToolAnswerMemory? memory = null)
        : base(
            environment ?? UserEnvironment.Current,
            runner ?? ProcessRunner.Default,
            inspector ?? ProcessInspector.Default,
            scanner,
            volumes: volumes)
    {
        _systemDirectories = systemDirectories ?? SystemDirectories.Current;
        _memory = memory ?? ToolAnswerMemory.For(runner);
    }

    public override string Id => "nuget";

    public override string Name => "NuGet package cache";

    public override SafetyTier Tier => SafetyTier.RegenerableCache;

    public override StepGrain Grain => StepGrain.Parts;

    public override string WhatHappensOnNextUse =>
        "The next restore re-downloads packages from your configured feeds. Projects and their configuration are untouched.";

    public override ProviderBasis Basis => ProviderBasis.Observed;

    public override ProviderDescription Description { get; } = new()
    {
        Category = ProviderCategory.PackageCaches,
        Application = "NuGet, the package manager for .NET",
        Publisher = "Microsoft and the .NET Foundation",
        Purpose = "NuGet keeps several caches in your profile: the downloaded package archives, "
            + "the extracted global packages folder every project builds against, and the "
            + "responses from the feeds it has queried.",
        Recommendation = "Deguffer asks the .NET SDK to clear them with its own command, which "
            + "reaches locations a path-based rule would miss. A restore fetches whatever is "
            + "missing from the feeds the machine is already configured for.",
    };

    protected override IReadOnlyList<string> ConflictingProcessNames => ["devenv", "MSBuild", "VBCSCompiler"];

    /// <summary>
    /// The two caches NuGet keeps under <c>%LOCALAPPDATA%\NuGet</c>: the HTTP cache, and the cache
    /// of what each plugin said it can do. Anything else there is not a cache NuGet's command
    /// clears, so it is Tier 4 by construction.
    /// </summary>
    private static readonly FrozenSet<string> LocalCacheNames =
        FrozenSet.Create(StringComparer.OrdinalIgnoreCase, "v3-cache", "plugins-cache");

    /// <summary>The one cache NuGet keeps under <c>.nuget</c>.</summary>
    private static readonly FrozenSet<string> ProfileCacheNames =
        FrozenSet.Create(StringComparer.OrdinalIgnoreCase, "packages");

    private const string NotACacheReason =
        "Not one of NuGet's caches, so NuGet's own command leaves it alone.";

    /// <summary>NuGet's folder in the profile, which holds the packages folder beside its configuration.</summary>
    private string ProfileFolder => Path.Combine(Environment.UserProfile, ".nuget");

    /// <summary>NuGet's folder in the local application data, which holds its HTTP and plugin caches.</summary>
    private string LocalFolder => Path.Combine(Environment.LocalAppData, "NuGet");

    /// <summary>The user's NuGet configuration, which may hold credentials for private feeds.</summary>
    private string UserConfiguration => Path.Combine(Environment.RoamingAppData, "NuGet", "NuGet.Config");

    /// <summary>
    /// §5.2 as §7.1 needs it read from outside. <c>.nuget</c> mixes cache with configuration:
    /// <c>NuGet.Config</c> and the credential-provider plugins under <c>plugins</c> sit beside the
    /// packages folder. <c>%LOCALAPPDATA%\NuGet</c> holds two caches, and nothing else in it is one.
    ///
    /// <para>The locations <c>dotnet nuget locals --list</c> reports are deliberately absent, here
    /// and from <see cref="DiscoverToolRootsAsync"/>. Each is a cache the plan clears, and the plan
    /// protects nothing it derives from them, so a declaration over one could only refuse what the
    /// Storage page offers. These are the documented defaults, and a declaration can only ever
    /// refuse — so naming them costs nothing and covers the ordinary machine.</para>
    /// </summary>
    public override IReadOnlyList<ToolRoot> ToolRoots =>
    [
        ToolRoot.Folders(
            ProfileFolder,
            "This is NuGet's own folder. Deguffer clears the downloaded packages inside it and "
            + "nothing else, because the NuGet.Config beside them may hold credentials for your "
            + "private feeds, and the plugins beside them sign in to those feeds.",
            ProfileCacheNames.Contains),

        ToolRoot.Folders(
            LocalFolder,
            "This is NuGet's own folder. Deguffer clears the HTTP and plugin caches inside it and "
            + "nothing else, because nothing else in it is one of NuGet's caches.",
            LocalCacheNames.Contains),

        new ToolRoot(
            UserConfiguration,
            "This is your NuGet configuration, and it may hold credentials for your private feeds. "
            + "Deguffer never removes it.",
            static _ => false),
    ];

    /// <summary>
    /// The three roots themselves, all at documented defaults. The locals NuGet reports are never
    /// roots, so its answer is not needed to bound them.
    /// </summary>
    public override ToolRootScope ToolRootScope => ToolRootScope.Under(ProfileFolder, LocalFolder, UserConfiguration);

    /// <summary>
    /// Every local <c>dotnet nuget locals all --clear</c> empties: each one <c>--list</c> reports, and
    /// the documented defaults as well, because <c>NUGET_PACKAGES</c>, <c>NUGET_HTTP_CACHE_PATH</c>
    /// or a <c>NuGet.Config</c> edit can move one back after a duplicate search has asked. Never
    /// the folders around them, where the configuration and the credential plugins are.
    /// </summary>
    public override async Task<IReadOnlyList<CleanedPlace>> CleanedPlacesAsync(CancellationToken ct = default)
    {
        IReadOnlyList<string> reported = Environment.FindExecutable("dotnet") is { } dotnet
            ? (await ResolveLocalsAsync(dotnet, ct).ConfigureAwait(false)).Paths
            : [];

        return
        [
            .. DefaultLocals().Concat(reported)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Select(CleanedPlace.Whole),
        ];
    }

    public override Task<bool> IsPresentAsync(CancellationToken ct = default) =>
        Task.FromResult(Environment.FindExecutable("dotnet") is not null);

    /// <summary>
    /// The locals NuGet reports are configuration: <c>NUGET_PACKAGES</c>, <c>NUGET_HTTP_CACHE_PATH</c>
    /// and a <c>NuGet.Config</c> edit all move them between one scan and the next, so the pass's answers
    /// are forgotten. The memory behind them keeps NuGet's answer only while everything NuGet read to
    /// give it (<see cref="NuGetInputs"/>) reads the same, and the claim asks NuGet afresh regardless.
    /// </summary>
    public override void InvalidateCaches()
    {
        _resolvedLocals.Forget();
        _askedLocals.Forget();
        base.InvalidateCaches();
    }

    /// <summary>
    /// NuGet's list of its cache locations, asked as the pass begins: <c>dotnet nuget</c> starts the .NET
    /// SDK and loads NuGet's command assemblies before it answers, which is most of this row's wait
    /// wherever the memory cannot answer.
    /// </summary>
    public override Task BeginPass(PassStart start) =>
        start.Ask(ct => Environment.FindExecutable("dotnet") is { } dotnet ? ResolveLocalsAsync(dotnet, ct) : Task.CompletedTask);

    /// <summary>
    /// NuGet's list asked afresh as the pass begins, for the claim below: the temporary-folder row
    /// walks nothing until the claim answers, and that row's turn comes near the end of the pass. Started
    /// for that row rather than by <see cref="BeginPass"/>, so a pass that plans the temporary folders
    /// alone has it, and a pass without them does not start <c>dotnet</c> where the memory answers.
    /// </summary>
    public Task BeginClaim(PassStart start) =>
        start.Ask(ct => Environment.FindExecutable("dotnet") is { } dotnet ? AskLocalsAfreshAsync(dotnet, ct) : Task.CompletedTask);

    /// <summary>
    /// NuGet's scratch folder, <c>NuGetScratch</c>, which its own command clears and which sits in
    /// the temporary folder.
    ///
    /// <para>Matched on the folder holding each local rather than on the name, because NuGet says
    /// where its locals are and the answer is configuration. The comparison is between folders: NuGet
    /// reports the temporary folder the way its own process sees it, which on a profile with a long
    /// folder name is the 8.3 short form, and <c>NUGET_SCRATCH</c> may name it through a letter
    /// <c>subst</c> made, or another mount of its volume.</para>
    ///
    /// <para><b>Asked of NuGet afresh, whatever the memory holds.</b> A claim spares an entry from the
    /// temporary-folder row's path-based deletion, so an input the memory missed would move what that
    /// row deletes (§5.2) rather than misstate a figure.</para>
    /// </summary>
    public async Task<IReadOnlyList<string>> ClaimedEntriesAsync(
        IReadOnlyList<string> folders,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(folders);

        if (Environment.FindExecutable("dotnet") is not { } dotnet)
        {
            return [];
        }

        var locals = (await AskLocalsAfreshAsync(dotnet, ct).ConfigureAwait(false)).Paths;
        var holders = locals
            .Select(local => (Local: local, Parent: Path.GetDirectoryName(local)))
            .Where(local => local.Parent is not null)
            .Select(local => (local.Local, Holder: Reach(local.Parent!)))
            .ToList();

        return
        [
            .. from folder in folders
               let reached = Reach(Path.TrimEndingDirectorySeparator(folder))
               from local in holders
               where reached.IsSameAs(local.Holder)
               let entry = Path.Combine(folder, Path.GetFileName(local.Local))

               // NuGet names its scratch folder whether or not it has made it, and a claim on an
               // entry that is not there would have the other row say it left something out.
               where LongPath.ProbeDirectory(entry) is not PathPresence.Absent
               select entry,
        ];
    }

    protected override async Task<CleanupPlan> BuildPlanAsync(MinimumAge keep, CancellationToken ct)
    {
        var dotnet = Environment.FindExecutable("dotnet");
        if (dotnet is null)
        {
            return EmptyPlan("The .NET SDK is not installed on this machine.");
        }

        var listed = await ResolveLocalsAsync(dotnet, ct).ConfigureAwait(false);
        var locals = listed.Paths;
        var found = ReachedDirectories.Of(locals);

        if (NothingToPlanFor(
                found,
                listed.Answered
                    ? "The .NET SDK is installed but none of its NuGet cache locations exist yet."
                    : "NuGet did not list its cache locations, and none of the documented defaults exist.") is { } nothing)
        {
            return nothing;
        }

        var present = found.Present;
        var measured = await MeasureAllAsync(present, ct).ConfigureAwait(false);

        var notes = new List<PlanNote>
        {
            new(PlanNoteSeverity.Information, listed.Answered
                ? "Cleared by NuGet itself, which reaches locations outside .nuget that a folder delete would miss: "
                  + string.Join(", ", present.Select(LongPath.Display))
                : "NuGet did not list its cache locations, so these are the documented defaults rather than this "
                  + "machine's settings: " + string.Join(", ", present.Select(LongPath.Display)) + ". NuGet's own "
                  + "command clears wherever NuGet really keeps its caches, which may not be these folders, so the "
                  + "figure may not describe what the command removes."),
        };

        // NuGet's command clears these too, so they are named rather than dropped: the figure above
        // leaves them out, by an amount nobody could measure.
        notes.AddRange(found.UnreachedNotes);

        if (measured.Note is { } scanNote)
        {
            notes.Add(scanNote);
        }

        if (BuildRunningProcessNote() is { } warning)
        {
            notes.Add(warning);
        }

        return new CleanupPlan
        {
            ProviderId = Id,
            ProviderName = Name,
            Tier = Tier,
            WhatHappensOnNextUse = WhatHappensOnNextUse,
            Steps =
            [
                new RunCommandStep(dotnet, "nuget locals all --clear", "Clear all NuGet caches using NuGet's own command")
                {
                    // NuGet takes a package folder holding its .nupkg.metadata as installed, so a clear ended
                    // part-way could leave a half-removed package that a restore then trusts. Left to finish.
                    WhenCancelled = CancelledCommand.Finishes,
                    Estimated = measured.Total,
                    MeasuredPaths = present,
                },
            ],
            ProtectedPaths = await BuildProtectedPathsAsync(locals, ct).ConfigureAwait(false),
            Notes = notes,
            Fallback = measured.Fallback,
            HasUnreadableRoot = found.CouldNotBeReached,
        };
    }

    /// <summary>
    /// §5.2 and §5.6. NuGet.Config's location cannot be assumed — on the audited machine it lived
    /// under <c>%APPDATA%\NuGet</c> rather than beside the packages folder — so probe both.
    ///
    /// <para>Both folders NuGet's command clears inside are named, and so is every child of them
    /// that is not one of its caches. Each is a sibling of a cache the command empties, which is
    /// exactly where an over-broad rule takes one with the other.</para>
    /// </summary>
    private Task<IReadOnlyList<ProtectedPath>> BuildProtectedPathsAsync(IReadOnlyList<string> locals, CancellationToken ct)
    {
        var profile = ProfileFolder;
        var local = LocalFolder;

        return ProtectAsync(
        [
            (UserConfiguration,
                "User NuGet configuration, which may hold private feed credentials."),
            (Path.Combine(profile, "NuGet.Config"),
                "The alternative NuGet.Config location — §5.2 says probe both."),
            (profile,
                "The .nuget root itself must survive; only its cache contents are cleared."),
            (Path.Combine(profile, "plugins"),
                "The credential-provider plugins NuGet runs to sign in to private feeds."),
            (local,
                "NuGet's folder in your local profile must survive; only the caches inside it are cleared."),
            .. Spared(profile, ProfileCacheNames, locals),
            .. Spared(local, LocalCacheNames, locals),
        ],
        ct);
    }

    /// <summary>
    /// The children of <paramref name="root"/> that NuGet's command leaves standing: every one not
    /// named in <paramref name="caches"/>, links included.
    ///
    /// <para>A child holding a location NuGet reported is left out. NuGet's settings can move a
    /// cache into any folder, and the command then empties it, so asserting that the folder holding
    /// it is unchanged would fail a successful run. Both sides are compared as folders, because NuGet
    /// reports a location the way its own process sees it, which can be the 8.3 short form, and a
    /// setting may name it through a letter <c>subst</c> made, or another mount of its volume.</para>
    /// </summary>
    private IEnumerable<(string Path, string Reason)> Spared(
        string root,
        FrozenSet<string> caches,
        IReadOnlyList<string> locals)
    {
        var scan = ChildDirectories.Under(root);
        var reported = locals.Select(Reach).ToList();

        return scan.Directories
            .Select(child => (child.Name, Path: LongPath.Display(child.FullName), Reason: NotACacheReason))
            .Concat(scan.Links.Select(link => (link.Name, Path: LongPath.Display(link.FullName), Reason: CacheLevelWalk.LinkReason)))
            .Where(child => !caches.Contains(child.Name)
                && !reported.Exists(Reach(child.Path).Holds))
            .Select(child => (child.Path, child.Reason));
    }

    /// <summary>
    /// The plan only sends NuGet its own clear (§5.1), so it may plan from a remembered answer: a missed
    /// input there misstates the figure and the survivors it asserts, and never moves what is removed.
    ///
    /// <para>Where the memory cannot answer, the plan awaits the ask the claim makes rather than
    /// starting <c>dotnet</c> beside it, whichever of the two comes first in the pass.</para>
    /// </summary>
    private Task<NuGetLocals> ResolveLocalsAsync(string dotnet, CancellationToken ct) =>
        _resolvedLocals.Get(() => _memory.TryRecall(LocalsQuestion(dotnet), out var remembered)
            ? Task.FromResult(remembered)
            : AskLocalsAfreshAsync(dotnet, ct));

    private Task<NuGetLocals> AskLocalsAfreshAsync(string dotnet, CancellationToken ct) =>
        _askedLocals.Get(() => _memory.AskAfreshAsync(LocalsQuestion(dotnet), ct));

    private ToolQuestion<NuGetLocals> LocalsQuestion(string dotnet)
    {
        var inputs = NuGetInputs.Of(dotnet, Environment, _systemDirectories);

        return new ToolQuestion<NuGetLocals>(
            $"nuget locals all --list|{dotnet}",
            Environment.ToolEnvironment,
            _ => inputs,
            static locals => locals.Answered,
            askCt => NuGetLocals.AskAsync(Runner, dotnet, DefaultLocals(), askCt));
    }

    /// <summary>Documented defaults, used only when NuGet declines to tell us.</summary>
    private IReadOnlyList<string> DefaultLocals() =>
    [
        Path.Combine(ProfileFolder, "packages"),
        Path.Combine(LocalFolder, "v3-cache"),
        Path.Combine(LocalFolder, "plugins-cache"),
        Path.Combine(Environment.TempPath, "NuGetScratch"),
    ];
}
