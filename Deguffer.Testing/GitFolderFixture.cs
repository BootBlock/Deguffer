namespace Deguffer.Testing;

/// <summary>The <c>.git</c> folder of a repository a fake git answers for.</summary>
public static class GitFolderFixture
{
    /// <summary>
    /// Give <paramref name="repository"/> a <c>.git</c> folder with an index in it, as a repository that
    /// tracks anything has. The fake git never reads the index, and Deguffer only looks for it.
    /// </summary>
    public static void Create(string repository) =>
        WithIndex(Path.Combine(repository, ".git"));

    /// <summary>Make <paramref name="folder"/> one that holds an index, as the folder a <c>.git</c> file names does.</summary>
    public static void WithIndex(string folder)
    {
        Directory.CreateDirectory(folder);
        File.WriteAllBytes(Path.Combine(folder, "index"), []);
    }
}
