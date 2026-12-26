namespace Deguffer.Core.Safety;

/// <summary>One directory a plan is considering, and where to look for signs that it is in use.</summary>
/// <param name="Directory">The directory a plan would remove.</param>
/// <param name="Project">
/// The project or solution folder <paramref name="Directory"/> belongs to.
///
/// Asked for separately because the strongest signal sits beside the build directory rather than
/// inside it: a build, a shell and an open editor all work in the <em>project</em>, and a live
/// Visual Studio's working directory is the solution folder rather than the <c>.vs</c> below it.
/// Where that solution folder is above the project instead, it is one of <see cref="Workspaces"/>.
/// </param>
/// <param name="LockFileNames">
/// Paths, relative to <paramref name="Directory"/>, of files the owning tool holds open for as long
/// as it is using it — Unity's <c>UnityLockfile</c>, Visual Studio's <c>.suo</c>. A full path is
/// taken as it stands, for a file that sits elsewhere in the project: the Unreal editor's log is in
/// <c>Saved\Logs</c>, beside the build directory rather than inside it.
///
/// Declared by the provider and never guessed, for the same reason
/// <see cref="DisposableChildSet"/>'s children are: a name list a reader can audit is worth more
/// than a rule inferred from what happens to be on disk. A provider that knows of no such file
/// passes none, and the directory is then judged by the process table alone.
/// </param>
public sealed record LiveTreeQuery(string Directory, string Project, IReadOnlyList<string> LockFileNames)
{
    public LiveTreeQuery(string directory, string project) : this(directory, project, []) { }

    /// <summary>
    /// Folders outside <see cref="Project"/> where a program working <em>exactly there</em> is using
    /// it too, because a file in the folder names the project: a Visual Studio solution kept above
    /// the projects it opens.
    ///
    /// <para>Declared by the provider for the reason <see cref="LockFileNames"/> are. Visual Studio
    /// works in the solution's folder, which is above every project but one kept beside it, and a
    /// terminal at the root of a repository sits in the same kind of place while using none of the
    /// projects below it. Only the solution file tells the two apart, so matching every folder above
    /// the project would fire wrongly, and matching none misses the editor.</para>
    ///
    /// <para>Exactly there, not below: a program in one project's folder is not using its sibling,
    /// even though both are below the solution.</para>
    /// </summary>
    public IReadOnlyList<string> Workspaces { get; init; } = [];

    /// <summary>
    /// Folders outside <see cref="Project"/> where a program working anywhere below is using <see cref="Directory"/> too,
    /// because the folder is another checkout of the same project: a linked worktree, which shares its repository's git
    /// directory.
    /// </summary>
    public IReadOnlyList<string> OtherCheckouts { get; init; } = [];

    /// <summary>
    /// Whether every one of <see cref="LockFileNames"/> was found as a file by a whole listing of its
    /// folder, made for this question, so Windows has described each already and is not asked about
    /// each one again before the Restart Manager is.
    ///
    /// <para>Only for a list read entirely from such listings, never one holding a name the provider
    /// expects: an expected name may be absent, a folder, or refused, which only a probe tells apart. A
    /// file removed after the listing is still safe to ask about, because the Restart Manager reports
    /// nothing for a path that is not there. A file replaced by a folder since, or one nobody may open,
    /// is refused by the Restart Manager, which leaves the answer incomplete and the directory held
    /// back, as the probe would.</para>
    /// </summary>
    public bool LockFilesListed { get; init; }

    /// <summary>
    /// The programs that write <see cref="Directory"/> from outside it, and when it was last
    /// written, or null where no program does.
    ///
    /// <para>For a directory a tool makes, fills and deletes from a process that neither runs from
    /// it nor works in it: Squirrel's updater unpacks an update into a staging directory from the
    /// application's own folder. The place a program is cannot show that it is using the directory,
    /// and the time can. A program that was already running when the directory was last written may
    /// be the one writing it, and one started since cannot have made it.</para>
    /// </summary>
    public LiveTreeWriters? Writers { get; init; }
}

/// <summary>Where the programs that write a directory from outside it run, and when it was last written.</summary>
/// <param name="Folders">
/// The folders such a program runs from. A program whose executable is at or below one of them, and
/// that was already running when the directory was last written, is using it.
/// </param>
/// <param name="LastWritten">
/// The later of the directory's creation and its own last write, or null where Windows would not say.
/// The creation time alone is not enough: Windows can give a directory made seconds after another of
/// the same name was deleted the deleted one's creation time, and that reads as older than the program
/// that made it.
/// </param>
public sealed record LiveTreeWriters(IReadOnlyList<string> Folders, DateTimeOffset? LastWritten);

