using System.Numerics;
using Babel.Models;
using Babel.Services;
using Dalamud.Bindings.ImGui;
using Dalamud.Game.Text;
using Dalamud.Interface.Utility.Raii;
using Dalamud.Interface.Windowing;

namespace Babel.Windows;

public sealed class ConfigWindow : Window
{
    private readonly Configuration config;
    private readonly LocalServerManager localServer;
    private readonly TranslationService translator;
    private readonly ChatMonitor chatMonitor;
    private readonly LogWindow logWindow;
    private readonly LiveChatWindow liveChatWindow;

    private string testInput = "よろしくお願いします！基本散開で大丈夫ですか？";
    private string testOutput = string.Empty;
    private string testMeta = string.Empty;
    private bool isTesting;

    private static readonly TranslationEntry PreviewEntry = new()
    {
        Timestamp = DateTime.Now,
        ChannelType = XivChatType.Party,
        ChannelTag = "Party",
        SenderName = "Y'shtola Rhul",
        SenderWorld = "Tonberry",
        OriginalText = "よろしくお願いします！基本散開で大丈夫ですか？",
        TranslatedText = "Nice to meet you! Is standard spread okay?",
        LatencyMs = 140,
    };

    public ConfigWindow(
        Configuration config,
        LocalServerManager localServer,
        TranslationService translator,
        ChatMonitor chatMonitor,
        LogWindow logWindow,
        LiveChatWindow liveChatWindow)
        : base($"Babel v{typeof(Plugin).Assembly.GetName().Version?.ToString(3) ?? "0.3.4"}###BabelConfigWindow")
    {
        this.config = config;
        this.localServer = localServer;
        this.translator = translator;
        this.chatMonitor = chatMonitor;
        this.logWindow = logWindow;
        this.liveChatWindow = liveChatWindow;

        SizeConstraints = new WindowSizeConstraints
        {
            MinimumSize = new Vector2(520, 420),
            MaximumSize = new Vector2(1200, 960),
        };
        Size = new Vector2(600, 540);
        SizeCondition = ImGuiCond.FirstUseEver;
    }

    public override void Draw()
    {
        DrawHeaderBar();
        LogWindow.DrawProgressBarIfBusy(translator);
        ImGui.Separator();

        using var tabBar = ImRaii.TabBar("##BabelTabs");
        if (!tabBar.Success)
            return;

        using (var tab = ImRaii.TabItem("Model & Backend"))
        {
            if (tab.Success)
                DrawBackendTab();
        }

        using (var tab = ImRaii.TabItem("Channels"))
        {
            if (tab.Success)
                DrawChannelsTab();
        }

        using (var tab = ImRaii.TabItem("Output & Preview"))
        {
            if (tab.Success)
                DrawOutputTab();
        }
    }

    private void DrawHeaderBar()
    {
        var enabled = config.Enabled;
        if (ImGui.Checkbox("Enable Translation", ref enabled))
        {
            config.Enabled = enabled;
            config.Save();
        }

        ImGui.SameLine(0, 16);
        var (statusColor, statusText) = GetBackendStatus();
        ImGui.TextColored(statusColor, $"● {statusText}");

        if (config.BackendMode == BackendMode.ManagedLocal && (localServer.State == LocalServerState.Running || localServer.State == LocalServerState.Starting))
        {
            ImGui.SameLine(0, 8);
            using var stopColor = ImRaii.PushColor(ImGuiCol.Button, new Vector4(0.55f, 0.20f, 0.20f, 0.85f));
            if (ImGui.SmallButton("Stop Runtime"))
                localServer.Stop();
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("Close llama-server.exe and free VRAM immediately.");
        }

        var btnWidth = 90f;
        var totalWidth = btnWidth * 2 + 6f;
        var avail = ImGui.GetContentRegionAvail().X;
        if (avail > totalWidth + 8)
        {
            ImGui.SameLine(ImGui.GetWindowContentRegionMax().X - totalWidth);
            if (ImGui.Button("Live Chat", new Vector2(btnWidth, 0)))
                liveChatWindow.Toggle();
            ImGui.SameLine(0, 6);
            if (ImGui.Button("Log Window", new Vector2(btnWidth, 0)))
                logWindow.Toggle();
        }
    }

