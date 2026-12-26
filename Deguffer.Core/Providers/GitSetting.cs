namespace Deguffer.Core.Providers;

/// <summary>
/// One setting as git lists it: the scope it was set in, its key and its value.
///
/// <para>git lower-cases a key's section and name, and keeps what stands between them as written.</para>
/// </summary>
/// <param name="Lines">The key and then the value, by line.</param>
internal sealed record GitSetting(string Scope, IReadOnlyList<string> Lines)
{
    /// <summary>
    /// Asks for every setting rather than for a pattern, which git matches by the case a key was written in,
    /// where Git LFS reads its own keys in any case.
    /// </summary>
    public const string Query = "config --show-scope -z --list";

    /// <summary>The scope of a setting given on the command line, as every one of Deguffer's own is.</summary>
    public const string CommandScope = "command";

    /// <summary>The same, of the one file at <paramref name="path"/>.</summary>
    public static string QueryOf(string path) => $"config --file \"{path}\" --show-scope -z --list";

    public string Key => Lines[0];

    /// <summary>Empty for a key set with no value at all, which has no line end after it.</summary>
    public string Value { get; } = string.Join('\n', Lines.Skip(1));

    /// <summary>
    /// The settings in what <see cref="Query"/> printed: each scope and each setting ended by a null
    /// character, and a key separated from its value by a line feed, so a value with line ends in it is read whole.
    /// </summary>
    public static IEnumerable<GitSetting> In(string output)
    {
        var answered = output.Split('\0');

        // The runner hands output over line by line, each line ended with a carriage return and a line feed,
        // and one more ends the output, so what stands last is a line end and no scope.
        for (var at = 0; at + 1 < answered.Length; at += 2)
        {
            yield return new GitSetting(answered[at], answered[at + 1].Split(["\r\n", "\n"], StringSplitOptions.None));
        }
    }

    /// <summary>
    /// Whether the key opens and ends so, in any case, with a name between or none.
    ///
    /// <para>The runner hands a lone carriage return over as a line end too, so a key with one in its name is
    /// cut there and goes on in the next line. The end is looked for in each line that can be the key's last.</para>
    /// </summary>
    public bool KeyIsWithin(string opening, string ending) =>
        Key.StartsWith(opening, StringComparison.OrdinalIgnoreCase)
        && (Key.AsSpan(opening.Length).EndsWith(ending, StringComparison.OrdinalIgnoreCase)
            || Lines.Skip(1).SkipLast(1).Any(line => line.EndsWith(ending, StringComparison.OrdinalIgnoreCase)));
}