/// <summary>A directory something is using right now.</summary>
/// <param name="Directory">The directory asked about, as it was asked.</param>
/// <param name="Holders">
/// What makes it live, in a form that goes straight into a plan note. Process names rather than
/// identifiers: the user has to recognise the thing they need to close.
/// </param>
public sealed record LiveTree(string Directory, IReadOnlyList<string> Holders);

/// <param name="Live">Every candidate found to be in use.</param>
/// <param name="Complete">
/// False when one of the mechanisms could not run at all — the Restart Manager refused the query,
/// Windows would not describe a declared lock file, or the process table could not be read — or when a 32-bit process's working directory could not be
/// shown to be the one it keeps current, and was left out rather than reported stale, or when a
/// path read from a process could not be put in a form that compares, and was left out rather than
/// compared as it arrived. Absence from
/// <see cref="Live"/> is then not evidence of dormancy.
///
/// The distinction is the whole point. "Nothing is using this" and "we could not tell" lead to
/// opposite decisions on a directory whose deletion breaks the work someone is doing right now, and
/// a seam that folded them together would report the second as the first — which is the direction
/// §5.2 calls dangerous, arriving through a different door.
///
/// <b>It reports a mechanism failing, not the standing limits of an unelevated run.</b> A process
/// belonging to another account, or one running elevated, cannot be opened at all from an ordinary
/// Deguffer, and one that opens without read access to its memory yields no working directory.
/// Neither is a per-run failure — both are true of every unelevated run on every machine — so
/// flagging them here would put a warning on every plan and teach the user to ignore the one that
/// matters. They are stated as a limit of the answer instead, on the interface below.
/// </param>
public sealed record LiveTreeFindings(IReadOnlyList<LiveTree> Live, bool Complete)
{
    public static readonly LiveTreeFindings Nothing = new([], Complete: true);

    /// <summary>
    /// The directories asked about whose own question could not be asked in full, where the rest of
    /// the answer was whole: a declared lock file Windows would not describe, a Restart Manager query
    /// that did not answer, or a folder that could not be put in a form that compares. Empty where
    /// the failure was the process table's, which leaves every directory unanswered.
    ///
    /// <para>Kept per directory because the failure is. One Unity project whose path the Restart
    /// Manager refuses says nothing about a <c>node_modules</c> in another project, and an answer that
    /// folded the two together would hold back every build directory on the disk for one long
    /// path.</para>
    /// </summary>
    public IReadOnlyList<string> Unanswered { get; private init; } = [];

    /// <summary>
    /// An answer whose process table was read in full, and whose questions about
    /// <paramref name="unanswered"/> alone could not be asked.
    /// </summary>
    public static LiveTreeFindings Partly(IReadOnlyList<LiveTree> live, IReadOnlyList<string> unanswered) =>
        new(live, Complete: unanswered.Count == 0) { Unanswered = unanswered };

    /// <summary>
    /// Whether the question about <paramref name="directory"/> was asked in full, so that its absence
    /// from <see cref="Live"/> is evidence that nothing is using it.
    /// </summary>
    public bool IsAnswered(string directory) =>
        Complete
        || (Unanswered.Count > 0
            && !Unanswered.Any(u => Path.TrimEndingDirectorySeparator(u).Equals(
                Path.TrimEndingDirectorySeparator(directory), StringComparison.OrdinalIgnoreCase)));

    /// <summary>Whether <paramref name="directory"/> was found to be in use.</summary>
    public bool IsLive(string directory) =>
        Live.Any(l => l.Directory.Equals(directory, StringComparison.OrdinalIgnoreCase));
}

