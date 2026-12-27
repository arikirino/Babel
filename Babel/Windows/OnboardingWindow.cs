using System.Numerics;
using Babel.Models;
using Babel.Services;
using Dalamud.Bindings.ImGui;
using Dalamud.Game.Text;
using Dalamud.Interface.Utility.Raii;
using Dalamud.Interface.Windowing;

namespace Babel.Windows;

public sealed class OnboardingWindow : Window
{
    private const int TotalSteps = 5;

    private static readonly string[] StepLabels =
    [
        "1. Welcome",
        "2. Languages",
        "3. Translator",
        "4. Where to show",
        "5. Try it!",
    ];

    private static readonly TranslationEntry SampleEchoEntry = new()
    {
        Timestamp = DateTime.Now,
        ChannelType = XivChatType.Party,
        ChannelTag = "Party",
        SenderName = "Y'shtola Rhul",
        SenderWorld = "Tonberry",
        OriginalText = "よろしくお願いします！基本散開で大丈夫ですか？",
        TranslatedText = "Let's have a good run! Is standard spread okay?",
        LatencyMs = 120,
    };

    private static readonly (string Id, string ShortName, string EasySummary)[] EasyLocalChoices =
    [
        ("hymt-q4", "Balanced (Recommended)", "Fast, accurate for JP & CN chat. Uses ~1.5 GB graphics memory (1.1 GB download)."),
        ("hymt-q6", "Higher Quality", "A bit smoother if your PC has extra graphics memory. Uses ~2.0 GB (1.5 GB download)."),
        ("hymt-q3", "Lightest (Older PCs / Laptops)", "Smallest download and memory use. Uses ~1.0 GB (0.9 GB download)."),
        ("qwen25-3b-q4", "Tone Control (Qwen 3B)", "Follows Casual / Polite style closely. Uses ~2.5 GB (2.1 GB download)."),
    ];

    private static readonly (XivChatType Type, string Label)[] QuickChannels =
    [
        (XivChatType.Party, "Party"),
        (XivChatType.CrossParty, "Cross-World Party"),
        (XivChatType.Say, "Say"),
        (XivChatType.Alliance, "Alliance"),
        (XivChatType.FreeCompany, "Free Company"),
        (XivChatType.TellIncoming, "Tells (Incoming)"),
        (XivChatType.CrossLinkShell1, "CWLS 1"),
        (XivChatType.Shout, "Shout"),
    ];

    private static readonly Vector4 Green = new(0.45f, 0.85f, 0.55f, 1f);
    private static readonly Vector4 Amber = new(0.95f, 0.78f, 0.40f, 1f);
    private static readonly Vector4 Red = new(0.95f, 0.45f, 0.45f, 1f);
    private static readonly Vector4 Blue = new(0.58f, 0.80f, 0.98f, 1f);
    private static readonly Vector4 Muted = new(0.68f, 0.68f, 0.74f, 1f);
    private static readonly Vector4 AccentBg = new(0.16f, 0.13f, 0.26f, 0.92f);
    private static readonly Vector4 CardBg = new(0.09f, 0.09f, 0.12f, 0.82f);
    private static readonly Vector4 SelectedCardBg = new(0.15f, 0.14f, 0.24f, 0.92f);
    private static readonly Vector4 PrimaryBtn = new(0.30f, 0.24f, 0.52f, 0.95f);
    private static readonly Vector4 PrimaryBtnHover = new(0.38f, 0.31f, 0.64f, 1.0f);
    private static readonly Vector4 FinishBtn = new(0.20f, 0.45f, 0.30f, 0.95f);
    private static readonly Vector4 FinishBtnHover = new(0.26f, 0.56f, 0.38f, 1.0f);

    private readonly Configuration config;
    private readonly LocalServerManager localServer;
    private readonly TranslationService translator;
    private readonly ChatMonitor chatMonitor;
    private readonly Action openConfig;
    private readonly Action openLiveChat;