    private (Vector4 Color, string Text) GetBackendStatus()
    {
        if (config.BackendMode == BackendMode.ManagedLocal)
        {
            return localServer.State switch
            {
                LocalServerState.Running => (new Vector4(0.45f, 0.85f, 0.55f, 1f), localServer.StatusMessage),
                LocalServerState.Starting => (new Vector4(0.95f, 0.80f, 0.40f, 1f), "Starting local model..."),
                LocalServerState.Error => (new Vector4(0.95f, 0.45f, 0.45f, 1f), localServer.StatusMessage),
                _ => (new Vector4(0.65f, 0.65f, 0.70f, 1f), localServer.StatusMessage),
            };
        }

        if (config.BackendMode == BackendMode.ExternalLocal)
            return (new Vector4(0.55f, 0.78f, 0.98f, 1f), $"External: {config.ExternalModel}");

        var hasKey = !string.IsNullOrWhiteSpace(config.ApiKey);
        return hasKey
            ? (new Vector4(0.45f, 0.85f, 0.55f, 1f), $"API: {config.ApiModel}")
            : (new Vector4(0.95f, 0.75f, 0.40f, 1f), "API key not set");
    }

    private void DrawBackendTab()
    {
        ImGui.Spacing();

        var mode = (int)config.BackendMode;
        ImGui.SetNextItemWidth(260);
        if (ImGui.Combo("Backend", ref mode, "Managed Local AI (llama.cpp)\0External Local (Ollama / LM Studio)\0API Key (OpenAI / Gemini / DeepSeek)\0"))
        {
            config.BackendMode = (BackendMode)mode;
            config.Save();
            translator.ClearCache();
        }

        ImGui.Spacing();
        ImGui.Separator();
        ImGui.Spacing();

        switch (config.BackendMode)
        {
            case BackendMode.ManagedLocal:
                DrawManagedLocalSection();
                break;
            case BackendMode.ExternalLocal:
                DrawExternalLocalSection();
                break;
            case BackendMode.ApiKey:
                DrawApiSection();
                break;
        }

        ImGui.Spacing();
        ImGui.Separator();
        ImGui.Spacing();
        DrawTestTranslateSection();
    }

