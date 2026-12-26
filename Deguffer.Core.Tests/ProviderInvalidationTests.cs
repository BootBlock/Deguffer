using System.Linq.Expressions;
using System.Reflection;
using System.Runtime.CompilerServices;
using Deguffer.Core.Cloud;
using Deguffer.Core.Configuration;
using Deguffer.Core.Execution;
using Deguffer.Core.InstalledApps;
using Deguffer.Core.Profiles;
using Deguffer.Core.Providers;
using Deguffer.Core.Safety;
using Deguffer.Core.Scanning;
using Deguffer.Core.SystemProtection;
using Deguffer.Core.VirtualDisks;
using Deguffer.Testing;
using Xunit.Sdk;

namespace Deguffer.Core.Tests;

/// <summary>
/// <see cref="Execution.CleanupPlanner.PlanAllAsync"/> invalidates every provider before planning, so a
/// rescan measures where a tool keeps its cache now rather than where it kept it last time. A
/// provider that memoises a resolved location has to clear it for that to hold, and the base
/// <see cref="CleanupProviderBase.InvalidateCaches"/> only clears the shared collaborators.
///
/// npm and NuGet both memoised a location and did not clear it, and nothing failed — the defect was
/// found by reading the providers side by side. These tests hold the invariant over every provider
/// that exists rather than over the ones someone thought to write a test for, so the next
/// <c>_resolvedX</c> field is caught by construction.
/// </summary>
public sealed class ProviderInvalidationTests : IDisposable
{
    private readonly TempDirectory _temp = new();
    private readonly FakeUserEnvironment _environment;

    /// <summary>
    /// One for a provider and every collaborator built for it, so none of them asks the machine
    /// running the suite where its volumes are.
    /// </summary>
    private readonly FakeVolumeInventory _volumes = new();

    public ProviderInvalidationTests() => _environment = new FakeUserEnvironment(_temp.Path);

    public void Dispose() => _temp.Dispose();

    /// <summary>
    /// Mutable state on a provider is memoised machine knowledge — every field here today holds a
    /// location resolved by asking the tool. Anything the provider must keep across a rescan belongs
    /// in a readonly field set at construction, so "mutable" is a sound stand-in for "memoised", and
    /// a future field that genuinely has to survive should have to argue for itself here.
    ///
    /// <para>A <see cref="PassMemo{T}"/> is memoised state in a readonly field, because the memo lives
    /// as long as the provider and only its answer is per pass. So it is found by its type, handed an
    /// answer, and asked afterwards whether it still holds one.</para>
    /// </summary>
    [Fact]
    public void EveryProviderClearsItsMemoisedStateOnInvalidation()
    {
        foreach (var type in ProviderTypes())
        {
            var provider = Construct(type);
            var fields = MemoisedFields(type);
            var memos = MemoFields(type);

            foreach (var field in fields)
            {
                field.SetValue(provider, Sentinel(field.FieldType, field));
            }

            foreach (var field in memos)
            {
                Remember(field, provider);
            }

            provider.InvalidateCaches();

            foreach (var field in memos)
            {
                Assert.False(
                    IsRemembered(field, provider),
                    $"{type.Name}.{field.Name} still held its answer after InvalidateCaches, so a rescan " +
                    "would reuse what the last pass found. Forget it in an InvalidateCaches override.");
            }

            foreach (var field in fields)
            {
                var remaining = field.GetValue(provider);

                Assert.True(
                    remaining is null,
                    $"{type.Name}.{field.Name} survived InvalidateCaches, so a rescan would reuse a " +
                    "location the tool may have stopped using. Clear it in an InvalidateCaches override.");
            }
        }
    }

    /// <summary>
    /// Every provider in the assembly, not only the registered ones: a provider is written before
    /// it is registered, and that is the window in which the field gets added.
    /// </summary>
    private static IReadOnlyList<Type> ProviderTypes() =>
    [
        .. typeof(CleanupProviderBase).Assembly
            .GetTypes()
            .Where(t => t is { IsAbstract: false } && t.IsSubclassOf(typeof(CleanupProviderBase)))
            .OrderBy(t => t.Name, StringComparer.Ordinal),
    ];

