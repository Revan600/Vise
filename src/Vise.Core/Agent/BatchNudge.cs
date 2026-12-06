using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Vise.Core.Agent;

/// <summary>
/// A tool that takes several targets in one call: further ones go in <see cref="Array"/>, as objects of <see cref="Keys"/>,
/// or as plain values of <see cref="ItemKey"/>.
/// </summary>
/// <param name="ReadsOn">Reading on in the same file is no single step to count: the next range follows from the last.</param>
public sealed record Batchable(string Tool, string Array, IReadOnlyList<string> Keys, int Max, string? ItemKey = null, bool ReadsOn = false);

/// <summary>
/// A reminder, at the moment it applies, that one call can carry several targets: after the second step in a row that was
/// a single call of a batchable tool without its array, the result ends with the one call that would have done both,
/// written with the model's own arguments. Then on every third such step, at most <see cref="MaxPerRun"/> times a run;
/// in full the first <see cref="FullExamples"/> times, one line after that.
/// </summary>
public sealed class BatchNudge(IReadOnlyList<Batchable> tools)
{
    public const int MaxPerRun = 12;
    public const int FullExamples = 3;
    private const int MaxExampleValue = 60;
    private const int ShortExampleValue = 40;
    private static readonly JsonSerializerOptions Relaxed = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private Batchable? lastTool;
    private JsonObject? lastInput;
    private int streak;

    public int Sent { get; private set; }

    /// <summary>After a step: the text to append to its only result, or null.</summary>
    public string? After(IReadOnlyList<(string Name, JsonObject Input, bool Ok)> calls)
    {
        if (calls.Count != 1 || tools.FirstOrDefault(t => t.Tool == calls[0].Name) is not { } tool || !calls[0].Ok
            || calls[0].Input[tool.Array] is JsonArray { Count: > 0 })
        {
            // Several calls in one step, the array, or something else: nothing to remind of.
            Reset();
            return null;
        }

        var input = calls[0].Input;
        if (tool.ReadsOn && lastTool == tool && input["path"]?.ToString() == lastInput?["path"]?.ToString())
        {
            // Reading on in one file is no new target; the next example starts from where it got to.
            lastInput = input;
            return null;
        }

        streak = lastTool == tool ? streak + 1 : 1;
        var previous = lastInput;
        (lastTool, lastInput) = (tool, input);
        if (previous is null || streak < 2 || Sent >= MaxPerRun || !(streak == 2 || (streak - 2) % 3 == 0))
        {
            return null;
        }

        Sent++;
        return Sent > FullExamples
            ? $"\n[{streak} steps in a row with one {tool.Tool} each: when you already know several targets, put them all in one call ({tool.Array}).]"
            : $"\n[{streak} steps in a row with one {tool.Tool} each. {Example(tool, previous, input)} Every step sends the whole conversation again, "
                + "so when you already know several targets, put them all in one call.]";
    }

    private void Reset() => (lastTool, lastInput, streak) = (null, null, 0);

    // The one call that would have done the last two, built from their own arguments.
    private static string Example(Batchable tool, JsonObject a, JsonObject b)
    {
        var one = Pick(a, tool.Keys);
        if (tool.ItemKey is { } item)
        {
            var samePlace = tool.Keys.Where(k => k != item).All(k => a[k]?.ToString() == b[k]?.ToString());
            if (!samePlace)
            {
                return $"Both {tool.Tool} calls can go out in ONE response (several tool calls at once are allowed and run together); for the same "
                    + $"options, {tool.Tool} takes further values of {item} in {tool.Array}.";
            }

            one[tool.Array] = new JsonArray(b[item]?.DeepClone());
        }
        else
        {
            one[tool.Array] = new JsonArray(Pick(b, tool.Keys));
        }

        return $"One call does both: {tool.Tool} {one.ToJsonString(Relaxed)} (up to {tool.Max} in one call).";
    }

    private static JsonObject Pick(JsonObject from, IReadOnlyList<string> keys)
    {
        var picked = new JsonObject();
        foreach (var key in keys)
        {
            if (from[key] is { } value)
            {
                picked[key] = value is JsonValue v && v.TryGetValue<string>(out var s) && s.Length > MaxExampleValue
                    ? s[..ShortExampleValue] + "..."
                    : value.DeepClone();
            }
        }

        return picked;
    }
}
