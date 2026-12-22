namespace RoadGuardSystem.ApiTests.Infrastructure;

internal static class EvidenceImageFixture
{
    internal static async Task<byte[]> GenerateImageAsync(string mime, string size = "2560x1920")
    {
        var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + (mime == "image/png" ? ".png" : ".jpg"));
        try
        {
            var start = new System.Diagnostics.ProcessStartInfo("ffmpeg") { UseShellExecute = false, CreateNoWindow = true };
            foreach (var arg in new[] { "-nostdin", "-v", "error", "-f", "lavfi", "-i",
                $"testsrc2=size={size}:rate=1", "-vf", "noise=alls=42:all_seed=7", "-frames:v", "1",
                "-threads", "1", "-q:v", "2", path }) start.ArgumentList.Add(arg);
            using var process = System.Diagnostics.Process.Start(start)!;
            await process.WaitForExitAsync();
            Xunit.Assert.Equal(0, process.ExitCode);
            return await File.ReadAllBytesAsync(path);
        }
        finally { File.Delete(path); }
    }
}
