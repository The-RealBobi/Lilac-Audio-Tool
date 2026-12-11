using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using Level5.AudioTool.Core.Hca;

namespace Level5.AudioTool.Core.Cri;

public sealed class CriStreamingPreview : IDisposable
{
    private const int PageFrames = 16_384;
    private const long MaximumPcmBytes = 256L * 1024 * 1024;
    private readonly string decoder;
    private readonly string input;
    private readonly int streamIndex;
    private readonly CriAudioTemp? staging;
    private readonly List<Task> readers = [];
    private readonly int[] peaks = new int[512];
    private volatile Segment segment = null!;
    private bool disposed;

    public int SampleRate { get; private set; }
    public int Channels { get; private set; }
    public int FrameCount { get; private set; }
    public (int Start, int End)? Loop { get; private set; }
    public bool DecodingComplete => segment.Finished;
    public string? DecodeError => segment.Error;

    private CriStreamingPreview(string decoder, string input, int streamIndex, CriAudioTemp? staging)
    {
        this.decoder = decoder;
        this.input = input;
        this.streamIndex = streamIndex;
        this.staging = staging;
    }

    public static async Task<CriStreamingPreview?> OpenAsync(string awb, string? acb, int entryId,
        string audioRoot, string dataRoot, CancellationToken token = default)
    {
        var result = await Task.Run(() => Prepare(awb, acb, entryId, audioRoot, dataRoot, token), token).ConfigureAwait(false);
        if (result is null)
            return null;
        try
        {
            result.StartSegment(0);
            Segment initial = result.segment;
            (result.SampleRate, result.Channels, result.FrameCount) = await initial.Format.Task.WaitAsync(token).ConfigureAwait(false);
            await result.PrepareFrameAsync(0, token).ConfigureAwait(false);
            return result;
        }
        catch
        {
            result.Dispose();
            throw;
        }
    }

    private static CriStreamingPreview? Prepare(string path, string? acb, int entryId, string audioRoot, string dataRoot,
        CancellationToken token)
    {
        var tools = new CriAudioTools(new CriArguments(["preview-awb-entry"], audioRoot, dataRoot));
        string? executable = tools.Vgmstream(download: false).Path;
        if (executable is null)
            return null;

        using var bank = new Afs2File(path);
        int index = Array.FindIndex(bank.Entries, item => item.Id == unchecked((uint)entryId));
        if (index < 0)
            throw new InvalidDataException($"No AWB entry found for id={entryId}.");
        string extension = bank.ReadExtension(index);
        if (extension is not (".hca" or ".adx"))
            return null;

        bool keyed = false;
        if (extension == ".hca")
        {
            byte[] prefix = bank.ReadPrefix(index, 8);
            if (prefix.Length == 8)
                keyed = HcaHeader.UsesExternalKey(bank.ReadPrefix(index, BinaryPrimitives.ReadUInt16BigEndian(prefix.AsSpan(6))));
        }

        CriAudioTemp? staging = null;
        try
        {
            string playable = path;
            int subsong = index + 1;
            if (keyed || !bank.IsPlain)
            {
                staging = new CriAudioTemp(Path.GetTempPath());
                Afs2Entry entry = bank.ReadEntry(index);
                if (keyed)
                    playable = CriAudioCommands.PrepareKeyedHca(staging.Path, bank.Header, entry,
                        CriAudioCommands.ReadHcaKeyFile(path), dataRoot, path,
                        file => CriAudioTools.Execute(executable, ["-m", file], -1), token);
                else
                {
                    playable = Path.Combine(staging.Path, "entry" + extension);
                    CriFiles.Write(playable, entry.Data);
                }
                subsong = 1;
            }

            var result = new CriStreamingPreview(executable, playable, subsong, staging);
            if (acb is not null && File.Exists(acb))
            {
                var info = CriAcbCommands.EntryInfo(CriFiles.Read(acb), unchecked((uint)entryId));
                if (info?.GetValueOrDefault("loop") is Dictionary<string, object?> loop &&
                    loop.GetValueOrDefault("start") is long start && loop.GetValueOrDefault("end") is long end &&
                    start >= 0 && end <= int.MaxValue && end > start)
                    result.Loop = ((int)start, (int)end);
            }
            return result;
        }
        catch
        {
            staging?.Dispose();
            throw;
        }
    }

    public async Task PrepareFrameAsync(int frame, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        ObjectDisposedException.ThrowIf(disposed, this);
        ArgumentOutOfRangeException.ThrowIfNegative(frame);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(frame, FrameCount);
        Segment state = segment;
        if (!state.CanReach(frame))
        {
            StartSegment(frame);
            state = segment;
            var (rate, channels, frames) = await state.Format.Task.WaitAsync(token).ConfigureAwait(false);
            if (rate != SampleRate || channels != Channels || frames != FrameCount)
                throw new InvalidDataException("The decoder returned a different format after seeking.");
        }

        while (!state.Contains(frame))
        {
            if (state.Error is { } error)
                throw new IOException(error);
            if (state.Finished)
                throw new EndOfStreamException("The decoder ended before the requested frame.");
            await Task.Delay(3, token).ConfigureAwait(false);
        }
    }

