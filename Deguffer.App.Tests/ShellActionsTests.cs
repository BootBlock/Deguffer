using System.ComponentModel;
using Deguffer.App.Shell;
using Deguffer.Testing;

namespace Deguffer.App.Tests;

/// <summary>What a reader is told when Windows does not open a file, which starts nothing.</summary>
public sealed class ShellActionsTests : IDisposable
{
    private const int FileNotFound = 2;

    private readonly TempDirectory _temp = new();

    public void Dispose() => _temp.Dispose();

    [Fact]
    public void AFileThatHasGoneIsReportedInWindowsOwnWordsAndNoOther() =>
        Assert.Equal(new Win32Exception(FileNotFound).Message, ShellActions.Open(Path.Combine(_temp.Path, "gone.txt")));
}
