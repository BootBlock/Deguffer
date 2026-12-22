namespace Deguffer.Core.Providers;

/// <summary>
/// One question a provider asks a tool about many paths at once, where the tool's answer for each path
/// stands by itself, for <see cref="ToolAnswerMemory.AskForEachAsync{T}"/>.
///
/// <para>Unlike a <see cref="ToolQuestion{T}"/>, what the tool reads is known before it is asked, so the
/// first answer can be trusted: its inputs are read before the tool starts and again once it has
/// answered.</para>
/// </summary>
/// <typeparam name="T">The answer for one path.</typeparam>
/// <param name="Key">What makes two questions the same one, whichever paths each asks about.</param>
/// <param name="Environment">Every variable the tool is started with.</param>
/// <param name="ReadInputs">
/// Finds what the tool reads as it stands when called, or null where that cannot be established, and the
/// answer is then used once and never remembered.
/// </param>
/// <param name="Ask">
/// Starts the tool about the paths given and returns its answer for each. A path it did not answer for is
/// left out, and is never remembered.
/// </param>
internal sealed record ToolPartsQuestion<T>(
    string Key,
    IReadOnlyDictionary<string, string> Environment,
    Func<ToolInputs?> ReadInputs,
    Func<IReadOnlyList<string>, CancellationToken, Task<IReadOnlyDictionary<string, T>>> Ask);
