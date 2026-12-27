using System;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Level5.AudioTool.Gui;

internal sealed class BankActivationRelay : IDisposable
{
    private static readonly TimeSpan ForwardTimeout = TimeSpan.FromSeconds(5);
    private readonly string pipeName;
    private readonly Mutex mutex;
    private readonly CancellationTokenSource shutdown = new();
    private Task listener = Task.CompletedTask;
    private bool ownsMutex;

    internal BankActivationRelay(string dataRoot)
    {
        if (OperatingSystem.IsWindows())
            dataRoot = dataRoot.ToUpperInvariant();
        byte[] identity = Encoding.UTF8.GetBytes(Environment.UserName + "\n" + dataRoot);
        string channel = "com.bobi.lat." + Convert.ToHexString(SHA256.HashData(identity).AsSpan(0, 16));
        mutex = new Mutex(false, channel);
        // Unix socket paths are short, and the launcher and desktop may have different TMPDIR values.
        pipeName = OperatingSystem.IsWindows() ? channel : Path.Combine("/tmp", channel);
    }

    internal bool TryAcquire()
    {
        try
        {
            ownsMutex = mutex.WaitOne(0);
        }
        catch (AbandonedMutexException)
        {
            ownsMutex = true;
        }

        return ownsMutex;
    }

    internal bool Forward(string? path) => ForwardAsync(path).GetAwaiter().GetResult();

    private async Task<bool> ForwardAsync(string? path)
    {
        using var timeout = new CancellationTokenSource(ForwardTimeout);
        try
        {
            using var pipe = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut,
                PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            await pipe.ConnectAsync(timeout.Token).ConfigureAwait(false);
            byte[] request = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(path) + "\n");
            await pipe.WriteAsync(request, timeout.Token).ConfigureAwait(false);
            byte[] reply = new byte[1];
            return await pipe.ReadAsync(reply, timeout.Token).ConfigureAwait(false) == 1 && reply[0] == 1;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or OperationCanceledException)
        {
            Trace.TraceWarning("Could not forward Lilac activation: {0}", exception.Message);
            return false;
        }
    }

    internal void Listen(Action<string?> activate) => listener = ListenAsync(activate, shutdown.Token);

    private async Task ListenAsync(Action<string?> activate, CancellationToken token)
    {
        try
        {
            using var pipe = new NamedPipeServerStream(pipeName, PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
                PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            while (!token.IsCancellationRequested)
            {
                await pipe.WaitForConnectionAsync(token).ConfigureAwait(false);
                try
                {
                    using var requestTimeout = CancellationTokenSource.CreateLinkedTokenSource(token);
                    requestTimeout.CancelAfter(ForwardTimeout);
                    using var reader = new StreamReader(pipe, Encoding.UTF8, leaveOpen: true);
                    if (await reader.ReadLineAsync(requestTimeout.Token).ConfigureAwait(false) is { } request)
                    {
                        activate(JsonSerializer.Deserialize<string>(request));
                        await pipe.WriteAsync(new byte[] { 1 }, requestTimeout.Token).ConfigureAwait(false);
                    }
                }
                catch (Exception exception) when (exception is IOException or JsonException or OperationCanceledException)
                {
                    // A client may have closed before sending its request or reading the reply.
                }
                finally
                {
                    pipe.Disconnect();
                }
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Trace.TraceError("Could not listen for Lilac activation: {0}", exception.Message);
        }
    }

    public void Dispose()
    {
        shutdown.Cancel();
        try
        {
            listener.GetAwaiter().GetResult();
        }
        finally
        {
            if (ownsMutex)
                mutex.ReleaseMutex();
            mutex.Dispose();
            shutdown.Dispose();
        }
    }
}