    private int step;
    private string testInput = "よろしくお願いします！基本散開で大丈夫ですか？";
    private string testTarget = "English";
    private string testOutput = string.Empty;
    private string testStatus = string.Empty;
    private bool testIsError;
    private bool isTesting;

    public OnboardingWindow(
        Configuration config,
        LocalServerManager localServer,
        TranslationService translator,
        ChatMonitor chatMonitor,
        Action openConfig,
        Action openLiveChat)
        : base("Welcome to Babel - Setup Guide###BabelOnboardingWindow")
    {
        this.config = config;
        this.localServer = localServer;
        this.translator = translator;
        this.chatMonitor = chatMonitor;
        this.openConfig = openConfig;
        this.openLiveChat = openLiveChat;

        SizeConstraints = new WindowSizeConstraints
        {
            MinimumSize = new Vector2(560, 460),
            MaximumSize = new Vector2(960, 760),
        };
        Size = new Vector2(640, 530);
        SizeCondition = ImGuiCond.FirstUseEver;
    }

    public void OpenFromStart()
    {
        step = 0;
        testOutput = string.Empty;
        testStatus = string.Empty;
        testIsError = false;
        IsOpen = true;
    }

    public override void Draw()
    {
        DrawStepHeader();
        ImGui.Separator();
        ImGui.Spacing();

        const float footerHeight = 42f;
        using (var body = ImRaii.Child("##OnboardingBody", new Vector2(0, -footerHeight), false))
        {
            if (body.Success)
            {
                switch (step)
                {
                    case 0:
                        DrawWelcomeStep();
                        break;
                    case 1:
                        DrawLanguagesStep();
                        break;
                    case 2:
                        DrawTranslatorStep();
                        break;
                    case 3:
                        DrawOutputStep();
                        break;
                    case 4:
                        DrawTryItStep();
                        break;
                }
            }
        }

        ImGui.Separator();
        ImGui.Spacing();
        DrawFooter();
    }

    private void DrawStepHeader()
    {
        using var tbl = ImRaii.Table("##StepBar", TotalSteps, ImGuiTableFlags.SizingStretchSame);
        if (!tbl.Success)
            return;

        for (var i = 0; i < TotalSteps; i++)
        {
            ImGui.TableNextColumn();
            var isCurrent = i == step;
            var isDone = i < step;

            var btnColor = isCurrent
                ? PrimaryBtn
                : isDone
                    ? new Vector4(0.16f, 0.30f, 0.22f, 0.85f)
                    : new Vector4(0.14f, 0.14f, 0.18f, 0.70f);

            using var col = ImRaii.PushColor(ImGuiCol.Button, btnColor);
            using var hover = ImRaii.PushColor(ImGuiCol.ButtonHovered, PrimaryBtnHover);
            if (ImGui.Button(StepLabels[i], new Vector2(-1, 26f)))
                step = i;
        }
    }

    private void DrawWelcomeStep()
    {
        using (var bg = ImRaii.PushColor(ImGuiCol.ChildBg, AccentBg))
        using (var hero = ImRaii.Child("##WelcomeHero", new Vector2(-1, 78f), true))
        {
            if (hero.Success)
            {
                ImGui.TextColored(Blue, "Babel translates FFXIV chat automatically — right inside the game.");
                ImGui.Spacing();
                ImGui.PushTextWrapPos(0f);
                ImGui.TextUnformatted("This quick 1-minute guide walks you through picking your languages, setting up the translator, and choosing where translations show up. You can replay this guide anytime.");
                ImGui.PopTextWrapPos();
            }
        }

        ImGui.Spacing();
        ImGui.Spacing();

        DrawFeatureCard(
            "1. Read foreign party & say chat",
            "When someone speaks Japanese, Chinese, Korean, or another language, Babel translates it automatically so you can follow along without alt-tabbing.");

        ImGui.Spacing();

        DrawFeatureCard(
            "2. Reply in their language",
            "Type what you want to say in your own language, translate it to JP or CN, check what it means, and send it straight to party chat.");

        ImGui.Spacing();

        DrawFeatureCard(
            "3. Understands FFXIV raid & PF slang",
            "Built-in JP and CN glossaries know terms like tankbuster, stack, spread, Arm's Length, glam, reclear, and job abbreviations — and you can add your own words anytime.");

        ImGui.Spacing();
        ImGui.TextDisabled("Nothing is sent to any server if you pick the free built-in local AI in Step 3.");
    }

