using System.ComponentModel;
using System.Diagnostics;

namespace KeyBump;

internal static class Shell
{
    public static async Task<string> RunAsync(string file, IEnumerable<string> arguments, string workingDirectory, IReadOnlyDictionary<string, string>? environment = null)
    {
        var (exitCode, output, error) = await TryRunAsync(file, arguments, workingDirectory, environment).ConfigureAwait(false);
        return exitCode == 0
            ? output
            : throw new KeyBumpException($"`{file} {string.Join(' ', arguments)}` failed: {(error.Length > 0 ? error : output).Trim()}");
    }

    /// <summary>A command's one line of output as it is: only the newline that ends it goes, never a path's own whitespace.</summary>
    public static string Line(string output) => output.EndsWith('\n') ? output[..^1] : output;

    /// <summary>
    /// Runs a command whose output a person reads as it comes (a build, a push), passing it to <paramref name="log"/> line by
    /// line, with extra environment; the exit code is the caller's to judge.
    /// </summary>

    public static async Task<int> StreamAsync(string file, IEnumerable<string> arguments, string workingDirectory, IReadOnlyDictionary<string, string> environment, TextWriter log)
    {
        var start = Start(file, arguments, workingDirectory, environment);

        using var process = Launch(start, file);
        var gate = new SemaphoreSlim(1, 1);
        async Task PipeAsync(StreamReader reader)
        {
            while (await reader.ReadLineAsync().ConfigureAwait(false) is { } line)
            {
                await gate.WaitAsync().ConfigureAwait(false);
                try
                {
                    await log.WriteLineAsync(line).ConfigureAwait(false);
                }
                finally
                {
                    gate.Release();
                }
            }
        }

        await Task.WhenAll(PipeAsync(process.StandardOutput), PipeAsync(process.StandardError), process.WaitForExitAsync()).ConfigureAwait(false);
        gate.Dispose();
        return process.ExitCode;
    }

    public static async Task<(int ExitCode, string Output, string Error)> TryRunAsync(string file, IEnumerable<string> arguments, string workingDirectory, IReadOnlyDictionary<string, string>? environment = null)
    {
        using var process = Launch(Start(file, arguments, workingDirectory, environment), file);
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync().ConfigureAwait(false);
        return (process.ExitCode, await output.ConfigureAwait(false), await error.ConfigureAwait(false));
    }

    private static ProcessStartInfo Start(string file, IEnumerable<string> arguments, string workingDirectory, IReadOnlyDictionary<string, string>? environment)
    {
        var start = new ProcessStartInfo(file)
        {
            WorkingDirectory = workingDirectory,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        foreach (var argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }

        foreach (var (name, value) in environment ?? new Dictionary<string, string>())
        {
            start.Environment[name] = value;
        }

        return start;
    }

    private static Process Launch(ProcessStartInfo start, string file)
    {
        try
        {
            return Process.Start(start) ?? throw new KeyBumpException($"Couldn't start {file}.");
        }
        catch (Win32Exception ex)
        {
            throw new KeyBumpException($"Couldn't start {file}: {ex.Message}", ex);
        }
    }
}
