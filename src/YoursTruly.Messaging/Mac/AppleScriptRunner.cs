using System.Diagnostics;

namespace YoursTruly.Messaging.Mac;

public sealed record AppleScriptResult(int ExitCode, string Output, string Error)
{
    public bool Ok => ExitCode == 0;
}

/// <summary>Runs an AppleScript. Behind an interface so everything above it — the
/// wording of each failure, the guard against running off a Mac — is testable on any
/// machine, with no Messages app and nobody receiving a text.</summary>
public interface IAppleScriptRunner
{
    bool IsAvailable { get; }

    /// <exception cref="TimeoutException">The script did not finish in time; whatever
    /// it was doing may or may not have happened.</exception>
    Task<AppleScriptResult> RunAsync(string script, IReadOnlyList<string> arguments, CancellationToken ct);
}

/// <summary>Runs osascript, and never waits on it for ever.
///
/// A Messages app that has hung — waiting on a sign-in prompt, or simply stuck — leaves
/// osascript waiting with it, and the relay sends one text at a time, so one hung text
/// would hold up every other computer's too. After <see cref="Limit"/>, or when the send
/// is cancelled, osascript and anything it started are killed: a text cancelled on
/// screen must not go out afterwards while the record says it was cancelled.</summary>
public sealed class AppleScriptRunner(TimeSpan? limit = null) : IAppleScriptRunner
{
    public static readonly TimeSpan DefaultLimit = TimeSpan.FromMinutes(1);

    public TimeSpan Limit { get; } = limit ?? DefaultLimit;

    public bool IsAvailable => OperatingSystem.IsMacOS();

    public async Task<AppleScriptResult> RunAsync(
        string script, IReadOnlyList<string> arguments, CancellationToken ct)
    {
        // The script comes in on stdin and the message text goes in as an argument, so
        // nothing ever has to be escaped into AppleScript source. An apostrophe in
        // "Relief Society's dinner" would otherwise end the string and change the
        // program.
        var start = new ProcessStartInfo("/usr/bin/osascript")
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        start.ArgumentList.Add("-");
        foreach (var argument in arguments) start.ArgumentList.Add(argument);

        using var process = Process.Start(start)
            ?? throw new InvalidOperationException("osascript could not be started.");

        using var patience = CancellationTokenSource.CreateLinkedTokenSource(ct);
        patience.CancelAfter(Limit);

        try
        {
            await process.StandardInput.WriteAsync(script.AsMemory(), patience.Token);
            process.StandardInput.Close();

            var stdout = process.StandardOutput.ReadToEndAsync(patience.Token);
            var stderr = process.StandardError.ReadToEndAsync(patience.Token);
            await process.WaitForExitAsync(patience.Token);

            return new AppleScriptResult(process.ExitCode, (await stdout).Trim(), (await stderr).Trim());
        }
        catch (OperationCanceledException)
        {
            Stop(process);
            if (ct.IsCancellationRequested) throw;
            throw new TimeoutException("osascript did not finish in time.");
        }
    }

    private static void Stop(Process process)
    {
        try
        {
            if (!process.HasExited) process.Kill(entireProcessTree: true);
        }
        catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException)
        {
            // Already gone.
        }
    }
}
