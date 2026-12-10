# Desktop client: exact operation guide

This guide explains the restored client implementation in `client/Client.Core/ChatClient.cs` and the WinForms calls that use it.

## 1. What stayed the same as the old sample

The protocol still has the same three essential ideas as the original `SynchronousSocketClient`:

```csharp
Command command = new Command();
command.CommandName = "Login";
command.ParametersList = new List<string> { "Palla1" };

string json = JsonConvert.SerializeObject(command) + "\n";
byte[] bytes = Encoding.UTF8.GetBytes(json);
socket.Send(bytes);

// receive bytes until '\n'
Response response = JsonConvert.DeserializeObject<Response>(line);
```

The class names and JSON property names are intentionally unchanged: `CommandName`, `ParametersList`, and `Result`. This means the C# client and Python server continue to understand exactly the same wire format.

## 2. Why it is not literally synchronous

The original sample calls `sender.Connect`, `sender.Send`, and `sender.Receive` directly. Doing that inside a WinForms button handler would freeze the window while DNS, TCP connection setup, or the server is slow. The current client keeps the sample's sequence but runs socket operations with `Task`/`await`:

1. `ConnectAsync` creates a `Socket(SocketType.Stream, ProtocolType.Tcp)`.
2. It asynchronously connects to the host and port typed in the form.
3. It starts one background receive loop.
4. A button calls `CallAsync`, which waits for the command lock so commands cannot interleave.
5. `CallAsync` creates a `Command`, serializes it with Newtonsoft.Json, appends one LF, and sends every byte.
6. The receive loop reads bytes and completes the waiting command when its response line arrives.

The UI thread is therefore free to repaint and accept input throughout the operation.

## 3. The `Command` class

```csharp
public sealed class Command
{
    public string CommandName { get; set; } = "";
    public List<string> ParametersList { get; set; } = new List<string>();
}
```

Every parameter is a string because the server protocol defines `ParametersList` as a list of strings. For example, the GUI sends:

```json
{"CommandName":"CreateForum","ParametersList":["music","Talk about music"]}
```

There is no C#-specific binary serialization. The exact UTF-8 JSON text is sent over the TCP socket, followed by `\n`.

## 4. Connecting

`MainForm` reads the host and port controls and calls:

```csharp
await _client.ConnectAsync(_host.Text, (int)_port.Value);
await _client.CallAsync("Login", _username.Text.Trim());
```

The server accepts the connection but requires `Login` before forum commands. A successful response is:

```json
{"Result":"ok","Data":{"username":"Palla1"}}
```

The default form values are `localhost` and `5000`. For a Codespaces server, the WinForms client must use a raw TCP tunnel, not the browser URL:

```powershell
gh auth login
gh codespace ports forward 5000:5000 -c <codespace-name>
```

The form then uses host `127.0.0.1` and port `5000`.

## 5. Sending a command

`CallAsync("CreateForum", "music", "Talk about music")` builds a command and calls `SendAsync`.

`SendAsync` converts the complete JSON line to UTF-8 and loops over `Socket.SendAsync` until all bytes have been written. A TCP send is allowed to write fewer bytes than requested, so one call to `SendAsync` cannot be assumed to send the whole JSON frame.

Only one command is in flight. This is important because the protocol has no request ID. The response belongs to the command currently waiting in `_waitingResponse`.

## 6. Receiving a response correctly

TCP is a byte stream, not a message queue. One `ReceiveAsync` can return half of a JSON document, exactly one JSON line, or several JSON lines at once.

The receive loop therefore keeps `bufferedBytes` between reads. It appends each received byte, searches for LF, extracts the bytes before LF as one JSON document, removes that frame, and repeats while another LF is present.

This is the equivalent of the sample's receive loop, but it also preserves extra bytes after the first newline instead of discarding them. UTF-8 is used because forum messages may contain accents, emoji, or other non-ASCII characters.

## 7. Responses and errors

The basic response remains:

```csharp
public sealed class Response
{
    public string Result { get; set; } = "";
    public JToken? Data { get; set; }
    public string? Error { get; set; }
}
```

`Result` is always present. Successful commands use `Result = "ok"`; failures use `Result = "error"` and an `Error` code. `Data` is an additive payload needed by the GUI, while a minimal old client can still read `Result` only.

`CallAsync` turns an error response into `ForumServerException`. The form catches it and displays a readable status instead of crashing.

## 8. Commands used by the GUI

| UI action | Command call | Purpose |
| --- | --- | --- |
| Connect | `Login(username)` | Establishes the demo identity. |
| Refresh popular feed | `ListMostCommentedForums("20")` | Loads forums ordered by message count. |
| Refresh recent feed | `ListRecentlyCommentedForums("20")` | Loads forums ordered by latest message. |
| Create forum | `CreateForum(name, description)` | Creates a forum and automatically subscribes its creator. |
| Open forum | `GetForumHistory(forumId, "100")` | Loads forum metadata, messages, and subscription state. |
| Subscribe | `SubscribeForum(forumId)` | Enables posting for the current user. |
| Post message | `PublishMessage(forumId, body)` | Stores and publishes a message. |
| Keep alive | `Ping()` | Detects a lost connection every 30 seconds. |

## 9. Live messages

The server may send this without the client asking for a command response:

```json
{"Result":"event","Data":{"event":"message","message":{"id":"...","forumId":"...","author":"alice","body":"Hello","createdAt":"..."}}}
```

The receive loop recognizes `Result == "event"` and raises `EventReceived`. It does not complete `_waitingResponse`, because this is a push event rather than the answer to the current command. `MainForm` marshals the event back to the UI thread, adds the message to the open forum, and refreshes the feeds.

The desktop client does not connect to MQTT. MQTT is an internal server transport; keeping it server-side avoids exposing broker credentials and topic permissions to every desktop installation.

## 10. Disconnects and shutdown

When the server closes the socket, `ReceiveAsync` returns zero. Socket and I/O exceptions are caught, the pending command receives an exception, and `Disconnected` is raised. The form disables posting and shows a reconnect message.

When the user closes the form, `Dispose` cancels the receive loop, fails any pending command, disposes the socket, and releases the command semaphore.

## 11. Build and run

From a Windows machine with .NET 8 SDK:

```powershell
dotnet clean .\client\Client.WinForms\Client.Winforms.csproj
dotnet run --project .\client\Client.WinForms\Client.Winforms.csproj
```

The server must be running first. With Docker Compose:

```bash
docker compose up --build
```

For a local server, use host `localhost`, port `5000`. For Codespaces, run the `gh codespace ports forward` tunnel and use `127.0.0.1:5000`.

## 12. Known limitation

The protocol permits only one normal command response to be outstanding per connection because responses do not contain request IDs. The command semaphore enforces that rule. Live events are safe because they are explicitly marked with `Result = "event"` and are handled separately.
