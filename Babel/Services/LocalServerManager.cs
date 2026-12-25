using System.Diagnostics;
using System.IO.Compression;
using System.Net.Http;
using System.Text.Json;
using Babel.Models;
using Dalamud.Plugin.Services;

namespace Babel.Services;

public enum LocalServerState
{
    Stopped,
    Starting,
    Running,
    Error,
}

public sealed class LocalServerManager : IDisposable
{
    private readonly Configuration config;
    private readonly IPluginLog log;
    private readonly HttpClient http;
    private readonly string baseDir;
    private readonly string runtimeDir;
    private readonly string modelsDir;
    private readonly object processLock = new();

    private Process? serverProcess;
    private CancellationTokenSource? downloadCts;

    public LocalServerState State { get; private set; } = LocalServerState.Stopped;
    public string StatusMessage { get; private set; } = "Stopped";
    public string LoadedModelPath { get; private set; } = string.Empty;
    public bool IsDownloading { get; private set; }
    public float DownloadProgress { get; private set; }
    public string DownloadLabel { get; private set; } = string.Empty;

    public string RuntimeExePath => Path.Combine(runtimeDir, "llama-server.exe");
    public bool HasRuntime => File.Exists(RuntimeExePath);
    public string ModelsDirectory => modelsDir;

    public LocalServerManager(Configuration config, IPluginLog log, string configDirectory)
    {
        this.config = config;
        this.log = log;
        baseDir = configDirectory;
        runtimeDir = Path.Combine(baseDir, "runtime");
        modelsDir = Path.Combine(baseDir, "models");

        Directory.CreateDirectory(runtimeDir);
        Directory.CreateDirectory(modelsDir);

        http = new HttpClient { Timeout = TimeSpan.FromMinutes(30) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("Babel-FFXIV-Plugin/0.1");
    }

    public string GetActiveModelPath()
    {
        if (!string.IsNullOrWhiteSpace(config.CustomGgufPath) && File.Exists(config.CustomGgufPath))
            return config.CustomGgufPath;

        var preset = ModelPresets.GetLocalPreset(config.SelectedLocalPresetId);
        return Path.Combine(modelsDir, preset.FileName);
    }

    public bool HasActiveModel() => File.Exists(GetActiveModelPath());

    public bool HasPresetModel(LocalModelPreset preset)
        => File.Exists(Path.Combine(modelsDir, preset.FileName));

    public string GetPresetModelPath(LocalModelPreset preset)
        => Path.Combine(modelsDir, preset.FileName);

    public IReadOnlyList<(string FileName, string FullPath, long SizeBytes)> GetDownloadedModels()
    {
        if (!Directory.Exists(modelsDir))
            return [];

        return Directory.GetFiles(modelsDir, "*.gguf")
            .Select(path =>
            {
                var info = new FileInfo(path);
                return (info.Name, info.FullName, info.Length);
            })
            .OrderBy(x => x.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public bool DeleteModelFile(string fullPath)
    {
        try
        {
            if (string.Equals(LoadedModelPath, fullPath, StringComparison.OrdinalIgnoreCase)
                && (State == LocalServerState.Running || State == LocalServerState.Starting))
            {
                Stop();
            }

            if (File.Exists(fullPath))
                File.Delete(fullPath);

            var partPath = fullPath + ".part";
            if (File.Exists(partPath))
                File.Delete(partPath);

            StatusMessage = $"Removed {Path.GetFileName(fullPath)}";
            log.Info($"Deleted model file {fullPath}");
            return true;
        }
        catch (Exception ex)
        {
            log.Error(ex, $"Failed to delete model file {fullPath}");
            StatusMessage = $"Delete failed: {ex.Message}";
            return false;
        }
    }

    public void OpenModelsFolder()
    {
        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = modelsDir,
                UseShellExecute = true,
            });
        }
        catch (Exception ex)
        {
            log.Warning(ex, "Failed to open models folder.");
        }
    }

    public string GetBaseUrl() => $"http://127.0.0.1:{config.LocalPort}/v1";