    private void DrawManagedLocalSection()
    {
        var currentPreset = ModelPresets.GetLocalPreset(config.SelectedLocalPresetId);
        ImGui.SetNextItemWidth(-1);
        using (var combo = ImRaii.Combo("##ModelPreset", $"{currentPreset.Label}  ({currentPreset.VramLabel})"))
        {
            if (combo.Success)
            {
                foreach (var preset in ModelPresets.LocalModels)
                {
                    var selected = preset.Id == config.SelectedLocalPresetId;
                    var installedTag = localServer.HasPresetModel(preset) ? " [Downloaded]" : string.Empty;
                    if (ImGui.Selectable($"{preset.Label}  ({preset.VramLabel}){installedTag}", selected))
                    {
                        if (config.SelectedLocalPresetId != preset.Id)
                        {
                            config.SelectedLocalPresetId = preset.Id;
                            config.CustomGgufPath = string.Empty;
                            config.Save();
                            translator.ClearCache();

                            if (localServer.State == LocalServerState.Running)
                            {
                                if (localServer.HasPresetModel(preset))
                                    _ = localServer.RestartAsync();
                                else
                                    localServer.Stop();
                            }
                        }
                    }

                    if (selected)
                        ImGui.SetItemDefaultFocus();
                }
            }
        }

        ImGui.TextDisabled(currentPreset.Note);
        ImGui.Spacing();

        // Runtime & model setup row
        using (var table = ImRaii.Table("##LocalSetupTable", 3, ImGuiTableFlags.SizingStretchProp))
        {
            if (table.Success)
            {
                ImGui.TableSetupColumn("Component", ImGuiTableColumnFlags.WidthFixed, 90);
                ImGui.TableSetupColumn("Status", ImGuiTableColumnFlags.WidthStretch);
                ImGui.TableSetupColumn("Action", ImGuiTableColumnFlags.WidthFixed, 175);

                // Runtime row
                ImGui.TableNextRow();
                ImGui.TableNextColumn();
                ImGui.AlignTextToFramePadding();
                ImGui.TextUnformatted("Runtime");
                ImGui.TableNextColumn();
                ImGui.AlignTextToFramePadding();
                if (localServer.HasRuntime)
                    ImGui.TextColored(new Vector4(0.45f, 0.85f, 0.55f, 1f), "llama-server.exe ready (Vulkan)");
                else
                    ImGui.TextColored(new Vector4(0.95f, 0.75f, 0.40f, 1f), "Not downloaded");
                ImGui.TableNextColumn();
                using (ImRaii.Disabled(localServer.IsDownloading))
                {
                    if (ImGui.Button(localServer.HasRuntime ? "Update Runtime" : "Download Runtime", new Vector2(-1, 0)))
                        _ = localServer.DownloadRuntimeAsync();
                }

                // Model row
                ImGui.TableNextRow();
                ImGui.TableNextColumn();
                ImGui.AlignTextToFramePadding();
                ImGui.TextUnformatted("Model");
                ImGui.TableNextColumn();
                ImGui.AlignTextToFramePadding();
                if (localServer.HasActiveModel())
                    ImGui.TextColored(new Vector4(0.45f, 0.85f, 0.55f, 1f), Path.GetFileName(localServer.GetActiveModelPath()));
                else
                    ImGui.TextColored(new Vector4(0.95f, 0.75f, 0.40f, 1f), $"{currentPreset.FileName} missing");
                ImGui.TableNextColumn();
                using (ImRaii.Disabled(localServer.IsDownloading))
                {
                    var hasSelectedPreset = localServer.HasPresetModel(currentPreset);
                    if (hasSelectedPreset)
                    {
                        if (ImGui.Button("Re-download", new Vector2(105, 0)))
                            _ = localServer.DownloadModelAsync(currentPreset);
                        ImGui.SameLine(0, 4);
                        using var delColor = ImRaii.PushColor(ImGuiCol.Button, new Vector4(0.55f, 0.20f, 0.20f, 0.85f));
                        if (ImGui.Button("Delete", new Vector2(-1, 0)))
                            localServer.DeleteModelFile(localServer.GetPresetModelPath(currentPreset));
                        if (ImGui.IsItemHovered())
                            ImGui.SetTooltip($"Delete {currentPreset.FileName} from disk.");
                    }
                    else
                    {
                        if (ImGui.Button("Download Model", new Vector2(-1, 0)))
                            _ = localServer.DownloadModelAsync(currentPreset);
                    }
                }
            }
        }

        if (localServer.IsDownloading)
        {
            ImGui.Spacing();
            ImGui.ProgressBar(localServer.DownloadProgress, new Vector2(-80, 0), localServer.DownloadLabel);
            ImGui.SameLine();
            if (ImGui.Button("Cancel", new Vector2(-1, 0)))
                localServer.CancelDownload();
        }
        else if (!string.IsNullOrEmpty(localServer.DownloadLabel) && localServer.DownloadLabel.Contains("failed", StringComparison.OrdinalIgnoreCase))
        {
            ImGui.Spacing();
            ImGui.PushTextWrapPos(0f);
            ImGui.TextColored(new Vector4(0.95f, 0.45f, 0.45f, 1f), localServer.DownloadLabel);
            ImGui.PopTextWrapPos();
        }

        ImGui.Spacing();

        var isRunning = localServer.State == LocalServerState.Running;
        var isStarting = localServer.State == LocalServerState.Starting;
        var activeModelPath = localServer.GetActiveModelPath();
        var modelMismatch = isRunning && !string.Equals(localServer.LoadedModelPath, activeModelPath, StringComparison.OrdinalIgnoreCase);

        using (ImRaii.Disabled(isStarting || localServer.IsDownloading || !localServer.HasRuntime || !localServer.HasActiveModel()))
        {
            if (isRunning)
            {
                if (ImGui.Button("Stop Server", new Vector2(110, 0)))
                    localServer.Stop();
                ImGui.SameLine();
                if (ImGui.Button(modelMismatch ? "Load Selected Model" : "Restart Server", new Vector2(140, 0)))
                {
                    translator.ClearCache();
                    _ = localServer.RestartAsync();
                }
            }
            else
            {
                if (ImGui.Button(isStarting ? "Starting..." : "Start Server", new Vector2(120, 0)))
                {
                    translator.ClearCache();
                    _ = localServer.StartAsync();
                }
            }
        }

        ImGui.SameLine();
        var autoStart = config.AutoStartLocalServer;
        if (ImGui.Checkbox("Auto-start on first message", ref autoStart))
        {
            config.AutoStartLocalServer = autoStart;
            config.Save();
        }

        var downloadedModels = localServer.GetDownloadedModels();
        var totalGb = downloadedModels.Sum(m => m.SizeBytes) / 1073741824.0;
        if (ImGui.TreeNode($"Downloaded Models ({downloadedModels.Count} · {totalGb:F2} GB)##DownloadedModels"))
        {
            if (downloadedModels.Count == 0)
            {
                ImGui.TextDisabled("No GGUF models downloaded.");
            }
            else
            {
                foreach (var m in downloadedModels)
                {
                    using var _ = ImRaii.PushId(m.FileName);
                    var sizeText = m.SizeBytes >= 1073741824L
                        ? $"{m.SizeBytes / 1073741824.0:F2} GB"
                        : $"{m.SizeBytes / 1048576.0:F0} MB";

                    using (ImRaii.Disabled(localServer.IsDownloading))
                    using (ImRaii.PushColor(ImGuiCol.Button, new Vector4(0.55f, 0.20f, 0.20f, 0.85f)))
                    {
                        if (ImGui.SmallButton("Delete"))
                            localServer.DeleteModelFile(m.FullPath);
                    }

                    ImGui.SameLine(0, 8);
                    ImGui.TextUnformatted(m.FileName);
                    ImGui.SameLine(0, 8);
                    ImGui.TextDisabled($"({sizeText})");
                }
            }

            if (ImGui.SmallButton("Open Models Folder"))
                localServer.OpenModelsFolder();

            ImGui.TreePop();
        }

        if (ImGui.TreeNode("Advanced Local Settings"))
        {
            var port = config.LocalPort;
            ImGui.SetNextItemWidth(120);
            if (ImGui.InputInt("Local Port", ref port))
            {
                config.LocalPort = Math.Clamp(port, 1024, 65535);
                config.Save();
            }

            var ngl = config.GpuLayers;
            ImGui.SetNextItemWidth(120);
            if (ImGui.InputInt("GPU Layers (99 = full GPU, 0 = CPU)", ref ngl))
            {
                config.GpuLayers = Math.Clamp(ngl, 0, 99);
                config.Save();
            }

            var ctx = config.ContextSize;
            ImGui.SetNextItemWidth(120);
            if (ImGui.InputInt("Context Size", ref ctx, 256))
            {
                config.ContextSize = Math.Clamp(ctx, 512, 4096);
                config.Save();
            }
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("Lower context (1024) keeps KV cache VRAM minimal for short chat lines.");

            var customPath = config.CustomGgufPath;
            ImGui.SetNextItemWidth(-1);
            if (ImGui.InputTextWithHint("##CustomGguf", "Optional custom .gguf file path (overrides preset)", ref customPath, 512))
            {
                config.CustomGgufPath = customPath;
                config.Save();
            }

            ImGui.TreePop();
        }
    }

