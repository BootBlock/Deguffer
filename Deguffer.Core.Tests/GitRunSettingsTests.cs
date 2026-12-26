using Deguffer.Core.Providers;
using Deguffer.Core.Safety;
using Deguffer.Testing;

namespace Deguffer.Core.Tests;

/// <summary>
/// The settings every git command is given (<see cref="GitRun"/>), against the git and the git-lfs on this
/// machine, in a scratch repository whose own settings name a program.
///
/// <para>The program only writes a line to a file beside it. A test that says nothing ran first has git run
/// it without Deguffer's settings, so it cannot pass because the program would never have run.</para>
///
/// <para>Git is required rather than skipped when absent, because a test that passes when git could
/// not be found has proved nothing.</para>
/// </summary>
public sealed class GitRunSettingsTests : IDisposable
{
    private readonly TempDirectory _temp = new();
    private readonly string _written;

    public GitRunSettingsTests() => _written = Path.Combine(_temp.Path, "written.txt");

    public void Dispose() => _temp.Dispose();

    /// <summary>The tracked-file check of a scan gives the same answer, and git runs nothing for it.</summary>
    [Fact]
    public async Task TheTrackedFileCheckRunsNothingTheRepositoryNames()
    {
        var repository = await RepositoryWithAMonitorAsync();
        await AssertRunsWithoutTheSettingsAsync(repository, "ls-files");

        await ScratchGit.AssertTrackedAsync(repository);

        AssertNothingRan();
    }

    /// <summary>
    /// A partial clone lacks what is outside its sparse checkout, and git would fetch it to answer. It is not
    /// fetched, and a folder whose tracked files git could then not read is left alone rather than read as
    /// holding none.
    /// </summary>
    [Fact]
    public async Task WhatAPartialCloneLacksIsNotFetchedAndIsNotReadAsUntracked()
    {
        var repository = await ScratchGit.RepositoryAsync(_temp.CreateDirectory("repo"));
        await ScratchGit.RunAsync(repository, "config remote.origin.url ssh://nobody@example.test/game.git");
        await ScratchGit.RunAsync(repository, $"config core.sshCommand \"{Program()}\"");
        await ScratchGit.RunAsync(repository, "config remote.origin.promisor true");
        await ScratchGit.RunAsync(repository, "config extensions.partialClone origin");

        var lacked = await ScratchGit.AskAsync(repository, "rev-parse HEAD:obj");
        await ScratchGit.RunAsync(repository, "sparse-checkout init --cone --sparse-index");
        await ScratchGit.RunAsync(repository, "sparse-checkout set kept");
        var tree = Path.Combine(repository, ".git", "objects", lacked.LastLine![..2], lacked.LastLine[2..]);
        File.SetAttributes(tree, FileAttributes.Normal);
        File.Delete(tree);
        await AssertRunsWithoutTheSettingsAsync(repository, "ls-files -- obj");

        await ScratchGit.AssertDeclinedAsync(repository);

        AssertNothingRan();
    }

    /// <summary>
    /// The preview's two questions for Git LFS, which starts git itself: the settings reach those too.
    /// </summary>
    [Fact]
    public async Task ThePreviewOfAPruneRunsNothingTheRepositoryNames()
    {
        var repository = await RepositoryWithAMonitorAsync();
        await AssertRunsWithoutTheSettingsAsync(repository, "lfs env");

        await PreviewAsync(repository);

        AssertNothingRan();
    }

    /// <summary>The preview lists the commits that were not pushed, and asks for no signature to be checked.</summary>
    [Fact]
    public async Task ThePreviewOfAPruneChecksNoSignature()
    {
        var repository = await ScratchGit.RepositoryAsync(_temp.CreateDirectory("repo"));
        File.WriteAllText(Path.Combine(repository, "large.bin"), $"version https://git-lfs.github.com/spec/v1\noid sha256:{new string('a', 64)}\nsize 9\n");
        await ScratchGit.RunAsync(repository, "add large.bin");
        await ScratchGit.RunAsync(repository, "commit --quiet -m pointer");
        await SignedAsync(repository);
        await ScratchGit.RunAsync(repository, "config log.showSignature true");
        await ScratchGit.RunAsync(repository, $"config gpg.program \"{Program()}\"");
        await AssertRunsWithoutTheSettingsAsync(repository, "lfs prune --dry-run");

        await PreviewAsync(repository);

        AssertNothingRan();
    }

