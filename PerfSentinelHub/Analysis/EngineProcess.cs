using System.Diagnostics;
using System.Text;

namespace PerfSentinelHub.Analysis;

public sealed class EngineOutputTooLargeException() : IOException("The engine wrote more than the allowed output.");

public static class EngineProcess
{
    private const int MaxStandardErrorChars = 4096;
    private const int CopyBufferSize = 81_920;

    /// <summary>
    ///     Runs the engine and captures its output, killing the whole process tree
    ///     when the caller's token trips. Throws <see cref="OperationCanceledException" />
    ///     on cancellation and <see cref="EngineOutputTooLargeException" /> past
    ///     <paramref name="maxOutputBytes" />.
    /// </summary>
    public static async Task<EngineResult> RunAsync(
        string binaryPath,
        IEnumerable<string> arguments,
        long maxOutputBytes,
        string workingDirectory,
        CancellationToken cancellationToken,
        IReadOnlyDictionary<string, string>? environment = null)
    {
        // Process.Start refuses a working directory that does not exist, and the
        // engine's first run happens before anything has written a report.
        Directory.CreateDirectory(workingDirectory);

        var startInfo = new ProcessStartInfo(binaryPath)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            // Pinned, because the engine looks for .perf-sentinel.toml relative
            // to its own working directory. Left unset it inherits whatever
            // directory the Hub was launched from, so a stray config file there
            // would silently decide detection thresholds for every run.
            WorkingDirectory = workingDirectory
        };
        foreach (var argument in arguments)
            startInfo.ArgumentList.Add(argument);
        foreach (var (name, value) in environment ?? new Dictionary<string, string>())
            startInfo.Environment[name] = value;

        using var process = Process.Start(startInfo)
                            ?? throw new IOException($"The engine at {binaryPath} did not start.");
        try
        {
            // Both streams are drained concurrently: a process that fills the
            // stderr pipe while nobody reads it blocks forever on its next write.
            var standardOutput = ReadBoundedAsync(process, maxOutputBytes, cancellationToken);
            var standardError = ReadTailAsync(process.StandardError, cancellationToken);
            // WhenAll observes both tasks even when the first one faults. Awaiting
            // them in sequence would leave the second unobserved on that path.
            await Task.WhenAll(standardOutput, standardError);
            await process.WaitForExitAsync(cancellationToken);
            return new EngineResult(process.ExitCode, await standardOutput, await standardError);
        }
        catch (Exception)
        {
            KillQuietly(process);
            throw;
        }
    }

    private static async Task<byte[]> ReadBoundedAsync(
        Process process,
        long maxOutputBytes,
        CancellationToken cancellationToken)
    {
        await using var input = process.StandardOutput.BaseStream;
        using var output = new MemoryStream();
        var buffer = new byte[CopyBufferSize];
        while (true)
        {
            var read = await input.ReadAsync(buffer, cancellationToken);
            if (read == 0)
                return output.ToArray();
            if (output.Length + read > maxOutputBytes)
                throw new EngineOutputTooLargeException();
            await output.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
        }
    }

    /// <summary>
    ///     Stderr, read to its end but held to its last chars all along: a whole read cut afterwards
    ///     is not bounded at all. One char more than the cap is kept, so <see cref="Truncate" /> still
    ///     sees whether its cut lands inside a line.
    /// </summary>
    internal static async Task<string> ReadTailAsync(TextReader input, CancellationToken cancellationToken)
    {
        const int keep = MaxStandardErrorChars + 1;
        var tail = new StringBuilder(2 * keep);
        var buffer = new char[keep];
        int read;
        while ((read = await input.ReadAsync(buffer, cancellationToken)) > 0)
        {
            tail.Append(buffer, 0, read);
            if (tail.Length > keep)
                tail.Remove(0, tail.Length - keep);
        }

        return Truncate(tail.ToString());
    }

    // The tail, because the engine prints its tracing first and its diagnostic last,
    // and the diagnostic is the line the Hub classifies and an operator reads. A cut
    // inside a line drops that partial line: without its timestamp it would pass for
    // a diagnostic line. A tail holding no line start (no newline, or only the final
    // one) is kept whole rather than emptied.
    private static string Truncate(string value)
    {
        if (value.Length <= MaxStandardErrorChars)
            return value;
        var tail = value[^MaxStandardErrorChars..];
        var cutInsideLine = value[^(MaxStandardErrorChars + 1)] != '\n';
        return cutInsideLine ? tail[(tail.AsSpan(0, tail.Length - 1).IndexOf('\n') + 1)..] : tail;
    }

    private static void KillQuietly(Process process)
    {
        try
        {
            if (!process.HasExited)
                process.Kill(true);
        }
        catch (Exception exception) when (exception is InvalidOperationException or NotSupportedException)
        {
            // Already gone between the check and the kill.
        }
    }
}
