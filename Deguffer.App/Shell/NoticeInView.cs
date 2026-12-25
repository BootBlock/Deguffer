using Deguffer.Core.Viewing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Deguffer.App.Shell;

/// <summary>Opens a notice in the middle of a page that scrolls, where it could open out of sight.</summary>
internal static class NoticeInView
{
    /// <summary>Open or close <paramref name="notice"/>, and scroll its page to it when it opens.</summary>
    public static void Show(this InfoBar notice, bool open)
    {
        notice.IsOpen = open;

        if (!open)
        {
            return;
        }

        // Laid out first: while it was closed the notice took no room, so the scroller would be asked
        // to show where it was rather than where it now is, and could stop short of its last line.
        notice.UpdateLayout();

        notice.StartBringIntoView(new BringIntoViewOptions
        {
            AnimationDesired = SystemMotion.Current.For(MotionToken.List).Travels,
        });
    }
}