    /// <summary>
    /// A submodule's own settings are not followed, though the repository asks for that, and nothing is offered
    /// where the submodule has no name to say so by.
    /// </summary>
    [Fact]
    public async Task ThePreviewOfAPruneDoesNotReadASubmodule()
    {
        var repository = await ScratchGit.RepositoryAsync(_temp.CreateDirectory("repo"));
        var submodule = await ScratchGit.RepositoryAsync(_temp.CreateDirectory(Path.Combine("repo", "engine")));
        await ScratchGit.RunAsync(repository, "add engine");
        await ScratchGit.RunAsync(repository, "commit --quiet -m submodule");
        File.WriteAllText(Path.Combine(submodule, ".gitattributes"), "* filter=other\n");
        var touched = DateTime.UnixEpoch.AddYears(31);
        await ScratchGit.RunAsync(submodule, $"config filter.other.clean \"{Program()}\"");
        TouchTheSubmodule();
        await AssertRunsWithoutTheSettingsAsync(repository, "lfs prune --dry-run");

        await AssertLeftAloneAsync(repository, "has another repository in it, 'engine'");

        File.WriteAllText(Path.Combine(repository, ".gitmodules"), "[submodule \"the engine\"]\n\tpath = engine\n\tignore = none\n");
        await ScratchGit.RunAsync(repository, "config \"submodule.the engine.ignore\" none");
        TouchTheSubmodule();
        await PreviewAsync(repository);

        AssertNothingRan();

        // git compares only a file whose time is not the one it recorded, and records the time it finds.
        void TouchTheSubmodule() =>
            File.SetLastWriteTimeUtc(Path.Combine(submodule, "obj", "committed.props"), touched = touched.AddDays(1));
    }

    /// <summary>A change to a submodule is listed without a look inside it, whatever the repository asks for.</summary>
    [Fact]
    public async Task AListOfChangesDoesNotCompareInsideASubmodule()
    {
        var repository = await ScratchGit.RepositoryAsync(_temp.CreateDirectory("repo"));
        var submodule = await ScratchGit.RepositoryAsync(_temp.CreateDirectory(Path.Combine("repo", "engine")));
        await ScratchGit.RunAsync(repository, "add engine");
        await ScratchGit.RunAsync(repository, "commit --quiet -m submodule");
        await ScratchGit.RunAsync(repository, "config diff.submodule diff");
        await ScratchGit.RunAsync(submodule, $"config diff.external \"{Program()}\"");
        await AssertRunsWithoutTheSettingsAsync(repository, "log -p");

        var log = await GitRun.AskAsync(
            RealToolRunner.Default, ScratchGit.Git, $"{GitRun.In(repository)} log -p", GitRun.Query, TestContext.Current.CancellationToken);

        Assert.Contains("+Subproject commit ", log.StandardOutput, StringComparison.Ordinal);
        AssertNothingRan();
    }