    private void DrawLanguagesStep()
    {
        ImGui.TextColored(Blue, "Step 2: Pick your languages");
        ImGui.TextDisabled("Tell Babel what you read, what to translate, and what you usually reply in.");
        ImGui.Spacing();

        using (var bg = ImRaii.PushColor(ImGuiCol.ChildBg, CardBg))
        using (var card = ImRaii.Child("##LangReadCard", new Vector2(-1, 86f), true))
        {
            if (card.Success)
            {
                ImGui.TextUnformatted("What language do you read?");
                ImGui.TextDisabled("Incoming chat will be translated into this language.");
                ImGui.Spacing();
                var target = config.TargetLanguage;
                ImGui.SetNextItemWidth(260f);
                if (ConfigWindow.DrawTargetLanguageCombo("##OnbTargetLang", ref target, shortLabels: false))
                {
                    config.TargetLanguage = target;
                    config.Save();
                    translator.ClearCache();
                }
            }
        }

        ImGui.Spacing();

        using (var bg = ImRaii.PushColor(ImGuiCol.ChildBg, CardBg))
        using (var card = ImRaii.Child("##LangFromCard", new Vector2(-1, 168f), true))
        {
            if (card.Success)
            {
                ImGui.TextUnformatted("Which languages should Babel auto-translate for you?");
                ImGui.TextDisabled("Pick a quick preset or check individual languages below.");
                ImGui.Spacing();

                if (ImGui.Button("JP & CN (Popular)"))
                {
                    config.EnabledSourceLanguages = ["ja", "zh-hans", "zh-hant"];
                    config.Save();
                }
                ImGui.SameLine(0, 6);
                if (ImGui.Button("JP, CN & KR"))
                {
                    config.EnabledSourceLanguages = [.. TranslationOptions.CjkLanguages];
                    config.Save();
                }
                ImGui.SameLine(0, 6);
                if (ImGui.Button("All foreign languages"))
                {
                    config.EnabledSourceLanguages = [.. TranslationOptions.DefaultForeignLanguages];
                    config.Save();
                }

                ImGui.Spacing();
                using var tbl = ImRaii.Table("##OnbQuickLangs", 2, ImGuiTableFlags.SizingStretchSame);
                if (tbl.Success)
                {
                    DrawSourceCheck("ja", "Japanese");
                    DrawSourceCheck("zh-hans", "Chinese (Simplified)");
                    DrawSourceCheck("zh-hant", "Chinese (Traditional)");
                    DrawSourceCheck("ko", "Korean");
                }

                ImGui.TextDisabled($"Currently selected: {TranslationOptions.FormatSelectedSummary(config.EnabledSourceLanguages)}  (More languages are in Settings > Languages)");
            }
        }

        ImGui.Spacing();

        using (var bg = ImRaii.PushColor(ImGuiCol.ChildBg, CardBg))
        using (var card = ImRaii.Child("##LangReplyCard", new Vector2(-1, 86f), true))
        {
            if (card.Success)
            {
                ImGui.TextUnformatted("When you type a reply, which language do you usually translate into?");
                ImGui.TextDisabled("You can switch this anytime right next to the reply box.");
                ImGui.Spacing();
                var composeTarget = config.ComposeTargetLanguage;
                ImGui.SetNextItemWidth(260f);
                if (ConfigWindow.DrawTargetLanguageCombo("##OnbComposeLang", ref composeTarget, shortLabels: false))
                {
                    config.ComposeTargetLanguage = composeTarget;
                    config.Save();
                }
            }
        }
    }

