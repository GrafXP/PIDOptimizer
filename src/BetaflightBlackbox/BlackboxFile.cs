// BetaflightBlackbox — C# port of orangebox (https://github.com/atomgomba/orangebox)
// Copyright (C) 2019-2024 Károly Kiripolszky · Copyright (C) 2026 PIDOptimizer contributors
// Licensed under the GNU General Public License v3 or later. See LICENSE.

using System.Text;

namespace BetaflightBlackbox;

/// <summary>
/// Thrown when a file does not look like a blackbox log at all.
/// </summary>
public sealed class InvalidLogException(string message) : Exception(message);

/// <summary>
/// A blackbox log file, which may contain several recorded flights.
/// </summary>
/// <remarks>
/// A flight controller appends each new recording to the same flash chip, so one downloaded
/// file routinely holds many flights back to back. Each begins with a fresh copy of the same
/// header block, which is how the sessions are located.
/// </remarks>
public sealed class BlackboxFile
{
    private readonly byte[] _data;

    private BlackboxFile(string path, byte[] data, IReadOnlyList<BlackboxSession> sessions)
    {
        Path = path;
        _data = data;
        Sessions = sessions;
    }

    /// <summary>Path the log was read from.</summary>
    public string Path { get; }

    /// <summary>The recordings contained in this file, in the order they appear.</summary>
    public IReadOnlyList<BlackboxSession> Sessions { get; }

    /// <summary>Total size of the file in bytes.</summary>
    public long SizeBytes => _data.Length;

    /// <summary>Reads and indexes a log file. Header parsing happens now; frame decoding is deferred.</summary>
    /// <exception cref="InvalidLogException">The file contains no recognisable log header.</exception>
    public static BlackboxFile Open(string path)
    {
        byte[] data = File.ReadAllBytes(path);
        return Load(path, data);
    }

    /// <summary>Indexes a log already held in memory.</summary>
    /// <exception cref="InvalidLogException">The data contains no recognisable log header.</exception>
    public static BlackboxFile Load(string path, byte[] data)
    {
        List<int> offsets = FindSessionOffsets(data);
        if (offsets.Count == 0)
        {
            throw new InvalidLogException(
                $"'{path}' does not contain a blackbox log header. Expected a file starting with "
                + "'H Product:Blackbox flight data recorder...'.");
        }

        var sessions = new List<BlackboxSession>(offsets.Count);
        var file = new BlackboxFile(path, data, sessions);

        for (int i = 0; i < offsets.Count; i++)
        {
            int start = offsets[i];
            int end = i + 1 < offsets.Count ? offsets[i + 1] : data.Length;
            sessions.Add(new BlackboxSession(file, data, i + 1, start, end));
        }

        return file;
    }

    /// <summary>
    /// Locates each recording by finding repeats of the file's very first header line. Every
    /// session starts with the same product banner, so its occurrences mark the boundaries.
    /// </summary>
    private static List<int> FindSessionOffsets(byte[] data)
    {
        var offsets = new List<int>();
        if (data.Length == 0)
        {
            return offsets;
        }

        int newline = Array.IndexOf(data, (byte)'\n');
        ReadOnlySpan<byte> firstLine = newline >= 0
            ? data.AsSpan(0, newline + 1)
            : data.AsSpan();

        // A log must begin with a header line; anything else is not a blackbox file.
        if (firstLine.Length == 0 || firstLine[0] != (byte)'H')
        {
            return offsets;
        }

        int index = 0;
        while (index >= 0 && index < data.Length)
        {
            int found = data.AsSpan(index).IndexOf(firstLine);
            if (found < 0)
            {
                break;
            }

            found += index;
            offsets.Add(found);
            index = found + firstLine.Length + 1;
        }

        return offsets;
    }

    /// <summary>
    /// Reads the <c>H key:value</c> block at <paramref name="start"/>, stopping at the first
    /// line that is not a header. Returns the number of bytes the header block occupies.
    /// </summary>
    internal static int ParseHeaders(byte[] data, int start, int end, BlackboxHeaders headers)
    {
        int position = start;
        while (position < end)
        {
            // The first intra frame marks the end of the header block.
            if (data[position] == (byte)'I')
            {
                break;
            }

            int lineStart = position;
            while (position < end && data[position] != (byte)'\n')
            {
                position++;
            }

            int lineEnd = position;
            if (position < end)
            {
                position++;
            }

            string line = Encoding.ASCII.GetString(data, lineStart, lineEnd - lineStart).TrimEnd('\r');
            if (!headers.ParseLine(line))
            {
                break;
            }
        }

        return position - start;
    }
}
