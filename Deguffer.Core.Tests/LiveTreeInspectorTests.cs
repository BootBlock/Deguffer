using System.Diagnostics;
using Deguffer.Core.Safety;
using Deguffer.Testing;

namespace Deguffer.Core.Tests;

/// <summary>
/// The live-tree veto, exercised against real live trees rather than against a fake.
///
/// A fake cannot establish that the Restart Manager answers without elevation, or that another
/// process's working directory is readable at all. Those are claims about this machine, and the
/// safety rule they carry — never delete a build directory somebody is using — is worth nothing if
/// they are wrong. So each test here starts a real second process, makes it hold a real path, and
/// asks.
///
/// One claim the code makes is deliberately not established here: that the Restart Manager refuses a
/// directory outright. It does, and that is why a provider has to name the file its tool locks — but
/// what is testable from outside is the consequence rather than the refusal, and it is the
/// consequence that carries the safety.
/// <see cref="ADeclaredLockFileThatIsADirectoryIsNeverAsked"/> covers it. Core's internals are
/// visible to this project, so <c>RestartManager</c> could be called directly; that is the reason
/// this stays a decision rather than a limit.
///
/// The helper processes are ordinary Windows programs started with a long wait, and each is stopped
/// in a <c>finally</c>. Nothing here needs elevation.
/// </summary>
public sealed class LiveTreeInspectorTests : IDisposable
{
    private readonly TempDirectory _temp = new();

    public void Dispose() => _temp.Dispose();

    /// <summary>
    /// A process whose working directory is inside the project makes the build directory live.
    ///
    /// This is the case a process-name check cannot reach and the one that matters most: a build in
    /// flight, or an editor with the solution open. Visual Studio was observed here — its working
    /// directory is the solution folder, and the process actually holding files inside <c>.vs</c> is
    /// a service host with a different name entirely.
    /// </summary>
    [Fact]
    public async Task ADirectoryIsLiveWhileAnotherProcessIsWorkingInTheProject()
    {
        var project = _temp.CreateDirectory("crate");
        var target = _temp.CreateDirectory("crate", "target");

        using var busy = await StartWaitingAsync(project, new LiveTreeQuery(target, project));

        var findings = await new LiveTreeInspector().FindLiveAsync([new LiveTreeQuery(target, project)], TestContext.Current.CancellationToken);

        Assert.True(findings.Complete);
        Assert.True(findings.IsLive(target));
        Assert.Contains(findings.Live.Single().Holders, h => h.Contains("crate", StringComparison.Ordinal));
    }

    /// <summary>
    /// The same for a 32-bit program, whose working directory Windows keeps in a 32-bit block of its
    /// own. Its 64-bit block reads the Windows directory, so this is what shows the 32-bit block is
    /// found on this machine and passes its check, which leaves the findings complete.
    /// </summary>
    [Fact]
    public async Task ADirectoryIsLiveWhileA32BitProcessIsWorkingInTheProject()
    {
        var project = _temp.CreateDirectory("x86");
        var target = _temp.CreateDirectory("x86", "bin");

        using var busy = await StartWaitingAsync(project, new LiveTreeQuery(target, project), Wow64Program("PING.EXE"));

        var findings = await new LiveTreeInspector().FindLiveAsync([new LiveTreeQuery(target, project)], TestContext.Current.CancellationToken);

        Assert.True(findings.Complete);
        Assert.True(findings.IsLive(target));
    }

