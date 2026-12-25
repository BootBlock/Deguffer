using Deguffer.Core.Execution;

namespace Deguffer.Core.Tests;

/// <summary>
/// Which choices the Storage page offers for after a clean, and which finished cleans are followed by
/// the one chosen. Every rule here decides whether Deguffer ends a session or turns a machine off.
/// </summary>
public sealed class WhenCleanCompleteTests
{
    [Fact]
    public void OffersEveryChoiceInOrderWhereTheMachineCanDoThemAll()
    {
        Assert.Equal(
            [
                CompletionAction.Nothing,
                CompletionAction.ExitDeguffer,
                CompletionAction.Lock,
                CompletionAction.LogOff,
                CompletionAction.Sleep,
                CompletionAction.Hibernate,
                CompletionAction.Restart,
                CompletionAction.ShutDown,
            ],
            WhenCleanComplete.Offered(canSleep: true, canHibernate: true));
    }

    [Theory]
    [InlineData(false, true, CompletionAction.Sleep)]
    [InlineData(true, false, CompletionAction.Hibernate)]
    public void LeavesOutWhatTheMachineCannotDo(bool canSleep, bool canHibernate, CompletionAction missing)
    {
        var offered = WhenCleanComplete.Offered(canSleep, canHibernate);

        Assert.DoesNotContain(missing, offered);
        Assert.Equal(7, offered.Count);
    }

    /// <summary>
    /// Every action is named, so one added later is placed on purpose: placed wrongly, a machine would
    /// come back to a page left half planned, or a shut-down would wait for rows nobody reads.
    /// </summary>
    [Fact]
    public void NamesTheActionsThatLeaveNoPageToComeBackTo()
    {
        Assert.Equal(
            [CompletionAction.ExitDeguffer, CompletionAction.LogOff, CompletionAction.Restart, CompletionAction.ShutDown],
            Enum.GetValues<CompletionAction>().Where(WhenCleanComplete.EndsDeguffer));
    }

    [Fact]
    public void FindsAStoredChoiceInTheList()
    {
        var offered = WhenCleanComplete.Offered(canSleep: false, canHibernate: true);

        Assert.Equal(offered.Count - 1, WhenCleanComplete.IndexOf(CompletionAction.ShutDown, offered));
        Assert.Equal(4, WhenCleanComplete.IndexOf(CompletionAction.Hibernate, offered));
    }

    /// <summary>Any reading but Do nothing would end a session nobody asked to end.</summary>
    [Theory]
    [InlineData(CompletionAction.Sleep)]
    [InlineData((CompletionAction)99)]
    public void ReadsAChoiceThatIsNotOfferedAsDoNothing(CompletionAction stored)
    {
        var offered = WhenCleanComplete.Offered(canSleep: false, canHibernate: false);

        Assert.Equal(CompletionAction.Nothing, offered[WhenCleanComplete.IndexOf(stored, offered)]);
    }

    [Theory]
    [InlineData(RunVerdict.AllSurvived)]
    [InlineData(RunVerdict.Unverified)]
    [InlineData(RunVerdict.RemovedFromOutside)]
    public void FollowsACleanThatRanToTheEnd(RunVerdict verdict)
    {
        Assert.True(WhenCleanComplete.Follows(CompletionAction.ShutDown, new RunOutcome(verdict, "Cleaned.", "Checked 1 item that had to survive.", Cancelled: false), cancelPressed: false));
    }

    /// <summary>The one sentence on the screen that must be read before the next run.</summary>
    [Fact]
    public void DoesNotFollowAVerificationFailure()
    {
        Assert.False(WhenCleanComplete.Follows(
            CompletionAction.ShutDown,
            new RunOutcome(RunVerdict.VerificationFailed, "Cleaned, but verification failed.", "Checked 1 item that had to survive.", Cancelled: false),
            cancelPressed: false));
    }

    /// <summary>Whoever cancelled it is at the machine.</summary>
    [Fact]
    public void DoesNotFollowACancelledClean()
    {
        Assert.False(WhenCleanComplete.Follows(
            CompletionAction.ShutDown,
            new RunOutcome(RunVerdict.AllSurvived, "Clean cancelled part-way.", "Checked 1 item that had to survive.", Cancelled: true),
            cancelPressed: true));
    }

    /// <summary>
    /// A Cancel pressed once the deletions were over leaves the run's own outcome uninterrupted, and
    /// still means somebody is at the machine.
    /// </summary>
    [Fact]
    public void DoesNotFollowACleanWhoseCancelCameAfterTheLastDeletion()
    {
        Assert.False(WhenCleanComplete.Follows(
            CompletionAction.ShutDown,
            new RunOutcome(RunVerdict.AllSurvived, "", "Checked 1 item that had to survive.", Cancelled: false),
            cancelPressed: true));
    }

    [Fact]
    public void DoNothingFollowsNothing()
    {
        Assert.False(WhenCleanComplete.Follows(
            CompletionAction.Nothing,
            new RunOutcome(RunVerdict.AllSurvived, "", "Checked 1 item that had to survive.", Cancelled: false),
            cancelPressed: false));
    }

    [Fact]
    public void NamesEveryChoice()
    {
        Assert.All(Enum.GetValues<CompletionAction>(), action => Assert.NotEmpty(WhenCleanComplete.Label(action)));
        Assert.Equal("Shut down PC", WhenCleanComplete.Label(CompletionAction.ShutDown));
    }

    [Fact]
    public void ARefusalSaysWhatWasNotDoneAndWhy()
    {
        Assert.Equal(
            "The clean finished, but Deguffer could not log you off. Access is denied.",
            WhenCleanComplete.Refused(CompletionAction.LogOff, "Access is denied."));
    }

    [Fact]
    public void TheExplanationStatesTheCountdownItIsCarriedOutBehind()
    {
        Assert.Contains($"counts down for {CompletionCountdown.Seconds} seconds", WhenCleanComplete.Explanation);
    }
}
