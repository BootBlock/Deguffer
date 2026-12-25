namespace Deguffer.App.Shell;

/// <summary>A component Deguffer ships inside its own folder, and the licence it ships under.</summary>
/// <param name="Name">The component's name, as its publisher gives it.</param>
/// <param name="Licence">The licence's name.</param>
public sealed record ThirdPartyComponent(string Name, string Licence);
