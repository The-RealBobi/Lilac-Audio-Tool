using System.Buffers.Binary;

namespace Level5.AudioTool.Core.Hca;

internal static class HcaHeader
{
    internal static bool UsesExternalKey(ReadOnlySpan<byte> data)
    {
        if (data.Length < 8 || ChunkAt(data, 0) != 0x48434100)
            return false;

        int headerSize = BinaryPrimitives.ReadUInt16BigEndian(data[6..]);
        if (headerSize < 10 || headerSize > data.Length)
            return false;

        // The size covers the checksum, which is not part of the chunk data.
        ReadOnlySpan<byte> header = data[..(headerSize - 2)];
        const int formatOffset = 8;
        if (ChunkAt(header, formatOffset) != 0x666D7400) // fmt
            return false;

        int offset = formatOffset + 16;
        int compressionSize = ChunkAt(header, offset) switch
        {
            0x636F6D70 => 16, // comp
            0x64656300 => 12, // dec
            _ => 0
        };
        if (compressionSize == 0)
            return false;

        offset += compressionSize;
        if (ChunkAt(header, offset) == 0x76627200) offset += 8; // vbr
        if (ChunkAt(header, offset) == 0x61746800) offset += 6; // ath
        if (ChunkAt(header, offset) == 0x6C6F6F70) offset += 16; // loop
        return offset <= header.Length - 6 && ChunkAt(header, offset) == 0x63697068 && // ciph
            BinaryPrimitives.ReadUInt16BigEndian(header[(offset + 4)..]) == 56;
    }

    private static uint ChunkAt(ReadOnlySpan<byte> data, int offset) =>
        offset <= data.Length - 4 ? BinaryPrimitives.ReadUInt32BigEndian(data[offset..]) & 0x7F7F7F7Fu : 0;
}
