using Deguffer.Core.Safety;

namespace Deguffer.Core.Providers;

/// <summary>
/// Everything <c>composer config --global</c> reads to report the folders in
/// <see cref="ComposerSettings"/>, for <see cref="ToolAnswerMemory"/>: <c>Factory::createConfig</c> in
/// <a href="https://github.com/composer/composer/blob/main/src/Composer/Factory.php">Factory.php</a>.
///
/// <para><b>Configuration.</b> <c>config.json</c> and <c>auth.json</c> in the home Composer reported,
/// which <c>COMPOSER_HOME</c> and <c>APPDATA</c> move, and a <c>composer.json</c> in the folder
/// <c>--working-dir</c> names, which Composer 2.11 loads first. Every variable is in the
/// fingerprint.</para>
///
/// <para><b>Code.</b> The starter on the PATH, the <c>composer.phar</c> beside it or the package list of
/// a globally required Composer above it, and the PHP on the PATH with the <c>php.ini</c> it reads
/// (<a href="https://www.php.net/manual/en/configuration.file.php">The configuration file</a>).</para>
/// </summary>
internal static class ComposerInputs
{
    /// <summary>The configuration of PHP's command-line build, which wins over <c>php.ini</c>, and <c>php.ini</c>.</summary>
    private static readonly string[] PhpConfiguration = ["php-cli.ini", "php.ini"];

    /// <param name="composer">The starter asked.</param>
    /// <param name="settings">Composer's answer, which names its home.</param>
    /// <param name="environment">The PATH PHP is found on and the variables Composer is started with.</param>
    /// <param name="variables">Every variable Composer is started with.</param>
    public static ToolInputs Of(
        string composer, ComposerSettings settings, IUserEnvironment environment, IReadOnlyDictionary<string, string> variables)
    {
        List<string> files =
        [
            .. ToolProgram.Files(composer),
            Path.Combine(ToolInputs.WorkingDirectory(environment), "composer.json"),
        ];

        // A home that is no full path is stamped as it was reported, which reads as refused, so the
        // answer is not kept: where its configuration is cannot be known.
        var home = settings.Home.Folder ?? settings.Home.Reported;
        files.Add(Path.Combine(home, "config.json"));
        files.Add(Path.Combine(home, "auth.json"));

        if (Path.GetDirectoryName(composer) is { } beside)
        {
            files.Add(Path.Combine(beside, "composer.phar"));

            if (Path.GetDirectoryName(beside) is { } vendor)
            {
                files.Add(Path.Combine(vendor, "composer", "installed.json"));
            }
        }

        if (environment.FindExecutable("php") is { } php)
        {
            files.AddRange(ToolProgram.Files(php));

            if (Path.GetDirectoryName(php) is { } phpFolder)
            {
                files.AddRange(PhpConfiguration.Select(name => Path.Combine(phpFolder, name)));
            }
        }

        // PHPRC names the folder php.ini is in, or the file itself.
        foreach (var named in ToolInputs.Named("PHPRC", environment, variables))
        {
            files.Add(named);
            files.AddRange(PhpConfiguration.Select(name => Path.Combine(named, name)));
        }

        return new ToolInputs { Files = files, Folders = ScannedFolders(environment, variables) };
    }

    /// <summary>The folders <c>PHP_INI_SCAN_DIR</c> lists, each of whose <c>.ini</c> files PHP reads.</summary>
    private static List<ListedFolder> ScannedFolders(IUserEnvironment environment, IReadOnlyDictionary<string, string> variables) =>
        variables.TryGetValue("PHP_INI_SCAN_DIR", out var listed)
            ?
            [
                .. listed.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                    .Select(folder => ToolInputs.Opened(folder, environment))
                    .OfType<string>()
                    .Select(static folder => new ListedFolder(folder)),
            ]
            : [];
}
