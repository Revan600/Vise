using System.Diagnostics;

namespace Vise.TestSupport;

/// <summary>
/// The Python of this machine for tests that run commands: <c>python3</c> or <c>python</c>, whichever answers. Without one
/// such a test is skipped, unless <see cref="RequiredVariable"/> is set (as CI sets it): then a missing Python fails it.
/// </summary>
public static class LocalPython
{
    public const string RequiredVariable = "VISE_TEST_REQUIRE_PYTHON";

    /// <summary>The command that starts Python, or null when none answers.</summary>
    public static string? Command { get; } = Find();

    /// <summary>The command; without one, the test's <paramref name="skip"/> (a failure where Python is required) says why.</summary>
    public static string Require(Action<string> skip)
    {
        if (Command is { } command)
        {
            return command;
        }

        if (Environment.GetEnvironmentVariable(RequiredVariable) is { Length: > 0 })
        {
            throw new InvalidOperationException($"no python3 or python on PATH, and {RequiredVariable} is set");
        }

        skip("no python3 or python on PATH");
        return "";
    }

    private static string? Find()
    {
        foreach (var name in OperatingSystem.IsWindows() ? new[] { "python", "python3" } : ["python3", "python"])
        {
            try
            {
                using var process = Process.Start(new ProcessStartInfo(name, "--version") { RedirectStandardOutput = true, RedirectStandardError = true });
                process!.WaitForExit(10_000);
                if (process.ExitCode == 0)
                {
                    return name;
                }
            }
            catch (System.ComponentModel.Win32Exception)
            {
            }
        }

        return null;
    }
}