    private void DrawExternalLocalSection()
    {
        if (ImGui.SmallButton("Ollama preset"))
        {
            config.ExternalBaseUrl = "http://127.0.0.1:11434/v1";
            config.ExternalModel = "qwen2.5:1.5b";
            config.Save();
        }
        ImGui.SameLine();
        if (ImGui.SmallButton("LM Studio preset"))
        {
            config.ExternalBaseUrl = "http://127.0.0.1:1234/v1";
            config.ExternalModel = "local-model";
            config.Save();
        }

        ImGui.Spacing();

        var url = config.ExternalBaseUrl;
        ImGui.SetNextItemWidth(-1);
        if (ImGui.InputText("Base URL", ref url, 256))
        {
            config.ExternalBaseUrl = url;
            config.Save();
        }

        var model = config.ExternalModel;
        ImGui.SetNextItemWidth(-1);
        if (ImGui.InputText("Model Name", ref model, 128))
        {
            config.ExternalModel = model;
            config.Save();
        }
    }

    private void DrawApiSection()
    {
        var current = ModelPresets.ApiProviders.FirstOrDefault(p => p.Id == config.ApiProviderId) ?? ModelPresets.ApiProviders[0];
        ImGui.SetNextItemWidth(260);
        using (var combo = ImRaii.Combo("Provider", current.Label))
        {
            if (combo.Success)
            {
                foreach (var p in ModelPresets.ApiProviders)
                {
                    if (ImGui.Selectable(p.Label, p.Id == config.ApiProviderId))
                    {
                        config.ApiProviderId = p.Id;
                        if (p.Id != "custom")
                        {
                            config.ApiBaseUrl = p.BaseUrl;
                            config.ApiModel = p.DefaultModel;
                        }
                        config.Save();
                    }
                }
            }
        }

        var apiUrl = config.ApiBaseUrl;
        ImGui.SetNextItemWidth(-1);
        if (ImGui.InputText("Base URL", ref apiUrl, 256))
        {
            config.ApiBaseUrl = apiUrl;
            config.Save();
        }

        var apiModel = config.ApiModel;
        ImGui.SetNextItemWidth(-1);
        if (ImGui.InputText("Model", ref apiModel, 128))
        {
            config.ApiModel = apiModel;
            config.Save();
        }

        var apiKey = config.ApiKey;
        ImGui.SetNextItemWidth(-1);
        if (ImGui.InputTextWithHint("API Key", current.KeyHint, ref apiKey, 256, ImGuiInputTextFlags.Password))
        {
            config.ApiKey = apiKey;
            config.Save();
        }
    }