    /// <summary>A merge is listed as it was made, and is not made again, whatever the repository asks for.</summary>
    [Fact]
    public async Task AListOfChangesDoesNotMergeAgain()
    {
        var repository = await ScratchGit.RepositoryAsync(_temp.CreateDirectory("repo"));
        var file = Path.Combine(repository, "obj", "committed.props");
        File.WriteAllText(Path.Combine(repository, ".gitattributes"), "* merge=other\n");
        await ScratchGit.RunAsync(repository, "add .gitattributes");
        await ScratchGit.RunAsync(repository, "commit --quiet -m attributes");
        await ScratchGit.RunAsync(repository, "checkout --quiet -b side");
        File.WriteAllText(file, "side");
        await ScratchGit.RunAsync(repository, "commit --quiet -a -m side");
        await ScratchGit.RunAsync(repository, "checkout --quiet -b ours HEAD~1");
        File.WriteAllText(file, "ours");
        await ScratchGit.RunAsync(repository, "commit --quiet -a -m ours");
        await ScratchGit.RunAsync(repository, "merge --quiet -s ours -m merge side");
        await ScratchGit.RunAsync(repository, $"config merge.other.driver \"{Program()}\"");
        await ScratchGit.RunAsync(repository, "config log.diffMerges remerge");
        await AssertRunsWithoutTheSettingsAsync(repository, "log -m --first-parent -p");

        var log = await GitRun.AskAsync(
            RealToolRunner.Default, ScratchGit.Git, $"{GitRun.In(repository)} log -m --first-parent -p", GitRun.Query, TestContext.Current.CancellationToken);

        Assert.True(log.Succeeded, log.Message);
        AssertNothingRan();
    }

    /// <summary>
    /// A file included for this work tree alone is read with the repository's own settings, as it is by the commands that
    /// name the work tree. git 2.56 is the first that includes a file so, and an earlier one has nothing to read.
    /// </summary>
    [Fact]
    public async Task APruneIsNotOfferedWhereASettingForThisWorkTreeAloneNamesAProgram()
    {
        var repository = await ScratchGit.RepositoryAsync(_temp.CreateDirectory("repo"));
        var git = (await ScratchGit.AskAsync(repository, "version")).LastLine!.Split(' ')[2].Split('.');
        Assert.SkipUnless(new Version(int.Parse(git[0], null), int.Parse(git[1], null)) >= new Version(2, 56), "This git includes no file for one work tree alone.");

        var included = Path.Combine(_temp.Path, "included");
        await ScratchGit.RunAsync(repository, $"config --file \"{included}\" filter.other.clean program");
        await ScratchGit.RunAsync(repository, $"config \"includeIf.worktree/i:**/repo.path\" \"{included.Replace('\\', '/')}\"");
        Assert.Equal("program", (await ScratchGit.AskAsync(repository, "config filter.other.clean")).LastLine);

        await AssertLeftAloneAsync(repository, "(filter.other.clean)");
    }

    /// <summary>A key with a carriage return in its name is read whole, though the runner ends a line there.</summary>
    [Fact]
    public async Task APruneIsNotOfferedWhereAKeyThatNamesAProgramHoldsALineEnd()
    {
        var repository = await ScratchGit.RepositoryAsync(_temp.CreateDirectory("repo"));
        File.AppendAllText(Path.Combine(repository, ".git", "config"), "[lfs \"customtransfer.a\rb\"]\n\tpath = program\n");

        await AssertLeftAloneAsync(repository, "(lfs.customtransfer.a)");
    }

    /// <summary>
    /// git reports the scope of each setting as <see cref="GitLfsSettings"/> reads it: a program in the
    /// repository's own configuration, or in a file that configuration includes, is a reason to leave it alone.
    /// </summary>
    [Theory]
    [InlineData("core.sshCommand")]
    [InlineData("core.askPass")]
    [InlineData("credential.helper")]
    [InlineData("credential.https://Example.test.helper")]
    [InlineData("lfs.standaloneTransferAgent")]
    [InlineData("lfs.https://example.test.standalonetransferagent")]
    [InlineData("lfs.customTransfer.agent.path")]
    [InlineData("lfs.customTransfer.agent.args")]
    [InlineData("lfs.extension.other.clean")]
    [InlineData("filter.other.clean")]
    [InlineData("filter.other.process")]
    public async Task APruneIsNotOfferedWhereTheRepositoryNamesAProgram(string key)
    {
        var repository = await ScratchGit.RepositoryAsync(_temp.CreateDirectory("repo"));

        Assert.NotNull((await ReadAsync(repository)).Checkout);

        var included = Path.Combine(_temp.Path, "included");
        await ScratchGit.RunAsync(repository, $"config --file \"{included}\" {key} program");
        await ScratchGit.RunAsync(repository, $"config include.path \"{included.Replace('\\', '/')}\"");

        await AssertLeftAloneAsync(repository, $"({key})");
    }

