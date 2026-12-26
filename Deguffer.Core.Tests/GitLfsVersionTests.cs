using Deguffer.Core.Providers;

namespace Deguffer.Core.Tests;

/// <summary>Which answers of <c>git lfs version</c> name a release that is new enough (<see cref="GitLfsVersion"/>).</summary>
public sealed class GitLfsVersionTests
{
    [Theory]
    [InlineData("git-lfs/3.8.1 (GitHub; windows amd64; go 1.27.3; git a662a6db)")]
    [InlineData("git-lfs/3.8.1")]
    [InlineData("git-lfs/3.10.0 (GitHub; windows amd64)")]
    [InlineData("git-lfs/4.0.0 (GitHub; windows amd64)")]
    public void TakesTheOldestReleaseAndEveryLaterOne(string said) => Assert.True(GitLfsVersion.IsNewEnough(said));

    /// <summary>A build made before a release has that release's number, and need not have what the release has.</summary>
    [Theory]
    [InlineData("git-lfs/3.8.0 (GitHub; windows amd64)")]
    [InlineData("git-lfs/2.13.3 (GitHub; windows amd64)")]
    [InlineData("git-lfs/3.8.1-pre (GitHub; windows amd64)")]
    [InlineData("git-lfs/3")]
    [InlineData("git-lfs/")]
    [InlineData("something else")]
    [InlineData("")]
    public void RefusesAnEarlierReleaseAndWhatNamesNone(string said) => Assert.False(GitLfsVersion.IsNewEnough(said));
}
