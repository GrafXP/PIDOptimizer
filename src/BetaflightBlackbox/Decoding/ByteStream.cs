// BetaflightBlackbox — C# port of orangebox (https://github.com/atomgomba/orangebox)
// Copyright (C) 2019-2024 Károly Kiripolszky · Copyright (C) 2026 PIDOptimizer contributors
// Licensed under the GNU General Public License v3 or later. See LICENSE.

namespace BetaflightBlackbox.Decoding;

/// <summary>
/// Thrown internally when a decoder runs past the end of the frame data. Blackbox logs are
/// routinely cut off mid-frame (the flight controller loses power before it can finish
/// writing), so this is an expected condition, not a fault: the frame loop catches it,
/// discards the partial frame and reports the session as truncated.
/// </summary>
internal sealed class EndOfLogException : Exception
{
    public EndOfLogException(int position)
        : base($"Unexpected end of frame data at offset 0x{position:X}.")
    {
        Position = position;
    }

    public int Position { get; }
}

/// <summary>
/// A forward-reading cursor over one session's frame bytes, with the seek/peek operations
/// the decoder needs to re-synchronise after corruption.
/// </summary>
internal sealed class ByteStream(byte[] data, int start, int length)
{
    private readonly byte[] _data = data;
    private readonly int _start = start;

    /// <summary>Position relative to the start of this session's frame data.</summary>
    public int Position { get; set; }

    public int Length { get; } = length;

    public bool AtEnd => Position >= Length;

    /// <summary>Reads the next byte, or throws <see cref="EndOfLogException"/> at end of data.</summary>
    public byte ReadByte()
    {
        if (Position >= Length)
        {
            throw new EndOfLogException(Position);
        }

        return _data[_start + Position++];
    }

    /// <summary>Reads the next byte without consuming it.</summary>
    public bool TryPeek(out byte value)
    {
        if (Position >= Length)
        {
            value = 0;
            return false;
        }

        value = _data[_start + Position];
        return true;
    }

    /// <summary>True when the bytes at the cursor equal <paramref name="expected"/>, without consuming them.</summary>
    public bool HasSubsequent(ReadOnlySpan<byte> expected)
    {
        if (Position + expected.Length > Length)
        {
            return false;
        }

        return _data.AsSpan(_start + Position, expected.Length).SequenceEqual(expected);
    }
}