    private void DrawTestTranslateSection()
    {
        ImGui.TextUnformatted("Test Translation");
        ImGui.SetNextItemWidth(-100);
        ImGui.InputText("##TestInput", ref testInput, 512);
        ImGui.SameLine();

        using (ImRaii.Disabled(isTesting || string.IsNullOrWhiteSpace(testInput)))
        {
            if (ImGui.Button(isTesting ? "..." : "Translate", new Vector2(-1, 0)))
            {
                isTesting = true;
                testOutput = string.Empty;
                testMeta = "Translating...";
                var inputCopy = testInput;
                _ = Task.Run(async () =>
                {
                    var res = await translator.TranslateAsync(inputCopy, "Test translation");
                    if (!string.IsNullOrEmpty(res.Error))
                    {
                        testOutput = string.Empty;
                        testMeta = $"Error: {res.Error}";
                    }
                    else
                    {
                        testOutput = res.Text;
                        testMeta = res.FromCache ? "Cached (0 ms)" : $"{res.LatencyMs} ms";
                    }
                    isTesting = false;
                });
            }
        }

        if (!string.IsNullOrEmpty(testOutput))
        {
            ImGui.PushTextWrapPos(0f);
            ImGui.TextColored(new Vector4(0.65f, 0.90f, 0.72f, 1f), testOutput);
            ImGui.PopTextWrapPos();
        }
        if (!string.IsNullOrEmpty(testMeta))
            ImGui.TextDisabled(testMeta);
    }

