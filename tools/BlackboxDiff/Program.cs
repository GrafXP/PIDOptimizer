// BlackboxDiff — development helper for BetaflightBlackbox. GPL-3.0-or-later. See LICENSE.
//
// Inspects a log, or compares a decode against an orangebox oracle dump. The test suite does
// the same comparison, but during development it is quicker to point this at one session and
// read the first divergence than to wait on a full test run.
//
//   BlackboxDiff info    <log.bbl> [session]
//   BlackboxDiff compare <log.bbl> <fixture-dir> [--max N]
//   BlackboxDiff bench   <log.bbl>

using System.Diagnostics;
using System.Globalization;
using System.IO.Compression;
using System.Text.Json;
using BetaflightBlackbox;

return args.Length == 0 ? Usage() : args[0].ToLowerInvariant() switch
{
    "info" when args.Length >= 2 => Info(args[1], args.Length > 2 ? int.Parse(args[2], CultureInfo.InvariantCulture) : 0),
    "compare" when args.Length >= 3 => Compare(args[1], args[2], ReadMax(args)),
    "bench" when args.Length >= 2 => Bench(args[1]),
    _ => Usage(),
};

static int Usage()
{
    Console.WriteLine("""
        BlackboxDiff — inspect and verify blackbox decoding

          info    <log.bbl> [session]        summarise sessions, headers and field layout
          compare <log.bbl> <fixture-dir>    diff a decode against an orangebox dump
          bench   <log.bbl>                  decode every session and report throughput

        Fixture directories are produced by tools/oracle/dump_oracle.py, e.g.
          tests/BetaflightBlackbox.Tests/fixtures/full/btfl_004__s1
        """);
    return 1;
}

static int ReadMax(string[] args)
{
    int index = Array.IndexOf(args, "--max");
    return index >= 0 && index + 1 < args.Length
        ? int.Parse(args[index + 1], CultureInfo.InvariantCulture)
        : 10;
}

static int Info(string path, int sessionIndex)
{
    BlackboxFile file = BlackboxFile.Open(path);
    Console.WriteLine($"{Path.GetFileName(path)}  {file.SizeBytes:N0} bytes  {file.Sessions.Count} session(s)");

    foreach (BlackboxSession session in file.Sessions)
    {
        if (sessionIndex > 0 && session.Index != sessionIndex)
        {
            continue;
        }

        var stopwatch = Stopwatch.StartNew();
        FlightLog log = session.Decode();
        stopwatch.Stop();

        BlackboxHeaders h = log.Headers;
        Console.WriteLine();
        Console.WriteLine($"  session {session.Index}: {log.FrameCount:N0} frames, "
                          + $"{log.DurationSeconds:F1} s @ {log.SampleRateHz:F0} Hz  "
                          + $"({stopwatch.Elapsed.TotalMilliseconds:F0} ms)");
        Console.WriteLine($"    firmware : {h.FirmwareRevision}");
        Console.WriteLine($"    craft    : {h.CraftName}  board {h.BoardInformation}");
        Console.WriteLine($"    pids     : roll {Join(h.RollPid)}  pitch {Join(h.PitchPid)}  yaw {Join(h.YawPid)}");
        Console.WriteLine($"    gyro     : scale {h.GyroScale} "
                          + $"({(h.GyroIsDegreesPerSecond ? "deg/s" : "raw units")})");
        Console.WriteLine($"    status   : {log.Diagnostics.Summary}");

        if (sessionIndex > 0)
        {
            Console.WriteLine($"    fields   : {string.Join(", ", log.FieldNames)}");
        }
    }

    return 0;
}

static int Bench(string path)
{
    BlackboxFile file = BlackboxFile.Open(path);
    long frames = 0;
    var stopwatch = Stopwatch.StartNew();
    foreach (BlackboxSession session in file.Sessions)
    {
        frames += session.DecodeRaw().FrameCount;
    }

    stopwatch.Stop();

    double seconds = stopwatch.Elapsed.TotalSeconds;
    Console.WriteLine($"{Path.GetFileName(path)}: {frames:N0} frames from {file.Sessions.Count} session(s) "
                      + $"in {stopwatch.ElapsedMilliseconds:N0} ms "
                      + $"({frames / Math.Max(seconds, 1e-9) / 1000:F0}k frames/s, "
                      + $"{file.SizeBytes / Math.Max(seconds, 1e-9) / (1024 * 1024):F0} MB/s)");
    return 0;
}

static int Compare(string path, string fixtureDirectory, int maxReported)
{
    JsonElement meta = JsonDocument.Parse(File.ReadAllText(Path.Combine(fixtureDirectory, "meta.json"))).RootElement;
    string[] fields = JsonSerializer.Deserialize<string[]>(
        File.ReadAllText(Path.Combine(fixtureDirectory, "fields.json")))!;

    int logIndex = meta.GetProperty("logIndex").GetInt32();
    int totalFrames = meta.GetProperty("totalFrames").GetInt32();
    bool truncated = meta.GetProperty("truncated").GetBoolean();

    int[] indices = ReadInts(Path.Combine(fixtureDirectory, "indices.bin.gz"));
    long[] expected = ReadLongs(Path.Combine(fixtureDirectory, "frames.bin.gz"));

    BlackboxSession session = BlackboxFile.Open(path).Sessions[logIndex - 1];
    RawFlightData actual = session.DecodeRaw();

    Console.WriteLine($"comparing {Path.GetFileName(path)} session {logIndex} against {fixtureDirectory}");
    Console.WriteLine($"  frames   : expected {totalFrames:N0}, got {actual.FrameCount:N0}");
    Console.WriteLine($"  truncated: expected {truncated}, got {actual.Diagnostics.Truncated}");
    Console.WriteLine($"  fields   : expected {fields.Length}, got {actual.FieldCount}");

    if (actual.FrameCount != totalFrames || actual.FieldCount != fields.Length)
    {
        Console.WriteLine("  -> shape differs; not comparing values");
        return 1;
    }

    int reported = 0;
    long compared = 0;
    for (int row = 0; row < indices.Length; row++)
    {
        ReadOnlySpan<long> want = expected.AsSpan(row * fields.Length, fields.Length);
        ReadOnlySpan<long> got = actual.Row(indices[row]);
        for (int f = 0; f < fields.Length; f++)
        {
            compared++;
            if (want[f] == got[f])
            {
                continue;
            }

            if (reported++ < maxReported)
            {
                Console.WriteLine($"  frame {indices[row]} field '{fields[f]}' (#{f}): "
                                  + $"expected {want[f]}, got {got[f]}");
            }
        }
    }

    Console.WriteLine(reported == 0
        ? $"  -> identical ({compared:N0} values compared)"
        : $"  -> {reported:N0} of {compared:N0} values differ");
    return reported == 0 ? 0 : 1;
}

static string Join(long[] values) => string.Join("/", values);

static byte[] Gunzip(string path)
{
    using FileStream file = File.OpenRead(path);
    using var gzip = new GZipStream(file, CompressionMode.Decompress);
    using var buffer = new MemoryStream();
    gzip.CopyTo(buffer);
    return buffer.ToArray();
}

static int[] ReadInts(string path)
{
    byte[] bytes = Gunzip(path);
    var result = new int[bytes.Length / sizeof(int)];
    Buffer.BlockCopy(bytes, 0, result, 0, result.Length * sizeof(int));
    return result;
}

static long[] ReadLongs(string path)
{
    byte[] bytes = Gunzip(path);
    var result = new long[bytes.Length / sizeof(long)];
    Buffer.BlockCopy(bytes, 0, result, 0, result.Length * sizeof(long));
    return result;
}
