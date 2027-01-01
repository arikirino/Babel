using System.Diagnostics;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.RegularExpressions;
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

public sealed partial class LocalServerManager : IDisposable
{
    private readonly Configuration config;
    private readonly IPluginLog log;
    private readonly HttpClient http;
    private readonly HttpClient directHttp;
    private readonly string baseDir;
    private readonly string runtimeDir;
    private readonly string modelsDir;
    private readonly object processLock = new();

    private Process? serverProcess;
    private CancellationTokenSource? downloadCts;
    private CancellationTokenSource? vramPollCts;
    private long cachedDownloadedBytes;
    private bool cachedHasDownloadedFiles;
    private DateTime lastStorageScanUtc = DateTime.MinValue;
    private long parsedGpuBufferBytes;
    private long lastActivityTicks = DateTime.UtcNow.Ticks;

    public LocalServerState State { get; private set; } = LocalServerState.Stopped;
    public string StatusMessage { get; private set; } = "Stopped";
    public string LoadedModelPath { get; private set; } = string.Empty;
    public bool IsRunningOnGpu { get; private set; }
    public bool WasIdleStopped { get; private set; }
    public long VramUsageBytes { get; private set; }
    public bool IsDownloading { get; private set; }
    public float DownloadProgress { get; private set; }
    public string DownloadLabel { get; private set; } = string.Empty;

    public void TouchActivity() => Interlocked.Exchange(ref lastActivityTicks, DateTime.UtcNow.Ticks);

    public string RuntimeExePath => Path.Combine(runtimeDir, "llama-server.exe");
    public bool HasRuntime => File.Exists(RuntimeExePath);
    public bool HasVulkanDriver => File.Exists(Path.Combine(Environment.SystemDirectory, "vulkan-1.dll"));
    public string RuntimeModeLabel => HasRuntime
        ? (File.Exists(Path.Combine(runtimeDir, "ggml-vulkan.dll")) ? "Ready (Vulkan GPU)" : "Ready (CPU)")
        : "Not downloaded";
    public string ModelsDirectory => modelsDir;

    public LocalServerManager(Configuration config, IPluginLog log, string configDirectory)
    {
        this.config = config;
        this.log = log;
        baseDir = configDirectory;
        runtimeDir = Path.Combine(baseDir, "runtime");
        modelsDir = Path.Combine(baseDir, "models");

        http = CreateHttpClient(useProxy: true);
        directHttp = CreateHttpClient(useProxy: false);
    }

    private static HttpClient CreateHttpClient(bool useProxy)
    {
        var handler = new SocketsHttpHandler
        {
            UseProxy = useProxy,
            AutomaticDecompression = DecompressionMethods.All,
            ConnectTimeout = TimeSpan.FromSeconds(15),
            PooledConnectionLifetime = TimeSpan.FromMinutes(2),
            ConnectCallback = ConnectIpv4FirstAsync,
        };

        var client = new HttpClient(handler)
        {
            Timeout = TimeSpan.FromMinutes(30),
        };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("Babel-FFXIV-Plugin");
        return client;
    }

    private static async ValueTask<Stream> ConnectIpv4FirstAsync(
        SocketsHttpConnectionContext context,
        CancellationToken ct)
    {
        var addresses = await Dns.GetHostAddressesAsync(context.DnsEndPoint.Host, ct);
        if (addresses.Length == 0)
            throw new SocketException((int)SocketError.HostNotFound);

        // Prefer IPv4 first so a blackholed IPv6 route doesn't stall and time out the connection
        var ordered = addresses
            .OrderBy(a => a.AddressFamily == AddressFamily.InterNetwork ? 0 : 1)
            .ToArray();

        Exception? lastError = null;
        foreach (var address in ordered)
        {
            var socket = new Socket(address.AddressFamily, SocketType.Stream, ProtocolType.Tcp)
            {
                NoDelay = true,
            };
            try
            {
                using var connectCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                connectCts.CancelAfter(TimeSpan.FromSeconds(10));
                await socket.ConnectAsync(new IPEndPoint(address, context.DnsEndPoint.Port), connectCts.Token);
                return new NetworkStream(socket, ownsSocket: true);
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                socket.Dispose();
                lastError = ex;
            }
            catch
            {
                socket.Dispose();
                throw;
            }
        }

        throw lastError ?? new SocketException((int)SocketError.TimedOut);
    }

