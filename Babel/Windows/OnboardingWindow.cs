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
    private const ImGuiWindowFlags CardFlags = ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse;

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
        ("hymt-babel-q4", "FFXIV Balanced (Recommended)", "Retrained HY-MT 1.8B for chat and Party Finder. Uses ~1.5 GB GPU memory (1.1 GB download)."),
        ("hymt-babel-q6", "FFXIV Quality", "Smoother retrained HY-MT 1.8B if you have extra GPU memory. Uses ~2.0 GB (1.4 GB download)."),
        ("hymt-babel-q8", "FFXIV High Quality", "Best retrained HY-MT 1.8B precision if you have over 2 GB GPU memory free. Uses ~2.3 GB (1.8 GB download)."),
        ("qwen25-3b-q4", "Tone Control (Qwen 3B)", "For casual chat with Style control (use HY-MT for Party Finder). Uses ~2.5 GB GPU memory (2.1 GB download)."),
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
        using (var hero = ImRaii.Child("##WelcomeHero", new Vector2(-1, Scale(88f)), true, CardFlags))
        {
            if (hero.Success)
            {
                ImGui.TextColored(Blue, "Babel translates FFXIV chat for you right in-game.");
                ImGui.Spacing();
                ImGui.PushTextWrapPos(0f);
                ImGui.TextUnformatted("Pick your languages, set up a translator, and choose where translations appear. You can replay this anytime.");
                ImGui.PopTextWrapPos();
            }
        }

        ImGui.Spacing();
        ImGui.Spacing();

        DrawFeatureCard(
            "1. Read foreign party & everyday chat",
            "When someone types in Japanese, Chinese, Korean, or another language, Babel translates it on the spot so you don't have to alt-tab.");

        ImGui.Spacing();

        DrawFeatureCard(
            "2. Reply in their language",
            "Type what you want to say in your own language, translate it to JP or CN, double-check what it means, and send it straight to chat.");

        ImGui.Spacing();

        DrawFeatureCard(
            "3. Understands both casual talk & raid slang",
            "Keeps everyday chat natural while automatically recognizing FFXIV raid, PF, and job terms in JP and CN. You can add your own words too.");

        ImGui.Spacing();
        ImGui.TextDisabled("If you pick Local AI Model in Step 3, everything runs on your own PC and nothing gets sent anywhere.");
    }

    private void DrawLanguagesStep()
    {
        ImGui.TextColored(Blue, "Step 2: Pick your languages");
        ImGui.TextDisabled("Pick what you want to read, what Babel should translate, and what you usually reply in.");
        ImGui.Spacing();

        using (var bg = ImRaii.PushColor(ImGuiCol.ChildBg, CardBg))
        using (var card = ImRaii.Child("##LangReadCard", new Vector2(-1, Scale(94f)), true, CardFlags))
        {
            if (card.Success)
            {
                ImGui.TextUnformatted("What language do you read?");
                ImGui.TextDisabled("Incoming chat gets translated into this.");
                ImGui.Spacing();
                var target = config.TargetLanguage;
                ImGui.SetNextItemWidth(Scale(260f));
                if (ConfigWindow.DrawTargetLanguageCombo("##OnbTargetLang", ref target, shortLabels: false))
                {
                    config.TargetLanguage = target;
                    var targetCode = TranslationOptions.NormalizeTargetCode(target);
                    if (targetCode != "en")
                        config.EnabledSourceLanguages.Add("en");
                    config.Save();
                    translator.ClearCache();
                }
            }
        }

        ImGui.Spacing();

        var isEnglishReader = TranslationOptions.NormalizeTargetCode(config.TargetLanguage) == "en";
        using (var bg = ImRaii.PushColor(ImGuiCol.ChildBg, CardBg))
        using (var card = ImRaii.Child("##LangFromCard", new Vector2(-1, Scale(isEnglishReader ? 178f : 204f)), true, CardFlags))
        {
            if (card.Success)
            {
                ImGui.TextUnformatted("Which languages should Babel auto-translate?");
                ImGui.TextDisabled("Grab a quick preset or check the ones you want below.");
                ImGui.Spacing();

                if (isEnglishReader)
                {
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
                }
                else
                {
                    if (ImGui.Button("English + JP/CN/KR"))
                    {
                        config.EnabledSourceLanguages = ["en", "ja", "zh-hans", "zh-hant", "ko"];
                        config.Save();
                    }
                    ImGui.SameLine(0, 6);
                    if (ImGui.Button("English only"))
                    {
                        config.EnabledSourceLanguages = ["en"];
                        config.Save();
                    }
                    ImGui.SameLine(0, 6);
                    if (ImGui.Button("All languages"))
                    {
                        config.EnabledSourceLanguages = [.. TranslationOptions.SourceLanguages.Select(l => l.Id)];
                        config.Save();
                    }
                }

                ImGui.Spacing();
                using var tbl = ImRaii.Table("##OnbQuickLangs", 2, ImGuiTableFlags.SizingStretchSame);
                if (tbl.Success)
                {
                    if (!isEnglishReader)
                        DrawSourceCheck("en", "English");
                    DrawSourceCheck("ja", "Japanese");
                    DrawSourceCheck("zh-hans", "Chinese (Simplified)");
                    DrawSourceCheck("zh-hant", "Chinese (Traditional)");
                    DrawSourceCheck("ko", "Korean");
                }

                ImGui.TextDisabled($"Currently selected: {TranslationOptions.FormatSelectedSummary(config.EnabledSourceLanguages)}  (More in Settings > Languages)");
            }
        }

        ImGui.Spacing();

        using (var bg = ImRaii.PushColor(ImGuiCol.ChildBg, CardBg))
        using (var card = ImRaii.Child("##LangReplyCard", new Vector2(-1, Scale(94f)), true, CardFlags))
        {
            if (card.Success)
            {
                ImGui.TextUnformatted("What language do you usually reply in?");
                ImGui.TextDisabled("You can always change this right next to the reply box.");
                ImGui.Spacing();
                var composeTarget = config.ComposeTargetLanguage;
                ImGui.SetNextItemWidth(Scale(260f));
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
        ImGui.TextColored(Blue, "Step 3: Pick your translator");
        ImGui.TextDisabled("Most people go with Local AI Model. It's free, stays on your PC, and sets up in one click.");
        ImGui.Spacing();

        // Option 1: Local AI Model
        var isLocal = config.BackendMode == BackendMode.ManagedLocal;
        using (var bg = ImRaii.PushColor(ImGuiCol.ChildBg, isLocal ? SelectedCardBg : CardBg))
        using (var card = ImRaii.Child("##ModeLocal", new Vector2(-1, Scale(isLocal ? 344f : 70f)), true))
        {
            if (card.Success)
            {
                if (ImGui.RadioButton("Local AI Model", isLocal))
                {
                    config.BackendMode = BackendMode.ManagedLocal;
                    config.Save();
                    translator.ClearCache();
                }
                ImGui.SameLine(0, 10);
                DrawLocalReadyBadge();

                if (!isLocal)
                {
                    ImGui.TextDisabled("Runs right on your PC with no account or fees. One-time download (~1.1 GB).");
                }
                else
                {
                    ImGui.PushTextWrapPos(0f);
                    ImGui.TextDisabled("Downloads a small translation model once and runs on your graphics card. No account or fees, and you can delete everything in one click from Settings > Model.");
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
                        ImGui.TextDisabled("Already downloaded, just hit Start.");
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
        using (var card = ImRaii.Child("##ModeApi", new Vector2(-1, Scale(isApi ? 148f : 70f)), true, CardFlags))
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
                    ImGui.TextDisabled("Bring your own OpenAI, Google Gemini, DeepSeek, or OpenRouter key.");
                }
                else
                {
                    ImGui.TextDisabled("Handy if you already have an API key and don't want to download anything.");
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
        using (var card = ImRaii.Child("##ModeExt", new Vector2(-1, Scale(isExt ? 130f : 70f)), true, CardFlags))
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
                    ImGui.TextDisabled("Hook into a local AI app you're already running.");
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
        ImGui.TextColored(Blue, "Step 4: Where should translations show up?");
        ImGui.TextDisabled("Put them right in your normal chat box, in a popout window, or both.");
        ImGui.Spacing();

        using (var bg = ImRaii.PushColor(ImGuiCol.ChildBg, CardBg))
        using (var card = ImRaii.Child("##OutEchoCard", new Vector2(-1, Scale(118f)), true, CardFlags))
        {
            if (card.Success)
            {
                var toEcho = config.OutputToEcho;
                if (ImGui.Checkbox("Show right inside my normal FFXIV chat box (Recommended)", ref toEcho))
                {
                    config.OutputToEcho = toEcho;
                    config.Save();
                }
                ImGui.TextDisabled("Shows up as /echo so only you can see it. Nothing is ever sent to other players.");
                ImGui.Spacing();

                using (ImRaii.Disabled(!config.OutputToEcho))
                {
                    var echoColorId = config.EchoColorId;
                    ImGui.AlignTextToFramePadding();
                    ImGui.TextUnformatted("Text color:");
                    ImGui.SameLine(0, 8);
                    ImGui.SetNextItemWidth(175f);
                    if (ConfigWindow.DrawEchoColorCombo("##OnbEchoColor", ref echoColorId))
                    {
                        config.EchoColorId = echoColorId;
                        config.Save();
                    }
                    ImGui.SameLine(0, 10);
                    if (ImGui.Button("Send a test line to chat"))
                        chatMonitor.PrintEcho(SampleEchoEntry);
                }
            }
        }

        ImGui.Spacing();

        using (var bg = ImRaii.PushColor(ImGuiCol.ChildBg, CardBg))
        using (var card = ImRaii.Child("##OutLiveCard", new Vector2(-1, Scale(90f)), true, CardFlags))
        {
            if (card.Success)
            {
                ImGui.TextUnformatted("Popout Live Chat window (Optional)");
                ImGui.TextDisabled("A separate chat window where you can click T on any message and type replies at the bottom.");
                ImGui.Spacing();
                if (ImGui.Button("Open Live Chat window"))
                    openLiveChat();
                ImGui.SameLine(0, 10);
                ImGui.TextDisabled("Or type /babel chat anytime.");
            }
        }

        ImGui.Spacing();

        using (var bg = ImRaii.PushColor(ImGuiCol.ChildBg, CardBg))
        using (var card = ImRaii.Child("##OutChannelsCard", new Vector2(-1, Scale(180f)), true, CardFlags))
        {
            if (card.Success)
            {
                ImGui.TextUnformatted("Which chat channels should Babel watch?");
                ImGui.TextDisabled("System messages and battle logs are always skipped.");
                ImGui.Spacing();

                if (ImGui.SmallButton("Party & Duties"))
                    ConfigWindow.ApplyPartyChannelsPreset(config);
                ImGui.SameLine(0, 6);
                if (ImGui.SmallButton("Social & FC"))
                    ConfigWindow.ApplySocialChannelsPreset(config);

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
        ImGui.TextDisabled("Click a sample line below or type your own to make sure everything works.");
        ImGui.Spacing();

        if (config.BackendMode == BackendMode.ManagedLocal && localServer.IsDownloading)
        {
            using var bg = ImRaii.PushColor(ImGuiCol.ChildBg, SelectedCardBg);
            using var dlBox = ImRaii.Child("##OnbDlBox", new Vector2(-1, Scale(62f)), true, CardFlags);
            if (dlBox.Success)
            {
                ImGui.TextColored(Amber, "Finishing download in the background. You can test right here once it's ready!");
                ImGui.ProgressBar(localServer.DownloadProgress, new Vector2(-84f, 0), localServer.DownloadLabel);
                ImGui.SameLine(0, 6);
                if (ImGui.Button("Cancel", new Vector2(-1, 0)))
                    localServer.CancelDownload();
            }
            ImGui.Spacing();
        }
        else if (config.BackendMode == BackendMode.ManagedLocal && localServer.State == LocalServerState.Starting)
        {
            using var bg = ImRaii.PushColor(ImGuiCol.ChildBg, SelectedCardBg);
            using var startBox = ImRaii.Child("##OnbStartBox", new Vector2(-1, Scale(42f)), true, CardFlags);
            if (startBox.Success)
            {
                ImGui.AlignTextToFramePadding();
                ImGui.TextColored(Amber, "Starting local translator... ready in a few seconds.");
            }
            ImGui.Spacing();
        }
        else if (config.BackendMode == BackendMode.ManagedLocal && (!localServer.HasRuntime || !localServer.HasActiveModel()))
        {
            using var bg = ImRaii.PushColor(ImGuiCol.ChildBg, new Vector4(0.24f, 0.18f, 0.08f, 0.85f));
            using var warn = ImRaii.Child("##NotReadyWarn", new Vector2(-1, Scale(48f)), true, CardFlags);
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

        // One-click sample buttons (everyday chatter + raid chat)
        if (ImGui.Button("Casual JP → EN"))
        {
            testInput = "ミストに家買ったよ！よかったら遊びに来てね";
            testTarget = "English";
            RunTestTranslation();
        }
        ImGui.SameLine(0, 6);
        if (ImGui.Button("Raid JP → EN"))
        {
            testInput = "よろしくお願いします！基本散開で大丈夫ですか？";
            testTarget = "English";
            RunTestTranslation();
        }
        ImGui.SameLine(0, 6);
        if (ImGui.Button("Casual CN → EN"))
        {
            testInput = "今天天气真好，晚上一起去吃拉面吗？";
            testTarget = "English";
            RunTestTranslation();
        }
        ImGui.SameLine(0, 6);
        if (ImGui.Button("Reply EN → JP"))
        {
            testInput = "Hey! Your glam looks super cute!";
            testTarget = "Japanese";
            RunTestTranslation();
        }

        ImGui.Spacing();

        ImGui.SetNextItemWidth(Scale(135f));
        ConfigWindow.DrawTargetLanguageCombo("##OnbTestTarget", ref testTarget, shortLabels: false);
        ImGui.SameLine(0, 6);
        ImGui.SetNextItemWidth(-Scale(94f));
        var enter = ImGui.InputTextWithHint("##OnbTestInput", "Type any line to test...", ref testInput, 256, ImGuiInputTextFlags.EnterReturnsTrue);
        ImGui.SameLine(0, 6);
        using (ImRaii.Disabled(isTesting || string.IsNullOrWhiteSpace(testInput)))
        {
            if ((ImGui.Button(isTesting ? "..." : "Translate", new Vector2(-1, 0)) || enter) && !isTesting && !string.IsNullOrWhiteSpace(testInput))
                RunTestTranslation();
        }

        ImGui.Spacing();

        using (var bg = ImRaii.PushColor(ImGuiCol.ChildBg, CardBg))
        using (var box = ImRaii.Child("##OnbTestResult", new Vector2(-1, Scale(82f)), true))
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
        using (var tips = ImRaii.Child("##OnbShortcuts", new Vector2(-1, Scale(132f)), true, CardFlags))
        {
            if (tips.Success)
            {
                ImGui.TextColored(Blue, "You're ready to go! Handy commands:");
                ImGui.Spacing();
                using var tbl = ImRaii.Table("##OnbShortcutsTbl", 2, ImGuiTableFlags.SizingStretchProp);
                if (tbl.Success)
                {
                    ImGui.TableSetupColumn("Cmd", ImGuiTableColumnFlags.WidthFixed, Scale(118f));
                    ImGui.TableSetupColumn("Desc", ImGuiTableColumnFlags.WidthStretch);

                    DrawShortcutRow("/babel", "Open Settings and the reply translator");
                    DrawShortcutRow("/babel chat", "Open the Live Chat popout window");
                    DrawShortcutRow("/babel toggle", "Quickly pause or resume auto-translate");
                    DrawShortcutRow("/babel guide", "Replay this setup guide anytime");
                }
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

    private static float Scale(float px) => ConfigWindow.Scale(px);

    private void DrawFeatureCard(string title, string body)
    {
        using var bg = ImRaii.PushColor(ImGuiCol.ChildBg, CardBg);
        using var card = ImRaii.Child($"##Feat_{title}", new Vector2(-1, Scale(78f)), true, CardFlags);
        if (!card.Success)
            return;

        ImGui.TextColored(Green, title);
        ImGui.PushTextWrapPos(0f);
        ImGui.TextColored(Muted, body);
        ImGui.PopTextWrapPos();
    }

    private static void DrawShortcutRow(string command, string description)
    {
        ImGui.TableNextRow();
        ImGui.TableNextColumn();
        ImGui.BulletText(command);
        ImGui.TableNextColumn();
        ImGui.TextUnformatted(description);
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
