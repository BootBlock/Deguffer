using Deguffer.Core.Execution;
using Deguffer.Core.Providers;
using Deguffer.Core.Safety;
using Deguffer.Core.Scanning;

namespace Deguffer.Testing;

/// <summary>
/// A provider whose plan the test states, for the rules that read a finding and for the shell that
/// holds findings together. What it plans is whatever <see cref="Steps"/> and
/// <see cref="ProtectedPaths"/> say at the moment it is asked, so a test can change them between a
/// scan and the re-plan after a clean.
///
/// <para>Its clean is real where it matters to §5.6: each directory step it is handed is removed from
/// disk, and nothing else is, so a test asserts what survived by looking at the tree it built. The
/// planner's own verifier then checks the plan's protected paths, as it does for every provider.</para>
///
/// <para>Cancelled as the real executor is: it stops before the next step rather than throwing, says
/// it was <see cref="CleanupResult.Interrupted"/>, and verifies whatever happened.</para>
/// </summary>
public sealed class FakeCleanupProvider(string id, SafetyTier tier = SafetyTier.RegenerableCache) : ICleanupProvider, IAwaitsLongAnswer
{
    public string Id { get; } = id;

    public string Name { get; init; } = id;

    public SafetyTier Tier => tier;

    public StepGrain Grain { get; init; } = StepGrain.Items;

    public string WhatHappensOnNextUse => "Rebuilt on next use.";

    /// <summary>The kind of location it stands in for, which the list of what to scan groups by.</summary>
    public ProviderCategory Category { get; init; } = ProviderCategory.TemporaryFiles;

    /// <summary>
    /// Observed unless a test says otherwise, so a fake stands in for the providers whose rows may
    /// start ticked. A test of the researched rule sets it.
    /// </summary>
    public ProviderBasis Basis { get; init; } = ProviderBasis.Observed;

    public ProviderDescription Description => field ??= new()
    {
        Category = Category,
        Application = "A fake, standing in for a real toolchain.",
        Publisher = "Nobody.",
        Purpose = "Nothing. This provider exists only for tests.",
        Recommendation = "Nothing to recommend.",
    };

    public bool IsPresent { get; set; } = true;

    public bool IsAwaitingSourceFolders { get; set; }

    /// <summary>What the next plan offers.</summary>
    public IReadOnlyList<CleanupStep> Steps { get; set; } = [];

    /// <summary>What the next plan promises will be standing afterwards (§5.6).</summary>
    public IReadOnlyList<ProtectedPath> ProtectedPaths { get; set; } = [];

    /// <summary>Thrown by the next plan instead of returning one: a provider failing, or a scan cancelled under it.</summary>
    public Exception? PlanFailure { get; set; }

    /// <summary>
    /// Asked by its §5.6 verification every other path a protected path and the run's targets are
    /// reachable at, so a test states the mounts and letters rather than reading the machine's.
    /// </summary>
    private readonly FakeVolumeInventory _volumes = new();

    /// <summary>The fractions of its own work a clean reports, in order, as a removal of a large tree does.</summary>
    public IReadOnlyList<double> Fractions { get; set; } = [];

    /// <summary>
    /// Run once its clean has removed what it was handed: the machine changing as a clean changes it,
    /// such as the volume's free space moving, or what the next plan will find.
    /// </summary>
    public Action? AfterCleaning { get; set; }

    /// <summary>
    /// How each step's removal comes out, in place of deleting its folder, for a test that has Windows
    /// refuse part of a row. Null deletes the folder and reports everything removed.
    /// </summary>
    public Func<DeleteDirectoryStep, StepOutcome>? Removes { get; set; }

    /// <summary>
    /// The tool its clean waits on, reported as under way around <see cref="AfterCleaning"/> as a
    /// command step's tool is, so a Cancel pressed there is pressed while the tool runs. Null for a
    /// clean that runs no command.
    /// </summary>
    public CommandUnderway? Running { get; set; }

    /// <summary>Run each time it is planned, such as the user pressing Cancel while a re-plan is under way.</summary>
    public Action? WhilePlanning { get; set; }

    /// <summary>
    /// Awaited each time it is planned, after <see cref="WhilePlanning"/>, with the plan's token: a plan
    /// waiting on a tool, which ends when the pass stops it.
    /// </summary>
    public Func<CancellationToken, Task>? AwaitWhilePlanning { get; set; }

    /// <summary>
    /// Whether its plan waits on a long answer, so a pass is handed over before it lands. A test holds the
    /// answer back through <see cref="AwaitWhilePlanning"/>.
    /// </summary>
    public bool AwaitsLongAnswer { get; set; }

    /// <summary>Protects what <see cref="ProtectedPaths"/> names, as a location with no answer yet.</summary>
    public Task<UnansweredPlan> DescribeWaitAsync(CancellationToken ct = default)
    {
        var plan = new CleanupPlan
        {
            ProviderId = Id,
            ProviderName = Name,
            Tier = tier,
            WhatHappensOnNextUse = WhatHappensOnNextUse,
            ProtectedPaths = [.. ProtectedPaths.Select(path => path with { Withheld = Withholding.NoAnswerYet })],
        };

        return Task.FromResult(new UnansweredPlan(plan, plan with { WasNotExamined = true }));
    }

