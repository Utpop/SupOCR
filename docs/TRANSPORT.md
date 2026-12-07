# Transport behaviour

The MCP server speaks newline-delimited JSON-RPC over stdin and stdout. A host can send a
frame that is not JSON, JSON that is not a request, a very large frame, or nothing at all.
Each of those has a correct answer and none of them may kill the session.

## Measured with `tools/probe_protocol.py`

Every read in that probe has a timeout, because a server that stops answering is exactly the
failure under test; waiting forever would hide it.

| Input | Answer | Exit |
|---|---|---|
| `this is not json` | `-32700 parse error` | — |
| `[1,2,3]` | `-32600 batch requests are not supported` | — |
| unknown method | `-32601 unknown method` | — |
| blank lines | no reply (notifications are not answered) | — |
| 2 MB single frame | answered normally | — |
| `tools/list` after all of the above | 15 tools | — |
| stdin closed | — | 0 |

## What was wrong

`JsonRpcChannel.ReadAsync` built a `-32700` frame for an unparsable line and returned it, but
the loop in `Program.cs` only looked at `method`:

```csharp
var method = frame["method"]?.GetValue<string>();
if (method is null) continue;   // a ready-made error frame silently dropped
```

So the server answered nothing at all. A host that sent one malformed frame got silence,
which is indistinguishable from a hung server, and the JSON-RPC specification names a code
for exactly this case.

The reader now returns the error frame and marks it (`IsProtocolError`), and the loop writes
it out. The two error codes are also separated: `-32700` for a line that is not JSON,
`-32600` for JSON that is not a request object — a batch array gets the second with a message
naming the limitation, rather than a misleading "parse error".

`JsonRpcChannelTests` pins each case, including that reading continues after a bad frame:
one rejected line must not consume the rest of the stream.

## Bytes that are not valid UTF-8

`StreamReader` replaces undecodable bytes with U+FFFD instead of throwing, so a corrupt frame
arrives as a valid-looking one with invented characters inside. A frame containing the
replacement character is now answered with `-32700` and the reason, because what would be
acted on is not what the sender sent.

```
invalid UTF-8 in a string      ERROR -32700: parse error: the frame contains bytes that are not valid UTF-8
raw invalid bytes as a frame   ERROR -32700: parse error: a frame must be a single JSON object
tools/list after invalid bytes OK (15 tools)
```

Valid UTF-8 Chinese text passes through untouched, which the encoding test asserts separately
so the guard cannot quietly start rejecting legitimate content.
