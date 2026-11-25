using System.Net.Sockets;

namespace Client.Core;

public sealed class ChatClient : IDisposable
{
    TcpClient? _tcp;
    StreamWriter? _writer;
    readonly SemaphoreSlim _writeLock = new(1, 1);

    public event Action<string>? LineReceived;
    public event Action? Disconnected;

    public async Task ConnectAsync(string host, int port)
    {
        _tcp?.Dispose();
        _tcp = new TcpClient();
        await _tcp.ConnectAsync(host, port);

        var stream = _tcp.GetStream();
        _writer = new StreamWriter(stream) { AutoFlush = true };
        _ = ReadLoopAsync(new StreamReader(stream));
    }

    // One writer at a time, so concurrent sends never interleave on the stream
    public async Task SendAsync(string line)
    {
        if (_writer is null) return;
        await _writeLock.WaitAsync();
        try { await _writer.WriteLineAsync(line); }
        finally { _writeLock.Release(); }
    }

    async Task ReadLoopAsync(StreamReader reader)
    {
        try
        {
            string? line;
            while ((line = await reader.ReadLineAsync()) != null)
                LineReceived?.Invoke(line);
        }
        catch (IOException) { }
        catch (ObjectDisposedException) { }
        Disconnected?.Invoke();
    }

    public void Dispose() => _tcp?.Dispose();
}