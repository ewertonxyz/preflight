namespace Preflight.TestSupport;

using System.Diagnostics;

/// <summary>
/// Asks git what this repository tracks, for the guards that assert something
/// about the published tree as a whole.
/// </summary>
/// <remarks>
/// <para>
/// <c>git ls-files</c> and not a directory walk. A walk would have to be told
/// about build output, the artifacts folder and every path this repository
/// keeps out of the tree, and that list would rot; git already holds the only
/// answer that is correct by definition. It also gives those guards their
/// definition of "published": a path this repository deliberately leaves
/// untracked is free to say whatever it likes, and asking git removes any need
/// to carry a list of those paths in a tracked file.
/// </para>
/// <para>
/// A checkout is what this repository always is, so a git that will not run is
/// a broken environment rather than a case to tolerate quietly. The exception
/// says which command failed and why something wanted it, because the
/// alternative is somebody deleting a guard they cannot explain.
/// </para>
/// </remarks>
public static class TrackedTree
{
    /// <summary>
    /// Every path this repository tracks, relative to the root and with
    /// forward slashes, as git spells them.
    /// </summary>
    public static IReadOnlyList<string> Paths() => Lines(Git("ls-files"));

    /// <summary>
    /// Every path this repository tracks that matches <paramref name="pathspec"/>.
    /// </summary>
    /// <param name="pathspec">
    /// A git pathspec, for example <c>tests/**/*.verified.txt</c>.
    /// </param>
    public static IReadOnlyList<string> Paths(string pathspec) =>
        Lines(Git("ls-files", "--", pathspec));

    /// <summary>
    /// Runs git in the repository root and returns what it wrote to standard
    /// output.
    /// </summary>
    /// <param name="arguments">The arguments, one per element and unquoted.</param>
    /// <exception cref="InvalidOperationException">
    /// git did not start, or exited non-zero.
    /// </exception>
    public static string Git(params string[] arguments)
    {
        ArgumentNullException.ThrowIfNull(arguments);

        var root = RepositoryLayout.RepositoryRoot();
        var startInfo = new ProcessStartInfo("git")
        {
            WorkingDirectory = root,
            RedirectStandardOutput = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };

        foreach (var argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        using var process = Process.Start(startInfo)
            ?? throw new InvalidOperationException("git did not start.");

        var output = process.StandardOutput.ReadToEnd();
        process.WaitForExit();

        return process.ExitCode == 0
            ? output
            : throw new InvalidOperationException(
                $"'git {string.Join(' ', arguments)}' failed in '{root}' with exit code " +
                $"{process.ExitCode}. The guards that read the tracked tree need a git " +
                "checkout, so this is a broken environment rather than a failing assertion.");
    }

    private static IReadOnlyList<string> Lines(string output) =>
    [
        .. from line in output.Split('\n', StringSplitOptions.RemoveEmptyEntries)
           let trimmed = line.Trim()
           where trimmed.Length > 0
           select trimmed,
    ];
}