    public async Task DownloadRuntimeAsync()
    {
        if (IsDownloading) return;
        downloadCts = new CancellationTokenSource();
        var ct = downloadCts.Token;

        IsDownloading = true;
        DownloadProgress = 0f;
        DownloadLabel = "Checking latest llama.cpp release...";

        try
        {
            using var resp = await http.GetAsync("https://api.github.com/repos/ggml-org/llama.cpp/releases?per_page=10", ct);
            resp.EnsureSuccessStatusCode();
            await using var stream = await resp.Content.ReadAsStreamAsync(ct);
            using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct);

            string? assetUrl = null;
            string? assetName = null;

            foreach (var release in doc.RootElement.EnumerateArray())
            {
                if (!release.TryGetProperty("assets", out var assets))
                    continue;

                foreach (var asset in assets.EnumerateArray())
                {
                    var name = asset.GetProperty("name").GetString() ?? string.Empty;
                    if (name.EndsWith("bin-win-vulkan-x64.zip", StringComparison.OrdinalIgnoreCase))
                    {
                        assetUrl = asset.GetProperty("browser_download_url").GetString();
                        assetName = name;
                        break;
                    }
                }

                if (!string.IsNullOrEmpty(assetUrl))
                    break;
            }

            if (string.IsNullOrEmpty(assetUrl) || string.IsNullOrEmpty(assetName))
                throw new InvalidOperationException("Could not find Windows Vulkan zip in recent llama.cpp releases.");

            var zipPath = Path.Combine(baseDir, assetName);
            await DownloadFileWithProgressAsync(assetUrl, zipPath, $"Downloading {assetName}", ct);

            DownloadLabel = "Extracting llama-server...";
            Stop();

            // Clean old runtime files before extracting
            foreach (var existing in Directory.GetFiles(runtimeDir))
            {
                try { File.Delete(existing); } catch { /* ignore locked */ }
            }

            using (var archive = ZipFile.OpenRead(zipPath))
            {
                foreach (var entry in archive.Entries)
                {
                    if (string.IsNullOrEmpty(entry.Name)) continue;
                    // Only extract llama-server.exe and required DLLs
                    if (entry.Name.Equals("llama-server.exe", StringComparison.OrdinalIgnoreCase)
                        || entry.Name.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
                    {
                        var dest = Path.Combine(runtimeDir, entry.Name);
                        entry.ExtractToFile(dest, overwrite: true);
                    }
                }
            }

            try { File.Delete(zipPath); } catch { /* ignore */ }

            if (!HasRuntime)
                throw new InvalidOperationException("llama-server.exe was not found inside the downloaded archive.");

            StatusMessage = "Runtime installed";
            DownloadLabel = "Runtime ready";
            log.Info("Downloaded llama-server runtime successfully.");
        }
        catch (OperationCanceledException)
        {
            DownloadLabel = "Download cancelled";
        }
        catch (Exception ex)
        {
            log.Error(ex, "Failed to download llama-server runtime.");
            StatusMessage = $"Runtime download failed: {ex.Message}";
            DownloadLabel = StatusMessage;
        }
        finally
        {
            IsDownloading = false;
            downloadCts?.Dispose();
            downloadCts = null;
        }
    }

    public async Task DownloadModelAsync(LocalModelPreset preset)
    {
        if (IsDownloading) return;
        downloadCts = new CancellationTokenSource();
        var ct = downloadCts.Token;

        IsDownloading = true;
        DownloadProgress = 0f;
        DownloadLabel = $"Starting {preset.FileName}...";

        var finalPath = Path.Combine(modelsDir, preset.FileName);
        var partPath = finalPath + ".part";

        try
        {
            await DownloadFileWithProgressAsync(preset.DownloadUrl, partPath, $"Downloading {preset.FileName}", ct);
            if (File.Exists(finalPath))
                File.Delete(finalPath);
            File.Move(partPath, finalPath);

            DownloadLabel = $"Downloaded {preset.FileName}";
            StatusMessage = "Model ready";
            log.Info($"Downloaded model {preset.FileName} to {finalPath}");
        }
        catch (OperationCanceledException)
        {
            try { if (File.Exists(partPath)) File.Delete(partPath); } catch { }
            DownloadLabel = "Download cancelled";
        }
        catch (Exception ex)
        {
            try { if (File.Exists(partPath)) File.Delete(partPath); } catch { }
            log.Error(ex, $"Failed to download model {preset.FileName}");
            StatusMessage = $"Model download failed: {ex.Message}";
            DownloadLabel = StatusMessage;
        }
        finally
        {
            IsDownloading = false;
            downloadCts?.Dispose();
            downloadCts = null;
        }
    }

    public void CancelDownload()
    {
        try { downloadCts?.Cancel(); } catch { }
    }

    public async Task<bool> RestartAsync()
    {
        Stop();
        await Task.Delay(250);
        return await StartAsync();
    }