    private void DrawTranslatorStep()
    {
        ImGui.TextColored(Blue, "Step 3: Choose how Babel translates");
        ImGui.TextDisabled("Most people just use Option 1 — it is free, private, and takes one click.");
        ImGui.Spacing();

        // Option 1: Built-in local AI
        var isLocal = config.BackendMode == BackendMode.ManagedLocal;
        using (var bg = ImRaii.PushColor(ImGuiCol.ChildBg, isLocal ? SelectedCardBg : CardBg))
        using (var card = ImRaii.Child("##ModeLocal", new Vector2(-1, isLocal ? 316f : 56f), true))
        {
            if (card.Success)
            {
                if (ImGui.RadioButton("Free Built-in AI on your PC (Recommended)", isLocal))
                {
                    config.BackendMode = BackendMode.ManagedLocal;
                    config.Save();
                    translator.ClearCache();
                }
                ImGui.SameLine(0, 10);
                DrawLocalReadyBadge();

                if (!isLocal)
                {
                    ImGui.TextDisabled("Runs on your PC with no account or fees. Downloads once (~1.1 GB).");
                }
                else
                {
                    ImGui.PushTextWrapPos(0f);
                    ImGui.TextDisabled("Downloads a small translator once and runs on your graphics card. No account, no fees, and you can delete all files in one click from Settings > Model.");
                    ImGui.PopTextWrapPos();
                    ImGui.Spacing();

                    ImGui.TextUnformatted("Pick a size for your PC:");
                    foreach (var (id, shortName, summary) in EasyLocalChoices)
                    {
                        var selected = config.SelectedLocalPresetId == id;
                        var preset = ModelPresets.GetLocalPreset(id);
                        var downloadedTag = localServer.HasPresetModel(preset) ? " [Ready]" : string.Empty;
                        if (ImGui.RadioButton($"{shortName}{downloadedTag}##onb_{id}", selected))
                        {
                            config.SelectedLocalPresetId = id;
                            config.CustomGgufPath = string.Empty;
                            config.Save();
                            translator.ClearCache();
                        }
                        ImGui.Indent(24f);
                        ImGui.PushTextWrapPos(0f);
                        ImGui.TextDisabled(summary);
                        ImGui.PopTextWrapPos();
                        ImGui.Unindent(24f);
                    }

                    ImGui.Spacing();
                    var activePreset = ModelPresets.GetLocalPreset(config.SelectedLocalPresetId);
                    if (localServer.IsDownloading)
                    {
                        ImGui.ProgressBar(localServer.DownloadProgress, new Vector2(-84f, 0), localServer.DownloadLabel);
                        ImGui.SameLine(0, 6);
                        if (ImGui.Button("Cancel", new Vector2(-1, 0)))
                            localServer.CancelDownload();
                    }
                    else if (localServer.State == LocalServerState.Running)
                    {
                        ImGui.TextColored(Green, $"● All set! {localServer.StatusMessage}");
                    }
                    else if (localServer.State == LocalServerState.Starting)
                    {
                        ImGui.TextColored(Amber, "● Starting translator... this takes a few seconds.");
                    }
                    else if (localServer.HasRuntime && localServer.HasActiveModel())
                    {
                        using (ImRaii.PushColor(ImGuiCol.Button, PrimaryBtn))
                        using (ImRaii.PushColor(ImGuiCol.ButtonHovered, PrimaryBtnHover))
                        {
                            if (ImGui.Button("Start Translator Now", new Vector2(180f, 0)))
                                _ = localServer.StartAsync();
                        }
                        ImGui.SameLine(0, 10);
                        ImGui.TextDisabled("Already downloaded — just needs to start.");
                    }
                    else
                    {
                        using (ImRaii.PushColor(ImGuiCol.Button, PrimaryBtn))
                        using (ImRaii.PushColor(ImGuiCol.ButtonHovered, PrimaryBtnHover))
                        {
                            if (ImGui.Button("Download & Start Now (One Click)", new Vector2(240f, 0)))
                                _ = localServer.SetupAndStartAsync(activePreset);
                        }
                        ImGui.SameLine(0, 10);
                        ImGui.TextDisabled($"Downloads ~{activePreset.DownloadSizeLabel} once.");
                    }
                }
            }
        }

        ImGui.Spacing();

        // Option 2: Cloud API Key
        var isApi = config.BackendMode == BackendMode.ApiKey;
        using (var bg = ImRaii.PushColor(ImGuiCol.ChildBg, isApi ? SelectedCardBg : CardBg))
        using (var card = ImRaii.Child("##ModeApi", new Vector2(-1, isApi ? 132f : 52f), true))
        {
            if (card.Success)
            {
                if (ImGui.RadioButton("Use a Cloud API Key (No download, 0 GPU memory)", isApi))
                {
                    config.BackendMode = BackendMode.ApiKey;
                    config.Save();
                    translator.ClearCache();
                }

                if (!isApi)
                {
                    ImGui.TextDisabled("Use your own OpenAI, Google Gemini, DeepSeek, or OpenRouter key.");
                }
                else
                {
                    ImGui.TextDisabled("Great if you have an API key and don't want to download anything.");
                    ImGui.Spacing();

                    var current = ModelPresets.ApiProviders.FirstOrDefault(p => p.Id == config.ApiProviderId) ?? ModelPresets.ApiProviders[0];
                    ImGui.SetNextItemWidth(170f);
                    using (var combo = ImRaii.Combo("Provider##OnbApiProv", current.Label))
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

                    var apiKey = config.ApiKey;
                    ImGui.SetNextItemWidth(-1);
                    if (ImGui.InputTextWithHint("##OnbApiKey", $"Paste your {current.Label} API key ({current.KeyHint})", ref apiKey, 256, ImGuiInputTextFlags.Password))
                    {
                        config.ApiKey = apiKey;
                        config.Save();
                    }
                }
            }
        }

        ImGui.Spacing();

        // Option 3: Ollama / LM Studio
        var isExt = config.BackendMode == BackendMode.ExternalLocal;
        using (var bg = ImRaii.PushColor(ImGuiCol.ChildBg, isExt ? SelectedCardBg : CardBg))
        using (var card = ImRaii.Child("##ModeExt", new Vector2(-1, isExt ? 114f : 52f), true))
        {
            if (card.Success)
            {
                if (ImGui.RadioButton("Connect Ollama or LM Studio (Already running one?)", isExt))
                {
                    config.BackendMode = BackendMode.ExternalLocal;
                    config.Save();
                    translator.ClearCache();
                }

                if (!isExt)
                {
                    ImGui.TextDisabled("For power users already running a local AI app.");
                }
                else
                {
                    if (ImGui.SmallButton("Use Ollama defaults"))
                    {
                        config.ExternalBaseUrl = "http://127.0.0.1:11434/v1";
                        config.ExternalModel = "qwen2.5:1.5b";
                        config.Save();
                    }
                    ImGui.SameLine(0, 6);
                    if (ImGui.SmallButton("Use LM Studio defaults"))
                    {
                        config.ExternalBaseUrl = "http://127.0.0.1:1234/v1";
                        config.ExternalModel = "local-model";
                        config.Save();
                    }

                    var url = config.ExternalBaseUrl;
                    ImGui.SetNextItemWidth(280f);
                    if (ImGui.InputText("Address##OnbExtUrl", ref url, 256)) { config.ExternalBaseUrl = url; config.Save(); }
                    ImGui.SameLine(0, 8);
                    var model = config.ExternalModel;
                    ImGui.SetNextItemWidth(-1);
                    if (ImGui.InputText("##OnbExtModel", ref model, 128)) { config.ExternalModel = model; config.Save(); }
                }
            }
        }
    }

