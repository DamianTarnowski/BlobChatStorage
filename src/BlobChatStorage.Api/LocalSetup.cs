using System.ComponentModel;
using System.Diagnostics;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Extensions.Configuration.UserSecrets;

namespace BlobChatStorage.Api;

// An explicit, local SDK command. Normal startup only reads configuration.
internal static class LocalSetup
{
    internal static int Usage() =>
        Refuse("Use --init-local by itself in Development.");

    internal static int Initialize()
    {
        try
        {
            return InitializeCore();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or WaitHandleCannotBeOpenedException)
        {
            return Refuse("Could not lock the Development profile for initialization. Check access and try again.");
        }
    }

    private static int InitializeCore()
    {
        var id = typeof(Program).Assembly.GetCustomAttribute<UserSecretsIdAttribute>()?.UserSecretsId;
        if (string.IsNullOrWhiteSpace(id)) return Refuse("UserSecretsId is missing.");

        using var guard = new Mutex(false, id);
        try
        {
            if (!guard.WaitOne(TimeSpan.FromSeconds(45)))
                return Refuse("Another initialization is still in progress. Try again when it finishes.");
        }
        catch (AbandonedMutexException)
        {
            // The previous owner exited. Read all settings from disk below.
        }
        try
        {
            // Build configuration after acquiring the lock. A concurrent first
            // run may have completed while this instance was waiting.
            var builder = WebApplication.CreateBuilder(new WebApplicationOptions
            {
                ApplicationName = typeof(Program).Assembly.GetName().Name
            });
            using var configuration = builder.Configuration;
            if (!builder.Environment.IsDevelopment()) return Usage();
            var store = new ConfigurationBuilder().AddUserSecrets<Program>(optional: true, reloadOnChange: false).Build();
            using var lifetime = store as IDisposable;
            var overrides = new ConfigurationBuilder().AddEnvironmentVariables().Build();
            using var environment = overrides as IDisposable;
            var missing = new Dictionary<string, string>();
            foreach (var key in new[] { StartupSettings.JwtKey, StartupSettings.LinkKey })
            {
                if (!string.IsNullOrWhiteSpace(configuration[key])) continue;
                if (store[key] is not null || overrides[key] is not null)
                    return Refuse($"Check the existing {key} setting or its override. Nothing was written.");
                missing.Add(key, Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)));
            }

            // Validate the effective configuration, including operator-provided values.
            configuration.AddInMemoryCollection(missing.Select(item =>
                KeyValuePair.Create<string, string?>(item.Key, item.Value)));
            StartupSettings.RequireJwt(configuration);
            StartupSettings.ReadSignedUrlKey(configuration);
            if (missing.Count == 0)
            {
                Console.WriteLine("Local signing settings are already configured. Nothing was changed.");
                return 0;
            }

            if (!Save(id, missing)) return Refuse("Could not save local settings. Check the .NET SDK and your user profile.");
            Console.WriteLine($"Saved {missing.Count} missing signing setting(s) in your Development profile.");
            return 0;
        }
        catch (StartupConfigurationException error)
        {
            return Refuse(error.Message);
        }
        catch (Exception error) when (error is InvalidOperationException or Win32Exception or AggregateException or
                                      IOException or UnauthorizedAccessException or FormatException)
        {
            return Refuse("Check the .NET SDK, existing signing settings and write access to your Development profile.");
        }
        finally
        {
            guard.ReleaseMutex();
        }
    }

    private static bool Save(string id, Dictionary<string, string> missing)
    {
        var host = Environment.GetEnvironmentVariable("DOTNET_HOST_PATH");
        if (string.IsNullOrEmpty(host) || !Path.IsPathFullyQualified(host) || !File.Exists(host)) host = "dotnet";
        var command = new ProcessStartInfo(host)
        {
            ArgumentList = { "user-secrets", "set", "--id", id },
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };
        using var process = Process.Start(command) ?? throw new InvalidOperationException();
        var output = process.StandardOutput.BaseStream.CopyToAsync(Stream.Null);
        var errors = process.StandardError.BaseStream.CopyToAsync(Stream.Null);
        using (var input = process.StandardInput)
            input.WriteLine(JsonSerializer.Serialize(missing));
        if (!process.WaitForExit(30_000))
        {
            try
            {
                if (!process.HasExited) process.Kill(entireProcessTree: true);
                if (!process.WaitForExit(5_000))
                    Console.Error.WriteLine("The .NET SDK did not stop in time. Check the local setup process.");
            }
            catch (Exception error) when (error is AggregateException or InvalidOperationException or Win32Exception)
            {
                Console.Error.WriteLine("The .NET SDK did not stop in time. Check the local setup process.");
            }
            return false;
        }
        return process.ExitCode == 0 && Task.WhenAll(output, errors).Wait(5_000);
    }

    private static int Refuse(string message)
    {
        Console.Error.WriteLine(message);
        return 2;
    }
}
