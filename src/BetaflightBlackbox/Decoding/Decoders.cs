// BetaflightBlackbox — C# port of orangebox (https://github.com/atomgomba/orangebox)
// Copyright (C) 2019-2024 Károly Kiripolszky · Copyright (C) 2026 PIDOptimizer contributors
// Licensed under the GNU General Public License v3 or later. See LICENSE.

namespace BetaflightBlackbox.Decoding;

/// <summary>
/// The field value encodings used by the blackbox format. Values arrive as variable-length
/// integers, sometimes packed several to a byte, so most of these read a whole group at once.
/// </summary>
internal static class Decoders
{
    /// <summary>Largest number of values any single encoding can produce in one call.</summary>
    public const int MaxGroupSize = 8;

    public static FieldDecoder Resolve(int encodingId, int dataVersion) => encodingId switch
    {
        0 => SignedVb,
        1 => UnsignedVb,
        3 => Neg14Bit,
        6 => Tag8_8Svb,
        7 => Tag2_3S32,
        8 => dataVersion >= 2
            ? Tag8_4S16V2
            : throw new UnsupportedEncodingException(8,
                "TAG8_4S16 version 1 (logs with 'Data version' < 2) is not implemented."),
        9 => Null,
        10 => throw new UnsupportedEncodingException(10,
            "TAG2_3SVARIABLE is not implemented. It is absent from Betaflight 4.x logs; "
            + "please open an issue with a sample log if you hit this."),
        _ => throw new UnsupportedEncodingException(encodingId, "Unknown encoding id."),
    };

    // ---- variable-byte integers -------------------------------------------------------

    /// <summary>
    /// Unsigned variable-length integer: 7 bits per byte, high bit set means "more follows".
    /// Reads at most 5 bytes and yields 0 if the value never terminates.
    /// </summary>
    public static long ReadUnsignedVb(ByteStream stream)
    {
        int shift = 0;
        long result = 0;
        for (int i = 0; i < 5; i++)
        {
            byte b = stream.ReadByte();
            result |= (long)(b & ~0x80) << shift;
            if (b < 128)
            {
                return result;
            }

            shift += 7;
        }

        return 0;
    }

    /// <summary>Signed variable-length integer: an unsigned VB carrying a zigzag-encoded value.</summary>
    public static long ReadSignedVb(ByteStream stream)
    {
        long value = ReadUnsignedVb(stream);
        uint truncated = (uint)(value & 0xFFFFFFFFL);
        long sign = -(value & 1);
        return (long)(truncated >> 1) ^ sign;
    }

    private static int UnsignedVb(ByteStream s, ParseContext ctx, Span<long> dest)
    {
        dest[0] = ReadUnsignedVb(s);
        return 1;
    }

    private static int SignedVb(ByteStream s, ParseContext ctx, Span<long> dest)
    {
        dest[0] = ReadSignedVb(s);
        return 1;
    }

    private static int Neg14Bit(ByteStream s, ParseContext ctx, Span<long> dest)
    {
        dest[0] = -SignExtend(ReadUnsignedVb(s), 14);
        return 1;
    }

    private static int Null(ByteStream s, ParseContext ctx, Span<long> dest)
    {
        dest[0] = 0;
        return 1;
    }

    // ---- grouped encodings ------------------------------------------------------------

    /// <summary>
    /// Up to 8 signed VB values behind a bitmap byte; a clear bit means that value is zero.
    /// The group spans however many consecutive fields also declare this encoding.
    /// </summary>
    private static int Tag8_8Svb(ByteStream s, ParseContext ctx, Span<long> dest)
    {
        int groupCount = 8;
        int fieldCount = ctx.CurrentFieldDefCount;
        var defs = ctx.CurrentFieldDefs;

        for (int i = ctx.FieldIndex + 1; i < ctx.FieldIndex + 8; i++)
        {
            if (i == fieldCount)
            {
                // Mirrors orangebox exactly, including this off-by-one relative to the
                // obvious `fieldCount - FieldIndex`. Reachable only if a run of encoding-6
                // fields extends to the very last field of a frame, which no Betaflight
                // layout does; kept as-is so decoded output stays identical to upstream.
                groupCount = fieldCount - 1 - ctx.FieldIndex;
                break;
            }

            if (defs[i].EncodingId != 6)
            {
                groupCount = i - ctx.FieldIndex;
                break;
            }
        }

        if (groupCount == 1)
        {
            dest[0] = ReadSignedVb(s);
            return 1;
        }

        int header = s.ReadByte();
        for (int i = 0; i < groupCount; i++)
        {
            dest[i] = (header & 0x01) != 0 ? ReadSignedVb(s) : 0;
            header >>= 1;
        }

        return groupCount;
    }