    private void DrawChannelsTab()
    {
        ImGui.Spacing();

        var filter = (int)config.LanguageFilter;
        ImGui.SetNextItemWidth(250);
        if (ImGui.Combo("Auto-Translate Filter", ref filter, "All languages (auto-detect)\0Non-ASCII languages only\0Japanese only (Kana / Kanji)\0"))
        {
            config.LanguageFilter = (LanguageFilterMode)filter;
            config.Save();
        }
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Auto-detect translates any foreign language (JP, ZH, KO, ES, FR, DE, ID, TL, etc.) and skips plain English.");

        ImGui.SameLine(0, 14);
        var targetLang = config.TargetLanguage;
        ImGui.SetNextItemWidth(110);
        if (ImGui.InputText("Target", ref targetLang, 48))
        {
            config.TargetLanguage = targetLang;
            config.Save();
        }

        var ignoreSelf = config.IgnoreOwnMessages;
        if (ImGui.Checkbox("Ignore my own messages", ref ignoreSelf))
        {
            config.IgnoreOwnMessages = ignoreSelf;
            config.Save();
        }
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Don't auto-translate messages sent by your character. Manual T button in Live Chat still works.");

        ImGui.SameLine(0, 14);
        var glossary = config.IncludeFfxivGlossary;
        if (ImGui.Checkbox("FFXIV term glossary", ref glossary))
        {
            config.IncludeFfxivGlossary = glossary;
            config.Save();
        }
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Hints common JP raid/party terms like 散開, 頭割り, よろしく, お疲れ様.");

        var cacheOn = config.EnablePhraseCache;
        if (ImGui.Checkbox($"Cache repeated phrases ({translator.CacheCount})", ref cacheOn))
        {
            config.EnablePhraseCache = cacheOn;
            config.Save();
        }
        ImGui.SameLine();
        if (ImGui.SmallButton("Clear Cache"))
            translator.ClearCache();

        ImGui.Spacing();
        ImGui.Separator();
        ImGui.Spacing();

        DrawChannelGroup("General", 3);
        DrawChannelGroup("Group", 3);
        DrawChannelGroup("CWLS", 4);
        DrawChannelGroup("Linkshells", 4);
    }

    private void DrawChannelGroup(string groupName, int columns)
    {
        var items = ModelPresets.PlayerChannels.Where(c => c.Group == groupName).ToList();

        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted(groupName);
        ImGui.SameLine(0, 12);
        if (ImGui.SmallButton($"All##{groupName}"))
        {
            foreach (var item in items)
                config.EnabledChannels.Add(item.Type);
            config.Save();
        }
        ImGui.SameLine();
        if (ImGui.SmallButton($"None##{groupName}"))
        {
            foreach (var item in items)
                config.EnabledChannels.Remove(item.Type);
            config.Save();
        }

        using (var table = ImRaii.Table($"##Ch_{groupName}", columns, ImGuiTableFlags.SizingStretchSame))
        {
            if (table.Success)
            {
                foreach (var item in items)
                {
                    ImGui.TableNextColumn();
                    var on = config.EnabledChannels.Contains(item.Type);
                    if (ImGui.Checkbox($"{item.Name}##{(int)item.Type}", ref on))
                    {
                        if (on) config.EnabledChannels.Add(item.Type);
                        else config.EnabledChannels.Remove(item.Type);
                        config.Save();
                    }
                }
            }
        }

        ImGui.Spacing();
    }