    private void DrawOutputStep()
    {
        ImGui.TextColored(Blue, "Step 4: Choose where translations appear");
        ImGui.TextDisabled("Pick whether you want translations in your normal chat box, a separate window, or both.");
        ImGui.Spacing();

        using (var bg = ImRaii.PushColor(ImGuiCol.ChildBg, CardBg))
        using (var card = ImRaii.Child("##OutEchoCard", new Vector2(-1, 108f), true))
        {
            if (card.Success)
            {
                var toEcho = config.OutputToEcho;
                if (ImGui.Checkbox("Show right inside my normal FFXIV chat box (Recommended)", ref toEcho))
                {
                    config.OutputToEcho = toEcho;
                    config.Save();
                }
                ImGui.TextDisabled("Printed as /echo — only you can see it, never sent to other players.");
                ImGui.Spacing();

                using (ImRaii.Disabled(!config.OutputToEcho))
                {
                    var colorOpt = ModelPresets.EchoColors.FirstOrDefault(c => c.UiForegroundId == config.EchoColorId) ?? ModelPresets.EchoColors[0];
                    ImGui.AlignTextToFramePadding();
                    ImGui.TextUnformatted("Text color:");
                    ImGui.SameLine(0, 8);
                    ImGui.SetNextItemWidth(175f);
                    using (var combo = ImRaii.Combo("##OnbEchoColor", colorOpt.Label))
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
                    ImGui.SameLine(0, 10);
                    if (ImGui.Button("Send a test line to chat"))
                        chatMonitor.PrintEcho(SampleEchoEntry);
                }
            }
        }

        ImGui.Spacing();

        using (var bg = ImRaii.PushColor(ImGuiCol.ChildBg, CardBg))
        using (var card = ImRaii.Child("##OutLiveCard", new Vector2(-1, 78f), true))
        {
            if (card.Success)
            {
                ImGui.TextUnformatted("Popout Live Chat window (Optional)");
                ImGui.TextDisabled("A separate chat box where you can click T on any message and type replies at the bottom.");
                ImGui.Spacing();
                if (ImGui.Button("Open Live Chat window"))
                    openLiveChat();
                ImGui.SameLine(0, 10);
                ImGui.TextDisabled("Or type /babel chat anytime.");
            }
        }

        ImGui.Spacing();

        using (var bg = ImRaii.PushColor(ImGuiCol.ChildBg, CardBg))
        using (var card = ImRaii.Child("##OutChannelsCard", new Vector2(-1, 144f), true))
        {
            if (card.Success)
            {
                ImGui.TextUnformatted("Which chat channels should Babel watch?");
                ImGui.TextDisabled("System messages and battle logs are always ignored.");
                ImGui.Spacing();

                using var tbl = ImRaii.Table("##OnbChGrid", 4, ImGuiTableFlags.SizingStretchSame);
                if (tbl.Success)
                {
                    foreach (var (type, label) in QuickChannels)
                    {
                        ImGui.TableNextColumn();
                        var on = config.EnabledChannels.Contains(type);
                        if (ImGui.Checkbox($"{label}##onbch_{(int)type}", ref on))
                        {
                            if (on) config.EnabledChannels.Add(type);
                            else config.EnabledChannels.Remove(type);
                            config.Save();
                        }
                    }
                }
                ImGui.TextDisabled("Need more Linkshells or CWLS? Check Settings > Channels.");
            }
        }
    }