    /// <summary>Gives the last commit a signature, which no program made.</summary>
    private async Task SignedAsync(string repository)
    {
        var commit = (await ScratchGit.AskAsync(repository, "cat-file commit HEAD")).StandardOutput.ReplaceLineEndings("\n");
        var body = commit.IndexOf("\n\n", StringComparison.Ordinal);
        var signed = Path.Combine(_temp.Path, "signed");
        File.WriteAllText(
            signed,
            $"{commit[..body]}\ngpgsig -----BEGIN PGP SIGNATURE-----\n \n iQ\n -----END PGP SIGNATURE-----{commit[body..]}");
        var written = await ScratchGit.AskAsync(repository, $"hash-object -t commit -w \"{signed}\"");
        await ScratchGit.RunAsync(repository, $"update-ref HEAD {written.LastLine}");
    }

    /// <summary>Everything the preview asks about a store, as the provider asks it.</summary>
    private static async Task PreviewAsync(string repository)
    {
        await ScratchGit.RunAsync(repository, "config remote.origin.url https://example.test/game.git");

        var settings = await ReadAsync(repository);
        Assert.True(settings.Checkout is not null, settings.WhyNot);
        Assert.Equal(["origin"], settings.Checkout.Remotes);

        var remote = await GitLfsRemote.ReadAsync(RealToolRunner.Default, ScratchGit.Git, settings.Checkout, TestContext.Current.CancellationToken);
        Assert.True(remote.Prune is not null, remote.WhyNot);

        var dryRun = await GitRun.AskAsync(
            RealToolRunner.Default, ScratchGit.Git, remote.Prune.DryRunArguments, GitRun.Query, TestContext.Current.CancellationToken);
        Assert.True(dryRun.Succeeded, dryRun.Message);
    }

    private static async Task AssertLeftAloneAsync(string repository, string because)
    {
        var reading = await ReadAsync(repository);

        Assert.Null(reading.Checkout);
        Assert.False(reading.Unanswered);
        Assert.Contains(because, reading.WhyNot, StringComparison.OrdinalIgnoreCase);
    }

    private static Task<GitLfsCheckoutReading> ReadAsync(string repository) =>
        GitLfsSettings.ReadAsync(
            RealToolRunner.Default,
            ScratchGit.Git,
            new GitLfsStore(Path.Combine(repository, ".git"), Submodule: null),
            TestContext.Current.CancellationToken);

    private async Task<string> RepositoryWithAMonitorAsync()
    {
        var repository = await ScratchGit.RepositoryAsync(_temp.CreateDirectory("repo"));
        await ScratchGit.RunAsync(repository, $"config core.fsmonitor \"{Program()}\"");
        return repository;
    }

    /// <summary>A program that writes a line to <see cref="_written"/> and fails, as git takes its path.</summary>
    private string Program()
    {
        var program = Path.Combine(_temp.Path, "program.sh");
        File.WriteAllText(program, "#!/bin/sh\necho ran >> \"$(dirname \"$0\")/written.txt\"\nexit 1\n");
        return program.Replace('\\', '/');
    }

    private async Task AssertRunsWithoutTheSettingsAsync(string repository, string command)
    {
        await RealToolRunner.Default.RunAsync(
            ScratchGit.Git, $"{GitRun.In(repository)} {command}", ToolRun.Query.Without(GitRun.Unset), TestContext.Current.CancellationToken);

        Assert.True(File.Exists(_written), $"git {command} did not run the repository's program, so this test proves nothing.");
        File.Delete(_written);
    }

    private void AssertNothingRan() =>
        Assert.False(File.Exists(_written), "git ran a program the repository's own settings name.");
}
