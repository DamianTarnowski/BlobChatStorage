namespace BlobChatStorage.Core.Services;

public enum ContentScanStatus
{
    Clean = 0,
    Infected = 1,
    Error = 2
}

public record ContentScanResult(ContentScanStatus Status, string? Detail = null);

public interface IContentScanService
{
    Task<ContentScanResult> ScanAsync(string filePath, string contentType);
}

public class NoopContentScanService : IContentScanService
{
    public Task<ContentScanResult> ScanAsync(string filePath, string contentType)
        => Task.FromResult(new ContentScanResult(ContentScanStatus.Clean));
}

public class ClamAvContentScanService : IContentScanService
{
    private readonly string _command;
    private readonly string _argsTemplate;
    private readonly TimeSpan _timeout;

    public ClamAvContentScanService(string command, string argsTemplate, TimeSpan timeout)
    {
        _command = command;
        _argsTemplate = argsTemplate;
        _timeout = timeout;
    }

    public async Task<ContentScanResult> ScanAsync(string filePath, string contentType)
    {
        try
        {
            if (!File.Exists(filePath))
                return new ContentScanResult(ContentScanStatus.Error, "file_not_found");

            var args = _argsTemplate.Replace("{file}", filePath);
            var psi = new System.Diagnostics.ProcessStartInfo
            {
                FileName = _command,
                Arguments = args,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            using var proc = System.Diagnostics.Process.Start(psi)!;
            var cts = new CancellationTokenSource(_timeout);
            var stdOutTask = proc.StandardOutput.ReadToEndAsync();
            var stdErrTask = proc.StandardError.ReadToEndAsync();
            await Task.WhenAny(Task.Run(() => proc.WaitForExit()), Task.Delay(_timeout, cts.Token));
            if (!proc.HasExited)
            {
                try { proc.Kill(entireProcessTree: true); } catch { }
                return new ContentScanResult(ContentScanStatus.Error, "timeout");
            }
            var output = await stdOutTask;
            var error = await stdErrTask;
            var exit = proc.ExitCode;
            if (exit == 0)
                return new ContentScanResult(ContentScanStatus.Clean);
            if (exit == 1)
                return new ContentScanResult(ContentScanStatus.Infected, string.IsNullOrWhiteSpace(output) ? error : output);
            return new ContentScanResult(ContentScanStatus.Error, $"exit_{exit}: {error}");
        }
        catch (Exception ex)
        {
            return new ContentScanResult(ContentScanStatus.Error, ex.Message);
        }
    }
}

public class SimulatedContentScanService : IContentScanService
{
    public Task<ContentScanResult> ScanAsync(string filePath, string contentType)
    {
        // Symulacja: jeśli nazwa pliku zawiera ".infected" albo "eicar", zwróć infekcję; jeśli ".error" → błąd
        var name = System.IO.Path.GetFileName(filePath).ToLowerInvariant();
        if (name.Contains(".error")) return Task.FromResult(new ContentScanResult(ContentScanStatus.Error, "sim_error"));
        if (name.Contains(".infected") || name.Contains("eicar")) return Task.FromResult(new ContentScanResult(ContentScanStatus.Infected, "sim_infected"));
        return Task.FromResult(new ContentScanResult(ContentScanStatus.Clean));
    }
}


