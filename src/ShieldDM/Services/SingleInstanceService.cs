using System.Collections.Concurrent;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;

namespace ShieldDM.Services;

/// <summary>
/// Enforces single-instance execution via Named Mutex and forwards CLI arguments
/// (URLs, magnet links, .torrent paths) to the running instance via Named Pipe.
/// Buffers early IPC messages arriving during Avalonia startup until a handler is attached.
/// </summary>
public sealed class SingleInstanceService : IDisposable
{
    private const string MutexName = @"Local\ShieldDM_SingleInstance_Mutex";
    private const string PipeName = "ShieldDM_IPC_Pipe";

    private readonly ConcurrentQueue<string[]> _pendingArgs = new();
    private readonly object _handlerSync = new();
    private Action<string[]>? _handler;
    private Mutex? _mutex;
    private CancellationTokenSource? _cts;
    private bool _ownsMutex;

    public void SetHandler(Action<string[]> handler)
    {
        lock (_handlerSync)
        {
            while (_pendingArgs.TryDequeue(out var queued))
            {
                handler(queued);
            }
            _handler = handler;
        }
    }

    public bool TryAcquireOrForward(string[] args)
    {
        bool createdNew;
        try
        {
            _mutex = new Mutex(initiallyOwned: true, MutexName, out createdNew);
            _ownsMutex = createdNew;
        }
        catch (AbandonedMutexException ex)
        {
            // Previous primary instance crashed without releasing; we now own the mutex.
            _mutex = ex.Mutex;
            createdNew = true;
            _ownsMutex = true;
        }

        if (createdNew)
        {
            StartPipeServer();
            return true;
        }

        // Another instance is already running -> forward args and exit
        try
        {
            using var client = new NamedPipeClientStream(".", PipeName, PipeDirection.Out);
            client.Connect(1500);
            string payload = JsonSerializer.Serialize(args);
            byte[] bytes = Encoding.UTF8.GetBytes(payload);
            client.Write(bytes, 0, bytes.Length);
            client.Flush();
        }
        catch
        {
            // Ignore if primary instance is closing
        }

        return false;
    }

    private void StartPipeServer()
    {
        _cts = new CancellationTokenSource();
        var token = _cts.Token;

        Task.Run(async () =>
        {
            while (!token.IsCancellationRequested)
            {
                try
                {
                    await using var server = new NamedPipeServerStream(
                        PipeName,
                        PipeDirection.In,
                        1,
                        PipeTransmissionMode.Byte,
                        PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);

                    await server.WaitForConnectionAsync(token);

                    const int maxIpcBytes = 4 * 1024 * 1024;
                    using var ms = new MemoryStream();
                    byte[] buf = new byte[8192];
                    int totalRead = 0;
                    int read;
                    while ((read = await server.ReadAsync(buf, token)) > 0)
                    {
                        totalRead += read;
                        if (totalRead > maxIpcBytes)
                            throw new InvalidDataException("IPC payload exceeded 4 MB limit.");
                        ms.Write(buf, 0, read);
                    }
                    string json = Encoding.UTF8.GetString(ms.ToArray());

                    if (!string.IsNullOrWhiteSpace(json))
                    {
                        var args = JsonSerializer.Deserialize<string[]>(json);
                        if (args is not null)
                        {
                            Action<string[]>? handler;
                            lock (_handlerSync)
                            {
                                handler = _handler;
                                if (handler is null)
                                    _pendingArgs.Enqueue(args);
                            }
                            handler?.Invoke(args);
                        }
                    }
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch
                {
                    await Task.Delay(250, token);
                }
            }
        }, token);
    }

    public void Dispose()
    {
        _cts?.Cancel();
        _cts?.Dispose();
        if (_ownsMutex && _mutex is not null)
        {
            try { _mutex.ReleaseMutex(); } catch { }
        }
        _mutex?.Dispose();
    }
}
