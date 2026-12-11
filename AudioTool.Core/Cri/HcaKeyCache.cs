using System.Buffers.Binary;
using System.Numerics;
using System.Security.Cryptography;
using System.Text;
using Level5.AudioTool.Core.Hca;

namespace Level5.AudioTool.Core.Cri;

internal sealed class HcaKeyCache(string dataRoot, byte[] entry, string bankPath, ushort subkey)
{
    private readonly string path = Path.Combine(dataRoot, ".cache", "hca-keys", Hash(entry) + ".key");
    private readonly string group = Path.Combine(dataRoot, ".cache", "hca-keys", "banks", BankGroup(bankPath));

    internal ulong? Read() => Read(path);

    internal void Write(ulong key) => Write(path, key);

    internal IEnumerable<ulong> Candidates()
    {
        ulong multiplier = SubkeyMultiplier(subkey);
        int targetLostBits = BitOperations.TrailingZeroCount(multiplier);
        var candidates = new HashSet<ulong>();
        foreach (string file in GroupFiles())
        {
            if (Read(file) is not { } record)
                continue;

            // Unknown upper bits of the base must make no difference in the target.
            int sourceLostBits = (int)(record >> 56);
            if (sourceLostBits > targetLostBits)
                continue;
            ulong effective = unchecked((record & HcaKeyRecovery.KeyMask) * multiplier) & HcaKeyRecovery.KeyMask;
            if (effective != 0 && candidates.Add(effective))
                yield return effective;
        }
    }

    private string[] GroupFiles()
    {
        try
        {
            return Directory.GetFiles(group, "*.key");
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    internal void RememberBaseKey(ulong effective)
    {
        ulong multiplier = SubkeyMultiplier(subkey);
        int lostBits = BitOperations.TrailingZeroCount(multiplier);
        if (BitOperations.TrailingZeroCount(effective) < lostBits)
            return;

        ulong oddFactor = multiplier >> lostBits;
        ulong inverse = 1;
        // Each Newton step doubles the number of correct low bits of the inverse.
        unchecked
        {
            for (int bits = 1; bits < 56; bits *= 2)
                inverse *= 2 - oddFactor * inverse;
        }

        ulong baseKey = unchecked((effective >> lostBits) * inverse) & (HcaKeyRecovery.KeyMask >> lostBits);
        // Store the number of undetermined bits alongside the canonical base value.
        ulong record = baseKey | ((ulong)lostBits << 56);
        var value = new byte[sizeof(ulong)];
        BinaryPrimitives.WriteUInt64LittleEndian(value, record);
        string file = Path.Combine(group, Hash(value) + ".key");
        if (Read(file) != record)
            Write(file, value);
    }

    private static ulong SubkeyMultiplier(ushort subkey) =>
        subkey == 0 ? 1UL : ((ulong)subkey << 16) | ((uint)unchecked((ushort)~subkey) + 2);

    private static string BankGroup(string bankPath)
    {
        string directory = Path.GetDirectoryName(Path.GetFullPath(bankPath))!;
        if (OperatingSystem.IsWindows())
            directory = directory.ToUpperInvariant();
        return Hash(Encoding.UTF8.GetBytes(directory));
    }

    private static string Hash(byte[] value) => Convert.ToHexStringLower(SHA256.HashData(value));

    private static ulong? Read(string file)
    {
        try
        {
            using var input = File.OpenRead(file);
            if (input.Length != sizeof(ulong))
                return null;

            Span<byte> value = stackalloc byte[sizeof(ulong)];
            input.ReadExactly(value);
            return BinaryPrimitives.ReadUInt64LittleEndian(value);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static void Write(string file, ulong key)
    {
        var value = new byte[sizeof(ulong)];
        BinaryPrimitives.WriteUInt64LittleEndian(value, key);
        Write(file, value);
    }

    private static void Write(string file, byte[] value)
    {
        try
        {
            CriFiles.Write(file, value);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // Playback can still use the key when its optional cache is unavailable.
        }
    }
}
