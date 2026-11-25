using System.Net.Sockets;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Client.Core;

public sealed class ForumServerException : Exception
{
    public ForumServerException(string error) : base(error) => Error = error;
    public string Error { get; }
}

public sealed class Command
{
    [JsonProperty("CommandName")]
    public string CommandName { get; init; } = "";

    [JsonProperty("ParametersList")]
    public List<string> ParametersList { get; init; } = [];
}

public sealed class Response
{
    [JsonProperty("Result")]
    public string Result { get; init; } = "";

    [JsonProperty("Data")]
    public JToken? Data { get; init; }

    [JsonProperty("Error")]
    public string? Error { get; init; }

    public T DataAs<T>() where T : class => Data?.ToObject<T>() ?? throw new InvalidDataException("The server returned an invalid response payload.");
}

public sealed class Forum
{
    [JsonProperty("id")] public string Id { get; init; } = "";
    [JsonProperty("name")] public string Name { get; init; } = "";
    [JsonProperty("description")] public string Description { get; init; } = "";
    [JsonProperty("creator")] public string Creator { get; init; } = "";
    [JsonProperty("createdAt")] public DateTimeOffset CreatedAt { get; init; }
    [JsonProperty("lastMessageAt")] public DateTimeOffset? LastMessageAt { get; init; }
    [JsonProperty("messageCount")] public long MessageCount { get; init; }
    public override string ToString() => $"{Name} ({MessageCount} messages)";
}

public sealed class ForumMessage
{
    [JsonProperty("id")] public string Id { get; init; } = "";
    [JsonProperty("forumId")] public string ForumId { get; init; } = "";
    [JsonProperty("author")] public string Author { get; init; } = "";
    [JsonProperty("body")] public string Body { get; init; } = "";
    [JsonProperty("createdAt")] public DateTimeOffset CreatedAt { get; init; }
}

public sealed class FeedData { [JsonProperty("forums")] public List<Forum> Forums { get; init; } = []; }
public sealed class CreateForumData { [JsonProperty("forum")] public Forum Forum { get; init; } = new(); }
public sealed class HistoryData
{
    [JsonProperty("forum")] public Forum Forum { get; init; } = new();
    [JsonProperty("messages")] public List<ForumMessage> Messages { get; init; } = [];
    [JsonProperty("subscribed")] public bool Subscribed { get; init; }
}
public sealed class LiveEventData { [JsonProperty("event")] public string Event { get; init; } = ""; [JsonProperty("message")] public ForumMessage? Message { get; init; } }

/// <summary>Asynchronous, newline-framed TCP client. Only one command is in flight while push events remain immediate.</summary>
public sealed class ChatClient : IDisposable
{
    private readonly SemaphoreSlim _commandLock = new(1, 1);
    private TcpClient? _tcp;
    private StreamWriter? _writer;
    private CancellationTokenSource? _readCancellation;
    private TaskCompletionSource<Response>? _pending;
    private bool _disposed;

    public bool IsConnected => _tcp?.Connected == true && _writer is not null;
    public event Action<LiveEventData>? EventReceived;
    public event Action<string>? ProtocolWarning;
    public event Action? Disconnected;

    public async Task ConnectAsync(string host, int port, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(host)) throw new ArgumentException("Enter a server address.", nameof(host));
        Disconnect();
        _tcp = new TcpClient();
        try
        {
            await _tcp.ConnectAsync(host.Trim(), port, cancellationToken);
            NetworkStream stream = _tcp.GetStream();
            _writer = new StreamWriter(stream, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false), 1024, leaveOpen: true) { AutoFlush = true, NewLine = "\n" };
            _readCancellation = new CancellationTokenSource();
            _ = ReadLoopAsync(_tcp, new StreamReader(stream, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false), detectEncodingFromByteOrderMarks: false, bufferSize: 1024, leaveOpen: true), _readCancellation.Token);
        }
        catch
        {
            Disconnect();
            throw;
        }
    }

    public async Task<Response> CallAsync(string commandName, params string[] parameters)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        await _commandLock.WaitAsync();
        try
        {
            if (_writer is null) throw new IOException("Not connected to the server.");
            _pending = new TaskCompletionSource<Response>(TaskCreationOptions.RunContinuationsAsynchronously);
            string line = JsonConvert.SerializeObject(new Command { CommandName = commandName, ParametersList = parameters.ToList() });
            try
            {
                await _writer.WriteLineAsync(line);
                Response response = await _pending.Task.WaitAsync(TimeSpan.FromSeconds(20));
                if (!string.Equals(response.Result, "ok", StringComparison.OrdinalIgnoreCase))
                    throw new ForumServerException(response.Error ?? "server_error");
                return response;
            }
            finally
            {
                _pending = null;
            }
        }
        finally
        {
            _commandLock.Release();
        }
    }

    private async Task ReadLoopAsync(TcpClient connection, StreamReader reader, CancellationToken cancellationToken)
    {
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                string? line = await reader.ReadLineAsync(cancellationToken);
                if (line is null) break;
                Response? response = JsonConvert.DeserializeObject<Response>(line);
                if (response is null || string.IsNullOrWhiteSpace(response.Result))
                {
                    ProtocolWarning?.Invoke("The server sent an invalid response.");
                    continue;
                }
                if (string.Equals(response.Result, "event", StringComparison.OrdinalIgnoreCase))
                {
                    LiveEventData? liveEvent = response.Data?.ToObject<LiveEventData>();
                    if (liveEvent is not null) EventReceived?.Invoke(liveEvent);
                    continue;
                }
                _pending?.TrySetResult(response);
            }
        }
        catch (OperationCanceledException) { }
        catch (IOException) { }
        catch (SocketException) { }
        catch (JsonException) { ProtocolWarning?.Invoke("The server sent malformed JSON."); }
        finally
        {
            if (ReferenceEquals(_tcp, connection))
            {
                _pending?.TrySetException(new IOException("The connection to the server was lost."));
                _writer?.Dispose();
                _writer = null;
                _tcp?.Dispose();
                _tcp = null;
                if (!_disposed) Disconnected?.Invoke();
            }
        }
    }

    public void Disconnect()
    {
        _pending?.TrySetException(new IOException("The connection was closed."));
        _readCancellation?.Cancel();
        _readCancellation?.Dispose();
        _readCancellation = null;
        _writer?.Dispose();
        _writer = null;
        _tcp?.Dispose();
        _tcp = null;
    }

    public void Dispose()
    {
        _disposed = true;
        Disconnect();
        _commandLock.Dispose();
    }
}
