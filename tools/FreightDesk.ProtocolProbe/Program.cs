using System.Net.WebSockets;
using System.Text;

// v0/v1 test client (successor of test-client.js, plan §2.4).
//   FreightDesk.ProtocolProbe [--url ws://localhost:24444] [--origin https://freightdesk.online] [--wait ms] [frame ...]
// Each frame argument is sent as one text frame (exactly what FDO's socket.send([...]) produces).
// With no frames, lines are read from stdin. Replies are printed as they arrive.
var url = "ws://localhost:24444/";
string? origin = "https://freightdesk.online";
var waitMs = 1500;
var frames = new List<string>();
for (var i = 0; i < args.Length; i++)
{
    switch (args[i])
    {
        case "--url": url = args[++i]; break;
        case "--origin": origin = args[++i] is "none" ? null : args[i]; break;
        case "--wait": waitMs = int.Parse(args[++i], System.Globalization.CultureInfo.InvariantCulture); break;
        default: frames.Add(args[i]); break;
    }
}

using var ws = new ClientWebSocket();
if (origin is not null) ws.Options.SetRequestHeader("Origin", origin);
await ws.ConnectAsync(new Uri(url), CancellationToken.None);
Console.Error.WriteLine($"connected to {url}");

var reader = Task.Run(async () =>
{
    var buffer = new byte[65536];
    while (ws.State == WebSocketState.Open)
    {
        var sb = new StringBuilder();
        WebSocketReceiveResult r;
        try
        {
            do
            {
                r = await ws.ReceiveAsync(buffer, CancellationToken.None);
                if (r.MessageType == WebSocketMessageType.Close) return;
                sb.Append(Encoding.UTF8.GetString(buffer, 0, r.Count));
            } while (!r.EndOfMessage);
        }
        catch (WebSocketException) { return; }
        Console.WriteLine($"<< {sb}");
    }
});

async Task Send(string text)
{
    Console.WriteLine($">> {text}");
    await ws.SendAsync(Encoding.UTF8.GetBytes(text), WebSocketMessageType.Text, true, CancellationToken.None);
}

if (frames.Count > 0)
{
    foreach (var f in frames) await Send(f);
}
else
{
    string? line;
    while ((line = Console.ReadLine()) is not null) await Send(line);
}

await Task.Delay(waitMs);
await ws.CloseAsync(WebSocketCloseStatus.NormalClosure, null, CancellationToken.None);
await reader;
