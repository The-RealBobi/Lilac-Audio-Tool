using System;
using System.Threading;
using Level5.AudioTool.Core.Cri;
using SoundFlow.Enums;
using SoundFlow.Interfaces;
using SoundFlow.Metadata.Models;

namespace Level5.AudioTool.Gui;

internal sealed class StreamingSoundData(CriStreamingPreview source, int firstFrame, int? loopStart, int endFrame) : ISoundDataProvider
{
    private int position = checked(firstFrame * source.Channels);
    private int pending = -1;
    public int Position => Volatile.Read(ref position);
    internal int PendingFrame => Volatile.Read(ref pending);
    public int Length => checked(source.FrameCount * source.Channels);
    public bool CanSeek => true;
    public SampleFormat SampleFormat => SampleFormat.F32;
    public int SampleRate => source.SampleRate;
    public bool IsDisposed { get; private set; }
    public SoundFormatInfo? FormatInfo => null;
    public event EventHandler<EventArgs>? EndOfStreamReached;
    public event EventHandler<PositionChangedEventArgs>? PositionChanged;

    public int ReadBytes(Span<float> output)
    {
        if (IsDisposed)
            return 0;

        int offset = Position;
        int end = endFrame * source.Channels;
        if (offset >= end && loopStart is { } restart)
            offset = restart * source.Channels;
        if (offset >= end || source.DecodeError is not null)
        {
            EndOfStreamReached?.Invoke(this, EventArgs.Empty);
            return 0;
        }

        int requested = Math.Min(output.Length, end - offset);
        int read = source.ReadSamples(offset, output[..requested]);
        Volatile.Write(ref position, offset + read);
        if (read == 0)
        {
            // SoundFlow treats zero returned samples as end of stream. Keep its
            // callback non-blocking while the decoder fills the requested page.
            Volatile.Write(ref pending, offset / source.Channels);
            output.Clear();
            return output.Length;
        }

        Volatile.Write(ref pending, -1);
        return read;
    }

    public void Seek(int offset)
    {
        offset = Math.Clamp(offset, 0, Length);
        Volatile.Write(ref position, offset);
        Volatile.Write(ref pending, -1);
        PositionChanged?.Invoke(this, new PositionChangedEventArgs(offset));
    }

    public void Dispose() => IsDisposed = true;
}