    public int ReadSamples(int sampleOffset, Span<float> destination)
    {
        Segment state = segment;
        if (sampleOffset < 0 || Channels == 0)
            return 0;
        int offset = sampleOffset;
        int written = 0;
        while (!destination.IsEmpty)
        {
            int frame = offset / Channels;
            int page = (frame - state.Start) / PageFrames;
            if (frame < state.Start || !state.Pages.TryGetValue(page, out byte[]? bytes))
                break;
            int first = offset - (state.Start + page * PageFrames) * Channels;
            int count = Math.Min(destination.Length, bytes.Length / 2 - first);
            if (count <= 0)
                break;
            for (int i = 0; i < count; i++)
                destination[i] = BinaryPrimitives.ReadInt16LittleEndian(bytes.AsSpan((first + i) * 2)) / 32768f;
            destination = destination[count..];
            offset += count;
            written += count;
        }
        Volatile.Write(ref state.Cursor, offset / Channels);
        return written;
    }

    public double[] ReadPeaks()
    {
        const long scale = short.MaxValue + 1L;
        var snapshot = new double[peaks.Length];
        for (int i = 0; i < snapshot.Length; i++)
            snapshot[i] = Volatile.Read(ref peaks[i]) / (double)scale;
        return snapshot;
    }

    private void StartSegment(int frame)
    {
        Segment? previous = segment;
        if (previous is not null)
        {
            previous.Stop.Cancel();
            readers[^1].ContinueWith(_ => previous.Stop.Dispose(), CancellationToken.None,
                TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        }
        var next = new Segment(frame);
        segment = next;
        readers.RemoveAll(task => task.IsCompleted);
        readers.Add(Task.Run(() => PumpAsync(next)));
    }

    private async Task PumpAsync(Segment state)
    {
        using var process = new Process();
        try
        {
            CancellationToken token = state.Stop.Token;
            token.ThrowIfCancellationRequested();
            var start = new ProcessStartInfo(decoder) { UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardOutput = true, RedirectStandardError = true };
            foreach (string value in new[] { "-i", "-p", "-W", "1", "-s", streamIndex.ToString(CultureInfo.InvariantCulture) })
                start.ArgumentList.Add(value);
            if (state.Start > 0)
            {
                start.ArgumentList.Add("-k");
                start.ArgumentList.Add(state.Start.ToString(CultureInfo.InvariantCulture));
            }
            start.ArgumentList.Add(input);
            process.StartInfo = start;
            if (!process.Start())
                throw new IOException("Could not start the audio decoder.");
            using var cancel = token.Register(() =>
            {
                try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
                catch (InvalidOperationException) { }
                catch (System.ComponentModel.Win32Exception) { }
            });
            Task<string> errors = process.StandardError.ReadToEndAsync();
            Stream output = process.StandardOutput.BaseStream;
            var (rate, channels, byteCount) = ReadWaveHeader(output);
            int bytesPerFrame = channels * 2;
            if (byteCount == 0 || byteCount % bytesPerFrame != 0)
                throw new InvalidDataException("Invalid length in decoded PCM.");
            int totalFrames = checked(state.Start + byteCount / bytesPerFrame);
            int pageSize = PageFrames * bytesPerFrame;
            int capacity = Math.Max(2, (int)(Math.Min(MaximumPcmBytes,
                GC.GetGCMemoryInfo().TotalAvailableMemoryBytes / 16) / pageSize));
            state.Capacity = capacity;
            state.Format.TrySetResult((rate, channels, totalFrames));

            int page = 0;
            while (byteCount > 0)
            {
                token.ThrowIfCancellationRequested();
                int remove = page - capacity;
                if (remove >= 0)
                {
                    while (Volatile.Read(ref state.Cursor) < state.Start + (remove + 1) * PageFrames)
                        await Task.Delay(8, token).ConfigureAwait(false);
                    state.Pages.TryRemove(remove, out _);
                    Volatile.Write(ref state.FirstPage, remove + 1);
                }
                var bytes = new byte[Math.Min(pageSize, byteCount)];
                await output.ReadExactlyAsync(bytes, token).ConfigureAwait(false);
                state.Pages[page] = bytes;
                UpdatePeaks(state, bytes, page, totalFrames, channels);
                byteCount -= bytes.Length;
                page++;
            }
            await process.WaitForExitAsync(token).ConfigureAwait(false);
            string report = await errors.ConfigureAwait(false);
            if (process.ExitCode != 0 || report.Contains("decryption key not found", StringComparison.OrdinalIgnoreCase))
                throw new IOException("The audio decoder did not finish normally.");
        }
        catch (Exception exception) when (exception is IOException or InvalidDataException or OperationCanceledException
            or InvalidOperationException or System.ComponentModel.Win32Exception or OverflowException)
        {
            state.Error = exception.Message;
            state.Format.TrySetException(exception);
            try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
            catch (InvalidOperationException) { }
            catch (System.ComponentModel.Win32Exception) { }
        }
        finally
        {
            state.Finished = true;
        }
    }

    private static (int Rate, int Channels, int ByteCount) ReadWaveHeader(Stream stream)
    {
        using var header = new BinaryReader(stream, System.Text.Encoding.ASCII, leaveOpen: true);
        if (header.ReadUInt32() != 0x46464952)
            throw new InvalidDataException("Expected RIFF from the audio decoder.");
        header.ReadUInt32();
        if (header.ReadUInt32() != 0x45564157)
            throw new InvalidDataException("Expected WAVE from the audio decoder.");

        int channels = 0, rate = 0, width = 0;
        while (true)
        {
            uint tag = header.ReadUInt32();
            int size = checked((int)header.ReadUInt32());
            if (tag == 0x61746164)
            {
                if (width != 16 || channels is < 1 or > 8 || rate <= 0)
                    throw new InvalidDataException("Expected 16-bit PCM from the audio decoder.");
                return (rate, channels, size);
            }
            if (size > 65536)
                throw new InvalidDataException("Invalid WAVE header chunk.");
            byte[] chunk = header.ReadBytes(size + (size & 1));
            if (chunk.Length != size + (size & 1))
                throw new EndOfStreamException();
            if (tag != 0x20746d66 || size < 16)
                continue;
            channels = BinaryPrimitives.ReadUInt16LittleEndian(chunk.AsSpan(2));
            rate = BinaryPrimitives.ReadInt32LittleEndian(chunk.AsSpan(4));
            width = BinaryPrimitives.ReadUInt16LittleEndian(chunk.AsSpan(14));
        }
    }

    private void UpdatePeaks(Segment state, byte[] bytes, int page, int totalFrames, int channels)
    {
        int baseFrame = state.Start + page * PageFrames;
        int bucketFrames = Math.Max(1, totalFrames / peaks.Length);
        int frameSize = channels * 2;
        for (int offset = 0; offset < bytes.Length;)
        {
            int frame = baseFrame + offset / frameSize;
            int bucket = frame / bucketFrames;
            if (bucket >= peaks.Length)
                return;
            int end = Math.Min(bytes.Length, offset + (bucketFrames - frame % bucketFrames) * frameSize);
            int peak = PeakPcm16(bytes.AsSpan(offset, end - offset));
            offset = end;
            int previous = Volatile.Read(ref peaks[bucket]);
            while (peak > previous)
            {
                int recorded = Interlocked.CompareExchange(ref peaks[bucket], peak, previous);
                if (recorded == previous)
                    break;
                previous = recorded;
            }
        }
    }

    private static int PeakPcm16(ReadOnlySpan<byte> bytes)
    {
        int peak = 0;
        for (int i = 0; i < bytes.Length; i += 2)
            peak = Math.Max(peak, Math.Abs((int)BinaryPrimitives.ReadInt16LittleEndian(bytes[i..])));
        return peak;
    }

    public void Dispose()
    {
        if (disposed)
            return;
        disposed = true;
        Segment? active = segment;
        active?.Stop.Cancel();
        bool removed = TryRemoveStaging();
        Task.WhenAll(readers).ContinueWith(_ =>
        {
            active?.Stop.Dispose();
            if (!removed)
                TryRemoveStaging();
        }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
    }

    private bool TryRemoveStaging()
    {
        try
        {
            if (staging is not null && Directory.Exists(staging.Path))
                staging.Dispose();
            return true;
        }
        catch (IOException)
        {
            // On Windows an exiting decoder can still have the input open.
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
    }

    private sealed class Segment(int start)
    {
        internal readonly CancellationTokenSource Stop = new();
        internal readonly TaskCompletionSource<(int Rate, int Channels, int Frames)> Format =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal readonly ConcurrentDictionary<int, byte[]> Pages = new();
        internal readonly int Start = start;
        internal int Capacity;
        internal int FirstPage;
        internal int Cursor = start;
        internal volatile string? Error;
        internal volatile bool Finished;

        internal bool CanReach(int frame)
        {
            int page = (frame - Start) / PageFrames;
            int first = Volatile.Read(ref FirstPage);
            return Contains(frame) || !Finished && frame >= Start && page >= first && page - first < Math.Max(1, Capacity);
        }
        internal bool Contains(int frame) => frame >= Start && Pages.ContainsKey((frame - Start) / PageFrames);
    }
}
