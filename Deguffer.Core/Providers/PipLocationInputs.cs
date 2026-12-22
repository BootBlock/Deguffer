using Deguffer.Core.Safety;

namespace Deguffer.Core.Providers;

/// <summary>
/// Everything <c>pip cache dir</c> reads to say where pip's cache is, for <see cref="ToolAnswerMemory"/>.
///
/// <para><b>The sources.</b> pip's configuration is read from its fixed files
/// (<see cref="PipConfigurationFiles"/>), the interpreter's <c>&lt;sys.prefix&gt;\pip.ini</c>, and the
/// file <c>PIP_CONFIG_FILE</c> names. The variables need no entry: the fingerprint holds the whole
/// block the tool is given.</para>
///
/// <para><b>The code.</b> <see cref="PythonProgramInputs"/>. A launcher that names no interpreter leaves
/// two of pip's sources unknown, and its answer is never kept.</para>
/// </summary>
internal static class PipLocationInputs
{
    /// <summary>What <paramref name="pip"/> reads to report its cache directory.</summary>
    /// <param name="pip">The executable asked, as <see cref="PipCommand.Find"/> found it.</param>
    /// <param name="environment">The profile and the variables the tool is started with.</param>
    /// <param name="system">Where the site-wide configuration is.</param>
    public static ToolInputs Of(string pip, IUserEnvironment environment, ISystemDirectories system)
    {
        var program = PythonProgramInputs.Of(pip, environment);
        var files = new List<string>(PipConfigurationFiles.Of(environment, system).Select(static file => file.Path));

        if (environment.ToolEnvironment.TryGetValue("PIP_CONFIG_FILE", out var named)
            && named.Length > 0
            && ToolInputs.Opened(named, environment) is { } configFile)
        {
            files.Add(configFile);
        }

        if (program.Prefix is { } prefix)
        {
            files.Add(Path.Combine(prefix, "pip.ini"));
        }

        return program.Inputs.And(new ToolInputs { Files = files });
    }
}