    /// <summary>
    /// Everything below <see cref="CleanupProviderBase"/>, not just the concrete type: if the
    /// command-based providers are ever factored onto a shared intermediate base, the memoised
    /// location moves with them and stopping at the leaf would quietly stop checking anything.
    /// The base class's own state is excluded because the base override is what clears it.
    /// </summary>
    private static IReadOnlyList<FieldInfo> MemoisedFields(Type type)
    {
        var fields = new List<FieldInfo>();

        for (var level = type; level is not null && level != typeof(CleanupProviderBase); level = level.BaseType)
        {
            fields.AddRange(level
                .GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly)
                .Where(f => !f.IsInitOnly));
        }

        return fields;
    }

    /// <summary>
    /// Every <see cref="PassMemo{T}"/> below <see cref="CleanupProviderBase"/>, for the reason
    /// <see cref="MemoisedFields"/> walks the bases.
    /// </summary>
    private static IReadOnlyList<FieldInfo> MemoFields(Type type)
    {
        var fields = new List<FieldInfo>();

        for (var level = type; level is not null && level != typeof(CleanupProviderBase); level = level.BaseType)
        {
            fields.AddRange(level
                .GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly)
                .Where(f => f.FieldType.IsGenericType && f.FieldType.GetGenericTypeDefinition() == typeof(PassMemo<>)));
        }

        return fields;
    }

    /// <summary>
    /// Hand the memo a sentinel answer through its own <c>Get</c>, and check it took it: a sentinel the
    /// memo declined, such as a null, would let the check after invalidation pass whatever the provider
    /// did.
    /// </summary>
    private static void Remember(FieldInfo field, object provider)
    {
        var memo = field.GetValue(provider)!;
        var answer = field.FieldType.GetGenericArguments()[0];
        var work = Expression.Lambda(
                typeof(Func<>).MakeGenericType(answer),
                Expression.Constant(Sentinel(answer, field), answer))
            .Compile();

        field.FieldType.GetMethod(nameof(PassMemo<object>.Get))!.Invoke(memo, [work]);

        Assert.True(
            IsRemembered(field, provider),
            $"{field.DeclaringType?.Name}.{field.Name} would not take a sentinel answer, so its invalidation went unchecked.");
    }

    private static bool IsRemembered(FieldInfo field, object provider) =>
        (bool)field.FieldType
            .GetProperty(nameof(PassMemo<object>.IsRemembered), BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)!
            .GetValue(field.GetValue(provider))!;

    /// <summary>
    /// Stands in for an answer the provider resolved by asking the tool. The value is never read,
    /// only observed to have been discarded, so any non-null of the right type will do.
    /// </summary>
    private static object Sentinel(Type type, FieldInfo field) =>
        type == typeof(string) ? "sentinel"
        : type.IsAssignableFrom(typeof(string[])) ? new[] { "sentinel" }
        : EmptyOfElementType(type)
        ?? Completed(type)
        ?? Constructed(type)
        ?? Uninitialised(type)
        ?? OneCase(type)
        ?? (type.IsValueType ? Activator.CreateInstance(type) : null)
        ?? throw new XunitException(
            $"{field.DeclaringType?.Name}.{field.Name} holds a {type.Name}, which this test " +
            "cannot fabricate a value for. Extend Sentinel so the field is still covered.");

    /// <summary>
    /// An empty array of the field's own element type, for a provider that memoises a collection
    /// rather than a single location — a discovery pass over the disk being the first.
    ///
    /// Empty rather than populated, because the elements would have to be fabricated too and this
    /// test never reads them. What it asserts is that the reference was discarded, and an empty
    /// collection is as discardable as a full one.
    /// </summary>
    private static object? EmptyOfElementType(Type fieldType)
    {
        if (!fieldType.IsGenericType)
        {
            return null;
        }

        var element = fieldType.GetGenericArguments()[0];

        return fieldType.IsAssignableFrom(element.MakeArrayType())
            ? Array.CreateInstance(element, 0)
            : null;
    }

    /// <summary>
    /// A finished task, for a provider that memoises the question it asked rather than the answer, so
    /// that the callers of one planning pass share a single subprocess — the driver store's listing
    /// being the first.
    /// </summary>
    private static object? Completed(Type fieldType) =>
        fieldType.IsGenericType && fieldType.GetGenericTypeDefinition() == typeof(Task<>)
            ? typeof(Task).GetMethod(nameof(Task.FromResult))!
                .MakeGenericMethod(fieldType.GetGenericArguments()[0])
                .Invoke(null, [null])
            : null;

    /// <summary>
    /// An instance of the record a provider memoises when the answer it remembers is several values
    /// rather than one path — where a tool was found, and whether the tool itself said so.
    ///
    /// Built through the type's own constructor with a default for each parameter. The values are
    /// never read: what this test asserts is that the reference was discarded, so any instance of
    /// the right type will do.
    /// </summary>
    private static object? Constructed(Type fieldType)
    {
        if (fieldType.GetConstructors() is not [var constructor])
        {
            return null;
        }

        var arguments = constructor
            .GetParameters()
            .Select(p => p.ParameterType.IsValueType ? Activator.CreateInstance(p.ParameterType) : null)
            .ToArray();

        return constructor.Invoke(arguments);
    }

    /// <summary>
    /// An instance of a class whose only constructor is its own, for a provider that memoises the
    /// result of one pass whose collaborators that pass supplied, the After Effects examination being
    /// the first. No constructor runs, because none can be called from here with values it accepts,
    /// and the instance is never read: this test asserts only that the reference was discarded.
    /// </summary>
    private static object? Uninitialised(Type fieldType) =>
        fieldType is { IsClass: true, IsAbstract: false } && fieldType.GetConstructors().Length == 0
            ? RuntimeHelpers.GetUninitializedObject(fieldType)
            : null;

    /// <summary>
    /// One case of an abstract record whose cases are nested in it, for a provider that memoises which
    /// of several outcomes it reached, Scoop's resolution being the first. Built as
    /// <see cref="Constructed"/> builds a record, and never read.
    /// </summary>
    private static object? OneCase(Type fieldType) =>
        fieldType.IsAbstract
        && fieldType.GetNestedTypes().FirstOrDefault(nested => !nested.IsAbstract && fieldType.IsAssignableFrom(nested)) is { } @case
            ? Constructed(@case)
            : null;

    /// <summary>
    /// Through the fakes, so this proves the invalidation rule without npm, NuGet or PlatformIO
    /// installed and without disturbing the real shared collaborators.
    /// </summary>
    private CleanupProviderBase Construct(Type type)
    {
        var constructors = type.GetConstructors();

        Assert.True(
            constructors.Length == 1,
            $"{type.Name} has {constructors.Length} constructors, so this test cannot tell which one " +
            "to build it with and its invalidation would go unchecked.");

        // Every parameter has to be something this test can supply from a fake. That is the property
        // worth holding rather than a fixed signature: a provider may legitimately need a dependency
        // of its own beyond the four shared collaborators — approved source roots are the first —
        // but one taking something that can only come from the real machine would quietly drop out
        // of this sweep, which is exactly how the npm and NuGet defect went unnoticed.
        var arguments = constructors[0].GetParameters().Select(p => Argument(type, p.ParameterType)).ToArray();

        return (CleanupProviderBase)constructors[0].Invoke(arguments);
    }

    private object Argument(Type provider, Type parameter) =>
        parameter == typeof(IUserEnvironment) ? _environment
        : parameter == typeof(IProcessRunner) ? new FakeProcessRunner()
        : parameter == typeof(IProcessInspector) ? FakeProcessInspector.NothingRunning
        : parameter == typeof(IDirectoryScanner)
            ? new DirectoryScanner(FakeMftSourceFactory.Unavailable(FallbackReason.NotElevated))
        : parameter == typeof(SourceRootStore) ? new SourceRootStore(_environment)
        : parameter == typeof(EmulatorFolderStore) ? new EmulatorFolderStore(_environment)
        : parameter == typeof(SourceDirectoryDiscovery)
            ? new SourceDirectoryDiscovery(new FakeDirectoryScanner(), new FakeVolumeInventory())
        : parameter == typeof(ILiveTreeInspector) ? FakeLiveTreeInspector.NothingLive
        : parameter == typeof(TrackedFileCheck) ? new TrackedFileCheck(_environment, new FakeProcessRunner())
        : parameter == typeof(ProtectionScope) ? ProtectionScope.Everything
        : parameter == typeof(ClaudeCodeTranscriptAnswers) ? new ClaudeCodeTranscriptAnswers(ClaudeCodeTranscriptReader.Default)
        : parameter == typeof(SquirrelDiscovery) ? new SquirrelDiscovery(_environment)
        : parameter == typeof(SteamDiscovery) ? new SteamDiscovery(_environment)
        : parameter == typeof(CargoTargetSurvey) ? new CargoTargetSurvey()
        : parameter == typeof(GodotProjectSurvey) ? new GodotProjectSurvey()
        : parameter == typeof(SymbolStoreDiscovery)
            ? new SymbolStoreDiscovery(_environment, new FakeSystemDirectories(_temp.Path), _volumes)
        : parameter == typeof(ChromiumUserDataDiscovery) ? new ChromiumUserDataDiscovery(_environment)
        : parameter == typeof(RowDeclarations) ? new RowDeclarations()
        : parameter == typeof(TempFolderListings) ? new TempFolderListings()
        : parameter == typeof(RetroArchDiscovery)
            ? new RetroArchDiscovery(_environment, system: new FakeSystemDirectories(_temp.Path), volumes: _volumes)
        : parameter == typeof(ClaudeCodeSessionRegistry)
            ? new ClaudeCodeSessionRegistry(_environment, FakeProcessInspector.NothingRunning, volumes: _volumes)
        : parameter == typeof(ClaudeCodeProjectsDiscovery) ? new ClaudeCodeProjectsDiscovery(_environment, volumes: _volumes)
        : parameter == typeof(IVolumeInventory) ? _volumes
        : parameter == typeof(ISystemDirectories) ? new FakeSystemDirectories(_temp.Path)
        : parameter == typeof(MachineWideProgram) ? new MachineWideProgram(static _ => null)
        : parameter == typeof(ToolAnswerMemory) ? new ToolAnswerMemory(new ManualTimeProvider())
        : parameter == typeof(ICurrentPreferences) ? new FakePreferences(AppPreferences.Default)
        : parameter == typeof(TimeProvider) ? new ManualTimeProvider()

        // The shipped values, which open none of the machine's devices to learn what they are.
        : parameter == typeof(ScanTuner) ? ScanTuner.Shipped

        // Never the real one: it would empty the Recycle Bin of whoever ran the suite.
        : parameter == typeof(IRecycleBinEmptier) ? new FakeRecycleBinEmptier()

        // Never the real one: it would walk and unpin the cloud accounts of whoever ran the suite.
        : parameter == typeof(ICloudFiles) ? new FakeCloudFiles()

        // Never the real one: it would remove the previous Windows installation of whoever ran the suite.
        : parameter == typeof(IDiskCleanupHandlers) ? FakeDiskCleanupHandlers.Windows()
        : parameter == typeof(ISystemProtection) ? new FakeSystemProtection()

        // Never the real one: it would read the Delivery Optimization cache of whoever ran the suite.
        : parameter == typeof(IDeliveryOptimizationStatus) ? FakeDeliveryOptimizationStatus.Reporting(0)

        // Never the real one either: it would register the Hyper-V machines of whoever ran the suite.
        : parameter == typeof(IHyperVManagement) ? new FakeHyperV()

        // Never the real one: it would remove the profiles of the machine that ran the suite.
        : parameter == typeof(IUserProfiles) ? new FakeUserProfiles(Path.Combine(_temp.Path, "Users"))

        // Never the real one: it would read the machine's installed programs.
        : parameter == typeof(IUninstallRegistry) ? new FakeUninstallRegistry()
        : parameter == typeof(IWindowsServicing) ? FakeWindowsServicing.Settled
        : parameter == typeof(OwnServicingCalls) ? new OwnServicingCalls(FakeWindowsServicing.Settled)

        // Never the real one: it would list the driver store of whoever ran the suite.
        : parameter == typeof(IDriverStore) ? new FakeDriverStore()

        // Built on a fake runner: the real DISM would analyse the component store of whoever ran the suite.
        : parameter == typeof(ComponentStoreAnalysis)
            ? new ComponentStoreAnalysis(new FakeSystemDirectories(_temp.Path), new FakeProcessRunner(), new OwnServicingCalls(FakeWindowsServicing.Settled))
        : parameter == typeof(ComponentStoreSettlement) ? new ComponentStoreSettlement(_environment)
        : parameter == typeof(INamedMutexes) ? FakeNamedMutexes.None
        : parameter == typeof(IReadOnlyList<ITemporaryFolderTenant>) ? Array.Empty<ITemporaryFolderTenant>()
        : throw new XunitException(
            $"{provider.Name} takes a {parameter.Name}, which this test cannot fabricate from a fake. " +
            "Extend Argument so the provider is still covered.");
}