    /// <summary>
    /// Three signed values sharing a 2-bit width selector in the leading byte: 2, 4 or 6 bits
    /// each, or a fourth mode where each value independently uses 8, 16, 24 or 32 bits.
    /// </summary>
    private static int Tag2_3S32(ByteStream s, ParseContext ctx, Span<long> dest)
    {
        int lead = s.ReadByte();
        switch (lead >> 6)
        {
            case 0:
                dest[0] = SignExtend((lead >> 4) & 0x03, 2);
                dest[1] = SignExtend((lead >> 2) & 0x03, 2);
                dest[2] = SignExtend(lead & 0x03, 2);
                return 3;

            case 1:
                dest[0] = SignExtend(lead & 0x0F, 4);
                lead = s.ReadByte();
                dest[1] = SignExtend(lead >> 4, 4);
                dest[2] = SignExtend(lead & 0x0F, 4);
                return 3;

            case 2:
                dest[0] = SignExtend(lead & 0x3F, 6);
                dest[1] = SignExtend(s.ReadByte() & 0x3F, 6);
                dest[2] = SignExtend(s.ReadByte() & 0x3F, 6);
                return 3;

            default:
                for (int i = 0; i < 3; i++)
                {
                    switch (lead & 0x03)
                    {
                        case 0:
                            dest[i] = SignExtend(s.ReadByte(), 8);
                            break;
                        case 1:
                        {
                            int v1 = s.ReadByte();
                            int v2 = s.ReadByte();
                            dest[i] = SignExtend(v1 | (v2 << 8), 16);
                            break;
                        }
                        case 2:
                        {
                            int v1 = s.ReadByte();
                            int v2 = s.ReadByte();
                            int v3 = s.ReadByte();
                            dest[i] = SignExtend(v1 | (v2 << 8) | (v3 << 16), 24);
                            break;
                        }
                        default:
                        {
                            long v1 = s.ReadByte();
                            long v2 = s.ReadByte();
                            long v3 = s.ReadByte();
                            long v4 = s.ReadByte();
                            // Upstream leaves this variant unsigned; kept for bit-exact parity.
                            dest[i] = v1 | (v2 << 8) | (v3 << 16) | (v4 << 24);
                            break;
                        }
                    }

                    lead >>= 2;
                }

                return 3;
        }
    }

    /// <summary>
    /// Four signed 16-bit values behind a selector byte giving each one zero, 4, 8 or 16 bits.
    /// Nibble-width values are packed two to a byte, so the reader tracks nibble alignment.
    /// </summary>
    private static int Tag8_4S16V2(ByteStream s, ParseContext ctx, Span<long> dest)
    {
        int selector = s.ReadByte();
        int nibbleIndex = 0;
        int buffer = 0;

        for (int i = 0; i < 4; i++)
        {
            switch (selector & 0x03)
            {
                case 0:
                    dest[i] = 0;
                    break;

                case 1:
                    if (nibbleIndex == 0)
                    {
                        buffer = s.ReadByte();
                        dest[i] = SignExtend(buffer >> 4, 4);
                        nibbleIndex = 1;
                    }
                    else
                    {
                        dest[i] = SignExtend(buffer & 0x0F, 4);
                        nibbleIndex = 0;
                    }

                    break;

                case 2:
                    if (nibbleIndex == 0)
                    {
                        dest[i] = SignExtend(s.ReadByte(), 8);
                    }
                    else
                    {
                        int v = (buffer & 0x0F) << 4;
                        buffer = s.ReadByte();
                        v |= buffer >> 4;
                        dest[i] = SignExtend(v, 8);
                    }

                    break;

                default:
                    if (nibbleIndex == 0)
                    {
                        int v1 = s.ReadByte();
                        int v2 = s.ReadByte();
                        dest[i] = SignExtend((v1 << 8) | v2, 16);
                    }
                    else
                    {
                        int v1 = s.ReadByte();
                        int v2 = s.ReadByte();
                        dest[i] = SignExtend(((buffer & 0x0F) << 12) | (v1 << 4) | (v2 >> 4), 16);
                        buffer = v2;
                    }

                    break;
            }

            selector >>= 2;
        }

        return 4;
    }

    /// <summary>
    /// Sign-extends the low <paramref name="bits"/> of a value to 32 bits, matching the
    /// format's 32-bit arithmetic. Values whose sign bit is clear pass through untouched.
    /// </summary>
    private static long SignExtend(long value, int bits)
    {
        long signBit = 1L << (bits - 1);
        if ((value & signBit) == 0)
        {
            return value;
        }

        uint mask = bits >= 32 ? 0u : uint.MaxValue << bits;
        return (int)(uint)(value | mask);
    }
}