/// <summary>
/// §5.3 generalised from <c>%TEMP%</c> to a directory anywhere: <em>is anything using this right
/// now?</em>
///
/// <para><see cref="IProcessInspector"/> answers different questions — whether a process of a given
/// name exists anywhere on the machine, or one with a given id — and neither fits a source tree. A
/// tree records no process id, and the name is the wrong question twice over. It is too broad, because one Unity editor open on some other project would veto every Unity
/// project on the disk. And it is too narrow, because the process actually holding a directory open
/// is often not the one whose name a reader would think of: a live Visual Studio solution's
/// <c>.vs</c> index is held open by <c>DevHub.exe</c>, a service host, while <c>devenv</c> holds
/// nothing in it at all. That was observed rather than assumed — see
/// <c>docs/todo/unreached-locations.md</c> §2.</para>
///
/// <para>This is a veto on a target, not a warning beside one. A cache a tool is still writing to
/// costs a slower next use; a build directory removed under a live editor or a running build breaks
/// the thing the user is working on at that moment, and nothing re-downloads the afternoon.</para>
///
/// <para><b>It can miss, and it must never fire wrongly.</b> Every signal here is positive evidence
/// that something is using the directory, so a directory reported live is one. The one judgement
/// that is not this inspector's is which folders a query names as
/// <see cref="LiveTreeQuery.Workspaces"/>, and a provider that names one on a file it could not read
/// says so where it does. The reverse does not follow, and it misses in two known ways. A compiler
/// holding a file deep inside a tree that is neither its own executable nor its working directory is
/// invisible to every signal, and
/// nothing unelevated answers that at directory granularity. And a program running as another
/// account or as administrator cannot be inspected from an ordinary Deguffer at all, so an elevated
/// build is not seen. Neither gap closes without elevation, and §6.3 makes unelevated the ordinary
/// run — so §7's age column carries the rest of the decision, and the user-facing guide says plainly
/// that the check is not exhaustive.</para>
/// </summary>
public interface ILiveTreeInspector
{
    /// <summary>
    /// Which of <paramref name="candidates"/> are in use. Batched because the process table is read
    /// once for the whole set — asking per directory would walk it once per project.
    ///
    /// <para>A candidate whose declared lock file Windows would not describe, whose Restart Manager
    /// query did not answer, or one of whose <see cref="LiveTreeQuery.Writers"/> is running at a time
    /// that cannot be compared with its last write, is named in
    /// <see cref="LiveTreeFindings.Unanswered"/>, and the rest of the answer stands. A process table that could not be read leaves every candidate unanswered.</para>
    /// </summary>
    Task<LiveTreeFindings> FindLiveAsync(IReadOnlyList<LiveTreeQuery> candidates, CancellationToken ct = default);

    /// <summary>
    /// Every directory a running program is in: the folder its executable was started from, and
    /// its working directory. <see cref="LiveTree.Holders"/> names each program in one.
    ///
    /// <para><b>The same evidence as <see cref="FindLiveAsync"/>, asked from the other end, and the
    /// reason is that the other end is a disk walk.</b> Explore refuses a build directory a plan
    /// holds back as in use (§7.1), and that method can only judge a directory somebody has named.
    /// Naming a source tree's build directories is discovery — a walk of every approved source root,
    /// each time Explore rebuilds its policy, with every path refused until it finished. The process
    /// table already holds the few places a live build directory can be reached from, and this is
    /// one pass over it.</para>
    ///
    /// <para><b>A place, not a verdict.</b> A program in a project's own <c>tools</c> folder is
    /// using neither the project nor its build output, so a caller that wants the plan's answer
    /// asks <see cref="FindLiveAsync"/> about what it finds from here. Declared lock files are no part of
    /// this answer, because a file held open is not a place a program is.</para>
    ///
    /// <para><see cref="LiveTreeFindings.Complete"/> is false where working directories could not be
    /// read, and the list then holds executables' folders alone, or where one 32-bit process's could
    /// not be checked, or one executable's or working directory's path could not be put in a form
    /// that compares, and the list then lacks that one. The same limits apply as to
    /// <see cref="FindLiveAsync"/>: every entry is positive evidence, and an elevated program or one
    /// belonging to another account cannot be inspected at all.</para>
    /// </summary>
    Task<LiveTreeFindings> FindOccupiedDirectoriesAsync(CancellationToken ct = default);

