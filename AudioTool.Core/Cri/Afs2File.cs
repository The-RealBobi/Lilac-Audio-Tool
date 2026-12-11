using Microsoft.Win32.SafeHandles;

namespace Level5.AudioTool.Core.Cri;

internal sealed class Afs2File : IDisposable
{
    private readonly SafeFileHandle handle;
    private readonly byte[]? readable;
    internal bool IsPlain => readable is null;
    internal Afs2Bank Header { get; }
    internal Afs2Bank.RangeEntry[] Entries { get; }

    internal Afs2File(string path)
    {
        handle = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.Read, FileOptions.RandomAccess);
        try
        {
            Span<byte> prefix = stackalloc byte[16];
            ReadAt(prefix, 0);
            long length = RandomAccess.GetLength(handle);
            if (prefix.StartsWith("AFS2"u8))
            {
                int directorySize = Afs2Bank.DirectorySize(prefix);
                if (directorySize > length)
                    throw new InvalidDataException("Truncated AFS2 tables.");
                var directory = new byte[directorySize];
                ReadAt(directory, 0);
                Header = Afs2Bank.ReadDirectory(directory, length, out var entries);
                Entries = entries;
            }
            else
            {
                var data = new byte[checked((int)length)];
                ReadAt(data, 0);
                readable = CriFiles.Readable(data, Path.GetFileName(path));
                Header = Afs2Bank.ReadDirectory(readable, length, out var entries);
                Entries = entries;
            }
        }
        catch
        {
            handle.Dispose();
            throw;
        }
    }

    internal Afs2Entry ReadEntry(int index)
    {
        var range = Entries[index];
        var data = new byte[range.Length];
        ReadAt(data, range.Offset);
        return new Afs2Entry(range.Id, data, range.Offset);
    }

    internal byte[] ReadPrefix(int index, int limit)
    {
        var range = Entries[index];
        var prefix = new byte[Math.Min(limit, range.Length)];
        ReadAt(prefix, range.Offset);
        return prefix;
    }

    internal string ReadExtension(int index)
    {
        var range = Entries[index];
        Span<byte> prefix = stackalloc byte[Math.Min(4, range.Length)];
        ReadAt(prefix, range.Offset);
        return Afs2Entry.GetExtension(prefix);
    }

    private void ReadAt(Span<byte> output, int offset)
    {
        if (readable is not null)
        {
            readable.AsSpan(offset, output.Length).CopyTo(output);
            return;
        }

        long position = offset;
        while (!output.IsEmpty)
        {
            int read = RandomAccess.Read(handle, output, position);
            if (read == 0)
                throw new InvalidDataException("Truncated AFS2 file.");
            output = output[read..];
            position += read;
        }
    }

    public void Dispose() => handle.Dispose();
}
