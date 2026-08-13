// BetaflightBlackbox tests — GPL-3.0-or-later. See LICENSE.

using System.Text;

namespace BetaflightBlackbox.Tests;

/// <summary>
/// Compares this decoder's output against orangebox, field by field and frame by frame.
/// </summary>
/// <remarks>
/// <para>
/// The <c>sample</c> tier runs on every build and covers a deterministic slice of each
/// session (the first and last 2000 frames plus a regular stride through the middle). The
/// <c>full</c> tier compares every frame of every field and is gitignored because of its
/// size; run it with:
/// </para>
/// <code>dotnet test --filter Category=Oracle</code>
/// <para>after generating fixtures with <c>tools/oracle/regen.ps1</c>.</para>
/// </remarks>
public class OracleComparisonTests
{
    /// <summary>How many differing values to report before giving up, to keep failures readable.</summary>
    private const int MaxReportedDivergences = 20;

    /// <summary>
    /// Stands in when a tier has no fixtures on disk. xUnit treats a theory with no data as a
    /// failure, so a fresh clone — where the exhaustive tier has not been generated yet —
    /// would fail the build. Reporting it as skipped, with the command to fix it, is the
    /// honest outcome: nothing was verified, but nothing is broken either.
    /// </summary>
    private const string NoFixtures = "(fixtures not generated)";

    public static TheoryData<string> SampleFixtures => ToTheoryData(OracleFixture.Discover("sample"));

    public static TheoryData<string> FullFixtures => ToTheoryData(OracleFixture.Discover("full"));

    [SkippableTheory]
    [MemberData(nameof(SampleFixtures))]
    public void DecodesIdenticallyToReferenceImplementation(string fixtureName)
    {
        SkipIfMissing(fixtureName, "sample");

        AssertMatchesOracle("sample", fixtureName);
    }

    [SkippableTheory]
    [Trait("Category", "Oracle")]
    [MemberData(nameof(FullFixtures))]
    public void DecodesEveryFrameIdenticallyToReferenceImplementation(string fixtureName)
    {
        SkipIfMissing(fixtureName, "full");

        OracleFixture fixture = OracleFixture.Load("full", fixtureName);

        // Guards against a truncated regeneration quietly weakening this tier into a sample.
        Assert.Equal(fixture.Meta.TotalFrames, fixture.FrameIndices.Length);

        AssertMatchesOracle("full", fixtureName);
    }

    private static void SkipIfMissing(string fixtureName, string tier) =>
        Skip.If(fixtureName == NoFixtures,
            $"No '{tier}' oracle fixtures found under '{TestPaths.Fixtures}'. "
            + "Generate them with tools/oracle/regen.ps1.");

    [Fact]
    public void SampleFixturesArePresent()
    {
        IReadOnlyList<string> fixtures = OracleFixture.Discover("sample");
        Assert.True(fixtures.Count > 0,
            $"No oracle fixtures found under '{TestPaths.Fixtures}'. Generate them with tools/oracle/regen.ps1.");
    }

    private static void AssertMatchesOracle(string tier, string fixtureName)
    {
        OracleFixture fixture = OracleFixture.Load(tier, fixtureName);

        BlackboxFile file = BlackboxFile.Open(TestPaths.Log(fixture.Meta.Source));
        Assert.Equal(fixture.Meta.LogCount, file.Sessions.Count);

        BlackboxSession session = file.Sessions[fixture.Meta.LogIndex - 1];
        RawFlightData actual = session.DecodeRaw();

        Assert.Equal(fixture.FieldNames, actual.FieldNames);
        Assert.Equal(fixture.Meta.TotalFrames, actual.FrameCount);
        Assert.Equal(fixture.Meta.Truncated, actual.Diagnostics.Truncated);

        CompareValues(fixture, actual);
    }

    private static void CompareValues(OracleFixture fixture, RawFlightData actual)
    {
        var divergences = new List<string>();
        int fieldCount = fixture.FieldCount;

        for (int row = 0; row < fixture.FrameIndices.Length; row++)
        {
            int frame = fixture.FrameIndices[row];
            ReadOnlySpan<long> expected = fixture.Row(row);
            ReadOnlySpan<long> got = actual.Row(frame);

            for (int field = 0; field < fieldCount; field++)
            {
                if (expected[field] == got[field])
                {
                    continue;
                }

                divergences.Add(DescribeDivergence(fixture, actual, frame, field, expected[field], got[field]));
                if (divergences.Count >= MaxReportedDivergences)
                {
                    Assert.Fail(BuildFailureMessage(fixture, divergences, truncatedReport: true));
                }
            }
        }

        if (divergences.Count > 0)
        {
            Assert.Fail(BuildFailureMessage(fixture, divergences, truncatedReport: false));
        }
    }

    /// <summary>
    /// Describes one differing value along with the frames leading up to it. Because values are
    /// reconstructed from deltas, the run-up is usually what identifies the faulty predictor or
    /// encoding.
    /// </summary>
    private static string DescribeDivergence(OracleFixture fixture, RawFlightData actual,
                                             int frame, int field, long expected, long got)
    {
        string name = fixture.FieldNames[field];
        var context = new StringBuilder();
        for (int back = 3; back >= 1; back--)
        {
            int previous = frame - back;
            if (previous >= 0)
            {
                context.Append($"      frame {previous}: {actual[previous, field]}\n");
            }
        }

        return $"    field '{name}' (index {field}) at frame {frame}:\n"
             + $"      expected {expected}, got {got}  (difference {got - expected})\n"
             + (context.Length > 0 ? $"      preceding decoded values:\n{context}" : "");
    }

    private static string BuildFailureMessage(OracleFixture fixture, List<string> divergences, bool truncatedReport)
    {
        var message = new StringBuilder();
        message.AppendLine($"Decoder output differs from orangebox for '{fixture.Name}'.");
        message.AppendLine($"  source: {fixture.Meta.Source} session {fixture.Meta.LogIndex}, "
                           + $"{fixture.Meta.TotalFrames} frames, {fixture.FieldCount} fields");
        message.AppendLine($"  {divergences.Count} differing value(s)"
                           + (truncatedReport ? " (stopped reporting at the limit)" : "") + ":");
        foreach (string divergence in divergences)
        {
            message.Append(divergence);
        }

        return message.ToString();
    }

    private static TheoryData<string> ToTheoryData(IReadOnlyList<string> names)
    {
        var data = new TheoryData<string>();
        foreach (string name in names)
        {
            data.Add(name);
        }

        if (names.Count == 0)
        {
            data.Add(NoFixtures);
        }

        return data;
    }
}
