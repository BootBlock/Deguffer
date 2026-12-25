using CommunityToolkit.Mvvm.ComponentModel;
using Deguffer.App.Shell;
using Deguffer.Core.Execution;

namespace Deguffer.App.ViewModels;

/// <summary>
/// The "When complete" box beside Clean: what it lists, what is chosen, and carrying the choice out
/// once a clean has finished.
///
/// <para>Whether a choice is offered and whether a finished clean is followed by it are
/// <see cref="WhenCleanComplete"/>'s to decide, and when it is due is
/// <see cref="CompletionCountdown"/>'s. This type wires them to the page.</para>
/// </summary>
public sealed partial class WhenCompleteViewModel : ObservableObject
{
    private readonly PreferenceService _preferences;
    private readonly IWindowsSession _session;
    private readonly IReadOnlyList<CompletionAction> _offered;

    private int _selectedIndex;

    public WhenCompleteViewModel(PreferenceService preferences, IWindowsSession session)
    {
        _preferences = preferences;
        _session = session;
        _offered = WhenCleanComplete.Offered(session.CanSleep, session.CanHibernate);
        Labels = (string[])[.. _offered.Select(WhenCleanComplete.Label)];

        // Not written back. A stored choice this machine does not offer is shown as Do nothing and
        // left on disk, so switching hibernation back on brings it back.
        _selectedIndex = WhenCleanComplete.IndexOf(preferences.Current.WhenCleanComplete, _offered);
    }

    public IReadOnlyList<string> Labels { get; }

    public string Explanation => WhenCleanComplete.Explanation;

    /// <summary>
    /// The chosen entry in <see cref="Labels"/>, bound both ways to the box.
    ///
    /// <para>Applied first and persisted second, as the page's View box is. What the box shows is
    /// what will happen after this clean, whether or not the preferences file can be written, and a
    /// failed write costs only the choice at the next launch.</para>
    /// </summary>
    public int SelectedIndex
    {
        get => _selectedIndex;
        set
        {
            // The box reports -1 while its items are being replaced. That is not a choice.
            if (value < 0 || value >= _offered.Count || value == _selectedIndex)
            {
                return;
            }

            _selectedIndex = value;
            OnPropertyChanged();

            var chosen = Selected;
            _preferences.Update(current => current with { WhenCleanComplete = chosen });
        }
    }

    public CompletionAction Selected => _offered[_selectedIndex];

    /// <summary>
    /// Counts down to the action and returns whether it is due: true once the count runs out or the
    /// user acts now, false where they cancel or nothing could be asked. The view supplies it, and
    /// leaving it null means nothing is ever carried out.
    /// </summary>
    public Func<CompletionCountdown, Task<bool>>? ConfirmAsync { get; set; }

    /// <summary>Raised when the user's choice was to close Deguffer, which only the window can do.</summary>
    public event EventHandler? ExitRequested;

    /// <summary>
    /// Carry out the chosen action after a clean that ended with <paramref name="outcome"/>, where
    /// the rules allow it and the countdown runs out. Returns a sentence for the user where Windows
    /// refused it, or null. <paramref name="ct"/> is the clean's own, so a Cancel pressed at any
    /// point in it is a reason not to follow it.
    ///
    /// <para>The choice is read here, when the clean ends, and not when it starts. Choosing to shut
    /// down part-way through a long clean is the ordinary way to use this.</para>
    /// </summary>
    public Task<string?> FollowAsync(RunOutcome outcome, CancellationToken ct) => FollowAsync(outcome, endReplan: null, ct);

    /// <summary>
    /// Whether the choice now is one the countdown need not wait for the re-plan to begin
    /// (<see cref="WhenCleanComplete.EndsDeguffer"/>).
    /// </summary>
    public bool FollowsBesideReplan => WhenCleanComplete.EndsDeguffer(Selected);

    /// <summary>
    /// As <see cref="FollowAsync(RunOutcome, CancellationToken)"/>, while <paramref name="replan"/> is
    /// still planning the rows the run changed, and returning once that has ended too.
    ///
    /// <para><paramref name="endReplan"/> is called as the action goes ahead and not before, so a
    /// countdown the user cancels leaves the page on its way to being up to date. The action does not
    /// wait for the re-plan to end, because a walk of a slow disk could then hold up a shut-down.</para>
    /// </summary>
    public async Task<string?> FollowBesideAsync(RunOutcome outcome, Task replan, Action endReplan, CancellationToken ct)
    {
        try
        {
            return await FollowAsync(outcome, endReplan, ct);
        }
        finally
        {
            await replan;
        }
    }

    private async Task<string?> FollowAsync(RunOutcome outcome, Action? endReplan, CancellationToken ct)
    {
        var action = Selected;

        if (!WhenCleanComplete.Follows(action, outcome, ct.IsCancellationRequested) || ConfirmAsync is not { } confirm)
        {
            return null;
        }

        // Asked again once the count has run out, because Cancel can be pressed while a re-plan runs
        // under the countdown.
        if (!await confirm(new CompletionCountdown(action))
            || !WhenCleanComplete.Follows(action, outcome, ct.IsCancellationRequested))
        {
            return null;
        }

        endReplan?.Invoke();

        if (action == CompletionAction.ExitDeguffer)
        {
            ExitRequested?.Invoke(this, EventArgs.Empty);
            return null;
        }

        // Off the window's thread: SetSuspendState does not return until the machine wakes.
        var refusal = await Task.Run(() => _session.Perform(action));

        return refusal is null ? null : WhenCleanComplete.Refused(action, refusal);
    }
}
