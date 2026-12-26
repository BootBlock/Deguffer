using System.Security.AccessControl;
using Deguffer.Core.Safety;
using Deguffer.Testing;

namespace Deguffer.Core.Tests;

/// <summary>
/// A program in a folder every account shares passes only where nobody but administrators and the system
/// could have put it there or changed it. The access lists are written out, because giving a file to
/// administrators takes rights a test does not have; the two tests at the end read real ones.
/// </summary>
public sealed class MachineWideProgramTests
{
    private const string Shared = @"C:\ProgramData";

    private const string Prefix = Shared + @"\tool";

    private const string Folder = Prefix + @"\Scripts";

    private const string Program = Folder + @"\tool.exe";

    /// <summary>Owned by administrators, who have full control with the system; users read and run.</summary>
    private const string Kept = "O:BAD:PAI(A;OICI;FA;;;SY)(A;OICI;FA;;;BA)(A;OICIIO;FA;;;CO)(A;OICI;0x1200a9;;;BU)";

    /// <summary>What a folder made in <c>C:\ProgramData</c> inherits: users may add files and folders.</summary>
    private const string Inherited = "O:BAD:AI(A;OICIID;FA;;;SY)(A;OICIID;FA;;;BA)(A;OICIID;0x1200a9;;;BU)(A;CIID;0x116;;;BU)";

    private static bool Passes(params (string Path, string? Sddl)[] different)
    {
        var program = new MachineWideProgram(path =>
        {
            var sddl = different.Where(entry => LongPath.Extended(entry.Path) == path).Select(entry => entry.Sddl).DefaultIfEmpty(Kept).Single();
            return sddl is null ? null : new RawSecurityDescriptor(sddl);
        });

        return program.OnlyAdministratorsCanChange(Shared, Program);
    }

    [Fact]
    public void AProgramOnlyAdministratorsCanChangePasses() => Assert.True(Passes());

    /// <summary>Each entry on the way is judged, so one weak folder above the program is enough.</summary>
    [Theory]
    [InlineData(Prefix)]
    [InlineData(Folder)]
    [InlineData(Program)]
    public void OneEntryOtherAccountsMayAddToFails(string path) => Assert.False(Passes((path, Inherited)));

    /// <summary>An owner may rewrite the access list unless the list says otherwise, so an owner who is not trusted fails.</summary>
    [Theory]
    [InlineData(Prefix)]
    [InlineData(Folder)]
    [InlineData(Program)]
    public void OneEntryAnotherAccountOwnsFails(string path) =>
        Assert.False(Passes((path, Kept.Replace("O:BA", "O:S-1-5-21-1-2-3-1001", StringComparison.Ordinal))));

    /// <summary>A link, and an entry Windows will not describe, are both read as null.</summary>
    [Theory]
    [InlineData(Prefix)]
    [InlineData(Folder)]
    [InlineData(Program)]
    public void OneEntryThatCannotBeReadFails(string path) => Assert.False(Passes((path, null)));

    [Theory]
    [InlineData("0x2")]
    [InlineData("0x4")]
    [InlineData("0x10")]
    [InlineData("0x40")]
    [InlineData("0x100")]
    [InlineData("SD")]
    [InlineData("WD")]
    [InlineData("WO")]
    [InlineData("GA")]
    [InlineData("GW")]
    public void EachRightThatChangesAnEntryFails(string right) =>
        Assert.False(Passes((Folder, $"{Kept}(A;;{right};;;BU)")));

    [Theory]
    [InlineData("0x1200a9")]
    [InlineData("GR")]
    [InlineData("GX")]
    public void ARightThatOnlyReadsOrRunsPasses(string right) =>
        Assert.True(Passes((Folder, $"{Kept}(A;;{right};;;WD)")));

    [Fact]
    public void AnEntryOnlyLaterFilesInheritSaysNothingAboutThisOne() =>
        Assert.True(Passes((Folder, $"{Kept}(A;OICIIO;FA;;;BU)")));

    [Fact]
    public void ADenyEntryAllowsNothing() => Assert.True(Passes((Folder, $"{Kept}(D;;FA;;;BU)")));

    [Fact]
    public void ConditionalAccessCountsAsAccess() =>
        Assert.False(Passes((Folder, $"{Kept}(XA;;FA;;;BU;(WIN://SYSAPPID Contains \"x\"))")));

    [Theory]
    [InlineData("O:SYD:P(A;;FA;;;SY)")]
    [InlineData("O:S-1-5-80-956008885-3418522649-1831038044-1853292631-2271478464D:P(A;;FA;;;S-1-5-80-956008885-3418522649-1831038044-1853292631-2271478464)")]
    [InlineData("O:BAD:P(A;;FA;;;OW)")]
    public void TheSystemTheInstallerServiceAndTheOwnersRightsAreTrusted(string sddl) => Assert.True(Passes((Folder, sddl)));

    /// <summary>No access list lets everyone do everything, and no owner says nobody vouches for it.</summary>
    [Theory]
    [InlineData("O:BA")]
    [InlineData("D:P(A;;FA;;;BA)")]
    public void AMissingOwnerOrAccessListFails(string sddl) => Assert.False(Passes((Folder, sddl)));

    /// <summary>
    /// §6.3 by the form of the path, and from the top down, stopping at the first folder that fails: what
    /// is below a folder another account controls can be changed while it is read.
    /// </summary>
    [Fact]
    public void AsksFromTheTopDownInExtendedFormAndStopsAtTheFirstThatFails()
    {
        var asked = new List<string>();
        var program = new MachineWideProgram(path =>
        {
            asked.Add(path);
            return new RawSecurityDescriptor(path.EndsWith("Scripts", StringComparison.Ordinal) ? Inherited : Kept);
        });

        Assert.False(program.OnlyAdministratorsCanChange(Shared, Program));
        Assert.Equal([@"\\?\" + Prefix, @"\\?\" + Folder], asked);
    }

    [Fact]
    public void AProgramOutsideTheSharedFolderIsRefusedAsAMistake() =>
        Assert.Throws<ArgumentException>(() => MachineWideProgram.Default.OnlyAdministratorsCanChange(Shared, @"D:\tool.exe"));

    /// <summary>The real read, over a program Windows installs for itself and lets nobody else change.</summary>
    [Fact]
    public void ReadsTheAccessListWindowsKeepsOnItsOwnProgram()
    {
        var windows = SystemDirectories.Current.WindowsDirectory;

        Assert.True(MachineWideProgram.Default.OnlyAdministratorsCanChange(windows, NativeSystemTool.In(SystemDirectories.Current, "cmd.exe")));
    }

    /// <summary>
    /// A link is not described at all, so a folder another account made cannot pass by pointing at one that
    /// administrators keep. The target is Windows' own folder, which passes when it is named itself.
    /// </summary>
    [Fact]
    public void ALinkToAFolderAdministratorsKeepIsNotRead()
    {
        using var temp = new TempDirectory();
        var link = Path.Combine(temp.Path, "tool");
        var system = Path.GetDirectoryName(NativeSystemTool.In(SystemDirectories.Current, "cmd.exe"))!;
        Junction.ToDirectory(link, system);

        Assert.NotNull(AccessListCalls.Read(LongPath.Extended(system)));
        Assert.Null(AccessListCalls.Read(LongPath.Extended(link)));
    }
}