    public async Task<bool> StartAsync()
    {
        if (State == LocalServerState.Running || State == LocalServerState.Starting)
            return true;

        if (!HasRuntime)
        {
            State = LocalServerState.Error;
            StatusMessage = "llama-server.exe not installed yet.";
            return false;
        }

        var modelPath = GetActiveModelPath();
        if (!File.Exists(modelPath))
        {
            State = LocalServerState.Error;
            StatusMessage = "Selected GGUF model not downloaded yet.";
            return false;
        }

        State = LocalServerState.Starting;
        StatusMessage = "Starting local server...";

        try
        {
            StopProcessOnly();

            var args = $"-m \"{modelPath}\" --host 127.0.0.1 --port {config.LocalPort} -c {Math.Clamp(config.ContextSize, 512, 4096)} -ngl {Math.Clamp(config.GpuLayers, 0, 99)} --no-webui";
            var psi = new ProcessStartInfo
            {
                FileName = RuntimeExePath,
                Arguments = args,
                WorkingDirectory = runtimeDir,
                CreateNoWindow = true,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };

            var proc = new Process { StartInfo = psi, EnableRaisingEvents = true };
            proc.OutputDataReceived += (_, _) => { };
            proc.ErrorDataReceived += (_, e) =>
            {
                if (!string.IsNullOrWhiteSpace(e.Data))
                    log.Debug($"[llama-server] {e.Data}");
            };
            proc.Exited += (_, _) =>
            {
                if (State == LocalServerState.Running)
                {
                    State = LocalServerState.Stopped;
                    StatusMessage = "Server exited";
                }
            };

            if (!proc.Start())
                throw new InvalidOperationException("Failed to start llama-server.exe");

            proc.BeginOutputReadLine();
            proc.BeginErrorReadLine();

            lock (processLock)
                serverProcess = proc;

            // Poll /health up to 30 seconds
            var healthUrl = $"http://127.0.0.1:{config.LocalPort}/health";
            using var healthHttp = new HttpClient { Timeout = TimeSpan.FromSeconds(2) };
            for (var i = 0; i < 60; i++)
            {
                if (proc.HasExited)
                    throw new InvalidOperationException($"llama-server exited early (code {proc.ExitCode}).");

                try
                {
                    using var r = await healthHttp.GetAsync(healthUrl);
                    if (r.IsSuccessStatusCode)
                    {
                        State = LocalServerState.Running;
                        LoadedModelPath = modelPath;
                        StatusMessage = $"Running on :{config.LocalPort} ({Path.GetFileName(modelPath)})";
                        log.Info($"Local llama-server ready on port {config.LocalPort} with {Path.GetFileName(modelPath)}.");
                        return true;
                    }
                }
                catch
                {
                    // Still loading weights
                }

                await Task.Delay(500);
            }

            StopProcessOnly();
            State = LocalServerState.Error;
            StatusMessage = "Timed out waiting for llama-server to load model.";
            return false;
        }
        catch (Exception ex)
        {
            log.Error(ex, "Failed to start llama-server.");
            StopProcessOnly();
            State = LocalServerState.Error;
            StatusMessage = $"Start failed: {ex.Message}";
            return false;
        }
    }

    public void Stop()
    {
        StopProcessOnly();
        KillOrphanedRuntimeProcesses();
        LoadedModelPath = string.Empty;
        State = LocalServerState.Stopped;
        StatusMessage = "Stopped";
    }

    private void KillOrphanedRuntimeProcesses()
    {
        try
        {
            foreach (var p in Process.GetProcessesByName("llama-server"))
            {
                try
                {
                    var path = p.MainModule?.FileName;
                    if (!string.IsNullOrEmpty(path) && path.Equals(RuntimeExePath, StringComparison.OrdinalIgnoreCase))
                        p.Kill(entireProcessTree: true);
                }
                catch
                {
                    // Ignore access denied / already exited
                }
                finally
                {
                    p.Dispose();
                }
            }
        }
        catch
        {
            // Ignore process enumeration errors
        }
    }

    private void StopProcessOnly()
    {
        lock (processLock)
        {
            if (serverProcess == null) return;
            try
            {
                if (!serverProcess.HasExited)
                    serverProcess.Kill(entireProcessTree: true);
            }
            catch (Exception ex)
            {
                log.Warning(ex, "Error stopping llama-server process.");
            }
            finally
            {
                serverProcess.Dispose();
                serverProcess = null;
            }
        }
    }

    private async Task DownloadFileWithProgressAsync(string url, string destinationPath, string label, CancellationToken ct)
    {
        DownloadLabel = label;
        using var resp = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct);
        resp.EnsureSuccessStatusCode();

        var totalBytes = resp.Content.Headers.ContentLength ?? -1L;
        await using var input = await resp.Content.ReadAsStreamAsync(ct);
        await using var output = new FileStream(destinationPath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true);

        var buffer = new byte[81920];
        long readTotal = 0;
        int read;
        while ((read = await input.ReadAsync(buffer, ct)) > 0)
        {
            await output.WriteAsync(buffer.AsMemory(0, read), ct);
            readTotal += read;
            if (totalBytes > 0)
            {
                DownloadProgress = (float)readTotal / totalBytes;
                DownloadLabel = $"{label} ({readTotal / 1048576.0:F1} / {totalBytes / 1048576.0:F1} MB)";
            }
            else
            {
                DownloadLabel = $"{label} ({readTotal / 1048576.0:F1} MB)";
            }
        }
    }

    public void Dispose()
    {
        CancelDownload();
        StopProcessOnly();
        http.Dispose();
    }
}
