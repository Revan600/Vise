using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json.Nodes;

namespace Vise.Integration.Tests.TestTask;

/// <summary>A chat-completions endpoint that answers with recorded replies in order and keeps every request.</summary>
public sealed class ScriptedModelServer : IDisposable
{
    private readonly HttpListener listener = new();
    private readonly IReadOnlyList<JsonObject> replies;
    private readonly List<string> requests = [];
    private readonly Task serving;

    public ScriptedModelServer(IReadOnlyList<JsonObject> replies)
    {
        this.replies = replies;
        var port = FreePort();
        Url = $"http://localhost:{port}/v1/chat/completions";
        listener.Prefixes.Add($"http://localhost:{port}/");
        listener.Start();
        serving = Task.Run(ServeAsync);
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

    public static JsonObject Text(string text) => Reply(new JsonObject { ["role"] = "assistant", ["content"] = text }, "stop");

    public void Dispose()
    {
        listener.Stop();
        listener.Close();
        serving.Wait(TimeSpan.FromSeconds(5));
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

            using var reader = new StreamReader(context.Request.InputStream, Encoding.UTF8);
            var body = await reader.ReadToEndAsync();
            int index;
            lock (requests)
            {
                requests.Add(body);
                index = requests.Count - 1;
            }

            var answer = Encoding.UTF8.GetBytes(replies[Math.Min(index, replies.Count - 1)].ToJsonString());
            context.Response.ContentType = "application/json";
            context.Response.ContentLength64 = answer.Length;
            await context.Response.OutputStream.WriteAsync(answer);
            context.Response.Close();
        }
    }

    private static int FreePort()
    {
        using var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        return ((IPEndPoint)probe.LocalEndpoint).Port;
    }
}