    private void DrawOutputTab()
    {
        ImGui.Spacing();

        // --- /echo section ---
        var toEcho = config.OutputToEcho;
        if (ImGui.Checkbox("Print to Chat (/echo)", ref toEcho))
        {
            config.OutputToEcho = toEcho;
            config.Save();
        }

        using (ImRaii.Disabled(!config.OutputToEcho))
        {
            ImGui.Indent(12f);

            var prefix = config.EchoPrefix;
            ImGui.SetNextItemWidth(140);
            if (ImGui.InputText("Prefix", ref prefix, 32))
            {
                config.EchoPrefix = prefix;
                config.Save();
            }

            ImGui.SameLine(0, 16);
            var colorOpt = ModelPresets.EchoColors.FirstOrDefault(c => c.UiForegroundId == config.EchoColorId) ?? ModelPresets.EchoColors[0];
            ImGui.SetNextItemWidth(170);
            using (var combo = ImRaii.Combo("Color", colorOpt.Label))
            {
                if (combo.Success)
                {
                    foreach (var opt in ModelPresets.EchoColors)
                    {
                        if (ImGui.Selectable(opt.Label, opt.UiForegroundId == config.EchoColorId))
                        {
                            config.EchoColorId = opt.UiForegroundId;
                            config.Save();
                        }
                    }
                }
            }

            var showTag = config.EchoShowChannelTag;
            if (ImGui.Checkbox("Channel tag", ref showTag)) { config.EchoShowChannelTag = showTag; config.Save(); }
            ImGui.SameLine(0, 12);
            var showWorld = config.EchoShowWorld;
            if (ImGui.Checkbox("Show @World", ref showWorld)) { config.EchoShowWorld = showWorld; config.Save(); }
            ImGui.SameLine(0, 12);
            var showOrig = config.EchoShowOriginal;
            if (ImGui.Checkbox("Append original", ref showOrig)) { config.EchoShowOriginal = showOrig; config.Save(); }

            // Live /echo preview box
            using (var bg = ImRaii.PushColor(ImGuiCol.ChildBg, new Vector4(0.06f, 0.06f, 0.08f, 0.90f)))
            using (var box = ImRaii.Child("##EchoPreview", new Vector2(-1, 44), true))
            {
                if (box.Success)
                {
                    var previewColor = ImGui.ColorConvertU32ToFloat4(colorOpt.PreviewAbgr);
                    ImGui.TextColored(previewColor, BuildEchoPreviewText());
                }
            }

            if (ImGui.SmallButton("Send Test /echo to Chat"))
                chatMonitor.PrintEcho(PreviewEntry);

            ImGui.Unindent(12f);
        }

        ImGui.Spacing();
        ImGui.Separator();
        ImGui.Spacing();

        // --- Translation window section ---
        var toWindow = config.OutputToWindow;
        if (ImGui.Checkbox("Show in Translation Window", ref toWindow))
        {
            config.OutputToWindow = toWindow;
            if (toWindow) logWindow.IsOpen = true;
            config.Save();
        }
        ImGui.SameLine(0, 12);
        if (ImGui.SmallButton(logWindow.IsOpen ? "Hide Window" : "Open Window"))
            logWindow.Toggle();

        ImGui.Indent(12f);

        var wTime = config.WindowShowTimestamps;
        if (ImGui.Checkbox("Timestamps", ref wTime)) { config.WindowShowTimestamps = wTime; config.Save(); }
        ImGui.SameLine(0, 12);
        var wWorld = config.WindowShowWorld;
        if (ImGui.Checkbox("@World##win", ref wWorld)) { config.WindowShowWorld = wWorld; config.Save(); }
        ImGui.SameLine(0, 12);
        var wCompact = config.WindowCompactMode;
        if (ImGui.Checkbox("Compact", ref wCompact)) { config.WindowCompactMode = wCompact; config.Save(); }

        var wOrig = config.WindowShowOriginal;
        if (ImGui.Checkbox("Show original JP", ref wOrig)) { config.WindowShowOriginal = wOrig; config.Save(); }
        ImGui.SameLine(0, 12);
        var wHover = config.WindowOriginalOnHoverOnly;
        if (ImGui.Checkbox("Original on hover only", ref wHover)) { config.WindowOriginalOnHoverOnly = wHover; config.Save(); }

        var wClick = config.WindowClickThrough;
        if (ImGui.Checkbox("Click-through overlay", ref wClick)) { config.WindowClickThrough = wClick; config.Save(); }
        ImGui.SameLine(0, 12);
        var alpha = config.WindowBgAlpha;
        ImGui.SetNextItemWidth(140);
        if (ImGui.SliderFloat("Opacity", ref alpha, 0.15f, 1.0f, "%.2f"))
        {
            config.WindowBgAlpha = alpha;
            config.Save();
        }

        // Live window preview box
        using (var bg = ImRaii.PushColor(ImGuiCol.ChildBg, new Vector4(0.08f, 0.08f, 0.10f, config.WindowBgAlpha)))
        using (var box = ImRaii.Child("##WindowPreview", new Vector2(-1, 74), true))
        {
            if (box.Success)
                LogWindow.DrawEntry(PreviewEntry, 9999, config, interactive: false);
        }

        ImGui.Unindent(12f);
    }

    private string BuildEchoPreviewText()
    {
        var parts = new List<string>();
        if (!string.IsNullOrWhiteSpace(config.EchoPrefix))
            parts.Add(config.EchoPrefix.Trim());
        if (config.EchoShowChannelTag)
            parts.Add($"[{PreviewEntry.ChannelTag}]");
        parts.Add($"{PreviewEntry.FormatSender(config.EchoShowWorld)}: {PreviewEntry.TranslatedText}");
        if (config.EchoShowOriginal)
            parts.Add($"({PreviewEntry.OriginalText})");
        return string.Join(" ", parts);
    }
}