    /// <summary>
    /// A 32-bit shell started in one folder that then changes to another is working in the second.
    /// The 32-bit block is the only one its <c>cd</c> updates.
    /// </summary>
    [Fact]
    public async Task A32BitShellIsSeenInTheDirectoryItChangedTo()
    {
        var started = _temp.CreateDirectory("started");
        var moved = _temp.CreateDirectory("moved");
        var target = _temp.CreateDirectory("moved", "bin");
        var query = new LiveTreeQuery(target, moved);

        // /k keeps the shell running after the cd, waiting on a standard input nothing writes to. One
        // argument string rather than a list, because cmd does not read the backslash-escaped quotes
        // a list would produce.
        var start = new ProcessStartInfo(Wow64Program("cmd.exe"), $"/d /k cd /d \"{moved}\"")
        {
            WorkingDirectory = started,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
        };

        using var shell = await VisibleOrStoppedAsync(
            new WaitingProcess(Process.Start(start)!),
            async () => (await new LiveTreeInspector().FindLiveAsync([query])).IsLive(target));

        var findings = await new LiveTreeInspector().FindOccupiedDirectoriesAsync(TestContext.Current.CancellationToken);

        Assert.True(findings.Complete);
        Assert.Contains(findings.Live, place => place.Directory.Equals(moved, StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(findings.Live, place => place.Directory.Equals(started, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// The same project with nothing running in it is not live. Without this the test above passes
    /// on a rule that answers "live" to everything.
    /// </summary>
    [Fact]
    public async Task ADormantProjectIsNotLive()
    {
        var project = _temp.CreateDirectory("dormant");
        var target = _temp.CreateDirectory("dormant", "target");

        var findings = await new LiveTreeInspector().FindLiveAsync([new LiveTreeQuery(target, project)], TestContext.Current.CancellationToken);

        Assert.True(findings.Complete);
        Assert.False(findings.IsLive(target));
        Assert.Empty(findings.Live);
    }

    /// <summary>
    /// A running program inside the directory makes it live — a <c>.venv</c> whose interpreter is
    /// running, which no lock file and no sibling project would reveal.
    /// </summary>
    [Fact]
    public async Task ADirectoryIsLiveWhileAProgramInsideItIsRunning()
    {
        var project = _temp.CreateDirectory("app");
        var venv = _temp.CreateDirectory("app", ".venv", "Scripts");
        var copied = Path.Combine(venv, "interpreter.exe");
        File.Copy(WaitingProgram, copied);

        using var running = await StartWaitingAsync(
            _temp.Path,
            new LiveTreeQuery(Path.Combine(project, ".venv"), project),
            copied);

        var findings = await new LiveTreeInspector().FindLiveAsync(
            [new LiveTreeQuery(Path.Combine(project, ".venv"), project)], TestContext.Current.CancellationToken);

        Assert.True(findings.IsLive(Path.Combine(project, ".venv")));
    }

    /// <summary>
    /// A real program running from a writer folder makes a directory last written after it started
    /// live, and leaves one written before it started alone. This is the start time read from
    /// Windows, which no fake establishes.
    /// </summary>
    [Fact]
    public async Task AProgramRunningFromAWriterFolderHoldsOnlyWhatWasWrittenSinceItStarted()
    {
        var installation = _temp.CreateDirectory("Chatterbox");
        var updater = Path.Combine(installation, "Update.exe");
        File.Copy(WaitingProgram, updater);

        var staging = _temp.CreateDirectory("SquirrelTemp");
        var fresh = new LiveTreeQuery(Path.Combine(staging, "tempa"), staging)
        {
            Writers = new LiveTreeWriters([installation], DateTimeOffset.UtcNow.AddMinutes(5)),
        };
        var leftover = new LiveTreeQuery(Path.Combine(staging, "tempb"), staging)
        {
            Writers = new LiveTreeWriters([installation], DateTimeOffset.UtcNow.AddHours(-1)),
        };

        using var running = await StartWaitingAsync(installation, fresh, updater);

        var findings = await new LiveTreeInspector().FindLiveAsync([fresh, leftover], TestContext.Current.CancellationToken);

        Assert.True(findings.IsLive(fresh.Directory));
        Assert.False(findings.IsLive(leftover.Directory));
        Assert.True(findings.IsAnswered(leftover.Directory));
    }

    /// <summary>
    /// A declared lock file that something holds open makes the directory live, which is Unity's
    /// <c>UnityLockfile</c> and Visual Studio's <c>.suo</c>.
    ///
    /// The Restart Manager answers this unelevated — established here, because the whole veto rests
    /// on it and §6.3 makes an unelevated run the ordinary one.
    /// </summary>
    [Fact]
    public async Task ADirectoryIsLiveWhileItsDeclaredLockFileIsHeldOpen()
    {
        var project = _temp.CreateDirectory("unity");
        var library = _temp.CreateDirectory("unity", "Library");
        var lockFile = Path.Combine(library, "UnityLockfile");
        File.WriteAllText(lockFile, string.Empty);

        using var holder = File.Open(lockFile, FileMode.Open, FileAccess.Read, FileShare.None);

        var findings = await new LiveTreeInspector().FindLiveAsync(
            [new LiveTreeQuery(library, project, ["UnityLockfile"])], TestContext.Current.CancellationToken);

        Assert.True(findings.Complete);
        Assert.True(findings.IsLive(library));
    }

    /// <summary>
    /// A lock file left behind by a crashed editor is not evidence of anything. Existence is the
    /// weaker test, and taking it would veto every project whose tool once died badly — for ever.
    /// </summary>
    [Fact]
    public async Task ALockFileNothingHoldsOpenDoesNotMakeADirectoryLive()
    {
        var project = _temp.CreateDirectory("unity");
        var library = _temp.CreateDirectory("unity", "Library");
        File.WriteAllText(Path.Combine(library, "UnityLockfile"), string.Empty);

        var findings = await new LiveTreeInspector().FindLiveAsync(
            [new LiveTreeQuery(library, project, ["UnityLockfile"])], TestContext.Current.CancellationToken);

        Assert.False(findings.IsLive(library));
    }

    /// <summary>
    /// A declared lock file that is not there is the ordinary case — Unity removes
    /// <c>UnityLockfile</c> when the editor closes — and it must not turn the answer into "could not
    /// tell". A plan that warned about every dormant project would train the user past the warning
    /// that matters.
    /// </summary>
    [Fact]
    public async Task AnAbsentLockFileIsNotAnUnansweredQuestion()
    {
        var project = _temp.CreateDirectory("unity");
        var library = _temp.CreateDirectory("unity", "Library");

        var findings = await new LiveTreeInspector().FindLiveAsync(
            [new LiveTreeQuery(library, project, ["UnityLockfile"])], TestContext.Current.CancellationToken);

        Assert.True(findings.Complete);
        Assert.Empty(findings.Live);
    }

    /// <summary>
    /// A lock file Windows will not describe may be there and held, so dropping it as absent would
    /// pass a project open in its editor as dormant. The answer is incomplete instead, which the plan
    /// states as a check that could not run.
    /// </summary>
    [Fact]
    public async Task ALockFileWindowsWillNotDescribeIsAnUnansweredQuestion()
    {
        var project = _temp.CreateDirectory("unity");
        var library = _temp.CreateDirectory("unity", "Library");
        var lockFile = Path.Combine(library, "UnityLockfile");
        File.WriteAllText(lockFile, string.Empty);

        using var denied = DeniedDirectory.WithUnreadableFile(lockFile);

        var findings = await new LiveTreeInspector().FindLiveAsync(
            [new LiveTreeQuery(library, project, ["UnityLockfile"])], TestContext.Current.CancellationToken);

        Assert.False(findings.Complete);
    }

    /// <summary>
    /// A lock file the provider read from a listing it just made is asked about as it stands: the
    /// listing described it, so the Restart Manager is asked without a probe of each file first, and a
    /// file held open still makes the directory live.
    /// </summary>
    [Fact]
    public async Task AListedLockFileHeldOpenMakesADirectoryLive()
    {
        var project = _temp.CreateDirectory("solution");
        var vs = _temp.CreateDirectory("solution", ".vs");
        var index = Path.Combine(vs, "index.vsidx");
        File.WriteAllText(index, string.Empty);

        using var holder = File.Open(index, FileMode.Open, FileAccess.Read, FileShare.None);

        var findings = await new LiveTreeInspector().FindLiveAsync(
            [new LiveTreeQuery(vs, project, [index]) { LockFilesListed = true }], TestContext.Current.CancellationToken);

        Assert.True(findings.Complete);
        Assert.True(findings.IsLive(vs));
    }

    /// <summary>
    /// Skipping the probe keeps the refusal exact: a listed file Windows will not let anyone open is
    /// refused by the Restart Manager itself, so the answer is still incomplete, as it is for the same
    /// file named in advance (<see cref="ALockFileWindowsWillNotDescribeIsAnUnansweredQuestion"/>).
    /// </summary>
    [Fact]
    public async Task AListedLockFileWindowsWillNotDescribeIsStillAnUnansweredQuestion()
    {
        var project = _temp.CreateDirectory("solution");
        var vs = _temp.CreateDirectory("solution", ".vs");
        var index = Path.Combine(vs, "index.vsidx");
        File.WriteAllText(index, string.Empty);

        using var denied = DeniedDirectory.WithUnreadableFile(index);

        var findings = await new LiveTreeInspector().FindLiveAsync(
            [new LiveTreeQuery(vs, project, [index]) { LockFilesListed = true }], TestContext.Current.CancellationToken);

        Assert.False(findings.Complete);
        Assert.False(findings.IsAnswered(vs));
    }

    /// <summary>
    /// A listed lock file is not probed again. The probe drops a name that is now a folder, as
    /// <see cref="ADeclaredLockFileThatIsADirectoryIsNeverAsked"/> shows, so a listed file replaced
    /// by a folder after its listing reaches the Restart Manager instead, which refuses it, and the
    /// answer errs toward holding the directory back.
    /// </summary>
    [Fact]
    public async Task AListedLockFileIsNotProbedAgain()
    {
        var project = _temp.CreateDirectory("solution");
        var vs = _temp.CreateDirectory("solution", ".vs");
        var replaced = _temp.CreateDirectory("solution", ".vs", "index.vsidx");

        var inspector = new LiveTreeInspector();

        Assert.True((await inspector.FindLiveAsync([new LiveTreeQuery(vs, project, [replaced])], TestContext.Current.CancellationToken)).Complete);
        Assert.False((await inspector.FindLiveAsync([new LiveTreeQuery(vs, project, [replaced]) { LockFilesListed = true }], TestContext.Current.CancellationToken)).Complete);
    }

    /// <summary>
    /// A declared lock-file name that turns out to be a directory is never handed to the Restart
    /// Manager, which refuses a directory outright with an access-denied result. Passing one would
    /// turn an ordinary project into "Deguffer could not check whether this is in use" — a warning
    /// with nothing behind it, on a plan that is in fact fine.
    /// </summary>
    [Fact]
    public async Task ADeclaredLockFileThatIsADirectoryIsNeverAsked()
    {
        var project = _temp.CreateDirectory("unity");
        var library = _temp.CreateDirectory("unity", "Library");
        _temp.CreateDirectory("unity", "Library", "UnityLockfile");

        var findings = await new LiveTreeInspector().FindLiveAsync(
            [new LiveTreeQuery(library, project, ["UnityLockfile"])], TestContext.Current.CancellationToken);

        Assert.True(findings.Complete);
        Assert.Empty(findings.Live);
    }

    /// <summary>
    /// One project being live says nothing about its neighbour. The veto has to be per directory,
    /// or the first busy project on a disk would take every other one off the list with it.
    /// </summary>
    [Fact]
    public async Task OnlyTheProjectInUseIsVetoed()
    {
        var busyProject = _temp.CreateDirectory("busy");
        var busyTarget = _temp.CreateDirectory("busy", "target");
        var idleProject = _temp.CreateDirectory("idle");
        var idleTarget = _temp.CreateDirectory("idle", "target");

        using var busy = await StartWaitingAsync(busyProject, new LiveTreeQuery(busyTarget, busyProject));

        var findings = await new LiveTreeInspector().FindLiveAsync(
        [
            new LiveTreeQuery(busyTarget, busyProject),
            new LiveTreeQuery(idleTarget, idleProject),
        ], TestContext.Current.CancellationToken);

        Assert.True(findings.IsLive(busyTarget));
        Assert.False(findings.IsLive(idleTarget));
    }

    /// <summary>
    /// A sibling directory whose name merely starts with the project's is not the project. Prefix
    /// matching without a separator would make <c>crate-old</c> vouch for <c>crate</c>, and a veto
    /// that fires on the wrong directory is as wrong as one that does not fire at all.
    /// </summary>
    [Fact]
    public async Task AProjectWhoseNameIsAPrefixOfAnothersIsNotConfusedWithIt()
    {
        var project = _temp.CreateDirectory("crate");
        var target = _temp.CreateDirectory("crate", "target");
        var lookalike = _temp.CreateDirectory("crate-old");

        // Waited on against the lookalike's own project, so the process is established before the
        // assertion that the real project is untouched by it.
        using var busy = await StartWaitingAsync(lookalike, new LiveTreeQuery(lookalike, lookalike));

        var findings = await new LiveTreeInspector().FindLiveAsync([new LiveTreeQuery(target, project)], TestContext.Current.CancellationToken);

        Assert.False(findings.IsLive(target));
    }

    /// <summary>
    /// A program working in one of the query's workspaces is using the project, though the folder is
    /// above it: Visual Studio in the folder of a solution kept above its projects. The working
    /// directory is read with a trailing separator, which the comparison has to ignore. Asked without
    /// the workspace, the same program is no evidence, which is a shell at a repository's root.
    /// </summary>
    [Fact]
    public async Task AProgramWorkingInAWorkspaceAboveTheProjectMakesItLive()
    {
        var solution = _temp.CreateDirectory("Solution");
        var project = _temp.CreateDirectory("Solution", "ProjectA");
        var target = _temp.CreateDirectory("Solution", "ProjectA", "obj");
        var opened = new LiveTreeQuery(target, project) { Workspaces = [solution] };

        using var busy = await StartWaitingAsync(solution, opened);

        var findings = await new LiveTreeInspector().FindLiveAsync([opened], TestContext.Current.CancellationToken);

        Assert.True(findings.Complete);
        Assert.Contains(
            Assert.Single(findings.Live).Holders,
            h => h.EndsWith("is working in Solution", StringComparison.Ordinal));
        Assert.False((await new LiveTreeInspector().FindLiveAsync([new LiveTreeQuery(target, project)], TestContext.Current.CancellationToken)).IsLive(target));
    }

    /// <summary>
    /// A workspace counts only for a program working exactly there. One working in a sibling project
    /// is below the solution's folder too, and it is using the sibling.
    /// </summary>
    [Fact]
    public async Task AProgramBelowAWorkspaceButOutsideTheProjectDoesNotMakeItLive()
    {
        var solution = _temp.CreateDirectory("Solution");
        var project = _temp.CreateDirectory("Solution", "ProjectA");
        var target = _temp.CreateDirectory("Solution", "ProjectA", "obj");
        var sibling = _temp.CreateDirectory("Solution", "ProjectB");

        using var busy = await StartWaitingAsync(sibling, new LiveTreeQuery(sibling, sibling));

        var findings = await new LiveTreeInspector().FindLiveAsync(
            [new LiveTreeQuery(target, project) { Workspaces = [solution] }], TestContext.Current.CancellationToken);

        Assert.False(findings.IsLive(target));
    }

    /// <summary>
    /// §6.3, and the answer here is a limit rather than a success. The Restart Manager refuses a path
    /// past <c>MAX_PATH</c> in both the plain and the extended-length form — established against a
    /// real file held open at 437 characters — so the lock-file signal genuinely cannot run that
    /// deep, and no amount of <c>LongPath</c> makes it.
    ///
    /// What this pins is that the failure is <em>reported</em>. A truncation or a refusal that read
    /// as "nothing holds this" would hand a live Unity project to a deletion, so the test requires
    /// the findings to come back incomplete: the plan then says the check could not run, which is the
    /// only honest thing to say. Asserting dormancy here would have passed whether or not any of this
    /// worked, which is what the test that used to sit here did.
    /// </summary>
    [Fact]
    public async Task ALockFilePastMaxPathIsReportedAsUncheckedRatherThanDormant()
    {
        var deep = Path.Combine(_temp.Path, string.Join('\\', Enumerable.Repeat(new string('d', 60), 5)));
        Directory.CreateDirectory(LongPath.Extended(deep));
        var library = Path.Combine(deep, "Library");
        Directory.CreateDirectory(LongPath.Extended(library));

        Assert.True(library.Length > 260, "the fixture is not long enough to test anything");

        var lockFile = Path.Combine(library, "UnityLockfile");
        File.WriteAllText(LongPath.Extended(lockFile), string.Empty);

        using var holder = File.Open(LongPath.Extended(lockFile), FileMode.Open, FileAccess.Read, FileShare.None);

        // A second project at an ordinary depth, whose lock file the Restart Manager can be asked
        // about, so the failure is shown to belong to the deep one alone.
        var shallow = _temp.CreateDirectory("shallow");
        var shallowLibrary = _temp.CreateDirectory("shallow", "Library");
        File.WriteAllText(Path.Combine(shallowLibrary, "UnityLockfile"), string.Empty);

        var findings = await new LiveTreeInspector().FindLiveAsync(
            [
                new LiveTreeQuery(library, deep, ["UnityLockfile"]),
                new LiveTreeQuery(shallowLibrary, shallow, ["UnityLockfile"]),
            ], TestContext.Current.CancellationToken);

        Assert.False(findings.Complete);
        Assert.False(findings.IsLive(library));
        Assert.False(findings.IsAnswered(library));

        // One long path says nothing about another project, so it must not hold that one back too.
        Assert.True(findings.IsAnswered(shallowLibrary));
    }

    /// <summary>
    /// The snapshot is taken once and dropped on <see cref="ILiveTreeInspector.Invalidate"/>, the
    /// same contract every other collaborator in a planning pass has.
    /// </summary>
    [Fact]
    public async Task TheProcessTableIsReadAgainAfterInvalidation()
    {
        var project = _temp.CreateDirectory("late");
        var target = _temp.CreateDirectory("late", "target");
        var inspector = new LiveTreeInspector();

        Assert.False((await inspector.FindLiveAsync([new LiveTreeQuery(target, project)], TestContext.Current.CancellationToken)).IsLive(target));

        using var busy = await StartWaitingAsync(project, new LiveTreeQuery(target, project));

        // Still the old snapshot, so the process started a moment ago is not in it.
        Assert.False((await inspector.FindLiveAsync([new LiveTreeQuery(target, project)], TestContext.Current.CancellationToken)).IsLive(target));

        inspector.Invalidate();

        Assert.True((await inspector.FindLiveAsync([new LiveTreeQuery(target, project)], TestContext.Current.CancellationToken)).IsLive(target));
    }

    /// <summary>
    /// Both places a program is, asked without naming either: the folder its executable was started
    /// from, and the directory it is working in. The program runs from one folder and works in
    /// another, so neither answer can stand in for the other.
    ///
    /// <para>The working directory is compared as the folder the test created, which has no
    /// trailing separator. Windows keeps one on a process's working directory, and the same folder
    /// reported both ways would be two places.</para>
    /// </summary>
    [Fact]
    public async Task NamesTheFolderAProgramRunsFromAndTheDirectoryItIsWorkingIn()
    {
        var installed = _temp.CreateDirectory("installed");
        var working = _temp.CreateDirectory("working");
        var copied = Path.Combine(installed, "waiter.exe");
        File.Copy(WaitingProgram, copied);

        // Waited on through the working directory alone, which is the half a process has to finish
        // starting before it can report.
        using var running = await StartWaitingAsync(working, new LiveTreeQuery(working, working), copied);

        var findings = await new LiveTreeInspector().FindOccupiedDirectoriesAsync(TestContext.Current.CancellationToken);

        Assert.True(findings.Complete);
        Assert.Contains(findings.Live, place =>
            place.Directory.Equals(installed, StringComparison.OrdinalIgnoreCase)
            && place.Holders.Any(h => h.EndsWith(" is running from inside it", StringComparison.Ordinal)));
        Assert.Contains(findings.Live, place =>
            place.Directory.Equals(working, StringComparison.OrdinalIgnoreCase)
            && place.Holders.Any(h => h.EndsWith(" is working in it", StringComparison.Ordinal)));
    }

    /// <summary>
    /// The same evidence asked from the other end, for a scratch folder whose children nobody can
    /// name in advance: which entry of this folder is something working in?
    ///
    /// <para>The answer is the immediate child rather than the process's own directory, because the
    /// child is the unit a plan can spare. A process four levels down still makes the one entry
    /// below the folder off limits, and nothing smaller can be expressed to a removal.</para>
    /// </summary>
    [Fact]
    public async Task NamesTheImmediateChildOfAScratchFolderThatSomethingIsWorkingIn()
    {
        var scratch = _temp.CreateDirectory("scratch");
        var session = _temp.CreateDirectory("scratch", "session-1");
        var deep = _temp.CreateDirectory("scratch", "session-1", "build", "objects");

        using var busy = await StartWaitingAsync(deep, new LiveTreeQuery(session, session));

        var findings = await new LiveTreeInspector().FindLiveChildrenAsync([scratch], TestContext.Current.CancellationToken);

        Assert.True(findings.Complete);
        Assert.Equal(session, Assert.Single(findings.Live).Directory);
    }

    /// <summary>
    /// Without this the test above passes on a rule answering "live" to everything it is shown.
    /// </summary>
    [Fact]
    public async Task NamesNothingInAScratchFolderNobodyIsWorkingIn()
    {
        var scratch = _temp.CreateDirectory("quiet");
        _temp.CreateDirectory("quiet", "session-1");

        var findings = await new LiveTreeInspector().FindLiveChildrenAsync([scratch], TestContext.Current.CancellationToken);

        Assert.True(findings.Complete);
        Assert.Empty(findings.Live);
    }

    /// <summary>
    /// A process sitting in the scratch folder itself names no child, and must not name the folder.
    ///
    /// The folder is never removed, so there would be nothing to spare — and reporting it would
    /// spare every entry in it, which on a machine with a shell open in <c>%TEMP%</c> would silently
    /// turn the whole row into a no-op.
    /// </summary>
    [Fact]
    public async Task NamesNothingForAProcessSittingInTheScratchFolderItself()
    {
        var scratch = _temp.CreateDirectory("shell");

        using var busy = await StartWaitingAsync(scratch, new LiveTreeQuery(scratch, scratch));

        var findings = await new LiveTreeInspector().FindLiveChildrenAsync([scratch], TestContext.Current.CancellationToken);

        Assert.Empty(findings.Live);
    }

    /// <summary>
    /// A working directory is compared in the form the filesystem stores it, not in whatever form
    /// the process happens to hold.
    ///
    /// <para><b>This is a safety assertion, and it was found by driving the real app.</b> Windows
    /// sets the per-user <c>TEMP</c> variable to its 8.3 form on a profile whose folder name exceeds
    /// eight characters, so a program that resolves its scratch folder from the environment reports
    /// a working directory such as <c>C:\Users\LONGPR~1\...</c>. That is inside <c>%TEMP%</c> and
    /// compares as though it were not, and the veto then misses a directory somebody is working in
    /// — the direction that deletes.</para>
    ///
    /// <para><b>What discriminates is <c>Assert.Single</c>, not the path's spelling.</b> Without the
    /// normalisation the short-form working directory is inside the long-form root and compares as
    /// though it were not, so the containment finds nothing at all and the assertion has no element
    /// to take.</para>
    ///
    /// <para><b>This proves nothing on a volume with 8.3 name creation disabled</b>, which is a real
    /// configuration on hardened and non-system volumes. There is then no short form to address the
    /// directory by, the fixture falls back to the ordinary path, and the test degrades into a
    /// duplicate of the one above rather than failing. Said here rather than hidden, because a test
    /// that cannot discriminate everywhere should say where.</para>
    /// </summary>
    [Fact]
    public async Task NormalisesAWorkingDirectoryHeldInAFormTheFilesystemDoesNotUse()
    {
        var scratch = _temp.CreateDirectory("Scratch");
        var session = _temp.CreateDirectory("Scratch", "Session-One");
        var asAddressed = ShortPath.Of(session) ?? session;

        using var busy = await StartWaitingAsync(asAddressed, new LiveTreeQuery(session, session));

        var findings = await new LiveTreeInspector().FindLiveChildrenAsync([scratch], TestContext.Current.CancellationToken);

        Assert.Equal(session, Assert.Single(findings.Live).Directory, StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>
    /// A program started with a scratch entry as the value of a switch is using it, the way Chromium
    /// is started with <c>--user-data-dir=</c> naming its test profile. It neither runs from the
    /// profile nor works in it, so the command line is the only place this can be seen.
    /// </summary>
    [Fact]
    public async Task NamesTheChildOfAScratchFolderAProgramWasStartedWith()
    {
        var scratch = _temp.CreateDirectory("Temp");
        var profile = _temp.CreateDirectory("Temp", "playwright_chromiumdev_profile-a1B2c3");

        using var browser = await StartLaunchedWithAsync(scratch, profile, $"--user-data-dir={profile}");

        var findings = await new LiveTreeInspector().FindLiveChildrenAsync([scratch], TestContext.Current.CancellationToken);

        Assert.True(findings.Complete);
        Assert.Equal(profile, Assert.Single(findings.Live).Directory, StringComparer.OrdinalIgnoreCase);
        Assert.Contains(findings.Live[0].Holders, h => h.Contains("was started with it", StringComparison.Ordinal));
    }

    /// <summary>
    /// A path given as the argument after a switch counts, as Firefox is given <c>-profile</c> and
    /// then its profile, and so does a path inside the entry. An entry whose name is a prefix of the
    /// one named is a different entry, and is not live.
    /// </summary>
    [Fact]
    public async Task NamesTheChildHoldingAPathGivenAfterASwitch()
    {
        var scratch = _temp.CreateDirectory("Temp");
        var profile = _temp.CreateDirectory("Temp", "playwright_firefoxdev_profile-d4E5f6");
        var inside = _temp.CreateDirectory("Temp", "playwright_firefoxdev_profile-d4E5f6", "storage");
        _temp.CreateDirectory("Temp", "playwright_firefoxdev_profile-d4E5f");

        using var browser = await StartLaunchedWithAsync(scratch, profile, "-profile", inside);

        var findings = await new LiveTreeInspector().FindLiveChildrenAsync([scratch], TestContext.Current.CancellationToken);

        Assert.True(findings.Complete);
        Assert.Equal(profile, Assert.Single(findings.Live).Directory, StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>
    /// A path named in its 8.3 form is compared in the form the filesystem stores. A test runner
    /// builds its profile's path from <c>%TEMP%</c>, which Windows sets to the short form on a
    /// profile whose folder name exceeds eight characters.
    ///
    /// <para>What discriminates is <c>Assert.Single</c>: without the expansion the short path is not
    /// inside the long one, and nothing is found. <b>This proves nothing on a volume with 8.3 name
    /// creation disabled</b>, where the fixture falls back to the ordinary path.</para>
    /// </summary>
    [Fact]
    public async Task NamesTheChildAProgramWasStartedWithInItsShortForm()
    {
        var scratch = _temp.CreateDirectory("Temporary Folder");
        var profile = _temp.CreateDirectory("Temporary Folder", "Profile-Folder-Long");
        var asNamed = ShortPath.Of(profile) ?? profile;

        using var browser = await StartLaunchedWithAsync(scratch, profile, $"--user-data-dir={asNamed}");

        var findings = await new LiveTreeInspector().FindLiveChildrenAsync([scratch], TestContext.Current.CancellationToken);

        Assert.Equal(profile, Assert.Single(findings.Live).Directory, StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>
    /// A path named in a device spelling is compared as the folder it names. A program may be handed
    /// <c>\\?\</c> or <c>\\.\</c> to reach past <c>MAX_PATH</c>, and read as it arrived, that path was
    /// outside every display-form folder, so the veto missed an entry somebody was using.
    ///
    /// <para><c>\\.\</c> discriminates on every machine. <c>\\?\</c> discriminates only where the
    /// temporary folder carries no 8.3 alias, because a path with one was already put in display
    /// form when its alias was expanded.</para>
    /// </summary>
    [Theory]
    [InlineData(@"\\?\")]
    [InlineData(@"\\.\")]
    public async Task NamesTheChildAProgramWasStartedWithInADeviceSpelling(string prefix)
    {
        var scratch = _temp.CreateDirectory("Temp");
        var profile = _temp.CreateDirectory("Temp", "playwright_chromiumdev_profile-g7H8i9");

        using var browser = await StartLaunchedWithAsync(scratch, profile, $"--user-data-dir={prefix}{profile}");

        var findings = await new LiveTreeInspector().FindLiveChildrenAsync([scratch], TestContext.Current.CancellationToken);

        Assert.Equal(profile, Assert.Single(findings.Live).Directory, StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>
    /// A path written with forward slashes, or through a <c>..</c>, is compared as the folder it
    /// names. Windows opens both as that folder, and compared as they arrived, neither started with
    /// the scratch folder's own path, so the veto missed an entry somebody was using.
    ///
    /// <para>What discriminates is <c>Assert.Single</c>: the helper never becomes visible without
    /// the canonical form, and the test fails before it asks. The <c>..</c> climbs in from above the
    /// scratch folder, because one below it already started with the folder's path.</para>
    /// </summary>
    [Fact]
    public Task NamesTheChildAProgramWasStartedWithInForwardSlashes() =>
        NamesTheProfileSpelledAsAsync((_, profile) =>
            profile.Replace(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));

    /// <inheritdoc cref="NamesTheChildAProgramWasStartedWithInForwardSlashes"/>
    [Fact]
    public Task NamesTheChildAProgramWasStartedWithThroughAParent() =>
        NamesTheProfileSpelledAsAsync((scratch, profile) =>
            Path.Combine(Path.GetDirectoryName(scratch)!, "elsewhere", "..", "Temp", Path.GetFileName(profile)));

    private async Task NamesTheProfileSpelledAsAsync(Func<string, string, string> spell)
    {
        var scratch = _temp.CreateDirectory("Temp");
        var profile = _temp.CreateDirectory("Temp", "playwright_chromiumdev_profile-j1K2l3");
        _temp.CreateDirectory("elsewhere");

        var spelled = spell(scratch, profile);

        Assert.NotEqual(profile, spelled);

        using var browser = await StartLaunchedWithAsync(scratch, profile, $"--user-data-dir={spelled}");

        var findings = await new LiveTreeInspector().FindLiveChildrenAsync([scratch]);

        Assert.True(findings.Complete);
        Assert.Equal(profile, Assert.Single(findings.Live).Directory, StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>
    /// A file named in 8.3 form before it exists is compared as the folder it will be written in. A
    /// program is routinely started with a log it has not opened yet, and <c>GetLongPathName</c>
    /// refuses a path whose last segment is missing. Kept in its short form, the path is outside the
    /// scratch folder, and the entry holding the log reads as unused until the file appears.
    ///
    /// <para>What discriminates is <c>Assert.Single</c>, as above. <b>This proves nothing on a
    /// volume with 8.3 name creation disabled</b>, where the fixture falls back to the ordinary
    /// path.</para>
    /// </summary>
    [Fact]
    public async Task NamesTheChildHoldingAShortFormFileNotYetWritten()
    {
        var scratch = _temp.CreateDirectory("Temporary Folder");
        var run = _temp.CreateDirectory("Temporary Folder", "Run-Folder-Long");
        var asNamed = ShortPath.Of(run) ?? run;
        var log = Path.Combine(asNamed, "out.log");

        Assert.False(File.Exists(log));

        using var program = await StartLaunchedWithAsync(scratch, run, $"--log-file={log}");

        var findings = await new LiveTreeInspector().FindLiveChildrenAsync([scratch], TestContext.Current.CancellationToken);

        Assert.Equal(run, Assert.Single(findings.Live).Directory, StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>
    /// The other side of the same comparison: a scratch folder asked about in its 8.3 form still
    /// finds the child a program named in full, and names it under the folder as it was asked. A
    /// temporary folder named in short form by a setting is where the question arrives like this.
    /// The same caveat applies about volumes with 8.3 name creation disabled.
    /// </summary>
    [Fact]
    public async Task NamesTheChildOfAScratchFolderAskedAboutInItsShortForm()
    {
        var scratch = _temp.CreateDirectory("Temporary Folder");
        var profile = _temp.CreateDirectory("Temporary Folder", "Profile-Folder-Asked");
        var asAsked = ShortPath.Of(scratch) ?? scratch;

        using var browser = await StartLaunchedWithAsync(scratch, profile, $"--user-data-dir={profile}");

        var findings = await new LiveTreeInspector().FindLiveChildrenAsync([asAsked], TestContext.Current.CancellationToken);

        Assert.Equal(
            Path.Combine(asAsked, "Profile-Folder-Asked"),
            Assert.Single(findings.Live).Directory,
            StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>
    /// A program that waits for two minutes having been started with <paramref name="arguments"/>,
    /// which it ignores: PowerShell joins everything after <c>-Command</c> into one command, and
    /// the <c>#</c> turns the arguments into a comment. Waits until the inspector names
    /// <paramref name="child"/> of <paramref name="scratch"/>, for the reason
    /// <see cref="StartWaitingAsync"/> gives.
    /// </summary>
    private static Task<WaitingProcess> StartLaunchedWithAsync(string scratch, string child, params string[] arguments)
    {
        var start = new ProcessStartInfo(Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.System), "WindowsPowerShell", "v1.0", "powershell.exe"))
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
        };

        foreach (var argument in (string[])["-NoProfile", "-NonInteractive", "-Command", "Start-Sleep -Seconds 120 #", .. arguments])
        {
            start.ArgumentList.Add(argument);
        }

        return VisibleOrStoppedAsync(
            new WaitingProcess(Process.Start(start)!),
            async () => (await new LiveTreeInspector().FindLiveChildrenAsync([scratch])).IsLive(child));
    }

    /// <summary>
    /// <paramref name="waiting"/> once <paramref name="visible"/> holds, or stopped before the
    /// failure is reported, so a helper that never became visible does not run on for two minutes.
    /// </summary>
    private static async Task<WaitingProcess> VisibleOrStoppedAsync(WaitingProcess waiting, Func<Task<bool>> visible)
    {
        var deadline = Stopwatch.StartNew();

        while (!await visible())
        {
            if (deadline.Elapsed > TimeSpan.FromSeconds(20))
            {
                waiting.Dispose();
                Assert.Fail("the helper process never became visible to the inspector, so the test below would prove nothing");
            }

            await Task.Delay(TimeSpan.FromMilliseconds(10));
        }

        return waiting;
    }

    /// <summary>
    /// A program that waits without reading its console, so it can be started with a chosen working
    /// directory and left running for the length of one test.
    /// </summary>
    private static string WaitingProgram =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "ping.exe");

    /// <summary>
    /// A 32-bit Windows program from <c>SysWOW64</c>. 64-bit desktop Windows always has one, and a
    /// machine with WOW64 removed cannot run these tests, so its absence fails them rather than
    /// skipping them.
    /// </summary>
    private static string Wow64Program(string name)
    {
        var program = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.SystemX86), name);

        Assert.True(File.Exists(program), $"{program} is missing, so no 32-bit process can be started");

        return program;
    }

    /// <param name="visibleAt">
    /// A query the started process must answer, which is what makes the wait a wait. A process that
    /// has begun but not finished starting has no environment block to read yet, so returning before
    /// the inspector can see it would leave every test here racing that initialisation. Waiting on
    /// the inspector itself is the only barrier that tests the thing the tests depend on.
    /// </param>
    private static Task<WaitingProcess> StartWaitingAsync(
        string workingDirectory,
        LiveTreeQuery visibleAt,
        string? program = null)
    {
        var start = new ProcessStartInfo(program ?? WaitingProgram)
        {
            WorkingDirectory = workingDirectory,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
        };

        start.ArgumentList.Add("-n");
        start.ArgumentList.Add("120");
        start.ArgumentList.Add("127.0.0.1");

        // Wrapped before anything can throw, so a failure while waiting still stops the child rather
        // than leaving a ping running for two minutes.
        return VisibleOrStoppedAsync(
            new WaitingProcess(Process.Start(start)!),
            async () => (await new LiveTreeInspector().FindLiveAsync([visibleAt])).IsLive(visibleAt.Directory));
    }

    private sealed class WaitingProcess(Process process) : IDisposable
    {
        public void Dispose()
        {
            try
            {
                if (!process.HasExited)
                {
                    process.Kill();
                }

                process.WaitForExit(TimeSpan.FromSeconds(10));
            }
            catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
            {
                // Already gone. Nothing to stop.
            }
            finally
            {
                process.Dispose();
            }
        }
    }
}