    private void DrawTryItStep()
    {
        ImGui.TextColored(Blue, "Step 5: Try it out!");
        ImGui.TextDisabled("Click a sample message below (or type your own) to see Babel in action.");
        ImGui.Spacing();

        var notReady = config.BackendMode == BackendMode.ManagedLocal && (!localServer.HasRuntime || !localServer.HasActiveModel());
        if (notReady)
        {
            using var bg = ImRaii.PushColor(ImGuiCol.ChildBg, new Vector4(0.24f, 0.18f, 0.08f, 0.85f));
            using var warn = ImRaii.Child("##NotReadyWarn", new Vector2(-1, 46f), true);
            if (warn.Success)
            {
                ImGui.AlignTextToFramePadding();
                ImGui.TextColored(Amber, "You haven't downloaded the local translator yet.");
                ImGui.SameLine(0, 10);
                if (ImGui.Button("Go back to Step 3"))
                    step = 2;
            }
            ImGui.Spacing();
        }

        // One-click sample buttons
        if (ImGui.Button("Try JP -> EN"))
        {
            testInput = "よろしくお願いします！基本散開で大丈夫ですか？";
            testTarget = "English";
            RunTestTranslation();
        }
        ImGui.SameLine(0, 6);
        if (ImGui.Button("Try CN -> EN"))
        {
            testInput = "大家辛苦了，下把记得防击退！";
            testTarget = "English";
            RunTestTranslation();
        }
        ImGui.SameLine(0, 6);
        if (ImGui.Button("Try EN -> JP reply"))
        {
            testInput = "Thanks for the party, gg!";
            testTarget = "Japanese";
            RunTestTranslation();
        }
        ImGui.SameLine(0, 6);
        if (ImGui.Button("Try EN -> CN reply"))
        {
            testInput = "No worries, we got this next pull!";
            testTarget = "Chinese (Simplified)";
            RunTestTranslation();
        }

        ImGui.Spacing();

        ImGui.SetNextItemWidth(135f);
        ConfigWindow.DrawTargetLanguageCombo("##OnbTestTarget", ref testTarget, shortLabels: false);
        ImGui.SameLine(0, 6);
        ImGui.SetNextItemWidth(-94f);
        var enter = ImGui.InputTextWithHint("##OnbTestInput", "Type any line to test...", ref testInput, 256, ImGuiInputTextFlags.EnterReturnsTrue);
        ImGui.SameLine(0, 6);
        using (ImRaii.Disabled(isTesting || string.IsNullOrWhiteSpace(testInput)))
        {
            if ((ImGui.Button(isTesting ? "..." : "Translate", new Vector2(-1, 0)) || enter) && !isTesting && !string.IsNullOrWhiteSpace(testInput))
                RunTestTranslation();
        }

        ImGui.Spacing();

        using (var bg = ImRaii.PushColor(ImGuiCol.ChildBg, CardBg))
        using (var box = ImRaii.Child("##OnbTestResult", new Vector2(-1, 76f), true))
        {
            if (box.Success)
            {
                if (isTesting)
                {
                    ImGui.TextColored(Amber, "Translating...");
                }
                else if (testIsError)
                {
                    ImGui.PushTextWrapPos(0f);
                    ImGui.TextColored(Red, testStatus);
                    ImGui.PopTextWrapPos();
                }
                else if (!string.IsNullOrEmpty(testOutput))
                {
                    ImGui.PushTextWrapPos(0f);
                    ImGui.TextColored(Green, testOutput);
                    ImGui.PopTextWrapPos();
                    if (!string.IsNullOrEmpty(testStatus))
                        ImGui.TextDisabled(testStatus);
                }
                else
                {
                    ImGui.TextDisabled("Click any sample button above or press Translate to test.");
                }
            }
        }

        ImGui.Spacing();

        using (var bg = ImRaii.PushColor(ImGuiCol.ChildBg, AccentBg))
        using (var tips = ImRaii.Child("##OnbShortcuts", new Vector2(-1, 118f), true))
        {
            if (tips.Success)
            {
                ImGui.TextColored(Blue, "Handy shortcuts to remember");
                ImGui.Spacing();
                ImGui.BulletText("/babel          — Open Settings and the Reply Translator");
                ImGui.BulletText("/babel chat     — Open the Live Chat popout window");
                ImGui.BulletText("/babel guide    — Replay this setup guide anytime (also in Settings)");
                ImGui.BulletText("Glossaries tab  — Add your static's nicknames or custom raid terms");
            }
        }
    }

