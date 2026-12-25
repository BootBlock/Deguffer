using Deguffer.Core.Cloud;
using Deguffer.Core.Configuration;
using Deguffer.Core.Profiles;
using Deguffer.Core.Providers;
using Deguffer.Core.Safety;
using Deguffer.Core.Scanning;
using Deguffer.Core.SystemProtection;

namespace Deguffer.Core.Execution;

/// <summary>
/// The rows <see cref="CleanupPlanner.CreateDefault"/> builds that know where their location is, rather
/// than search the user's source folders for it (<see cref="SourceTreeRows"/>). Built together because
/// several share one listing, one finding or one analysis of the machine.
/// </summary>
internal static class CacheRows
{
    /// <summary>
    /// Every such row, in the order the planner lists them. What two or more of them share with a row
    /// built elsewhere is handed in, and what only they share is built here.
    /// </summary>
    public static IReadOnlyList<ICleanupProvider> Create(
        IUserEnvironment environment,
        SquirrelDiscovery squirrel,
        SteamDiscovery steam,
        RetroArchDiscovery retroArch,
        ClaudeCodeSessionRegistry claudeSessions,
        ClaudeCodeProjectsDiscovery claudeProjects,
        ILiveTreeInspector liveTrees,
        ICurrentPreferences preferences,
        RowDeclarations declarations,
        IDirectoryScanner scanner,
        IDirectoryScanner hardLinks,
        ScanTuner tuning,
        ProtectionScope scope)
    {
        // Every row that offers an entry of a temporary folder under the name of the tool that wrote
        // it, built and listed first so the "Temporary files" row can leave those entries to them.
        // They share one listing of each folder they examine, on the reasoning of the shared discoveries
        // the planner builds: the caches, installer downloads and logs rows each start from the
        // temporary folders themselves, which hold tens of thousands of entries on a developer's machine,
        // and unshared listings would read them in full once per row per pass. The Claude Code row reads
        // only a folder inside them, and shares the listing so that every row of this kind reads alike.
        var tempListings = new TempFolderListings();
        var nuget = new NuGetCacheProvider(environment, scanner: scanner);
        var toolCaches = new TempToolCacheProvider(
            environment, liveTrees: liveTrees, scanner: scanner, listings: tempListings);
        var installerDownloads = new TempInstallerDownloadProvider(
            environment, liveTrees: liveTrees, scanner: scanner, listings: tempListings);
        var toolLogs = new TempToolLogProvider(environment, liveTrees: liveTrees, scanner: scanner, listings: tempListings);
        var testBrowsers = new TestBrowserProfileProvider(environment, liveTrees: liveTrees, preferences: preferences, scanner: scanner);
        var afterEffects = new AfterEffectsDiskCacheProvider(environment, scanner: scanner);
        var claudeSnapshots = new ClaudeCodeCommandSnapshotProvider(
            environment, liveTrees: liveTrees, sessions: claudeSessions, scanner: scanner, listings: tempListings);

        // One finding for the two symbol rows, so a store two settings name is put on exactly one of them.
        var symbolStores = new SymbolStoreDiscovery(environment);
        var microsoftSymbols = new DebuggerSymbolCacheProvider(environment, scanner: scanner, discovery: symbolStores);
        var otherSymbols = new OtherServerSymbolCacheProvider(environment, scanner: scanner, discovery: symbolStores);

        // The routes that hand Windows a whole volume or a cloud account are given here and nowhere else
        // in the product. A provider takes each as a required argument, so a test builds one only by
        // naming a stand-in, and never inherits the one that empties its runner's Recycle Bin.
        var handlers = DiskCleanupHandlers.Default;

        // One analysis of the component store for both its rows: the analysis takes a minute or more,
        // and the cleanup and the reset ask it the same question.
        var componentStore = new ComponentStoreAnalysis(SystemDirectories.Current, ProcessRunner.Default, OwnServicingCalls.Current);

        // One record of what each of the store's cleanups left, because the reset settles the cleanup's
        // row as well as its own, within the session as across sessions.
        var componentStoreSettlement = new ComponentStoreSettlement(environment);

        // One walk for the two rows inside every Chromium user-data folder, on the same reasoning: each
        // lists every directory below both application-data roots to find the folders, and the folders
        // are the same for both.
        var chromium = new ChromiumUserDataDiscovery(environment, tuning, scope);

        return
        [
            nuget,
            new GradleCacheProvider(environment, declarations: declarations, scanner: scanner),
            new CoursierCacheProvider(environment, declarations: declarations, scanner: scanner),
            new IvyCacheProvider(environment, declarations: declarations, scanner: scanner),
            new NpmCacheProvider(environment, scanner: scanner),
            new PnpmStoreProvider(environment, scanner: hardLinks),
            new YarnClassicCacheProvider(environment, scanner: scanner),
            new BunInstallCacheProvider(environment, scanner: hardLinks),
            new ComposerCacheProvider(environment, scanner: scanner),
            new ArduinoCacheProvider(environment, scanner: scanner),
            new EspIdfArchiveProvider(environment, scanner: scanner),
            new ScoopCacheProvider(environment, scanner: scanner),
            new VsCodeCppToolsCacheProvider(environment, scanner: scanner),
            new DartAnalysisServerProvider(environment, declarations: declarations, scanner: scanner),
            new RoslynCacheProvider(environment, scanner: scanner),
            new JetBrainsSupersededSystemProvider(environment, scanner: scanner, tuning: tuning),
            toolCaches,
            new UvCacheProvider(environment, scanner: scanner),
            new PipCacheProvider(environment, scanner: scanner),
            new PoetryCacheProvider(environment, declarations: declarations, scanner: scanner),
            new PipenvCacheProvider(environment, declarations: declarations, scanner: scanner),
            new CondaCacheProvider(environment, scanner: scanner),
            new PreCommitStoreProvider(environment, scanner: scanner),
            new CargoCacheProvider(environment, scanner: scanner),
            new GoCacheProvider(environment, scanner: scanner),
            new ZigCacheProvider(environment, scanner: scanner),
            new DenoCacheProvider(environment, scanner: scanner),
            new ElectronCacheProvider(environment, scanner: scanner),
            new TypeScriptTypingsCacheProvider(environment, liveTrees: liveTrees, scanner: scanner),
            new NxSharedCacheProvider(environment, scanner: scanner, liveTrees: liveTrees),
            new CcacheProvider(environment, scanner: scanner),
            new SccacheProvider(environment, scanner: scanner),
            microsoftSymbols,
            otherSymbols,
            new MavenRepositoryProvider(environment, scanner: scanner),
            new VcpkgCacheProvider(environment, scanner: scanner),
            new ConanCacheProvider(environment, scanner: scanner),
            new ResticCacheProvider(environment, declarations: declarations, scanner: scanner),
            new KopiaCacheProvider(environment, declarations: declarations, scanner: scanner),
            new GpuShaderCacheProvider(environment, scanner: scanner),
            new ChromiumCacheProvider(environment, liveTrees: liveTrees, discovery: chromium, declarations: declarations, scanner: scanner),
            new ChromiumServiceWorkerStorageProvider(
                environment, liveTrees: liveTrees, discovery: chromium, declarations: declarations,
                scanner: scanner),
            new VsCodeCacheProvider(environment, declarations: declarations, scanner: scanner),
            new FirefoxCacheProvider(environment, scanner: scanner),
            new ThunderbirdCacheProvider(environment, scanner: scanner),
            new EpicLauncherWebCacheProvider(environment, declarations: declarations, scanner: scanner),
            new EpicLauncherContentCacheProvider(environment, scanner: scanner),
            new BattleNetCacheProvider(environment, scanner: scanner),
            new SteamCacheProvider(environment, discovery: steam, scanner: scanner),
            new SteamLibraryArtworkProvider(environment, discovery: steam, scanner: scanner),
            new SteamShaderCacheProvider(environment, discovery: steam, scanner: scanner),
            new EmulatorShaderCacheProvider(environment, scanner: scanner),
            new RetroArchDownloadProvider(environment, discovery: retroArch, scanner: scanner),
            new RetroArchThumbnailProvider(environment, discovery: retroArch, scanner: scanner),
            new UnrealDerivedDataCacheProvider(environment, scanner: scanner),
            new UnityGiCacheProvider(environment, scanner: scanner),
            new SpotifyCacheProvider(environment, scanner: scanner),
            new PlexTranscodeProvider(environment, scanner: scanner),
            new JellyfinTranscodeProvider(environment, scanner: scanner),
            new EmbyTranscodeProvider(environment, scanner: scanner),
            new AffinityModelCacheProvider(environment, scanner: scanner),
            new TopazModelsProvider(environment, scanner: scanner, liveTrees: liveTrees),
            new CaptureOneCacheProvider(environment, liveTrees: liveTrees, scanner: scanner),
            new ResolveRenderCacheProvider(environment, scanner: scanner),
            afterEffects,
            new AdobeMediaCacheProvider(environment, scanner: scanner),
            new RedshiftCacheProvider(environment, declarations: declarations, scanner: scanner),
            new CapCutCacheProvider(environment, scanner: scanner),
            new SquirrelStagingProvider(environment, discovery: squirrel, liveTrees: liveTrees, scanner: scanner),
            new PlatformIoCacheProvider(environment, scanner: scanner),
            new Stm32CubeFirmwareZipProvider(environment, scanner: scanner),
            new YarnBerryCacheProvider(environment, scanner: scanner),
            new PlaywrightBrowsersProvider(environment, liveTrees: liveTrees, scanner: scanner),
            new PuppeteerBrowsersProvider(environment, liveTrees: liveTrees, scanner: scanner),
            new VsCodeExtensionBrowsersProvider(environment, liveTrees: liveTrees, scanner: scanner),
            new VsCodeExtensionLeftoversProvider(environment, liveTrees: liveTrees, scanner: scanner),
            new LmStudioRuntimeProvider(environment, scanner: scanner),
            new HuggingFaceHubProvider(environment, scanner: scanner, liveTrees: liveTrees),
            new VagrantSupersededBoxProvider(environment, scanner: scanner),
            new PulumiPluginProvider(environment, scanner: scanner, liveTrees: liveTrees),
            testBrowsers,
            new SquirrelSupersededVersionProvider(environment, discovery: squirrel, liveTrees: liveTrees, scanner: scanner),
            new CapCutSupersededBuildProvider(environment, liveTrees: liveTrees, scanner: scanner),
            new AzureFunctionsToolsProvider(environment, liveTrees: liveTrees, scanner: scanner),
            new GraphicsDriverInstallerProvider(environment, liveTrees: liveTrees, scanner: scanner),
            new AutodeskInstallerProvider(environment, liveTrees: liveTrees, scanner: scanner),
            new ClaudeCodeDerivedStateProvider(
                environment, projects: claudeProjects, sessions: claudeSessions, declarations: declarations,
                scanner: scanner),
            claudeSnapshots,
            new RecycleBinProvider(ShellRecycleBinEmptier.Default, environment, preferences: preferences, scanner: scanner),
            new FileHistoryProvider(environment, preferences: preferences, scanner: scanner),
            new CloudLocalCopiesProvider(CloudFiles.Default, environment, scanner: scanner, tuning: tuning),
            new DropboxCacheProvider(environment, scanner: scanner),
            installerDownloads,
            toolLogs,
            new TempDirectoryProvider(
                environment,
                liveTrees: liveTrees,
                preferences: preferences,
                tenants: [nuget, toolCaches, installerDownloads, toolLogs, testBrowsers, afterEffects, claudeSnapshots, microsoftSymbols, otherSymbols],
                scanner: scanner),
            new DeliveryOptimizationProvider(environment, scanner: scanner),
            new PreviousWindowsInstallationProvider(handlers, environment, scanner: scanner),
            new UpgradeDiscardedFilesProvider(handlers, environment, scanner: scanner),
            new WindowsUpdateLeftoverProvider(environment, scanner: scanner),
            new DriverStoreProvider(handlers, environment, scanner: hardLinks),
            new ComponentStoreCleanupProvider(environment, analysis: componentStore, scanner: scanner, settlement: componentStoreSettlement),
            new ComponentStoreResetBaseProvider(environment, analysis: componentStore, scanner: scanner, settlement: componentStoreSettlement),
            new RestorePointProvider(WindowsSystemProtection.Default, environment, scanner: scanner),
            new OtherAccountProfilesProvider(WindowsUserProfiles.Default, environment, scanner: scanner),
            new CrashDumpProvider(environment, scanner: scanner),
            new WindowsServicingLogProvider(handlers, environment, scanner: scanner),
            new EpicLauncherLogProvider(environment, scanner: scanner),
            new BattleNetLogProvider(environment, scanner: scanner),
            new VsCodeLogProvider(environment, declarations: declarations, scanner: scanner),
            new ClaudeCodeMcpLogProvider(environment, scanner: scanner),
            new ClaudeCodeFileHistoryProvider(environment, sessions: claudeSessions, scanner: scanner),
            new ClaudeCodeConversationProvider(environment, projects: claudeProjects, sessions: claudeSessions, scanner: scanner, scope: scope),
            new VirtualDiskProvider(SystemDirectories.Current, environment, scanner: scanner),
            new HyperVDiskProvider(SystemDirectories.Current, environment, scanner: scanner),
            new VmwareDiskProvider(environment, scanner: scanner),
            new VirtualBoxDiskProvider(environment, scanner: scanner),
            new ModManagerDownloadProvider(SystemDirectories.Current, environment, scanner: scanner),
        ];
    }
}
