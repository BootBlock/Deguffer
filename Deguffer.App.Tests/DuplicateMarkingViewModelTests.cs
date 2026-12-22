using System.ComponentModel;
using Deguffer.App.ViewModels;
using Deguffer.Core.Duplicates;
using Deguffer.Core.Execution;
using Deguffer.Core.Exploring.Acting;
using Deguffer.Core.Safety;
using Deguffer.Core.Scanning;
using Deguffer.Testing;

namespace Deguffer.App.Tests;

/// <summary>
/// How the Duplicates page wires Core's marking and removal (§7.4): a rule marks what Core decides, a
/// mark Core refuses never shows as made, the confirmation shows Core's words, and no rule, mark or
/// removal works on groups whose locations changed, while the search is still adding groups, or
/// while another action reads them. What may be marked and what goes is proved in Core.
/// </summary>
public sealed class DuplicateMarkingViewModelTests : DuplicatesPageScene
{
    private static readonly DateTime Day = new(2024, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    private DuplicateCandidate Copy(string folder, string name, int day, LocationRole role = LocationRole.Search) =>
        _scene.Copy(Path.Combine(folder, name), role: role) with { Modified = Day.AddDays(day) };

    private static DuplicateGroup Group(params DuplicateCandidate[] copies) => DuplicateScene.Group(MatchCriteria.Content, copies);

    private static DuplicateCopyRow Row(DuplicatesViewModel page, DuplicateCandidate copy) =>
        page.Groups.SelectMany(group => group).Single(row => row.Copy.Identity == copy.Identity);

    private static void Toggle(DuplicatesViewModel page, DuplicateCandidate copy) => Row(page, copy).ToggleCommand.Execute(null);

    private static HashSet<FileIdentity> MarkedOn(DuplicatesViewModel page) =>
        [.. page.Groups.SelectMany(group => group).Where(row => row.IsMarked).Select(row => row.Copy.Identity)];

    /// <summary>Whether each rule, removal and mark the page offers is open.</summary>
    private static bool[] Open(DuplicatesViewModel page) =>
    [
        page.Marking.RunRuleCommand.CanExecute(null),
        page.Marking.MoveToRecycleBinCommand.CanExecute(null),
        page.Marking.DeletePermanentlyCommand.CanExecute(null),
        page.Groups[0][0].ToggleCommand.CanExecute(null),
    ];

    /// <summary>
    /// Each rule the page offers, run from the page, marks exactly what Core's rule marks over the
    /// same groups. The groups make every rule mark something different, so a rule handed over as
    /// another, or a folder rule handed another folder, shows.
    /// </summary>
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    public void EachRuleMarksWhatCoreDecided(int index) => UiThread.Run(async () =>
    {
        var camera = Directory.CreateDirectory(_scene.Folder("Camera")).FullName;
        DuplicateGroup[] groups =
        [
            Group(Copy(camera, "a.jpg", 2), Copy(Path.Combine(_scene.Folder("Documents"), "Trips"), "a.jpg", 3), Copy(_scene.Folder("D"), "a.jpg", 1)),
            Group(Copy(Path.Combine(_scene.Folder("Documents"), "A longer folder"), "b.jpg", 1), Copy(camera, "b.jpg", 2)),

            // Every copy a reference, so every rule leaves this group as it was and says why.
            Group(Copy(Photos, "c.jpg", 1, LocationRole.Reference), Copy(Path.Combine(Photos, "Old"), "c.jpg", 2, LocationRole.Reference)),
        ];
        MarkingRule[] rules =
        [
            new MarkingRule.KeepNewest(),
            new MarkingRule.KeepOldest(),
            new MarkingRule.KeepShortestPath(),
            new MarkingRule.KeepInFolder(camera),
            new MarkingRule.MarkInFolder(camera),
        ];
        Assert.Equal(rules.Length, DuplicateMarkingViewModel.RuleNames.Count);

        var page = PageWithPhotos(Finds(groups));
        await page.SearchCommand.ExecuteAsync(null);
        page.Marking.RuleIndex = index;
        page.Marking.RuleFolder = camera;
        await page.Marking.RunRuleCommand.ExecuteAsync(null);

        // Core's own answer, over marks made as the search makes them.
        var core = _scene.Marks(DuplicateScene.Finding(groups));

        foreach (var group in groups)
        {
            core.Add(core.Judge(group));
        }

        core.Complete();
        var outcome = core.Run(rules[index]);
        HashSet<FileIdentity> marked = [.. core.Groups.SelectMany(group => group.Group.Files.Where(group.IsMarked)).Select(copy => copy.Identity)];

        Assert.NotEmpty(marked);
        Assert.Equal(marked, MarkedOn(page));
        Assert.Equal(outcome.Summary, page.Marking.Outcome.Sentence);

        // Each group the rule left as it was says why, in Core's words; the others say nothing.
        var untouched = outcome.Untouched.ToDictionary(pair => pair.Group.Group, pair => pair.Reason);
        Assert.Equal(
            page.Groups.Select(row => untouched.GetValueOrDefault(row.Marks.Group) ?? string.Empty),
            page.Groups.Select(row => row.Note));
    });

    /// <summary>
    /// A mark Core refuses is never shown as made: the check box is told the copy's state again, and
    /// the row says Core's reason, where pointer, keyboard and screen reader all reach it. A reference
    /// copy says why it is never marked before anyone tries.
    /// </summary>
    [Fact]
    public void ThePageOffersNoWayPastACoreRefusal() => UiThread.Run(async () =>
    {
        var first = Copy(_scene.Folder("Documents"), "a.jpg", 1);
        var last = Copy(_scene.Folder("Downloads"), "a.jpg", 1);
        var reference = Copy(Photos, "b.jpg", 1, LocationRole.Reference);
        var page = PageWithPhotos(Finds(Group(first, last), Group(Copy(_scene.Folder("Documents"), "b.jpg", 1), reference)));
        await page.SearchCommand.ExecuteAsync(null);

        Toggle(page, first);
        Assert.True(Row(page, first).IsMarked);

        var lastRow = Row(page, last);
        List<string?> told = [];
        ((INotifyPropertyChanged)lastRow).PropertyChanged += (_, changed) => told.Add(changed.PropertyName);
        Toggle(page, last);

        Assert.False(lastRow.IsMarked);
        Assert.False(lastRow.Group.IsMarked(last));
        Assert.Contains(nameof(DuplicateCopyRow.IsMarked), told);
        Assert.Equal("Marking this would leave no copy in the group that can be kept, and every group keeps one.", lastRow.Note);
        Assert.Contains(lastRow.Note, lastRow.Description, StringComparison.Ordinal);

        var referenceRow = Row(page, reference);
        var never = CopyRefusals.WhyNeverMarked(reference)!;
        Assert.Equal(never, referenceRow.WhyNotMarked);
        Assert.Contains(never, referenceRow.Description, StringComparison.Ordinal);

        Toggle(page, reference);

        Assert.False(referenceRow.IsMarked);
        Assert.Equal(never, referenceRow.Note);

        // The refusal repeats why the copy is never marked, and a screen reader hears it once.
        Assert.Equal(2, referenceRow.Description.Split(never).Length);
        Assert.DoesNotContain("..", referenceRow.Description, StringComparison.Ordinal);
    });

    /// <summary>
    /// A file with several names is listed with every one of them (§7.4), as text under its path that
    /// pointer, keyboard and screen reader all reach, never in a tooltip alone.
    /// </summary>
    [Fact]
    public void AFileWithSeveralNamesShowsEveryName() => UiThread.Run(async () =>
    {
        var alias = Path.Combine(_scene.Folder("Music"), "song-alias.mp3");
        var linked = Copy(_scene.Folder("Music"), "song.mp3", 1) with { NameCount = 2 };
        linked = linked with { Names = [linked.Path, alias] };
        var page = PageWithPhotos(Finds(Group(Copy(_scene.Folder("Documents"), "song.mp3", 1), linked)));
        await page.SearchCommand.ExecuteAsync(null);

        var row = Row(page, linked);

        Assert.True(row.HasReasons);
        Assert.Contains(alias, row.Reasons, StringComparison.Ordinal);
        Assert.Contains(linked.Path, row.Reasons, StringComparison.Ordinal);
        Assert.Contains(alias, row.Description, StringComparison.Ordinal);
    });

    /// <summary>
    /// The confirmation the page asks with is Core's for the marks shown, in the way the button chosen
    /// says: the Recycle Bin by default, and permanent removal only from its own button. How the
    /// dialog lays Core's words out is seen by driving the page.
    /// </summary>
    [Theory]
    [InlineData(ExploreRemovalMode.RecycleBin)]
    [InlineData(ExploreRemovalMode.Permanent)]
    public void TheConfirmationIsCoresForTheMarksAndTheButtonChosen(ExploreRemovalMode mode) => UiThread.Run(async () =>
    {
        var group = _scene.Pair("a.jpg", 4096);
        var page = PageWithPhotos(Finds(group));
        await page.SearchCommand.ExecuteAsync(null);
        Toggle(page, group.Files[1]);

        await (mode == ExploreRemovalMode.RecycleBin ? page.Marking.MoveToRecycleBinCommand : page.Marking.DeletePermanentlyCommand)
            .ExecuteAsync(null);

        var asked = Assert.Single(Prompt.Asked);
        var core = await RemovalConfirmation.ForAsync(page.Marks!, await _scene.ProtectionsAsync(), mode, _ => null, BinAnswers.TakesEvery);

        Assert.Equal(mode, asked.Mode);
        Assert.Equal([group.Files[1]], asked.Copies);
        Assert.Equal(core.Title, asked.Title);
        Assert.Equal(core.Summary, asked.Summary);
        Assert.Equal(core.Warnings, asked.Warnings);
        Assert.Equal(core.ConfirmLabel, asked.ConfirmLabel);
        Assert.Equal("Nothing was removed.", page.Marking.Outcome.Sentence);
    });

    public static TheoryData<string> LocationChanges => ["role", "added", "taken away"];

    /// <summary>
    /// Once the locations change after a search, its groups show copies in roles the user no longer
    /// chose, so every rule, mark and removal stops, even invoked without asking, and says Core's
    /// reason; a search in the new roles opens them again.
    /// </summary>
    [Theory]
    [MemberData(nameof(LocationChanges))]
    public void ALocationChangedAfterASearchStopsEveryRuleAndRemovalUntilTheNextSearch(string change) => UiThread.Run(async () =>
    {
        // Three copies, so with one marked a rule or a hand mark would still have another to mark.
        var group = Group(Copy(_scene.Folder("Documents"), "a.jpg", 1), Copy(_scene.Folder("Downloads"), "a.jpg", 1), Copy(_scene.Folder("Pictures"), "a.jpg", 1));
        var page = PageWithPhotos(Finds(group));
        page.Locations.AddFolder(_scene.Folder("Backup"));
        await page.SearchCommand.ExecuteAsync(null);
        Toggle(page, group.Files[1]);
        Assert.All(Open(page), Assert.True);

        switch (change)
        {
            case "role":
                page.Locations.Rows[1].IsReference = true;
                break;
            case "added":
                page.Locations.AddFolder(_scene.Folder("Music"));
                break;
            default:
                page.Locations.Rows[1].RemoveCommand.Execute(null);
                break;
        }

        Assert.All(Open(page), Assert.False);
        Assert.False(page.Marking.ClearMarksCommand.CanExecute(null));
        Assert.Equal(_searches[^1].WhyResultsDoNotApply(page.Locations.Chosen), page.Marking.WhyClosed);

        // Invoked anyway, as an automation client can.
        await page.Marking.RunRuleCommand.ExecuteAsync(null);
        await page.Marking.MoveToRecycleBinCommand.ExecuteAsync(null);
        await page.Marking.DeletePermanentlyCommand.ExecuteAsync(null);
        page.Marking.ClearMarksCommand.Execute(null);
        Toggle(page, group.Files[0]);

        Assert.Empty(Prompt.Asked);
        Assert.Equal([group.Files[1].Identity], MarkedOn(page));

        // A new search starts with nothing marked, so a removal waits for a mark as well.
        await page.SearchCommand.ExecuteAsync(null);
        Toggle(page, group.Files[1]);

        Assert.All(Open(page), Assert.True);
    });

    /// <summary>
    /// While the search still adds groups on the page's thread, no rule, confirmation or removal reads
    /// them on another, even invoked without asking. A mark by hand, made on the page's thread, stays
    /// open. Once the search ends, all of them open.
    /// </summary>
    [Fact]
    public void NoConfirmationOrRemovalCanStartWhileASearchRuns() => UiThread.Run(async () =>
    {
        var group = _scene.Pair("a.jpg", 4096);
        var ended = new TaskCompletionSource();

        RunDuplicateSearch run = async (search, marksMade, finding, found, progress, ct) =>
        {
            _searches.Add(search);
            var candidates = DuplicateScene.Finding(group);
            var marks = await HandOverAsync(candidates, marksMade, ct);
            finding.Report(candidates);
            found.Report(marks.Judge(group));
            await ended.Task;

            return new DuplicateSearchResult(candidates, [group], default, Stopped: false);
        };

        var page = PageWithPhotos(run);
        var searching = page.SearchCommand.ExecuteAsync(null);
        await Eventually.HoldsAsync(() => page.Groups.Count == 1, "the group arriving");

        Toggle(page, group.Files[1]);
        Assert.True(Row(page, group.Files[1]).IsMarked);

        Assert.False(page.Marking.RunRuleCommand.CanExecute(null));
        Assert.False(page.Marking.MoveToRecycleBinCommand.CanExecute(null));
        Assert.False(page.Marking.DeletePermanentlyCommand.CanExecute(null));
        Assert.NotEmpty(page.Marking.WhyClosed);

        await page.Marking.RunRuleCommand.ExecuteAsync(null);
        await page.Marking.MoveToRecycleBinCommand.ExecuteAsync(null);
        await page.Marking.DeletePermanentlyCommand.ExecuteAsync(null);

        Assert.Empty(Prompt.Asked);

        ended.SetResult();
        await searching;

        Assert.All(Open(page), Assert.True);
    });

    /// <summary>
    /// While a removal is being asked about or carried out, nothing changes the marks it reads on
    /// another thread, and no search takes its groups from under it.
    /// </summary>
    [Fact]
    public void WhileARemovalRunsNoMarkChangesAndNoSearchStarts() => UiThread.Run(async () =>
    {
        var group = _scene.Pair("a.jpg", 4096);
        var answer = new TaskCompletionSource<bool>();
        Prompt = new FakeDuplicateConfirmation(answer.Task);
        var page = PageWithPhotos(Finds(group));
        await page.SearchCommand.ExecuteAsync(null);
        Toggle(page, group.Files[1]);

        var removing = page.Marking.MoveToRecycleBinCommand.ExecuteAsync(null);
        await Eventually.HoldsAsync(() => Prompt.Asked.Count == 1, "the confirmation");

        Assert.True(page.Marking.IsBusy);
        Assert.All(Open(page), Assert.False);
        Assert.False(page.Marking.ClearMarksCommand.CanExecute(null));
        Assert.False(page.SearchCommand.CanExecute(null));

        // Invoked anyway, as an automation client can.
        var shown = page.Groups[0];
        Toggle(page, group.Files[1]);
        page.Marking.ClearMarksCommand.Execute(null);
        await page.SearchCommand.ExecuteAsync(null);
        Assert.Equal([group.Files[1].Identity], MarkedOn(page));
        Assert.Single(_searches);
        Assert.Same(shown, Assert.Single(page.Groups));

        answer.SetResult(false);
        await removing;

        Assert.All(Open(page), Assert.True);
        Assert.True(page.SearchCommand.CanExecute(null));
    });

    /// <summary>
    /// A confirmed removal moves the marked copy to the Recycle Bin and leaves the copy kept, each row
    /// says what became of its copy, and the groups, which now describe the disk as it was, take no
    /// more marks until the next search.
    /// </summary>
    [Fact]
    public void AConfirmedRemovalMovesTheMarkedCopyAndKeepsTheOther() => UiThread.Run(async () =>
    {
        var content = new byte[200 * 1024];
        new Random(297).NextBytes(content);
        var kept = _scene.Written(Path.Combine(_scene.Folder("Documents"), "a.bin"), content);
        var copy = _scene.Written(Path.Combine(_scene.Folder("Downloads"), "a.bin"), content);
        Prompt = new FakeDuplicateConfirmation(true);
        var page = PageWithPhotos(Finds(Group(kept, copy)));
        await page.SearchCommand.ExecuteAsync(null);
        Toggle(page, copy);
        var failures = 0;
        _work.Failed += (_, _) => failures++;

        await page.Marking.MoveToRecycleBinCommand.ExecuteAsync(null);

        // The taskbar shows nothing under way, and nothing failed to turn it red.
        Assert.True(_work.IsIdle);
        Assert.Equal(0, failures);
        Assert.False(File.Exists(copy.Path));
        Assert.True(File.Exists(kept.Path));
        Assert.Single(Directory.GetFiles(_scene.Bin));
        Assert.Equal("Moved to the Recycle Bin.", Row(page, copy).Note);
        Assert.StartsWith("Moved 1 copy", page.Marking.Outcome.Sentence, StringComparison.Ordinal);
        Assert.True(_running.MayEndProcess);
        Assert.All(Open(page), Assert.False);
        Assert.NotEmpty(page.Marking.WhyClosed);
        Assert.Empty(page.Marking.Outcome.Checks);
    });

    /// <summary>
    /// #301: a removal that took more than the copies it was asked to names each check that failed,
    /// by the copy or folder it failed on and what it found, beside the sentence that counts them.
    /// Here the bin, moving one group's copy, takes a file beside it and a copy another group leaves
    /// in place but does not hold (the copy a group keeps is held while its copies go), and the page
    /// says which of each. The next search takes the list with it.
    /// </summary>
    [Fact]
    public void AFailedCheckAfterARemovalIsNamedBesideTheOutcome() => UiThread.Run(async () =>
    {
        var first = new byte[200 * 1024];
        var second = new byte[200 * 1024];
        new Random(301).NextBytes(first);
        new Random(302).NextBytes(second);
        var keptFirst = _scene.Written(Path.Combine(_scene.Folder("Documents"), "a.bin"), first);
        var copyFirst = _scene.Written(Path.Combine(_scene.Folder("Downloads"), "a.bin"), first);
        var kept = _scene.Written(Path.Combine(_scene.Folder("Pictures"), "b.bin"), second);
        var copy = _scene.Written(Path.Combine(_scene.Folder("Desktop"), "b.bin"), second);
        var spare = _scene.Written(Path.Combine(_scene.Folder("Music"), "b.bin"), second);
        var beside = Path.Combine(_scene.Folder("Downloads"), "note.txt");
        File.WriteAllText(beside, "beside the copy");
        RecycleBin = FakeRecycleBin.MovingTo(_scene.Bin, path =>
        {
            if (Path.GetFileName(path) == "a.bin")
            {
                File.Delete(beside);
                File.Delete(spare.Path);
            }
        });
        Prompt = new FakeDuplicateConfirmation(true);
        var page = PageWithPhotos(Finds(Group(keptFirst, copyFirst), Group(kept, copy, spare)));
        await page.SearchCommand.ExecuteAsync(null);
        Toggle(page, copyFirst);
        Toggle(page, copy);
        var failures = 0;
        _work.Failed += (_, _) => failures++;

        await page.Marking.MoveToRecycleBinCommand.ExecuteAsync(null);

        // §5.6 did not pass, which the taskbar shows as a failure once the removal has ended.
        Assert.True(_work.IsIdle);
        Assert.Equal(1, failures);
        Assert.Contains("did not pass", page.Marking.Outcome.Sentence, StringComparison.Ordinal);
        Assert.True(page.Marking.Outcome.HasChecks);
        Assert.Equal(2, page.Marking.Outcome.Checks.Count);

        var folder = Assert.Single(page.Marking.Outcome.Checks, check => check.Subject == _scene.Folder("Downloads"));
        Assert.Equal(VerificationOutcome.Failed, folder.Outcome);
        Assert.Contains("'note.txt'", folder.Detail, StringComparison.Ordinal);

        var lost = Assert.Single(page.Marking.Outcome.Checks, check => check.Subject == spare.Path);
        Assert.Equal(VerificationOutcome.Failed, lost.Outcome);
        Assert.StartsWith("MISSING", lost.Detail, StringComparison.Ordinal);

        await page.SearchCommand.ExecuteAsync(null);

        Assert.Empty(page.Marking.Outcome.Checks);
        Assert.False(page.Marking.Outcome.HasChecks);
    });

    /// <summary>
    /// A marked copy the Recycle Bin cannot take, as on a USB stick with no bin, is not asked about,
    /// its row says why it stayed, and the page says nothing went, rather than the row staying blank
    /// as though the removal had not looked at it.
    /// </summary>
    [Fact]
    public void AMarkedCopyTheBinCannotTakeSaysWhyItStayed() => UiThread.Run(async () =>
    {
        var content = new byte[200 * 1024];
        new Random(297).NextBytes(content);
        var kept = _scene.Written(Path.Combine(_scene.Folder("Documents"), "a.bin"), content);
        var copy = _scene.Written(Path.Combine(_scene.Folder("USB"), "a.bin"), content);
        RecycleBin.CannotTake = path => path.EndsWith(Path.Combine("USB", "a.bin"), StringComparison.OrdinalIgnoreCase)
            ? "This drive has no Recycle Bin."
            : null;
        Prompt = new FakeDuplicateConfirmation(true);
        var page = PageWithPhotos(Finds(Group(kept, copy)));
        await page.SearchCommand.ExecuteAsync(null);
        Toggle(page, copy);

        await page.Marking.MoveToRecycleBinCommand.ExecuteAsync(null);

        Assert.Empty(Prompt.Asked);
        Assert.True(File.Exists(copy.Path));
        Assert.Equal("This drive has no Recycle Bin.", Row(page, copy).Note);
        Assert.StartsWith("No marked copy can go to the Recycle Bin", page.Marking.Outcome.Sentence, StringComparison.Ordinal);
    });

    /// <summary>A new search drops the count of what the last one marked, since those groups are gone.</summary>
    [Fact]
    public void ANewSearchDropsTheCountOfTheLastSearchsMarks() => UiThread.Run(async () =>
    {
        var group = Group(Copy(_scene.Folder("Documents"), "a.jpg", 1), Copy(_scene.Folder("Downloads"), "a.jpg", 2));
        var page = PageWithPhotos(Finds(group));
        await page.SearchCommand.ExecuteAsync(null);
        Toggle(page, group.Files[1]);
        Assert.Equal($"1 copy, {FreeSpace.Format(group.Files[1].SizeOnDisk)}", page.Marking.MarkedFigure);
        List<string?> told = [];
        page.Marking.PropertyChanged += (_, changed) => told.Add(changed.PropertyName);

        await page.SearchCommand.ExecuteAsync(null);

        Assert.Contains(nameof(DuplicateMarkingViewModel.MarkedFigure), told);
        Assert.Equal("None", page.Marking.MarkedFigure);
    });

    /// <summary>
    /// While a rule runs on another thread, nothing changes the marks it reads and no search takes
    /// its groups: the hold is in place before the rule leaves the page's thread.
    /// </summary>
    [Fact]
    public void WhileARuleRunsNoMarkChangesAndNoSearchStarts() => UiThread.Run(async () =>
    {
        var group = Group(Copy(_scene.Folder("Documents"), "a.jpg", 1), Copy(_scene.Folder("Downloads"), "a.jpg", 2), Copy(_scene.Folder("Pictures"), "a.jpg", 3));
        var page = PageWithPhotos(Finds(group));
        await page.SearchCommand.ExecuteAsync(null);

        // The rule keeps a folder's copies, so it asks the machine where the folder is, and is held there.
        using var asked = new ManualResetEventSlim();
        using var answering = new ManualResetEventSlim();
        page.Marking.RuleIndex = 3;
        page.Marking.RuleFolder = _scene.Folder("Documents");
        _scene.Volumes.Asked = _ =>
        {
            asked.Set();
            answering.Wait(TimeSpan.FromSeconds(30));
        };

        var ruling = page.Marking.RunRuleCommand.ExecuteAsync(null);

        Assert.True(asked.Wait(TimeSpan.FromSeconds(30)));
        Assert.True(page.Marking.IsBusy);
        Assert.All(Open(page), Assert.False);
        Assert.False(page.Marking.ClearMarksCommand.CanExecute(null));
        Assert.False(page.SearchCommand.CanExecute(null));

        _scene.Volumes.Asked = null;
        answering.Set();
        await ruling;

        Assert.False(page.Marking.IsBusy);
        Assert.True(page.SearchCommand.CanExecute(null));
    });

    /// <summary>
    /// A removal asked for judges the marks again; where none stands now, nothing is asked, and each
    /// copy and group says how it was judged, so the reason nothing could go is on the page.
    /// </summary>
    [Fact]
    public void AfterARemovalIsAskedForEachCopySaysHowItWasJudgedAgain() => UiThread.Run(async () =>
    {
        var group = _scene.Pair("a.jpg", 4096);
        var page = PageWithPhotos(Finds(group));
        await page.SearchCommand.ExecuteAsync(null);
        Toggle(page, group.Files[1]);
        Assert.Empty(Row(page, group.Files[0]).WhyNotKept);

        // The copy that would stay is in the temporary folder by the time the removal is asked for.
        _scene.Environment.WithTempPath(_scene.Folder("Documents"));
        await page.Marking.MoveToRecycleBinCommand.ExecuteAsync(null);

        Assert.Empty(Prompt.Asked);
        Assert.Contains("temporary folder", Row(page, group.Files[0]).WhyNotKept, StringComparison.Ordinal);
        Assert.Equal(page.Marks!.Keeping.Standing(group.Files[0]).WhyNotKept, Row(page, group.Files[0]).WhyNotKept);
        Assert.Equal(page.Groups[0].Marks.WhyNothingCanBeKept(page.Marks.Keeping) ?? string.Empty, page.Groups[0].Note);
        Assert.StartsWith("No marked copy can go", page.Marking.Outcome.Sentence, StringComparison.Ordinal);
    });

    /// <summary>
    /// A location given another role while the confirmation is open makes the marks stale, so saying
    /// yes afterwards removes nothing, and the page says why.
    /// </summary>
    [Fact]
    public void ARoleChangedWhileTheConfirmationIsOpenRemovesNothing() => UiThread.Run(async () =>
    {
        var content = new byte[200 * 1024];
        new Random(297).NextBytes(content);
        var kept = _scene.Written(Path.Combine(_scene.Folder("Documents"), "a.bin"), content);
        var copy = _scene.Written(Path.Combine(_scene.Folder("Downloads"), "a.bin"), content);
        var answer = new TaskCompletionSource<bool>();
        Prompt = new FakeDuplicateConfirmation(answer.Task);
        var page = PageWithPhotos(Finds(Group(kept, copy)));
        await page.SearchCommand.ExecuteAsync(null);
        Toggle(page, copy);

        var removing = page.Marking.MoveToRecycleBinCommand.ExecuteAsync(null);
        await Eventually.HoldsAsync(() => Prompt.Asked.Count == 1, "the confirmation");
        page.Locations.Rows[0].IsReference = true;
        answer.SetResult(true);
        await removing;

        Assert.True(File.Exists(copy.Path));
        Assert.False(Directory.Exists(_scene.Bin));
        Assert.Equal(_searches[^1].WhyResultsDoNotApply(page.Locations.Chosen), page.Marking.Outcome.Sentence);
        Assert.False(page.Marks!.WasRemovedFrom);
    });
}