    private async Task<HttpResponseMessage> SendWithFallbackAsync(
        Func<HttpClient, CancellationToken, Task<HttpResponseMessage>> send,
        CancellationToken ct)
    {
        try
        {
            return await send(http, ct);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested && ex is HttpRequestException or TaskCanceledException or SocketException)
        {
            log.Warning($"Download request failed ({ex.Message}); retrying without system proxy...");
            await Task.Delay(500, ct);
            return await send(directHttp, ct);
        }
    }

    private const string FallbackLlamaTag = "b13880";

    public void OpenManualDownloadUrl(LocalModelPreset preset)
    {
        var suffix = HasVulkanDriver ? "bin-win-vulkan-x64.zip" : "bin-win-cpu-x64.zip";
        var url = !HasRuntime
            ? $"https://github.com/ggml-org/llama.cpp/releases/download/{FallbackLlamaTag}/llama-{FallbackLlamaTag}-{suffix}"
            : preset.DownloadUrl;
        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = url,
                UseShellExecute = true,
            });
        }
        catch (Exception ex)
        {
            log.Warning(ex, $"Failed to open download URL {url}");
        }
    }

    public long GetTotalDownloadedBytes()
    {
        RefreshStorageCacheIfNeeded();
        return cachedDownloadedBytes;
    }

    public bool HasAnyDownloadedFiles()
    {
        RefreshStorageCacheIfNeeded();
        return cachedHasDownloadedFiles;
    }

    public void InvalidateStorageCache() => lastStorageScanUtc = DateTime.MinValue;

    private void RefreshStorageCacheIfNeeded()
    {
        var now = DateTime.UtcNow;
        if ((now - lastStorageScanUtc).TotalSeconds < 2.0)
            return;
        lastStorageScanUtc = now;

        long total = 0;
        total += GetDirectorySize(runtimeDir);
        total += GetDirectorySize(modelsDir);

        var hasZip = false;
        if (Directory.Exists(baseDir))
        {
            foreach (var zip in Directory.GetFiles(baseDir, "*.zip"))
            {
                hasZip = true;
                try { total += new FileInfo(zip).Length; } catch { }
            }
        }

        cachedDownloadedBytes = total;
        cachedHasDownloadedFiles = hasZip
            || HasRuntime
            || (Directory.Exists(runtimeDir) && Directory.EnumerateFileSystemEntries(runtimeDir).Any())
            || (Directory.Exists(modelsDir) && Directory.EnumerateFileSystemEntries(modelsDir).Any());
    }

    public async Task<(bool Ok, string Message)> DeleteAllDownloadedFilesAsync()
    {
        try
        {
            CancelDownload();
            Stop();

            // Give the OS a moment to release handles on llama-server.exe and its DLLs
            await Task.Delay(250);

            DeleteDirectoryIfExists(runtimeDir);
            DeleteDirectoryIfExists(modelsDir);

            if (Directory.Exists(baseDir))
            {
                foreach (var zip in Directory.GetFiles(baseDir, "*.zip"))
                {
                    try { File.Delete(zip); } catch { }
                }
            }

            // Also remove glossaries folder if it is empty so the config folder stays clean
            var userGlossariesDir = Path.Combine(baseDir, "glossaries");
            if (Directory.Exists(userGlossariesDir) && !Directory.EnumerateFileSystemEntries(userGlossariesDir).Any())
            {
                try { Directory.Delete(userGlossariesDir); } catch { }
            }

            DownloadLabel = string.Empty;
            DownloadProgress = 0f;
            StatusMessage = "All downloaded files removed";
            InvalidateStorageCache();
            log.Info("Removed all downloaded Babel runtime and model files.");
            return (true, "Removed the local AI engine and all downloaded models. You can uninstall Babel now.");
        }
        catch (Exception ex)
        {
            log.Error(ex, "Failed to remove all downloaded files.");
            StatusMessage = $"Cleanup failed: {ex.Message}";
            return (false, $"Couldn't remove some files: {ex.Message}");
        }
    }

    public void OpenDataFolder()
    {
        try
        {
            Directory.CreateDirectory(baseDir);
            Process.Start(new ProcessStartInfo
            {
                FileName = baseDir,
                UseShellExecute = true,
            });
        }
        catch (Exception ex)
        {
            log.Warning(ex, "Failed to open Babel data folder.");
        }
    }

    private static long GetDirectorySize(string dir)
    {
        if (!Directory.Exists(dir))
            return 0;

        long total = 0;
        try
        {
            foreach (var file in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories))
            {
                try { total += new FileInfo(file).Length; } catch { }
            }
        }
        catch { }
        return total;
    }

    private static void DeleteDirectoryIfExists(string dir)
    {
        if (!Directory.Exists(dir))
            return;

        for (var attempt = 0; attempt < 3; attempt++)
        {
            try
            {
                Directory.Delete(dir, recursive: true);
                return;
            }
            catch when (attempt < 2)
            {
                Thread.Sleep(200);
            }
        }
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
            Directory.CreateDirectory(modelsDir);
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

    public async Task SetupAndStartAsync(LocalModelPreset preset)
    {
        if (IsDownloading) return;

        if (!HasRuntime)
        {
            await DownloadRuntimeAsync();
            if (!HasRuntime)
                return;
        }

        if (!HasActiveModel())
        {
            await DownloadModelAsync(preset);
            if (!HasActiveModel())
                return;
        }

        await StartAsync();
    }

    public async Task DownloadRuntimeAsync()
    {
        if (IsDownloading) return;
        downloadCts = new CancellationTokenSource();
        var ct = downloadCts.Token;

        IsDownloading = true;
        DownloadProgress = 0f;
        DownloadLabel = "Checking for local AI engine...";

        try
        {
            var preferVulkan = HasVulkanDriver;
            var preferredSuffix = preferVulkan ? "bin-win-vulkan-x64.zip" : "bin-win-cpu-x64.zip";
            var fallbackSuffix = "bin-win-cpu-x64.zip";

            var (assetUrl, assetName) = await FindLlamaReleaseAssetAsync(preferredSuffix, fallbackSuffix, ct);

            if (string.IsNullOrEmpty(assetUrl) || string.IsNullOrEmpty(assetName))
                throw new InvalidOperationException("Couldn't find a Windows build in recent llama.cpp releases.");

            Directory.CreateDirectory(baseDir);
            var zipPath = Path.Combine(baseDir, assetName);
            await DownloadFileWithProgressAsync(assetUrl, zipPath, $"Downloading {assetName}", ct);

            DownloadLabel = "Unpacking AI engine...";
            Stop();

            Directory.CreateDirectory(runtimeDir);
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
                throw new InvalidOperationException("AI engine file was missing from the download.");

            StatusMessage = "AI engine ready";
            DownloadLabel = "AI engine ready";
            log.Info($"Downloaded llama-server runtime ({assetName}) successfully.");
        }
        catch (OperationCanceledException)
        {
            DownloadLabel = "Download cancelled";
        }
        catch (Exception ex)
        {
            log.Error(ex, "Failed to download llama-server runtime.");
            StatusMessage = $"Download failed: {ex.Message}";
            DownloadLabel = StatusMessage;
        }
        finally
        {
            IsDownloading = false;
            downloadCts?.Dispose();
            downloadCts = null;
        }
    }

    private async Task<(string? Url, string? Name)> FindLlamaReleaseAssetAsync(string preferredSuffix, string fallbackSuffix, CancellationToken ct)
    {
        // Primary: resolve recent bXXXX build tags via github.com/releases + expanded_assets
        // (skips source-only v1.x releases and avoids api.github.com blocks/rate limits)
        try
        {
            var viaWeb = await TryFindLlamaAssetViaReleasesPageAsync(preferredSuffix, fallbackSuffix, ct);
            if (!string.IsNullOrEmpty(viaWeb.Url))
                return viaWeb;
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            log.Warning($"GitHub releases page lookup failed ({ex.Message}); falling back to GitHub API...");
        }

        // Secondary: GitHub REST API
        try
        {
            using var resp = await SendWithFallbackAsync(
                (c, token) => c.GetAsync("https://api.github.com/repos/ggml-org/llama.cpp/releases?per_page=10", token),
                ct);
            resp.EnsureSuccessStatusCode();
            await using var stream = await resp.Content.ReadAsStreamAsync(ct);
            using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct);

            string? fallbackUrl = null;
            string? fallbackName = null;

            foreach (var release in doc.RootElement.EnumerateArray())
            {
                if (!release.TryGetProperty("assets", out var assets))
                    continue;

                foreach (var asset in assets.EnumerateArray())
                {
                    var name = asset.GetProperty("name").GetString() ?? string.Empty;
                    if (name.EndsWith(preferredSuffix, StringComparison.OrdinalIgnoreCase))
                        return (asset.GetProperty("browser_download_url").GetString(), name);

                    if (fallbackUrl == null && name.EndsWith(fallbackSuffix, StringComparison.OrdinalIgnoreCase))
                    {
                        fallbackUrl = asset.GetProperty("browser_download_url").GetString();
                        fallbackName = name;
                    }
                }
            }

            if (!string.IsNullOrEmpty(fallbackUrl))
                return (fallbackUrl, fallbackName);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            log.Warning($"GitHub API lookup failed ({ex.Message}); using pinned fallback build {FallbackLlamaTag}.");
        }

        // Last resort: pinned known-good release on github.com
        var pinnedName = $"llama-{FallbackLlamaTag}-{preferredSuffix}";
        return ($"https://github.com/ggml-org/llama.cpp/releases/download/{FallbackLlamaTag}/{pinnedName}", pinnedName);
    }

    private async Task<(string? Url, string? Name)> TryFindLlamaAssetViaReleasesPageAsync(string preferredSuffix, string fallbackSuffix, CancellationToken ct)
    {
        using var listResp = await SendWithFallbackAsync(
            (c, token) => c.GetAsync("https://github.com/ggml-org/llama.cpp/releases", token),
            ct);
        listResp.EnsureSuccessStatusCode();

        var listHtml = await listResp.Content.ReadAsStringAsync(ct);
        var tags = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (Match m in ReleaseBuildTagRegex().Matches(listHtml))
        {
            var tag = m.Groups[1].Value;
            if (seen.Add(tag))
            {
                tags.Add(tag);
                if (tags.Count >= 5)
                    break;
            }
        }

        string? fallbackUrl = null;
        string? fallbackName = null;

        foreach (var tag in tags)
        {
            using var assetsResp = await SendWithFallbackAsync(
                (c, token) => c.GetAsync($"https://github.com/ggml-org/llama.cpp/releases/expanded_assets/{Uri.EscapeDataString(tag)}", token),
                ct);
            if (!assetsResp.IsSuccessStatusCode)
                continue;

            var html = await assetsResp.Content.ReadAsStringAsync(ct);
            foreach (Match match in ReleaseAssetHrefRegex().Matches(html))
            {
                var href = match.Groups[1].Value;
                var slash = href.LastIndexOf('/');
                var name = slash >= 0 ? href[(slash + 1)..] : href;
                if (name.EndsWith(preferredSuffix, StringComparison.OrdinalIgnoreCase))
                    return ("https://github.com" + href, name);

                if (fallbackUrl == null && name.EndsWith(fallbackSuffix, StringComparison.OrdinalIgnoreCase))
                {
                    fallbackUrl = "https://github.com" + href;
                    fallbackName = name;
                }
            }
        }

        return (fallbackUrl, fallbackName);
    }

    public async Task DownloadModelAsync(LocalModelPreset preset)
    {
        if (IsDownloading) return;
        downloadCts = new CancellationTokenSource();
        var ct = downloadCts.Token;

        IsDownloading = true;
        DownloadProgress = 0f;
        DownloadLabel = $"Starting {preset.FileName}...";

        Directory.CreateDirectory(modelsDir);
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
            StatusMessage = "AI engine not downloaded yet.";
            return false;
        }

        var modelPath = GetActiveModelPath();
        if (!File.Exists(modelPath))
        {
            State = LocalServerState.Error;
            StatusMessage = "Selected model not downloaded yet.";
            return false;
        }

        var requestedGpuLayers = Math.Clamp(config.GpuLayers, 0, 99);
        var started = await TryStartWithGpuLayersAsync(modelPath, requestedGpuLayers);
        if (!started && requestedGpuLayers > 0)
        {
            log.Warning("GPU start failed; retrying on CPU only.");
            StatusMessage = "GPU failed, retrying on CPU...";
            started = await TryStartWithGpuLayersAsync(modelPath, 0);
        }

        return started;
    }

    private async Task<bool> TryStartWithGpuLayersAsync(string modelPath, int gpuLayers)
    {
        State = LocalServerState.Starting;
        StatusMessage = gpuLayers == 0 ? "Starting local AI (CPU)..." : "Starting local AI...";

        try
        {
            StopProcessOnly();
            KillOrphanedRuntimeProcesses();
            Interlocked.Exchange(ref parsedGpuBufferBytes, 0);
            VramUsageBytes = 0;
            IsRunningOnGpu = gpuLayers > 0;

            var args = $"-m \"{modelPath}\" --host 127.0.0.1 --port {config.LocalPort} -c {Math.Clamp(config.ContextSize, 512, 4096)} -ngl {gpuLayers} --no-webui";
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
                if (string.IsNullOrWhiteSpace(e.Data))
                    return;

                TryAccumulateGpuBufferBytes(e.Data);
                log.Debug($"[llama-server] {e.Data}");
            };
            proc.Exited += (_, _) =>
            {
                if (State == LocalServerState.Running)
                {
                    StopVramPolling();
                    IsRunningOnGpu = false;
                    VramUsageBytes = 0;
                    State = LocalServerState.Stopped;
                    StatusMessage = "Stopped";
                }
            };

            if (!proc.Start())
                throw new InvalidOperationException("Couldn't start the local AI engine.");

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
                    throw new InvalidOperationException($"Local AI stopped early (code {proc.ExitCode}).");

                try
                {
                    using var r = await healthHttp.GetAsync(healthUrl);
                    if (r.IsSuccessStatusCode)
                    {
                        State = LocalServerState.Running;
                        WasIdleStopped = false;
                        TouchActivity();
                        LoadedModelPath = modelPath;
                        IsRunningOnGpu = gpuLayers > 0;
                        if (IsRunningOnGpu)
                            RefreshVramUsage(proc.Id);
                        StartVramPolling(proc.Id);
                        StatusMessage = FormatRunningStatus();
                        var modeTag = IsRunningOnGpu ? "GPU" : "CPU";
                        log.Info($"Local llama-server ready on port {config.LocalPort} ({modeTag}) with {Path.GetFileName(modelPath)}.");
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
            StatusMessage = "Timed out waiting for local AI to load.";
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

    public void Stop() => StopInternal(isIdleStop: false);

    private void StopInternal(bool isIdleStop)
    {
        StopVramPolling();
        StopProcessOnly();
        KillOrphanedRuntimeProcesses();
        LoadedModelPath = string.Empty;
        IsRunningOnGpu = false;
        VramUsageBytes = 0;
        Interlocked.Exchange(ref parsedGpuBufferBytes, 0);
        State = LocalServerState.Stopped;
        WasIdleStopped = isIdleStop;
        StatusMessage = isIdleStop
            ? $"Idle-stopped ({config.LocalIdleUnloadMinutes}m). Wakes on next message."
            : "Stopped";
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
        using var resp = await SendWithFallbackAsync(
            (c, token) => c.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, token),
            ct);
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
        StopVramPolling();
        StopProcessOnly();
        http.Dispose();
        directHttp.Dispose();
    }

    private string FormatRunningStatus()
    {
        if (!IsRunningOnGpu)
            return "Running (CPU)";

        var bytes = VramUsageBytes > 0 ? VramUsageBytes : Interlocked.Read(ref parsedGpuBufferBytes);
        if (bytes <= 0)
            return "Running (GPU)";

        var gb = bytes / 1073741824.0;
        return $"Running (GPU - {gb:F1}GB)";
    }

    private void StartVramPolling(int pid)
    {
        StopVramPolling();
        var cts = new CancellationTokenSource();
        vramPollCts = cts;
        var ct = cts.Token;

        _ = Task.Run(async () =>
        {
            while (!ct.IsCancellationRequested && State == LocalServerState.Running)
            {
                try
                {
                    await Task.Delay(3000, ct);
                    if (ct.IsCancellationRequested || State != LocalServerState.Running)
                        break;

                    if (IsRunningOnGpu)
                    {
                        RefreshVramUsage(pid);
                        if (State == LocalServerState.Running)
                            StatusMessage = FormatRunningStatus();
                    }

                    var idleMinutes = config.LocalIdleUnloadMinutes;
                    if (idleMinutes > 0)
                    {
                        var lastTicks = Interlocked.Read(ref lastActivityTicks);
                        var idleFor = DateTime.UtcNow - new DateTime(lastTicks, DateTimeKind.Utc);
                        if (idleFor.TotalMinutes >= idleMinutes)
                        {
                            log.Info($"Local AI idle for {idleFor.TotalMinutes:F1}m; stopping to free memory.");
                            StopInternal(isIdleStop: true);
                            break;
                        }
                    }
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch
                {
                    // Ignore transient counter read errors
                }
            }
        }, ct);
    }

    private void StopVramPolling()
    {
        var cts = Interlocked.Exchange(ref vramPollCts, null);
        if (cts == null)
            return;
        try { cts.Cancel(); } catch { }
        cts.Dispose();
    }

    private void RefreshVramUsage(int pid)
    {
        var pdhBytes = QueryProcessDedicatedVramBytes(pid);
        var fallbackBytes = Interlocked.Read(ref parsedGpuBufferBytes);
        VramUsageBytes = pdhBytes > 0 ? pdhBytes : fallbackBytes;
    }

    private void TryAccumulateGpuBufferBytes(string line)
    {
        var match = GpuBufferRegex().Match(line);
        if (!match.Success)
            return;

        if (!double.TryParse(match.Groups[1].Value, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var val) || val <= 0)
            return;

        var bytes = match.Groups[2].Value.ToLowerInvariant() switch
        {
            "gib" => (long)(val * 1073741824.0),
            "gb" => (long)(val * 1000000000.0),
            "mib" => (long)(val * 1048576.0),
            "mb" => (long)(val * 1000000.0),
            _ => 0L,
        };

        if (bytes > 0)
            Interlocked.Add(ref parsedGpuBufferBytes, bytes);
    }

    private static long QueryProcessDedicatedVramBytes(int pid)
    {
        if (pid <= 0)
            return 0;

        IntPtr query = IntPtr.Zero;
        IntPtr buffer = IntPtr.Zero;
        try
        {
            if (PdhOpenQuery(null, IntPtr.Zero, out query) != 0)
                return 0;

            var counterPath = $@"\GPU Process Memory(pid_{pid}_*)\Dedicated Usage";
            if (PdhAddEnglishCounterW(query, counterPath, IntPtr.Zero, out var counter) != 0)
                return 0;

            if (PdhCollectQueryData(query) != 0)
                return 0;

            uint bufferSize = 0;
            uint itemCount = 0;
            const uint PDH_FMT_LARGE = 0x00000400;
            const uint PDH_MORE_DATA = 0x800007D2;

            var status = PdhGetFormattedCounterArrayW(counter, PDH_FMT_LARGE, ref bufferSize, ref itemCount, IntPtr.Zero);
            if (status != PDH_MORE_DATA || bufferSize == 0)
                return 0;

            buffer = Marshal.AllocHGlobal((int)bufferSize);
            status = PdhGetFormattedCounterArrayW(counter, PDH_FMT_LARGE, ref bufferSize, ref itemCount, buffer);
            if (status != 0 || itemCount == 0)
                return 0;

            long total = 0;
            var itemSize = Marshal.SizeOf<PdhFmtCounterValueItem>();
            for (var i = 0; i < itemCount; i++)
            {
                var item = Marshal.PtrToStructure<PdhFmtCounterValueItem>(IntPtr.Add(buffer, i * itemSize));
                if (item.FmtValue.CStatus == 0 && item.FmtValue.LongValue > 0)
                    total += item.FmtValue.LongValue;
            }

            return total;
        }
        catch
        {
            return 0;
        }
        finally
        {
            if (buffer != IntPtr.Zero)
                Marshal.FreeHGlobal(buffer);
            if (query != IntPtr.Zero)
                PdhCloseQuery(query);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PdhFmtCounterValue
    {
        public uint CStatus;
        public long LongValue;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PdhFmtCounterValueItem
    {
        public IntPtr SzName;
        public PdhFmtCounterValue FmtValue;
    }

    [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
    private static extern uint PdhOpenQuery(string? szDataSource, IntPtr dwUserData, out IntPtr phQuery);

    [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
    private static extern uint PdhAddEnglishCounterW(IntPtr hQuery, string szFullCounterPath, IntPtr dwUserData, out IntPtr phCounter);

    [DllImport("pdh.dll")]
    private static extern uint PdhCollectQueryData(IntPtr hQuery);

    [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
    private static extern uint PdhGetFormattedCounterArrayW(IntPtr hCounter, uint dwFormat, ref uint lpdwBufferSize, ref uint lpdwItemCount, IntPtr itemBuffer);

    [DllImport("pdh.dll")]
    private static extern uint PdhCloseQuery(IntPtr hQuery);

    [GeneratedRegex(@"\b(?:Vulkan|CUDA|ROCm|SYCL|Metal)\d*\s+[^=]*buffer size\s*=\s*([\d.]+)\s*(MiB|GiB|MB|GB)", RegexOptions.IgnoreCase)]
    private static partial Regex GpuBufferRegex();

    [GeneratedRegex(@"/ggml-org/llama\.cpp/releases/tag/(b\d+)", RegexOptions.IgnoreCase)]
    private static partial Regex ReleaseBuildTagRegex();

    [GeneratedRegex(@"href=""(/ggml-org/llama\.cpp/releases/download/[^""]+\.zip)""", RegexOptions.IgnoreCase)]
    private static partial Regex ReleaseAssetHrefRegex();
}
