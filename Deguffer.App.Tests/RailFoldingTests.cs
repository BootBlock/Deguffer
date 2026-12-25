using Deguffer.App.Shell;
using Deguffer.Core.Configuration;
using Deguffer.Core.Viewing;
using Deguffer.Testing;

namespace Deguffer.App.Tests;

/// <summary>
/// The rail folds and opens as the window crosses the width, and the reader's choice survives every
/// crossing. The rail reports its own folds as it reports the toggle's, so each test's rail tells the
/// fold back to it inside the assignment, as the navigation view's property callback does.
/// </summary>
public sealed class RailFoldingTests : IDisposable
{
    private const double Narrow = WindowSizing.MinimumWidth;
    private const double Wide = 1200;

    private readonly TempDirectory _temp = new();
    private readonly FakeUserEnvironment _environment;
    private readonly PreferenceService _preferences;
    private readonly List<bool> _shown = [];

    public RailFoldingTests()
    {
        _environment = new FakeUserEnvironment(_temp.Path);
        _preferences = new PreferenceService(new PreferenceStore(_environment));
    }

    public void Dispose() => _temp.Dispose();

    /// <summary>Half a 1920 x 1080 display at 150% is 640 effective pixels, and the window has to fit it to snap there.</summary>
    [Fact]
    public void TheWindowFitsHalfACommonLaptopScreen() =>
        Assert.True(WindowSizing.MinimumWidth <= 640);

    /// <summary>The narrowest window folds the rail, or the page at that width loses 184 pixels to labels.</summary>
    [Fact]
    public void TheNarrowestWindowFoldsTheRail() =>
        Assert.True(WindowSizing.MinimumWidth < RailFold.OpenWidth);

    [Fact]
    public void TheRailFoldsAndOpensAsTheWindowCrossesTheWidth()
    {
        var rail = Rail();

        rail.Fit(Wide);
        rail.Settle();
        rail.Fit(Narrow);
        rail.Fit(Wide);

        Assert.Equal([true, false, true], _shown);
    }

    /// <summary>
    /// Each choice starting on either side of the width, because a choice is only at risk where the rail
    /// first shows it on the side the width would not: an open rail on a wide window reads back as a
    /// rail the width opened.
    /// </summary>
    [Theory]
    [InlineData(RailChoice.Automatic, Narrow)]
    [InlineData(RailChoice.Automatic, Wide)]
    [InlineData(RailChoice.Open, Narrow)]
    [InlineData(RailChoice.Open, Wide)]
    [InlineData(RailChoice.Collapsed, Narrow)]
    [InlineData(RailChoice.Collapsed, Wide)]
    public void CrossingTheWidthDoesNotRewriteTheStoredChoice(RailChoice stored, double first)
    {
        Assert.NotEqual(SaveOutcome.Refused, _preferences.Update(current => current with { Rail = stored }));
        var written = File.GetLastWriteTimeUtc(PreferencesFile);
        var rail = Rail();
        var second = first == Narrow ? Wide : Narrow;

        rail.Fit(first);
        rail.Settle();
        rail.Fit(second);
        rail.Fit(first);

        Assert.Equal(stored, _preferences.Current.Rail);
        Assert.Equal(stored, new PreferenceStore(_environment).Load().Rail);
        Assert.Equal(written, File.GetLastWriteTimeUtc(PreferencesFile));
    }

    /// <summary>
    /// The launch as the navigation view reports it, measured on a real window: it folds its pane while
    /// it is built, the window is fitted, and the view opens its pane as it takes its template, before
    /// it has loaded. The rail is laid out once more before it loads, or is not.
    /// </summary>
    [Theory]
    [InlineData(RailChoice.Automatic, Narrow, true)]
    [InlineData(RailChoice.Automatic, Narrow, false)]
    [InlineData(RailChoice.Automatic, Wide, true)]
    [InlineData(RailChoice.Automatic, Wide, false)]
    [InlineData(RailChoice.Open, Narrow, true)]
    [InlineData(RailChoice.Open, Narrow, false)]
    [InlineData(RailChoice.Open, Wide, true)]
    [InlineData(RailChoice.Open, Wide, false)]
    [InlineData(RailChoice.Collapsed, Narrow, true)]
    [InlineData(RailChoice.Collapsed, Narrow, false)]
    [InlineData(RailChoice.Collapsed, Wide, true)]
    [InlineData(RailChoice.Collapsed, Wide, false)]
    public void ALaunchKeepsTheStoredChoiceAndShowsIt(RailChoice stored, double width, bool laidOutAgain)
    {
        Assert.NotEqual(SaveOutcome.Refused, _preferences.Update(current => current with { Rail = stored }));
        var changes = 0;
        _preferences.Changed += (_, _) => changes++;
        var rail = Rail();

        MovesItself(rail, open: false);
        rail.Fit(width);
        MovesItself(rail, open: true);

        if (laidOutAgain)
        {
            rail.Fit(width);
        }

        rail.Settle();

        Assert.Equal(RailFold.IsOpen(stored, width), _shown[^1]);
        Assert.Equal(stored, new PreferenceStore(_environment).Load().Rail);
        Assert.Equal(0, changes);
    }

    /// <summary>The first press after a launch is a choice, whatever the view did to its pane while it loaded.</summary>
    [Fact]
    public void TheFirstPressAfterALaunchIsAChoice()
    {
        var rail = Rail();
        rail.Fit(Wide);
        MovesItself(rail, open: true);
        rail.Settle();

        rail.Changed(open: false);

        Assert.Equal(RailChoice.Collapsed, new PreferenceStore(_environment).Load().Rail);
    }

    [Fact]
    public void FoldingAWideWindowsRailKeepsItFoldedWhenTheWindowNarrowsAndWidens()
    {
        var rail = Rail();
        rail.Fit(Wide);
        rail.Settle();

        rail.Changed(open: false);
        rail.Fit(Narrow);
        rail.Fit(Wide);

        Assert.Equal(RailChoice.Collapsed, new PreferenceStore(_environment).Load().Rail);
        Assert.Equal([true], _shown);
    }

    [Fact]
    public void OpeningANarrowWindowsRailKeepsItOpenWhenTheWindowWidensAndNarrows()
    {
        var rail = Rail();
        rail.Fit(Narrow);
        rail.Settle();

        rail.Changed(open: true);
        rail.Fit(Wide);
        rail.Fit(Narrow);

        Assert.Equal(RailChoice.Open, new PreferenceStore(_environment).Load().Rail);
        Assert.Equal([false], _shown);
    }

    [Fact]
    public void FoldingTheRailBackOnANarrowWindowHandsItBackToTheWidth()
    {
        Assert.Equal(SaveOutcome.Saved, _preferences.Update(current => current with { Rail = RailChoice.Open }));
        var rail = Rail();
        rail.Fit(Narrow);
        rail.Settle();

        rail.Changed(open: false);
        rail.Fit(Wide);

        Assert.Equal(RailChoice.Automatic, new PreferenceStore(_environment).Load().Rail);
        Assert.Equal([true, true], _shown);
    }

    private string PreferencesFile => Path.Combine(_environment.LocalAppData, "Deguffer", "preferences.json");

    /// <summary>The navigation view moves its pane without being asked, and reports it as it reports every move.</summary>
    private void MovesItself(RailFolding rail, bool open)
    {
        _shown.Add(open);
        rail.Changed(open);
    }

    private RailFolding Rail()
    {
        RailFolding? rail = null;
        rail = new RailFolding(_preferences, open =>
        {
            _shown.Add(open);
            rail!.Changed(open);
        });

        return rail;
    }
}
