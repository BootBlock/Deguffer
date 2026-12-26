using System.Net;
using System.Text.Json;
using Deguffer.Core.Providers;
using Deguffer.Core.Safety;
using Deguffer.Testing;

namespace Deguffer.Core.Tests;

/// <summary>
/// What the clean's own command removes, run by the git and the git-lfs on this machine against a server that says which
/// objects it has (<see cref="GitLfsPrune"/>).
/// </summary>
public sealed class GitLfsPruneTests : IDisposable
{
    private readonly TempDirectory _temp = new();
    private readonly HttpListener _server = new();
    private readonly HashSet<string> _held = new(StringComparer.Ordinal);

    public void Dispose()
    {
        _server.Close();
        _temp.Dispose();
    }

    /// <summary>
    /// A rebase puts the changes in the checkout aside in a commit no ref names, so its version of a large file is
    /// kept only while the server is asked about it. The second prune removes the file, so the first one did
    /// not keep it for another reason.
    /// </summary>
    [Fact]
    public async Task KeepsWhatARebasePutAsideUntilTheServerHasIt()
    {
        var url = Serve();
        var repository = await ScratchGit.RepositoryAsync(_temp.CreateDirectory("repo"));
        await ScratchGit.RunAsync(repository, $"config remote.origin.url {url}game.git");

        foreach (var digit in "ab")
        {
            _held.Add(Store(repository, digit).Oid);
            await ScratchGit.RunAsync(repository, "add art.bin");
            await ScratchGit.RunAsync(repository, $"commit --quiet -m {digit}");
        }

        await ScratchGit.RunAsync(repository, "update-ref refs/remotes/origin/main HEAD");
        var (oid, file) = Store(repository, 'c');
        Assert.False((await ScratchGit.AskAsync(repository, "rebase --autostash --exec false HEAD~1")).Succeeded);
        Assert.True(File.Exists(Path.Combine(repository, ".git", "rebase-merge", "autostash")));

        var refused = await PruneAsync(repository);

        Assert.False(refused.Succeeded);
        Assert.Contains(oid, refused.StandardOutput + refused.StandardError, StringComparison.Ordinal);
        Assert.True(File.Exists(file));

        lock (_held)
        {
            _held.Add(oid);
        }

        var pruned = await PruneAsync(repository);

        Assert.True(pruned.Succeeded, pruned.StandardError);
        Assert.False(File.Exists(file));
        Assert.True(File.Exists(Path.Combine(repository, ".git", "HEAD")));
    }

    private static async Task<CommandOutcome> PruneAsync(string repository)
    {
        var store = new GitLfsStore(Path.Combine(repository, ".git"), Submodule: null);
        var prune = new GitLfsPrune(new GitLfsCheckout(store, repository, ["origin"]), "origin");

        return await RealToolRunner.Default.RunAsync(
            ScratchGit.Git, $"{prune.PrunePreamble} {prune.PruneArguments}", GitRun.Query, TestContext.Current.CancellationToken);
    }

    /// <summary>Writes the pointer of a large file in the checkout and its object in the store.</summary>
    private static (string Oid, string File) Store(string repository, char digit)
    {
        var oid = new string(digit, 64);
        var folder = Directory.CreateDirectory(Path.Combine(repository, ".git", "lfs", "objects", oid[..2], oid[2..4])).FullName;
        File.WriteAllText(Path.Combine(folder, oid), "nine byte");
        File.WriteAllText(Path.Combine(repository, "art.bin"), $"version https://git-lfs.github.com/spec/v1\noid sha256:{oid}\nsize 9\n");
        return (oid, Path.Combine(folder, oid));
    }

    /// <summary>Answers the one question prune asks, on a port that was free, until the test ends.</summary>
    private string Serve()
    {
        using (var probe = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0))
        {
            probe.Start();
            _server.Prefixes.Add($"http://localhost:{((IPEndPoint)probe.LocalEndpoint).Port}/");
        }

        _server.Start();
        _server.BeginGetContext(Answer, null);
        return _server.Prefixes.Single();
    }

    private void Answer(IAsyncResult asked)
    {
        HttpListenerContext context;

        try
        {
            context = _server.EndGetContext(asked);
            _server.BeginGetContext(Answer, null);
        }
        catch (Exception ex) when (ex is ObjectDisposedException or HttpListenerException or InvalidOperationException)
        {
            // The test ended and closed the server.
            return;
        }

        using var question = JsonDocument.Parse(context.Request.InputStream);
        using var response = context.Response;
        response.ContentType = "application/vnd.git-lfs+json";

        lock (_held)
        {
            JsonSerializer.Serialize(response.OutputStream, new
            {
                transfer = "basic",
                objects = question.RootElement.GetProperty("objects").EnumerateArray().Select(entry => entry.GetProperty("oid").GetString()!).Select(oid =>
                    _held.Contains(oid)
                        ? (object)new { oid, size = 9, actions = new { download = new { href = "http://localhost/none" } } }
                        : new { oid, size = 9, error = new { code = 404, message = "not here" } }),
            });
        }
    }
}
