using System.Text;

namespace Deguffer.Core.Starting;

/// <summary>
/// A <see cref="ShellStart"/> written as the command line of the second Deguffer that makes it
/// (<see cref="DesktopRelay"/>), and read back.
/// </summary>
public static class RelayRequest
{
    private const string Watch = "--open-and-watch";
    private const string Leave = "--open";
    private const string Properties = "--properties";

    /// <summary>The request <paramref name="arguments"/> make, or null where Deguffer was started for its window.</summary>
    /// <param name="arguments">The process's arguments, without its own name.</param>
    public static ShellStart? From(IReadOnlyList<string> arguments) => arguments switch
    {
        [Watch, var file, var folder, var given] => new ShellStart(file, given, folder, AfterStart.Watched),
        [Leave, var file, var folder, var given] => new ShellStart(file, given, folder, AfterStart.LeftRunning),
        [Properties, var file, var folder, var given] =>
            new ShellStart(file, given, folder, AfterStart.LeftRunning) { Verb = ShellVerb.Properties },
        _ => null,
    };

    /// <summary>The arguments, quoted so that <see cref="From"/> reads back exactly what was asked.</summary>
    internal static string CommandLineFor(ShellStart start)
    {
        var line = new StringBuilder(start switch
        {
            { Verb: ShellVerb.Properties } => Properties,
            { After: AfterStart.Watched } => Watch,
            _ => Leave,
        });

        foreach (var argument in (ReadOnlySpan<string>)[start.File, start.Folder, start.Arguments])
        {
            line.Append(' ');
            AppendQuoted(line, argument);
        }

        return line.ToString();
    }

    /// <summary>
    /// Quoted as the C runtime reads arguments: a backslash stands for itself except in front of a
    /// quotation mark, where each one is written twice, and the mark itself has one more.
    /// </summary>
    private static void AppendQuoted(StringBuilder line, string argument)
    {
        line.Append('"');
        var backslashes = 0;

        foreach (var c in argument)
        {
            if (c == '\\')
            {
                backslashes++;
                continue;
            }

            line.Append('\\', c == '"' ? (2 * backslashes) + 1 : backslashes).Append(c);
            backslashes = 0;
        }

        line.Append('\\', 2 * backslashes).Append('"');
    }
}
