using Deguffer.Core.Safety;

namespace Deguffer.Core.Providers;

/// <summary>
/// Everything one Arduino CLI reads to report the folders in <see cref="ArduinoSettings"/>, for
/// <see cref="ToolAnswerMemory"/>.
///
/// <para>The program, the one configuration file it opens (<see cref="ArduinoConfiguration.File"/>), and
/// an <c>arduino-cli.yaml</c> in the folder it runs in or any above it, where a CLI before 1.0 looked.
/// Every <c>ARDUINO_</c> variable is in the fingerprint. The defaults come from two Windows known
/// folders, which no file records, so <see cref="Defaults"/> is part of the question instead.</para>
/// </summary>
internal static class ArduinoInputs
{
    private const string FileName = "arduino-cli.yaml";

    private const string ShellFolders = @"Software\Microsoft\Windows\CurrentVersion\Explorer\User Shell Folders";

    /// <summary>
    /// Stands for a configuration file whose setting is no full path. A relative path always reads as
    /// refused (<see cref="InputStamp.Of(string)"/>), so the answer is never kept.
    /// </summary>
    private const string UnknownFile = "the configuration file a setting names by no full path";

    /// <param name="cli">The executable asked.</param>
    /// <param name="configurationFile">The file it opens, or null where the setting naming it is no full path.</param>
    /// <param name="environment">Whose working folder the CLI runs in.</param>
    public static ToolInputs Of(string cli, string? configurationFile, IUserEnvironment environment) => new()
    {
        Files =
        [
            .. ToolProgram.Files(cli),
            configurationFile ?? UnknownFile,
            .. ToolInputs.InEachFolderUp(ToolInputs.WorkingDirectory(environment), FileName),
        ],
    };

    /// <summary>
    /// Where Windows is set to keep the Documents and local application data folders at this moment, as
    /// the registry records them. The CLI's default sketchbook and data folder are inside them
    /// (<c>getDefaultUserDir</c>, <c>getDefaultArduinoDataDir</c>), and
    /// <see cref="IUserEnvironment.Documents"/> is read once, when Deguffer starts.
    /// </summary>
    public static string Defaults(IUserEnvironment environment)
    {
        var hive = environment.RunningAccountHive ?? environment.UserHive;

        return $"{hive.ReadValue(ShellFolders, "Personal")}|{hive.ReadValue(ShellFolders, "Local AppData")}";
    }
}
