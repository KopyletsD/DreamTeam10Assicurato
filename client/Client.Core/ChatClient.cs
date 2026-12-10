using System.Net.Sockets;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Client.Core;

// These two classes deliberately mirror the original socket-client exercise.
public sealed class Command
{
    public string CommandName { get; set; } = "";
    public List<string> ParametersList { get; set; } = new List<string>();
}

public sealed class Response
{
    public string Result { get; set; } = "";
    public JToken? Data { get; set; }
    public string? Error { get; set; }

    public T DataAs<T>() where T : class =>
        Data?.ToObject<T>() ?? throw new InvalidDataException("The server returned an invalid response payload.");
}

public sealed class ForumServerException : Exception
{
    public ForumServerException(string error) : base(error) => Error = error;
    public string Error { get; }
}

public sealed class Forum
{
    [JsonProperty("id")] public string Id { get; set; } = "";
    [JsonProperty("name")] public string Name { get; set; } = "";
    [JsonProperty("description")] public string Description { get; set; } = "";
    [JsonProperty("creator")] public string Creator { get; set; } = "";
    [JsonProperty("createdAt")] public DateTimeOffset CreatedAt { get; set; }
    [JsonProperty("lastMessageAt")] public DateTimeOffset? LastMessageAt { get; set; }
    [JsonProperty("messageCount")] public long MessageCount { get; set; }
}

public sealed class ForumMessage
{
    [JsonProperty("id")] public string Id { get; set; } = "";
    [JsonProperty("forumId")] public string ForumId { get; set; } = "";
    [JsonProperty("author")] public string Author { get; set; } = "";
    [JsonProperty("body")] public string Body { get; set; } = "";
    [JsonProperty("createdAt")] public DateTimeOffset CreatedAt { get; set; }
}

public sealed class FeedData { [JsonProperty("forums")] public List<Forum> Forums { get; set; } = new List<Forum>(); }
public sealed class CreateForumData { [JsonProperty("forum")] public Forum Forum { get; set; } = new Forum(); }
public sealed class HistoryData
{
    [JsonProperty("forum")] public Forum Forum { get; set; } = new Forum();
    [JsonProperty("messages")] public List<ForumMessage> Messages { get; set; } = new List<ForumMessage>();
    [JsonProperty("subscribed")] public bool Subscribed { get; set; }
}
public sealed class LiveEventData
{
    [JsonProperty("event")] public string Event { get; set; } = "";
    [JsonProperty("message")] public ForumMessage? Message { get; set; }
}

/// <summary>
/// Small Socket client modeled on the reference client.
/// It is asynchronous only so a WinForms click handler never blocks the UI thread.
/// </summary>
public sealed class ChatClient : IDisposable
{
    private static readonly Encoding Utf8 = new UTF8Encoding(false);
    private readonly SemaphoreSlim _commandLock = new SemaphoreSlim(1, 1);
    private Socket? _socket;
    private CancellationTokenSource? _receiveCancellation;
    private TaskCompletionSource<Response>? _waitingResponse;
    private bool _disposed;

    public bool IsConnected => _socket?.Connected == true;
    public event Action<LiveEventData>? EventReceived;
    public event Action<string>? ProtocolWarning;
    public event Action? Disconnected;

    public async Task ConnectAsync(string host, int port, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(host))
            throw new ArgumentException("Enter a server address.", nameof(host));

        Disconnect();
        Socket socket = new Socket(SocketType.Stream, ProtocolType.Tcp);
        try
        {
            await socket.ConnectAsync(host.Trim(), port, cancellationToken);
            _socket = socket;
            _receiveCancellation = new CancellationTokenSource();
            _ = ReceiveLoopAsync(socket, _receiveCancellation.Token);
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }

    public async Task<Response> CallAsync(string commandName, params string[] parameters)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        await _commandLock.WaitAsync();
        try
        {
            if (_socket is null)
                throw new IOException("Not connected to the server.");

            _waitingResponse = new TaskCompletionSource<Response>(TaskCreationOptions.RunContinuationsAsynchronously);
            Command command = new Command
            {
                CommandName = commandName,
                ParametersList = parameters.ToList()
            };

            // Same JSON + newline frame as the reference client, but UTF-8 and fully sent.
            await SendLineAsync(JsonConvert.SerializeObject(command) + "\n");
            Response response = await _waitingResponse.Task.WaitAsync(TimeSpan.FromSeconds(20));
            if (!string.Equals(response.Result, "ok", StringComparison.OrdinalIgnoreCase))
                throw new ForumServerException(response.Error ?? "server_error");
            return response;
        }
        finally
        {
            _waitingResponse = null;
            _commandLock.Release();
        }
    }

    private async Task SendLineAsync(string line)
    {
        Socket socket = _socket ?? throw new IOException("Not connected to the server.");
        byte[] bytes = Utf8.GetBytes(line);
        int sent = 0;
        while (sent < bytes.Length)
        {
            int written = await socket.SendAsync(bytes.AsMemory(sent), SocketFlags.None);
            if (written == 0)
                throw new IOException("The connection to the server was closed.");
            sent += written;
        }
    }

    private async Task ReceiveLoopAsync(Socket socket, CancellationToken cancellationToken)
    {
        byte[] bytes = new byte[1024];
        char[] chars = new char[2048];
        Decoder decoder = Utf8.GetDecoder();
        StringBuilder data = new StringBuilder();
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                int received = await socket.ReceiveAsync(bytes, SocketFlags.None, cancellationToken);
                if (received == 0)
                    break;

                int charCount = decoder.GetChars(bytes, 0, received, chars, 0);
                data.Append(chars, 0, charCount);
                int newline;
                while ((newline = data.ToString().IndexOf('\n')) >= 0)
                {
                    string line = data.ToString(0, newline).TrimEnd('\r');
                    data.Remove(0, newline + 1);
                    if (line.Length > 0)
                        HandleResponse(line);
                }
            }
        }
        catch (OperationCanceledException) { }
        catch (SocketException) { }
        catch (IOException) { }
        finally
        {
            if (ReferenceEquals(_socket, socket))
            {
                _waitingResponse?.TrySetException(new IOException("The connection to the server was lost."));
                _socket = null;
                socket.Dispose();
                if (!_disposed)
                    Disconnected?.Invoke();
            }
        }
    }

    private void HandleResponse(string json)
    {
        try
        {
            Response? response = JsonConvert.DeserializeObject<Response>(json);
            if (response is null || string.IsNullOrWhiteSpace(response.Result))
            {
                ProtocolWarning?.Invoke("The server sent an invalid response.");
                return;
            }
            if (string.Equals(response.Result, "event", StringComparison.OrdinalIgnoreCase))
            {
                LiveEventData? liveEvent = response.Data?.ToObject<LiveEventData>();
                if (liveEvent is not null)
                    EventReceived?.Invoke(liveEvent);
                return;
            }
            _waitingResponse?.TrySetResult(response);
        }
        catch (JsonException)
        {
            ProtocolWarning?.Invoke("The server sent malformed JSON.");
        }
    }

    public void Disconnect()
    {
        _waitingResponse?.TrySetException(new IOException("The connection was closed."));
        _receiveCancellation?.Cancel();
        _receiveCancellation?.Dispose();
        _receiveCancellation = null;
        Socket? socket = _socket;
        _socket = null;
        socket?.Dispose();
    }

    public void Dispose()
    {
        _disposed = true;
        Disconnect();
        _commandLock.Dispose();
    }
}
