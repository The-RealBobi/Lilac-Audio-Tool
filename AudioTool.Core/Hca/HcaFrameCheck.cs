using System.Buffers.Binary;

namespace Level5.AudioTool.Core.Hca;

// The HCA bitstream layout and resolution curve were checked against the clHCA
// decoder by nyaga, kode54 and bnnm in vgmstream r2117. See LICENSE.md for
// vgmstream's notice. This verifier walks the codes without synthesizing PCM.
internal readonly record struct HcaFrameCheck(int Version, int Channels, int BaseBands, int StereoBands,
    int HfrGroups, int MinResolution, int MaxResolution)
{
    internal static HcaFrameCheck? ReadProfile(ReadOnlySpan<byte> header)
    {
        int version = BinaryPrimitives.ReadUInt16BigEndian(header[4..]);
        int channels = header[12];
        int tracks = Math.Max(1, (int)header[32]);
        int highestBand = header[34], baseBands = header[35], stereoBands = header[36], hfrWidth = header[37];
        int hfrBands = highestBand - baseBands - stereoBands;
        if (version is not (0x0200 or 0x0300) || channels is < 1 or > 2 || tracks != 1
            || (BinaryPrimitives.ReadUInt32BigEndian(header[24..]) & 0x7f7f7f7f) != 0x636f6d70
            || highestBand > 128 || hfrBands < 0 || header[30] > header[31] || header[31] > 15)
            return null;
        int hfrGroups = hfrWidth == 0 ? 0 : (hfrBands + hfrWidth - 1) / hfrWidth;
        if (baseBands + stereoBands == 0 || baseBands + stereoBands + hfrGroups > 128 ||
            (channels == 1 && stereoBands != 0))
            return null;
        ReadOnlySpan<byte> extras = header[40..^2];
        if (extras.Length >= 4 && (BinaryPrimitives.ReadUInt32BigEndian(extras) & 0x7f7f7f7f) == 0x76627200)
            return null;
        if (extras.Length >= 6 && (BinaryPrimitives.ReadUInt32BigEndian(extras) & 0x7f7f7f7f) == 0x61746800 &&
            BinaryPrimitives.ReadUInt16BigEndian(extras[4..]) != 0)
            return null;
        return new HcaFrameCheck(version, channels, baseBands, stereoBands, hfrGroups, header[30], header[31]);
    }

    private static ReadOnlySpan<byte> ResolutionCurve =>
    [
        14,14,14,14,14,14,13,13,13,13,13,13,12,12,12,12,12,12,11,11,11,11,11,11,
        10,10,10,10,10,10,10,9,9,9,9,9,9,8,8,8,8,8,8,7,6,6,5,4,4,4,3,3,3,
        2,2,2,2,1,1,1,1,1,1,1,1,1
    ];

    private static ReadOnlySpan<byte> CoefficientWidth => [0,2,3,3,4,4,4,4,5,6,7,8,9,10,11,12];

    internal int Evaluate(ReadOnlySpan<byte> frame, ReadOnlySpan<byte> table)
    {
        ReadOnlySpan<byte> payload = frame[2..^2];
        if (!payload.ContainsAnyExcept((byte)0))
            return 0;
        var bits = new Bits(payload, table);
        int noise = (bits.Take(9) << 8) - bits.Take(7);
        Span<byte> resolutions = stackalloc byte[256];
        Span<int> counts = stackalloc int[2];
        for (int channel = 0; channel < Channels; channel++)
        {
            bool stereoRight = channel == 1 && StereoBands != 0;
            int bands = BaseBands + (stereoRight ? 0 : StereoBands);
            counts[channel] = bands;
            int scales = bands + (Version == 0x0300 && !stereoRight ? HfrGroups : 0);
            int mode = bits.Take(3);
            int reference = 0;
            int escape = (1 << mode) - 1;
            for (int band = 0; band < scales; band++)
            {
                if (mode >= 6 || (mode != 0 && band == 0))
                    reference = bits.Take(6);
                else if (mode != 0)
                {
                    int delta = bits.Take(mode);
                    reference = delta == escape ? bits.Take(6) : reference + delta - (escape >> 1);
                    if ((uint)reference >= 64)
                        return -1;
                }

                if (band >= bands)
                    continue;
                int resolution = 0;
                if (reference != 0)
                {
                    int position = ((noise + band) >> 8) + 1 - ((5 * reference) >> 1);
                    int mapped = position < 0 ? 15 : position < ResolutionCurve.Length ? ResolutionCurve[position] : 0;
                    resolution = Math.Clamp(mapped, MinResolution, MaxResolution);
                }
                resolutions[channel * 128 + band] = (byte)resolution;
            }
            if (stereoRight)
            {
                int initial = bits.Peek(4);
                if (Version == 0x0200)
                {
                    if (initial != 15)
                        bits.Advance(32);
                }
                else
                {
                    bits.Advance(4);
                    if (initial != 15)
                    {
                        int width = bits.Take(2) + 1;
                        int limit = (1 << width) - 1;
                        for (int i = 0; i < 7; i++)
                        {
                            int code = bits.Take(width);
                            initial = width == 4 ? code : code == limit ? bits.Take(4) : initial + code - (limit >> 1);
                            if ((uint)initial > 15)
                                return -1;
                        }
                    }
                }
            }
            else if (Version == 0x0200)
            {
                bits.Advance(HfrGroups * 6);
            }
        }

        for (int subframe = 0; subframe < 8; subframe++)
        {
            for (int channel = 0; channel < Channels; channel++)
            {
                foreach (byte resolution in resolutions.Slice(channel * 128, counts[channel]))
                {
                    if (resolution == 0)
                        continue;
                    int width = CoefficientWidth[resolution];
                    int code = bits.Peek(width);
                    int used = resolution switch
                    {
                        1 => code < 2 ? 1 : 2,
                        2 => code < 6 ? 2 : 3,
                        3 => code < 2 ? 2 : 3,
                        4 => code < 14 ? 3 : 4,
                        5 => code < 10 ? 3 : 4,
                        6 => code < 6 ? 3 : 4,
                        7 => code < 2 ? 3 : 4,
                        _ => code < 2 ? width - 1 : width
                    };
                    bits.Advance(used);
                }
            }
        }
        // Zero remains zero under every type-56 table, so read the remaining
        // ciphertext directly once the packed code lengths have been verified.
        return bits.Position <= 8 * payload.Length && !payload[((bits.Position + 7) >> 3)..].ContainsAnyExcept((byte)0) ? 1 : -1;
    }

    private ref struct Bits
    {
        private readonly ReadOnlySpan<byte> payload;
        private readonly ReadOnlySpan<byte> table;

        internal Bits(ReadOnlySpan<byte> payload, ReadOnlySpan<byte> table)
        {
            this.payload = payload;
            this.table = table;
        }

        internal int Position { get; private set; }
        internal void Advance(int width) => Position += width;
        internal int Take(int width)
        {
            int value = Peek(width);
            Advance(width);
            return value;
        }

        internal int Peek(int width)
        {
            int offset = Position >> 3;
            int value = (At(offset) << 16) | (At(offset + 1) << 8) | At(offset + 2);
            return (value >> (24 - (Position & 7) - width)) & ((1 << width) - 1);
        }

        private int At(int offset) => offset < payload.Length ? table[payload[offset]] : 0;
    }
}
