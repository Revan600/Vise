using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json.Nodes;

namespace Vise.Integration.Tests.TestTask;

/// <summary>
/// A chat-completions endpoint that answers with recorded replies in order (the last one ever after), after an optional
/// delay, and keeps every request. A reply made by <see cref="Error"/> answers with that HTTP status.
/// </summary>
public sealed class ScriptedModelServer : IDisposable
{
    private readonly HttpListener listener;
    private readonly IReadOnlyList<JsonObject> replies;
    private readonly List<string> requests = [];
    private readonly Task serving;
    private readonly TimeSpan delay;
    private readonly CancellationTokenSource stopping = new();

    public ScriptedModelServer(IReadOnlyList<JsonObject> replies, TimeSpan delay = default)
    {
        this.replies = replies;
        this.delay = delay;
        (listener, Url) = StartListener();
        serving = Task.Run(ServeAsync);
    }

    // Bind 127.0.0.1 (matching FreePort's IPv4 loopback) and retry if another process grabs the ephemeral port first.
    private static (HttpListener Listener, string Url) StartListener()
    {
        for (var attempt = 0; ; attempt++)
        {
            var port = FreePort();
            var candidate = new HttpListener();
            candidate.Prefixes.Add($"http://127.0.0.1:{port}/");
            try
            {
                candidate.Start();
                return (candidate, $"http://127.0.0.1:{port}/v1/chat/completions");
            }
            catch (HttpListenerException) when (attempt < 10)
            {
                CloseQuietly(candidate);
            }
        }
    }

    public string Url { get; }

    public IReadOnlyList<string> Requests
    {
        get
        {
            lock (requests)
            {
                return [.. requests];
            }
        }
    }

    public static JsonObject ToolCall(string id, string tool, JsonObject input) => Reply(
        new JsonObject
        {
            ["role"] = "assistant",
            ["content"] = "",
            ["tool_calls"] = new JsonArray(new JsonObject
            {
                ["id"] = id,
                ["type"] = "function",
                ["function"] = new JsonObject { ["name"] = tool, ["arguments"] = input.ToJsonString() },
            }),
        },
        "tool_calls");

    public static JsonObject Error(int status) => new() { ["__status"] = status };

    public static JsonObject Text(string text) => Reply(new JsonObject { ["role"] = "assistant", ["content"] = text }, "stop");

    public void Dispose()
    {
        stopping.Cancel();
        // Close stops and disposes in one call: calling Stop() then Close() hits a .NET Unix HttpListener bug
        // where RemovePrefixInternal re-binds the port and throws "Address already in use".
        CloseQuietly(listener);
        serving.Wait(TimeSpan.FromSeconds(5));
        stopping.Dispose();
    }

    private static void CloseQuietly(HttpListener target)
    {
        try
        {
            target.Close();
        }
        catch (Exception e) when (e is HttpListenerException or ObjectDisposedException)
        {
        }
    }

    private static JsonObject Reply(JsonObject message, string finish) => new()
    {
        ["id"] = "scripted",
        ["choices"] = new JsonArray(new JsonObject { ["index"] = 0, ["message"] = message, ["finish_reason"] = finish }),
        ["usage"] = new JsonObject { ["prompt_tokens"] = 1000, ["completion_tokens"] = 50 },
    };

    private async Task ServeAsync()
    {
        while (listener.IsListening)
        {
            HttpListenerContext context;
            try
            {
                context = await listener.GetContextAsync();
            }
            catch (Exception e) when (e is HttpListenerException or ObjectDisposedException or InvalidOperationException)
            {
                return;
            }

            _ = Task.Run(() => AnswerAsync(context));
        }
    }

    // Each request on its own: runs at once wait for their own replies.
    private async Task AnswerAsync(HttpListenerContext context)
    {
        try
        {
            using var reader = new StreamReader(context.Request.InputStream, Encoding.UTF8);
            var body = await reader.ReadToEndAsync();
            int index;
            lock (requests)
            {
                requests.Add(body);
                index = requests.Count - 1;
            }

            if (delay > TimeSpan.Zero)
            {
                await Task.Delay(delay, stopping.Token);
            }

            var reply = replies[Math.Min(index, replies.Count - 1)];
            var status = reply["__status"]?.GetValue<int>() ?? 200;
            var answer = Encoding.UTF8.GetBytes(status == 200 ? reply.ToJsonString() : "{\"error\":\"scripted failure\"}");
            context.Response.StatusCode = status;
            context.Response.ContentType = "application/json";
            context.Response.ContentLength64 = answer.Length;
            await context.Response.OutputStream.WriteAsync(answer);
            context.Response.Close();
        }
        catch (Exception e) when (e is HttpListenerException or ObjectDisposedException or InvalidOperationException or OperationCanceledException or IOException)
        {
            // The server stopped, or the client gave up.
        }
    }

    private static int FreePort()
    {
        using var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        return ((IPEndPoint)probe.LocalEndpoint).Port;
    }
}