    /// <summary>How many times it has been planned. A re-plan that left it alone did not add to this.</summary>
    public int PlanCount { get; private set; }

    /// <summary>Every plan it was handed to clean, in order, as the planner narrowed it.</summary>
    public List<CleanupPlan> Executed { get; } = [];

    /// <summary>The tool roots it declares, as a test states them, which Explore's policy refuses beside.</summary>
    public IReadOnlyList<ToolRoot> ToolRoots { get; set; } = [];

    /// <summary>
    /// Where <see cref="ToolRoots"/> may lie: anywhere unless a test narrows it, so a test that states
    /// only roots has them read for every question.
    /// </summary>
    public ToolRootScope ToolRootScope { get; set; } = ToolRootScope.Anywhere;

    public Task<IReadOnlyList<ToolRoot>> DiscoverToolRootsAsync(CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<ToolRoot>>([]);

    /// <summary>What it says its clean can delete in, as a test states it.</summary>
    public IReadOnlyList<CleanedPlace> Cleaned { get; set; } = [];

    public Task<IReadOnlyList<CleanedPlace>> CleanedPlacesAsync(CancellationToken ct = default) =>
        Task.FromResult(Cleaned);

    public void InvalidateCaches()
    {
    }

    /// <summary>How many holds of what it builds for a pass have not ended.</summary>
    public int Holds => Volatile.Read(ref _holds);

    private int _holds;

    public PassHold HoldCaches()
    {
        Interlocked.Increment(ref _holds);
        return new PassHold(() => Interlocked.Decrement(ref _holds));
    }

    /// <summary>
    /// The tool query it starts as a pass begins, under the pass's bound as a provider's is, or null for
    /// a provider that starts nothing early.
    /// </summary>
    public Func<CancellationToken, Task>? EarlyQuery { get; set; }

    /// <summary>The clean its last pass directly followed, as the planner said, or null where it followed none.</summary>
    public RunActivity? Followed { get; private set; }

    /// <summary>The record of the last clean it ran in, or null before it ran in one.</summary>
    public RunActivity? RanIn { get; private set; }

    public Task BeginPass(PassStart start)
    {
        Followed = start.Follows;

        return EarlyQuery is null ? Task.CompletedTask : start.Ask(EarlyQuery);
    }

    public Task<bool> IsPresentAsync(CancellationToken ct = default) => Task.FromResult(IsPresent);

    /// <summary>
    /// The running figures its plan reports as counted so far, in order, before <see cref="WhilePlanning"/>
    /// runs: a provider part-way through measuring a large location.
    /// </summary>
    public IReadOnlyList<long> Counted { get; set; } = [];

    public async Task<CleanupPlan> PlanAsync(
        MinimumAge keep = default, IProgress<ScanSize>? counted = null, CancellationToken ct = default)
    {
        PlanCount++;

        foreach (var bytes in Counted)
        {
            counted?.Report(ScanSize.FromLengths(bytes));
        }

        WhilePlanning?.Invoke();

        if (AwaitWhilePlanning is { } waiting)
        {
            await waiting(ct).ConfigureAwait(false);
        }

        return PlanFailure is { } failure
            ? throw failure
            : new CleanupPlan
            {
                ProviderId = Id,
                ProviderName = Name,
                Tier = tier,
                WhatHappensOnNextUse = WhatHappensOnNextUse,
                Steps = Steps,
                ProtectedPaths = ProtectedPaths,
            };
    }

    public Task<CleanupResult> ExecuteAsync(
        CleanupPlan plan,
        RunReach? runReach = null,
        RunResidue? residue = null,
        RunActivity? activity = null,
        IProgress<double>? progress = null,
        IProgress<RunWait?>? underway = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(plan);

        Executed.Add(plan);
        RanIn = activity;

        List<StepOutcome> outcomes = [];
        var interrupted = false;

        foreach (var step in plan.Steps.OfType<DeleteDirectoryStep>())
        {
            if (ct.IsCancellationRequested)
            {
                interrupted = true;
                break;
            }

            if (Removes is { } removes)
            {
                outcomes.Add(removes(step));
                continue;
            }

            if (LongPath.DirectoryExists(step.Path))
            {
                Directory.Delete(LongPath.Extended(step.Path), recursive: true);
            }

            outcomes.Add(new StepOutcome(step.Description, Succeeded: true, step.EstimatedBytes, Refusals.None));
        }

        foreach (var fraction in Fractions)
        {
            progress?.Report(fraction);
        }

        if (Running is { } running)
        {
            underway?.Report(running);
        }

        AfterCleaning?.Invoke();

        if (Running is not null)
        {
            underway?.Report(null);
        }

        return Task.FromResult(new CleanupResult
        {
            ProviderId = Id,
            ProviderName = Name,
            Steps = outcomes,
            Interrupted = interrupted,
            Verification = PlanVerifier.Verify(plan, runReach, residue, CancellationToken.None, new VerificationSources(Volumes: _volumes)),
        });
    }

    public Task<VerificationResult> VerifyAsync(
        CleanupPlan plan,
        RunReach? runReach = null,
        RunResidue? residue = null,
        CancellationToken ct = default) =>
        Task.FromResult(PlanVerifier.Verify(plan, runReach, residue, ct, new VerificationSources(Volumes: _volumes)));
}
