using System.Diagnostics;

namespace BlobChatStorage.Core.Services;

internal static class VideoTool
{
    internal static async Task<bool> RunAsync(string input, string output, params string[] arguments)
    {
        var result = await ExecuteAsync("ffmpeg", TimeSpan.FromMinutes(10),
            ["-nostdin", "-hide_banner", "-loglevel", "error", "-y", "-threads", "2", "-i", input,
                "-map", "0:V:0", .. arguments, "-threads", "2", output]);
        return result is not null && new FileInfo(output) is { Exists: true, Length: > 0 };
    }

    // Encode quality limits are upper bounds. Label the actual output, including
    // short or rotated recordings, without guessing from the target bitrate.
    internal static async Task<(int Width, int Height)?> DimensionsAsync(string path)
    {
        var line = await ExecuteAsync("ffprobe", TimeSpan.FromSeconds(15),
            ["-v", "error", "-select_streams", "V:0", "-show_entries", "stream=width,height",
                "-of", "csv=p=0:s=x", path]);
        if (line?.Trim().Split('x') is [var w, var h] &&
            int.TryParse(w, out var width) && width > 0 && int.TryParse(h, out var height) && height > 0)
            return (width, height);
        return null;
    }

    private static async Task<string?> ExecuteAsync(string command, TimeSpan limit, string[] arguments)
    {
        var start = new ProcessStartInfo
        {
            FileName = command, UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardError = true, RedirectStandardOutput = true
        };
        foreach (var item in arguments) start.ArgumentList.Add(item);

        using var process = new Process { StartInfo = start };
        process.Start();
        var drain = process.StandardError.BaseStream.CopyToAsync(Stream.Null);
        var output = process.StandardOutput.ReadToEndAsync();
        using var timeout = new CancellationTokenSource(limit);
        try
        {
            await process.WaitForExitAsync(timeout.Token);
        }
        catch (OperationCanceledException) when (timeout.IsCancellationRequested)
        {
            try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
            catch (InvalidOperationException) when (process.HasExited) { }
            await process.WaitForExitAsync();
            await Task.WhenAll(drain, output);
            return null;
        }
        await drain;
        var text = await output;
        return process.ExitCode == 0 ? text : null;
    }
}
