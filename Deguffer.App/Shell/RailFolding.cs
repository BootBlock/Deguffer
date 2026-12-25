using Deguffer.Core.Configuration;
using Deguffer.Core.Viewing;

namespace Deguffer.App.Shell;

/// <summary>
/// Opens and folds the window's navigation rail as the window's width and the reader's toggle say,
/// and remembers what the toggle chose. <see cref="RailFold"/> makes both decisions.
///
/// <para>The rail reports every change to it, its own folds included, and only the toggle's are a
/// choice. A fold of its own read back as one would rewrite the setting each time the window crossed
/// the width: a reader who opened the rail on a narrow window would find it handed back to the width
/// the first time the window was wide. So <see cref="Fit"/> notes what it shows before it shows it,
/// and a report of the rail as it was last shown is not a choice.</para>
///
/// <para>The navigation view also moves its own pane while it is built: it folds it, then opens it as
/// it takes its template, over whatever was shown before. No reader can press the toggle until the
/// view has loaded, so until <see cref="Settle"/> a report says only how the rail now stands, and the
/// next fit puts back what it changed. Read as a choice, it would replace the stored one at every
/// launch.</para>
///
/// <para>The choice is held for the session whether or not it reaches the file, for the reason
/// <see cref="DrawnSetting{T}"/> gives.</para>
/// </summary>
internal sealed class RailFolding
{
    private readonly PreferenceService _preferences;
    private readonly Action<bool> _show;
    private RailChoice _choice;
    private double _width = RailFold.OpenWidth;
    private bool? _shown;
    private bool _settled;

    /// <param name="preferences">Where the choice is kept.</param>
    /// <param name="show">Opens the rail for true and folds it for false.</param>
    public RailFolding(PreferenceService preferences, Action<bool> show)
    {
        _preferences = preferences;
        _show = show;
        _choice = preferences.Current.Rail;
    }

    /// <summary>The window is now <paramref name="windowWidth"/> effective pixels wide.</summary>
    public void Fit(double windowWidth)
    {
        _width = windowWidth;

        var open = RailFold.IsOpen(_choice, windowWidth);

        if (open == _shown)
        {
            return;
        }

        _shown = open;
        _show(open);
    }

    /// <summary>
    /// The rail has loaded, so it moves only for its toggle or for <see cref="Fit"/> from here on.
    /// Shows the rail as chosen where the last thing to move it was its own loading.
    /// </summary>
    public void Settle()
    {
        _settled = true;
        Fit(_width);
    }

    /// <summary>The rail opened or folded: by its toggle, by <see cref="Fit"/>, or by itself as it loaded.</summary>
    public void Changed(bool open)
    {
        if (open == _shown)
        {
            return;
        }

        _shown = open;

        if (!_settled)
        {
            return;
        }

        var chosen = RailFold.Chosen(open, _width);

        if (chosen == _choice)
        {
            return;
        }

        _choice = chosen;
        _preferences.Update(current => current with { Rail = chosen });
    }
}
