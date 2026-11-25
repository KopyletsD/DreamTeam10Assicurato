# TCP JSON command protocol (stage 2)

The transport is a long-lived TCP connection. Every frame is UTF-8 encoded JSON followed by exactly one LF (`\n`). JSON values must not contain a literal LF; standard JSON escaping (`\\n`) is fine. The server rejects frames over 64 KiB and malformed JSON with a JSON error response, without crashing.

This retains the supplied client's shape:

```csharp
public sealed class Command {
    public string CommandName { get; set; }
    public List<string> ParametersList { get; set; }
}
public sealed class Response {
    public string Result { get; set; }
    public object? Data { get; set; } // additive, backwards-compatible payload
    public string? Error { get; set; }
}
```

`Result` is always present. `Data` and `Error` are additive fields so a client that only reads `Result` remains valid. The GUI serializes with Newtonsoft.Json and permits only one outstanding command per connection, which makes an untagged, push-capable stream unambiguous.

## Commands

All parameters are strings in `ParametersList`, in the stated order. Commands other than `Login` and `Ping` require a successful `Login` on that connection.

| Command | Parameters | Successful response `Data` | Errors |
| --- | --- | --- | --- |
| `Login` | `username` (1–40 chars: letters, digits, `_`, `-`) | `{ "username": "alice" }` | `invalid_username`, `already_logged_in` |
| `Ping` | none | `{ "serverTime": "2026-...Z" }` | — |
| `ListMostCommentedForums` | optional `limit` (1–100; default 20) | `{ "forums": [Forum...] }` | `invalid_limit` |
| `ListRecentlyCommentedForums` | optional `limit` (1–100; default 20) | `{ "forums": [Forum...] }` | `invalid_limit` |
| `CreateForum` | `name` (1–80 chars), `description` (0–300 chars) | `{ "forum": Forum }` | `invalid_forum_name`, `forum_name_exists`, `invalid_description` |
| `SubscribeForum` | `forumId` UUID | `{ "forumId": "...", "subscribed": true }` | `forum_not_found`, `invalid_forum_id` |
| `PublishMessage` | `forumId` UUID, `body` (1–4000 chars) | `{ "message": Message }` | `not_subscribed`, `forum_not_found`, `invalid_message`, `broker_unavailable_message_saved` |
| `GetForumHistory` | `forumId` UUID, optional `limit` (1–200; default 100) | `{ "forum": Forum, "messages": [Message...], "subscribed": true|false }` | `forum_not_found`, `invalid_forum_id`, `invalid_limit` |

For each normal command success, the full response is `{ "Result": "ok", "Data": ... }`. For example:

```json
{"CommandName":"PublishMessage","ParametersList":["665a31f2-0f8f-45e6-bf4b-a5c9d8ce898b","Hello, mondo 👋"]}
{"Result":"ok","Data":{"message":{"id":"...","forumId":"665a31f2-0f8f-45e6-bf4b-a5c9d8ce898b","author":"alice","body":"Hello, mondo 👋","createdAt":"2026-11-25T10:00:00+00:00"}}}
```

For failures, the format is `{ "Result": "error", "Error": "machine_readable_reason" }`. The GUI maps known reasons to clear messages and shows the server text for unknown errors.

If MQTT is temporarily unreachable after PostgreSQL has committed a message, `PublishMessage` returns `broker_unavailable_message_saved`. The message is safely stored and delivered to local subscribers; clients should inform the user that cross-server live delivery is delayed.

`Forum` has `id`, `name`, `description`, `creator`, `createdAt`, `lastMessageAt` (nullable), and `messageCount`. `Message` has `id`, `forumId`, `author`, `body`, and `createdAt`. Times are ISO 8601 UTC strings.

## Server push event

The server may send a live response between command responses:

```json
{"Result":"event","Data":{"event":"message","message":{"id":"...","forumId":"...","author":"alice","body":"Hello","createdAt":"2026-11-25T10:00:00+00:00"}}}
```

It sends this only to connections whose logged-in user is subscribed to the forum. The GUI updates an open forum immediately and refreshes its feed. It treats unknown event names as safely ignorable.
