using System.ComponentModel;
using System.Diagnostics;

namespace KeyBump;

internal static class Shell
{
    public static async Task<string> RunAsync(string file, IEnumerable<string> arguments, string workingDirectory)
    {
        var (exitCode, output, error) = await TryRunAsync(file, arguments, workingDirectory).ConfigureAwait(false);
        return exitCode == 0
            ? output
            : throw new KeyBumpException($"`{file} {string.Join(' ', arguments)}` failed: {(error.Length > 0 ? error : output).Trim()}");
    }

    public static async Task<(int ExitCode, string Output, string Error)> TryRunAsync(string file, IEnumerable<string> arguments, string workingDirectory)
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

        Process process;
        try
        {
            process = Process.Start(start) ?? throw new KeyBumpException($"Couldn't start {file}.");
        }
        catch (Win32Exception ex)
        {
            throw new KeyBumpException($"Couldn't start {file}: {ex.Message}", ex);
        }

        using (process)
        {
            var output = process.StandardOutput.ReadToEndAsync();
            var error = process.StandardError.ReadToEndAsync();
            await process.WaitForExitAsync().ConfigureAwait(false);
            return (process.ExitCode, await output.ConfigureAwait(false), await error.ConfigureAwait(false));
        }
    }
}