    /// <summary>
    /// Which immediate children of <paramref name="directories"/> something is running from,
    /// working in, or was started with, asked without naming the children.
    ///
    /// <para><b>The same evidence as <see cref="FindLiveAsync"/>, asked from the other end, and the
    /// reason is arithmetic.</b> That method tests each candidate against every process, which is
    /// what a set of projects wants: there are tens of them and the caller knows their names. A
    /// scratch folder is the opposite shape — the user's <c>%TEMP%</c> held 18,056 immediate
    /// entries on the machine this was written against — so naming them would mean enumerating the
    /// folder to build the list and then walking the process table once per entry, to learn a fact
    /// the process table already holds outright. Asked this way it is one pass over the processes,
    /// whatever the folder holds.</para>
    ///
    /// <para><see cref="LiveTree.Directory"/> is the child rather than the process's own path,
    /// because the child is the unit a caller can act on: <c>%TEMP%\pip-build-abc123</c> is what
    /// gets spared, not the executable four levels inside it. A process sitting in one of
    /// <paramref name="directories"/> itself has no such child and is not reported — there is
    /// nothing below it to spare, and the folder itself is never a candidate for removal.</para>
    ///
    /// <para><b>A path a program was started with counts here, and only here</b>, because it is
    /// the only signal that sees a test browser using its profile in <c>%TEMP%</c>. The browser
    /// runs from its own install folder and works wherever the test runner does; the profile is on
    /// its command line instead, as <c>--user-data-dir=</c> for Chromium and <c>-profile</c> for
    /// Firefox, for as long as it runs. A project folder named on an editor's command line is not
    /// evidence that its build output is in use, which is why <see cref="FindLiveAsync"/> and
    /// <see cref="FindOccupiedDirectoriesAsync"/> do not read it.</para>
    ///
    /// <para>Both sides are put in <see cref="LongPath.Canonical"/> form before anything is
    /// compared, so forward slashes, a <c>..</c>, a device prefix and an 8.3 alias all read as the
    /// folder Windows would open. The alias is the common one, because a program builds its paths
    /// from <c>%TEMP%</c>, which Windows sets to the short form on a profile whose folder name is
    /// longer than eight characters. Each child is named under its folder as the folder was
    /// asked.</para>
    ///
    /// <para><see cref="LiveTreeFindings.Complete"/> is false where working directories or command
    /// lines could not be read at all, where one 32-bit process's working directory could not be
    /// checked, or where a path a program holds, or one of <paramref name="directories"/>, could
    /// not be put in canonical form. Only the last of those is about one folder, so only it names the
    /// folder in <see cref="LiveTreeFindings.Unanswered"/> and leaves the rest of the answer whole. The same limits apply as to <see cref="FindLiveAsync"/>: every
    /// signal is positive evidence, and an elevated program or one belonging to another account
    /// cannot be inspected at all.</para>
    /// </summary>
    Task<LiveTreeFindings> FindLiveChildrenAsync(IReadOnlyList<string> directories, CancellationToken ct = default);

    /// <summary>
    /// The folder at <paramref name="path"/>, at every path it is reachable at, as the rule that
    /// matches programs against directories follows it, and kept until <see cref="Invalidate"/>.
    ///
    /// <para>For a caller that compares a place <see cref="FindOccupiedDirectoriesAsync"/> reported with
    /// folders of its own. Every build provider asks about the same places in one planning pass, and
    /// following a path asks the machine where its volume is mounted, so each is followed once
    /// (G4).</para>
    /// </summary>
    ReachedFolder Reach(string path);

    /// <summary>
    /// The reading the next answer comes from: the snapshot held, or one taken now where none is.
    ///
    /// <para>For a caller that builds something from what this inspector reads, and asks the same
    /// question many times within one reading. The check at the clean builds a provider's question
    /// from where programs are, which for <c>obj</c> means listing folders and parsing solutions, and
    /// a clean of hundreds of steps would otherwise build it again for every step from an identical
    /// reading. Asked after <see cref="DiscardOlderThan"/>, so what is kept against it is never older
    /// than the bound that call kept.</para>
    ///
    /// <para>For a planning pass too, which starts it at its top so the reading runs while the rows begin
    /// planning, and the first row to ask finds it taken or under way rather than paying for it inside
    /// its own slot. Everyone who asks while it runs waits for the same reading.</para>
    /// </summary>
    Task<LiveTreeReading> ReadingAsync(CancellationToken ct = default);

    /// <summary>
    /// Discard any cached snapshot, so every provider in one planning pass sees the same machine.
    /// The same contract as <see cref="IProcessInspector.Invalidate"/>.
    /// </summary>
    void Invalidate();

    /// <summary>
    /// Discard the snapshot where it began longer ago than <paramref name="maxAge"/>. The same
    /// contract as <see cref="IProcessInspector.DiscardOlderThan"/>.
    /// </summary>
    void DiscardOlderThan(TimeSpan maxAge);
}
