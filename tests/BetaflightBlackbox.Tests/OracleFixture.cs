// BetaflightBlackbox tests — GPL-3.0-or-later. See LICENSE.

using System.IO.Compression;
using System.Text.Json;

namespace BetaflightBlackbox.Tests;

/// <summary>
/// One session's decode as produced by orangebox, the Python implementation this library was
/// ported from.
/// </summary>
/// <remarks>
/// These fixtures are the correctness contract. Both implementations reconstruct absolute
/// values from deltas, so a single wrong predictor or misread bit corrupts every subsequent
/// frame — comparing full decoded output catches that immediately, where spot-checking a few
/// values would not. Regenerate with <c>tools/oracle/regen.ps1</c>.
/// </remarks>
internal sealed class OracleFixture
{
    private OracleFixture(string name, string directory, OracleMeta meta,
                          string[] fieldNames, int[] frameIndices, long[] values)
    {
        Name = name;
        Directory = directory;
        Meta = meta;
        FieldNames = fieldNames;
        FrameIndices = frameIndices;
        Values = values;
    }

    /// <summary>Fixture name, e.g. <c>btfl_004__s1</c>.</summary>
    public string Name { get; }

    public string Directory { get; }

    public OracleMeta Meta { get; }

    /// <summary>Field names in column order, as orangebox reported them.</summary>
    public string[] FieldNames { get; }

    /// <summary>Which frames of the full decode this fixture contains.</summary>
    public int[] FrameIndices { get; }

    /// <summary>Values for the sampled frames, row-major.</summary>
    public long[] Values { get; }

    public int FieldCount => FieldNames.Length;

    /// <summary>Values for the sampled frame at <paramref name="row"/>.</summary>
    public ReadOnlySpan<long> Row(int row) => Values.AsSpan(row * FieldCount, FieldCount);

    /// <summary>Lists the fixtures available in a tier, or an empty list when it has not been generated.</summary>
    public static IReadOnlyList<string> Discover(string tier)
    {
        string tierDirectory = Path.Combine(TestPaths.Fixtures, tier);
        if (!System.IO.Directory.Exists(tierDirectory))
        {
            return [];
        }

        return [.. System.IO.Directory
            .EnumerateDirectories(tierDirectory)
            .Where(d => File.Exists(Path.Combine(d, "meta.json")))
            .Select(Path.GetFileName)
            .OfType<string>()
            .Order(StringComparer.Ordinal)];
    }

    public static OracleFixture Load(string tier, string name)
    {
        string directory = Path.Combine(TestPaths.Fixtures, tier, name);
        if (!System.IO.Directory.Exists(directory))
        {
            throw new InvalidOperationException(
                $"Oracle fixture '{tier}/{name}' is missing. Regenerate it with tools/oracle/regen.ps1.");
        }

        OracleMeta meta = JsonSerializer.Deserialize<OracleMeta>(
                              File.ReadAllText(Path.Combine(directory, "meta.json")),
                              JsonOptions)
                          ?? throw new InvalidOperationException($"Unreadable meta.json in '{directory}'.");

        string[] fieldNames = JsonSerializer.Deserialize<string[]>(
                                  File.ReadAllText(Path.Combine(directory, "fields.json")))
                              ?? throw new InvalidOperationException($"Unreadable fields.json in '{directory}'.");

        int[] frameIndices = ReadInt32Array(Path.Combine(directory, "indices.bin.gz"));
        long[] values = ReadInt64Array(Path.Combine(directory, "frames.bin.gz"));

        int expected = frameIndices.Length * fieldNames.Length;
        if (values.Length != expected)
        {
            throw new InvalidOperationException(
                $"Fixture '{name}' is inconsistent: {values.Length} values for {frameIndices.Length} frames "
                + $"x {fieldNames.Length} fields (expected {expected}). Regenerate with tools/oracle/regen.ps1.");
        }

        return new OracleFixture(name, directory, meta, fieldNames, frameIndices, values);
    }

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
    };

    private static byte[] Decompress(string path)
    {
        using FileStream file = File.OpenRead(path);
        using var gzip = new GZipStream(file, CompressionMode.Decompress);
        using var buffer = new MemoryStream();
        gzip.CopyTo(buffer);
        return buffer.ToArray();
    }

    private static int[] ReadInt32Array(string path)
    {
        byte[] bytes = Decompress(path);
        var result = new int[bytes.Length / sizeof(int)];
        Buffer.BlockCopy(bytes, 0, result, 0, result.Length * sizeof(int));
        return result;
    }

    private static long[] ReadInt64Array(string path)
    {
        byte[] bytes = Decompress(path);
        var result = new long[bytes.Length / sizeof(long)];
        Buffer.BlockCopy(bytes, 0, result, 0, result.Length * sizeof(long));
        return result;
    }
}

/// <summary>Metadata written alongside each oracle fixture.</summary>
internal sealed class OracleMeta
{
    public string Source { get; set; } = "";

    public string SourceSha256 { get; set; } = "";

    public int LogIndex { get; set; }

    public int LogCount { get; set; }

    public int TotalFrames { get; set; }

    public int DumpedFrames { get; set; }

    public int FieldCount { get; set; }

    public bool Truncated { get; set; }

    public string? Error { get; set; }

    public long MissingSentinel { get; set; }

    public string OrangeboxVersion { get; set; } = "";
}
