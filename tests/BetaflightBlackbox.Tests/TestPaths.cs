// BetaflightBlackbox tests — GPL-3.0-or-later. See LICENSE.

namespace BetaflightBlackbox.Tests;

/// <summary>
/// Locates repository files from the test assembly's output directory.
/// </summary>
/// <remarks>
/// The oracle fixtures are referenced in place rather than copied to the output directory:
/// the exhaustive tier is ~24 MB and is regenerated on demand, so copying it per build would
/// be wasteful and would let a stale copy silently pass.
/// </remarks>
internal static class TestPaths
{
    private static readonly Lazy<string> RootLazy = new(FindRepositoryRoot);

    /// <summary>Repository root, found by walking up to the solution file.</summary>
    public static string Root => RootLazy.Value;

    /// <summary>Directory holding the sample <c>.bbl</c> logs.</summary>
    public static string TestData => Path.Combine(Root, "TestData");

    /// <summary>Directory holding oracle fixtures, one subdirectory per tier.</summary>
    public static string Fixtures => Path.Combine(Root, "tests", "BetaflightBlackbox.Tests", "fixtures");

    /// <summary>Path to a named log in <see cref="TestData"/>.</summary>
    public static string Log(string fileName) => Path.Combine(TestData, fileName);

    private static string FindRepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            if (File.Exists(Path.Combine(directory.FullName, "PIDOptimizer.slnx"))
                || File.Exists(Path.Combine(directory.FullName, "PIDOptimizer.sln")))
            {
                return directory.FullName;
            }

            directory = directory.Parent;
        }

        throw new InvalidOperationException(
            $"Could not locate the repository root above '{AppContext.BaseDirectory}'.");
    }
}
