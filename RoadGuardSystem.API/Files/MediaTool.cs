using System.ComponentModel;
using System.Diagnostics;

namespace RoadGuardSystem.API.Files;

internal static class MediaTool
{
    internal static async Task<string> RunAsync(string tool, string[] args, CancellationToken token)
    {
        var nice = OperatingSystem.IsLinux() && tool == "ffmpeg";
        var info = new ProcessStartInfo(nice ? "nice" : tool)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        if (nice) { info.ArgumentList.Add("-n"); info.ArgumentList.Add("10"); info.ArgumentList.Add(tool); }
        foreach (var arg in args) info.ArgumentList.Add(arg);
        using var process = Process.Start(info) ?? throw new IOException("Media tool unavailable.");
        using var registration = token.Register(() =>
        {
            try { if (!process.HasExited) process.Kill(true); }
            catch (InvalidOperationException) { }
            catch (Win32Exception) { }
        });
        // Cancellation kills the process above. Drain the pipes and await its exit before deleting temporary files.
        var stdout = process.StandardOutput.ReadToEndAsync(CancellationToken.None);
        var drain = process.StandardError.BaseStream.CopyToAsync(Stream.Null, CancellationToken.None);
        await Task.WhenAll(stdout, drain, process.WaitForExitAsync(CancellationToken.None));
        token.ThrowIfCancellationRequested();
        if (process.ExitCode != 0) throw new InvalidDataException("preview_media_invalid");
        return await stdout;
    }
}