    private void DrawFooter()
    {
        if (step > 0)
        {
            if (ImGui.Button("← Back", new Vector2(88f, 0)))
                step--;
        }
        else
        {
            if (ImGui.Button("Skip for now", new Vector2(104f, 0)))
            {
                config.HasCompletedOnboarding = true;
                config.Save();
                IsOpen = false;
            }
        }

        var rightBtnWidth = step == TotalSteps - 1 ? 132f : 112f;
        var openSettingsWidth = step == TotalSteps - 1 ? 124f : 0f;
        var totalRight = rightBtnWidth + (openSettingsWidth > 0 ? openSettingsWidth + 8f : 0f);
        ImGui.SameLine(Math.Max(ImGui.GetCursorPosX() + 12f, ImGui.GetWindowContentRegionMax().X - totalRight));

        if (step < TotalSteps - 1)
        {
            using var col = ImRaii.PushColor(ImGuiCol.Button, PrimaryBtn);
            using var hover = ImRaii.PushColor(ImGuiCol.ButtonHovered, PrimaryBtnHover);
            var label = step == 0 ? "Get started →" : "Next →";
            if (ImGui.Button(label, new Vector2(rightBtnWidth, 0)))
                step++;
        }
        else
        {
            if (ImGui.Button("Open Settings", new Vector2(openSettingsWidth, 0)))
            {
                config.HasCompletedOnboarding = true;
                config.Save();
                IsOpen = false;
                openConfig();
            }
            ImGui.SameLine(0, 8f);
            using var col = ImRaii.PushColor(ImGuiCol.Button, FinishBtn);
            using var hover = ImRaii.PushColor(ImGuiCol.ButtonHovered, FinishBtnHover);
            if (ImGui.Button("Finish Setup", new Vector2(rightBtnWidth, 0)))
            {
                config.HasCompletedOnboarding = true;
                config.Save();
                IsOpen = false;
            }
        }
    }

