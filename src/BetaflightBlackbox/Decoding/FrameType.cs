// BetaflightBlackbox — C# port of orangebox (https://github.com/atomgomba/orangebox)
// Copyright (C) 2019-2024 Károly Kiripolszky · Copyright (C) 2026 PIDOptimizer contributors
// Licensed under the GNU General Public License v3 or later. See LICENSE.

namespace BetaflightBlackbox.Decoding;

/// <summary>
/// The kinds of frame a blackbox log can contain. The enum values are the ASCII markers
/// written at the start of each frame in the log.
/// </summary>
public enum FrameType : byte
{
    /// <summary>Intra ("key") frame holding absolute values for every field.</summary>
    Intra = (byte)'I',

    /// <summary>Inter frame holding deltas against previous frames.</summary>
    Inter = (byte)'P',

    /// <summary>Slow frame, written at a lower rate than the main loop.</summary>
    Slow = (byte)'S',

    /// <summary>GPS data frame.</summary>
    Gps = (byte)'G',

    /// <summary>GPS home position frame.</summary>
    GpsHome = (byte)'H',

    /// <summary>Log event frame (arm/disarm, flight mode change, end of log, ...).</summary>
    Event = (byte)'E',
}

internal static class FrameTypeExtensions
{
    /// <summary>
    /// Maps a raw frame marker byte to a <see cref="FrameType"/>. Returns false for any byte
    /// that is not a known marker, which is how the decoder detects that it has lost sync.
    /// </summary>
    public static bool TryFromByte(byte value, out FrameType frameType)
    {
        switch (value)
        {
            case (byte)'I':
            case (byte)'P':
            case (byte)'S':
            case (byte)'G':
            case (byte)'H':
            case (byte)'E':
                frameType = (FrameType)value;
                return true;
            default:
                frameType = default;
                return false;
        }
    }

    /// <summary>The single-character header key fragment used for this frame type ("Field I name" etc).</summary>
    public static char Marker(this FrameType frameType) => (char)(byte)frameType;
}
