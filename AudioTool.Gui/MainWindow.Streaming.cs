using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Threading;
using Level5.AudioTool.Core.Cri;

namespace Level5.AudioTool.Gui;

public partial class MainWindow
{
    private CriStreamingPreview? streamingPreview;
    private CancellationTokenSource? streamSeek;
    private CancellationTokenSource? streamOpen;
    private CancellationTokenSource? streamBufferWait;

    private async Task<bool> OpenOriginalStreamAsync(AwbEntryViewModel entry, bool autoPlay)
    {
        StopPlayback();
        ReleaseStreamingPreview();
        using var request = new CancellationTokenSource();
        streamOpen = request;
        try
        {
            CriStreamingPreview? source = await CriStreamingPreview.OpenAsync(_awbPath!, _acbPath,
                entry.Id, _audioRoot, _dataRoot, request.Token);
            if (source is null)
                return false;
            if (request.IsCancellationRequested)
            {
                source.Dispose();
                return true;
            }

            streamingPreview = source;
            _playerSourcePath = null;
            _loopEditorItem = null;
            _previewEntryId = entry.Id;
            WavLoop? loop = null;
            if (source.Loop is { } bounds)
            {
                int start = Math.Clamp(bounds.Start, 0, source.FrameCount - 1);
                loop = new WavLoop { Start = start, End = Math.Clamp(bounds.End, start + 1, source.FrameCount) };
            }
            ApplyWavInfo(new WavInfo
            {
                SampleCount = source.FrameCount,
                SampleRate = source.SampleRate,
                Channels = source.Channels,
                Loop = loop,
                Peaks = source.ReadPeaks()
            });
            UpdateSourceLabel();
            UpdatePlaybackVisuals();
            ObserveStreamWaveform(source);
            ShowStatus("");
            if (autoPlay)
                await StartPlaybackAsync();
            return true;
        }
        catch (HcaKeyUnavailableException exception)
        {
            AppendLog(exception.Message);
            ClearPreview();
            ShowStatus(HcaKeyRequiredMessage());
            return true;
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested)
        {
            return true;
        }
        catch (Exception exception) when (exception is IOException or InvalidDataException or OverflowException or System.ComponentModel.Win32Exception)
        {
            AppendLog(exception.Message);
            return false;
        }
        finally
        {
            if (ReferenceEquals(streamOpen, request))
                streamOpen = null;
        }
    }

    private void ObserveStreamWaveform(CriStreamingPreview source)
    {
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
        timer.Tick += (_, _) =>
        {
            if (streamingPreview != source)
            {
                timer.Stop();
                return;
            }
            LoopTimeline.Peaks = source.ReadPeaks();
            if (source.DecodingComplete)
                timer.Stop();
        };
        timer.Start();
    }

    private async Task PlayStreamingAsync(CriStreamingPreview source, int startSample, bool loops)
    {
        StopPlayback();
        startSample = Math.Clamp(startSample, 0, source.FrameCount - 1);
        int end = loops ? CurrentLoopEnd() : source.FrameCount;
        int? restart = loops ? CurrentLoopStart() : null;
        using var request = new CancellationTokenSource();
        streamSeek = request;
        try
        {
            Task ready = source.PrepareFrameAsync(startSample, request.Token);
            if (!ready.IsCompleted)
                ShowStatus(Local("Seeking…", "Buscando posición…"));
            await ready;
            if (request.IsCancellationRequested || streamingPreview != source)
                return;
            ShowStatus("");
            if (!_soundFlowPlayer.TryPlay(source, startSample, restart, end, out string? error))
            {
                ReportStreamFailure(error);
                return;
            }
            BeginPlayback(startSample, end, loops);
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        catch (Exception exception) when (exception is IOException or InvalidDataException) { ReportStreamFailure(exception.Message); }
        finally
        {
            if (ReferenceEquals(streamSeek, request))
                streamSeek = null;
        }
    }

    private async void ResumeStreamBuffer(CriStreamingPreview source, int frame)
    {
        if (streamBufferWait is not null)
            return;
        using var request = new CancellationTokenSource();
        streamBufferWait = request;
        try
        {
            await source.PrepareFrameAsync(frame, request.Token);
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        catch (Exception exception) when (exception is IOException or InvalidDataException or ObjectDisposedException)
        {
            if (!request.IsCancellationRequested && streamingPreview == source)
                ReportStreamFailure(exception.Message);
        }
        finally
        {
            streamBufferWait = null;
        }
    }

    private void ReportStreamFailure(string? error)
    {
        StopPlayback();
        if (!string.IsNullOrWhiteSpace(error))
            AppendLog(error);
        ShowStatus(Local("Could not play audio. See the log.", "No se pudo reproducir el audio. Consulta el registro."));
    }

    private void ReleaseStreamingPreview()
    {
        streamOpen?.Cancel();
        var source = streamingPreview;
        streamingPreview = null;
        source?.Dispose();
    }
}