    private void RunTestTranslation()
    {
        var inputCopy = testInput;
        var targetCopy = testTarget;
        isTesting = true;
        testOutput = string.Empty;
        testStatus = string.Empty;
        testIsError = false;

        _ = Task.Run(async () =>
        {
            var res = await translator.TranslateAsync(inputCopy, $"Test → {targetCopy}", overrideTargetLanguage: targetCopy, allowSameToken: false);
            if (!string.IsNullOrEmpty(res.Error))
            {
                testStatus = res.Error;
                testIsError = true;
            }
            else
            {
                testOutput = res.Text;
                testStatus = res.FromCache ? "Instant (cached)" : $"Translated in {res.LatencyMs} ms";
                testIsError = false;
            }
            isTesting = false;
        });
    }

    private void DrawFeatureCard(string title, string body)
    {
        using var bg = ImRaii.PushColor(ImGuiCol.ChildBg, CardBg);
        using var card = ImRaii.Child($"##Feat_{title}", new Vector2(-1, 68f), true);
        if (!card.Success)
            return;

        ImGui.TextColored(Green, title);
        ImGui.PushTextWrapPos(0f);
        ImGui.TextColored(Muted, body);
        ImGui.PopTextWrapPos();
    }

    private void DrawSourceCheck(string langId, string label)
    {
        ImGui.TableNextColumn();
        var on = config.EnabledSourceLanguages.Contains(langId);
        if (ImGui.Checkbox($"{label}##onbsl_{langId}", ref on))
        {
            if (on) config.EnabledSourceLanguages.Add(langId);
            else config.EnabledSourceLanguages.Remove(langId);
            config.Save();
        }
    }

    private void DrawLocalReadyBadge()
    {
        if (localServer.IsDownloading)
            ImGui.TextColored(Amber, "Downloading...");
        else if (localServer.State == LocalServerState.Running)
            ImGui.TextColored(Green, "● Running");
        else if (localServer.HasRuntime && localServer.HasActiveModel())
            ImGui.TextColored(Blue, "● Downloaded");
        else
            ImGui.TextDisabled("Needs 1-click download");
    }
}
