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
    private enum NavPage
    {
        Translate,
        Languages,
        Glossaries,
        Channels,
        Output,
        Model,
    }

    private static readonly (NavPage Page, string Label, bool SeparatorAfter)[] NavItems =
    [
        (NavPage.Translate, "Translate", true),
        (NavPage.Languages, "Languages", false),
        (NavPage.Glossaries, "Glossaries", false),
        (NavPage.Channels, "Channels", false),
        (NavPage.Output, "Output", false),
        (NavPage.Model, "Model", false),
    ];

    private static readonly TranslationEntry PreviewEntry = new()
    {
        Timestamp = DateTime.Now,
        ChannelType = XivChatType.Party,
        ChannelTag = "Party",
        SenderName = "Y'shtola Rhul",
        SenderWorld = "Tonberry",
        OriginalText = "よろしくお願いします！基本散開で大丈夫ですか？",
        TranslatedText = "Hey! Standard spread okay?",
        LatencyMs = 140,
    };

    private static readonly Vector4 Green = new(0.45f, 0.85f, 0.55f, 1f);
    private static readonly Vector4 Amber = new(0.95f, 0.78f, 0.40f, 1f);
    private static readonly Vector4 Red = new(0.95f, 0.45f, 0.45f, 1f);
    private static readonly Vector4 Blue = new(0.58f, 0.80f, 0.98f, 1f);
    private static readonly Vector4 Muted = new(0.62f, 0.62f, 0.68f, 1f);
    private static readonly Vector4 DangerBtn = new(0.55f, 0.20f, 0.20f, 0.85f);
    private static readonly Vector4 PrimaryBtn = new(0.30f, 0.24f, 0.52f, 0.95f);
    private static readonly Vector4 PrimaryBtnHover = new(0.38f, 0.31f, 0.64f, 1.0f);

    private static readonly (string Label, string Value)[] QuickTargetPills =
    [
        ("JP", "Japanese"),
        ("CN-S", "Chinese (Simplified)"),
        ("CN-T", "Chinese (Traditional)"),
        ("EN", "English"),
        ("KR", "Korean"),
    ];

    private static readonly (string Label, string Phrase)[] QuickPhrases =
    [
        ("Hi / GL", "Hello! Let's have a good run!"),
        ("TYFP / GG", "Thanks for the party, gg!"),
        ("BRB", "One sec, brb!"),
        ("My bad", "My bad, sorry!"),
        ("No worries", "No worries at all!"),
        ("Nice glam", "Your glam looks really cute!"),
    ];

    private readonly Configuration config;
    private readonly LocalServerManager localServer;
    private readonly GlossaryManager glossary;
    private readonly TranslationService translator;
    private readonly ChatMonitor chatMonitor;
    private readonly ChatSender chatSender;
    private readonly LogWindow logWindow;
    private readonly LiveChatWindow liveChatWindow;
    private readonly PartyFinderWindow pfWindow;
    private readonly Action openOnboarding;

    private NavPage activePage = NavPage.Translate;

    // Outgoing composer state
    private string composeInput = string.Empty;
    private string composeOutput = string.Empty;
    private string composeCheckOutput = string.Empty;
    private string composeStatus = string.Empty;
    private bool composeStatusIsError;
    private bool isComposing;
    private bool isChecking;
    private bool focusComposeInput;

    // Glossary editor state
    private string glossaryImportPath = string.Empty;
    private string glossaryMessage = string.Empty;
    private bool glossaryMessageIsError;
    private string selectedGlossaryId = string.Empty;
    private string editTargetGlossaryId = GlossaryManager.DefaultCustomGlossaryId;
    private int? editingEntryIndex;
    private string wordInput = string.Empty;
    private string meaningInput = string.Empty;
    private string aliasesInput = string.Empty;
    private bool exactWordOnly;
    private string glossarySearch = string.Empty;
    private bool showNewListForm;
    private string newListName = string.Empty;
    private int newListLangIdx;
    private string confirmDeleteListId = string.Empty;
    private string quickAddSourceText = string.Empty;
    private Action? quickAddOnSaved;
    private string[] quickAddTokens = [];

    private static readonly (string Code, string Label)[] GlossaryLanguageOptions =
    [
        ("custom", "Any (both ways)"),
        ("ja", "Japanese"),
        ("zh", "Chinese"),
        ("ko", "Korean"),
        ("en", "English"),
    ];

    // Cleanup / uninstall & connection test state
    private bool confirmRemoveAll;
    private bool isRemovingAll;
    private string cleanupMessage = string.Empty;
    private bool cleanupMessageIsError;
    private bool isTestingConnection;
    private string connectionTestMessage = string.Empty;
    private bool connectionTestIsError;

    public ConfigWindow(
        Configuration config,
        LocalServerManager localServer,
        GlossaryManager glossary,
        TranslationService translator,
        ChatMonitor chatMonitor,
        ChatSender chatSender,
        LogWindow logWindow,
        LiveChatWindow liveChatWindow,
        PartyFinderWindow pfWindow,
        Action openOnboarding)
        : base($"Babel v{typeof(Plugin).Assembly.GetName().Version?.ToString(3) ?? "0.4.0"}###BabelConfigWindow")
    {
        this.config = config;
        this.localServer = localServer;
        this.glossary = glossary;
        this.translator = translator;
        this.chatMonitor = chatMonitor;
        this.chatSender = chatSender;
        this.logWindow = logWindow;
        this.liveChatWindow = liveChatWindow;
        this.pfWindow = pfWindow;
        this.openOnboarding = openOnboarding;

        SizeConstraints = new WindowSizeConstraints
        {
            MinimumSize = new Vector2(560, 420),
            MaximumSize = new Vector2(1280, 960),
        };
        Size = new Vector2(680, 560);
        SizeCondition = ImGuiCond.FirstUseEver;
    }

    public void OpenCompose()
    {
        IsOpen = true;
        activePage = NavPage.Translate;
        focusComposeInput = true;
    }

    public void OpenGlossaryQuickAdd(string sourceText, Action? onSaved = null)
    {
        IsOpen = true;
        activePage = NavPage.Glossaries;
        editingEntryIndex = null;
        quickAddSourceText = sourceText.Trim();
        quickAddOnSaved = onSaved;
        quickAddTokens = ExtractQuickAddTokens(quickAddSourceText);
        wordInput = quickAddSourceText.Length <= 16 ? quickAddSourceText : string.Empty;
        meaningInput = string.Empty;
        aliasesInput = string.Empty;
        exactWordOnly = false;
    }

    private static string[] ExtractQuickAddTokens(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return [];

        var parts = text.Split(
            [' ', '\t', '\r', '\n', '　', '、', '。', '！', '？', '!', '?', ',', '.', '/', '／', '（', '）', '(', ')', '「', '」', '【', '】', ':', '：'],
            StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        var result = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var part in parts)
        {
            if (part.Length == 0 || part.Length > 24 || !seen.Add(part))
                continue;
            result.Add(part);
            if (result.Count >= 10)
                break;
        }
        return [.. result];
    }

    public override void Draw()
    {
        DrawTopBar();
        LogWindow.DrawProgressBarIfBusy(translator);
        ImGui.Separator();
        ImGui.Spacing();

        const float sidebarWidth = 132f;

        using (var sidebar = ImRaii.Child("##BabelSidebar", new Vector2(sidebarWidth, 0), true))
        {
            if (sidebar.Success)
                DrawSidebar();
        }

        ImGui.SameLine(0, 10f);

        using (var content = ImRaii.Child("##BabelContent", Vector2.Zero, false))
        {
            if (content.Success)
            {
                switch (activePage)
                {
                    case NavPage.Translate:
                        DrawTranslatePage();
                        break;
                    case NavPage.Languages:
                        DrawLanguagesPage();
                        break;
                    case NavPage.Glossaries:
                        DrawGlossariesPage();
                        break;
                    case NavPage.Channels:
                        DrawChannelsPage();
                        break;
                    case NavPage.Output:
                        DrawOutputPage();
                        break;
                    case NavPage.Model:
                        DrawModelPage();
                        break;
                }
            }
        }
    }

    private void DrawTopBar()
    {
        var enabled = config.Enabled;
        if (ImGui.Checkbox("Enabled", ref enabled))
        {
            config.Enabled = enabled;
            config.Save();
        }
        Tooltip("Auto-translate incoming chat");

        ImGui.SameLine(0, 14);
        var (statusColor, statusText) = GetBackendStatus();
        ImGui.TextColored(statusColor, $"● {statusText}");

        if (config.BackendMode == BackendMode.ManagedLocal && !localServer.IsDownloading)
        {
            if (localServer.State == LocalServerState.Running || localServer.State == LocalServerState.Starting)
            {
                ImGui.SameLine(0, 8);
                using (ImRaii.PushColor(ImGuiCol.Button, DangerBtn))
                {
                    if (ImGui.Button("Stop"))
                        localServer.Stop();
                }
                Tooltip("Frees GPU memory");
            }
            else if (localServer.HasRuntime && localServer.HasActiveModel())
            {
                ImGui.SameLine(0, 8);
                using (ImRaii.PushColor(ImGuiCol.Button, PrimaryBtn))
                using (ImRaii.PushColor(ImGuiCol.ButtonHovered, PrimaryBtnHover))
                {
                    if (ImGui.Button("Start"))
                        _ = localServer.StartAsync();
                }
                Tooltip("Start local AI");
            }
            else
            {
                ImGui.SameLine(0, 8);
                using (ImRaii.PushColor(ImGuiCol.Button, PrimaryBtn))
                using (ImRaii.PushColor(ImGuiCol.ButtonHovered, PrimaryBtnHover))
                {
                    if (ImGui.Button("Set up"))
                        openOnboarding();
                }
                Tooltip("Open setup guide");
            }
        }

        var guideW = Scale(84f);
        var chatW = Scale(72f);
        var pfW = Scale(40f);
        var logW = Scale(44f);
        const float gap = 5f;
        var totalW = guideW + chatW + pfW + logW + gap * 3;
        if (ImGui.GetContentRegionAvail().X > totalW + 10f)
            ImGui.SameLine(ImGui.GetWindowContentRegionMax().X - totalW);

        if (ImGui.Button("Setup Guide", new Vector2(guideW, 0)))
            openOnboarding();
        Tooltip("Guided setup and quick test");
        ImGui.SameLine(0, gap);
        if (ImGui.Button("Live Chat", new Vector2(chatW, 0)))
            liveChatWindow.Toggle();
        Tooltip("Popout chat (/babel chat)");
        ImGui.SameLine(0, gap);
        if (ImGui.Button("PF", new Vector2(pfW, 0)))
            pfWindow.Toggle();
        Tooltip("Party Finder translator (/babel pf)");
        ImGui.SameLine(0, gap);
        if (ImGui.Button("Log", new Vector2(logW, 0)))
            logWindow.Toggle();
        Tooltip("Translated log (/babel log)");
    }

    private void DrawSidebar()
    {
        using var pad = ImRaii.PushStyle(ImGuiStyleVar.SelectableTextAlign, new Vector2(0.08f, 0.5f));
        using var spacing = ImRaii.PushStyle(ImGuiStyleVar.ItemSpacing, new Vector2(0, 4f));

        foreach (var (page, label, sepAfter) in NavItems)
        {
            var selected = activePage == page;
            if (ImGui.Selectable(label, selected, ImGuiSelectableFlags.None, new Vector2(0, 26f)))
                activePage = page;

            if (sepAfter)
            {
                ImGui.Spacing();
                ImGui.Separator();
                ImGui.Spacing();
            }
        }
    }

    private void DrawTranslatePage()
    {
        if (config.BackendMode == BackendMode.ManagedLocal && (!localServer.HasRuntime || !localServer.HasActiveModel()))
        {
            var preset = ModelPresets.GetLocalPreset(config.SelectedLocalPresetId);
            using (var bg = ImRaii.PushColor(ImGuiCol.ChildBg, new Vector4(0.14f, 0.11f, 0.22f, 0.85f)))
            using (var banner = BeginAutoCard("##SetupBanner"))
            {
                if (banner.Success)
                {
                    if (localServer.IsDownloading)
                    {
                        ImGui.TextColored(Amber, "Setting up local AI...");
                        ImGui.ProgressBar(localServer.DownloadProgress, new Vector2(-Scale(80f), 0), localServer.DownloadLabel);
                        ImGui.SameLine();
                        if (ImGui.Button("Cancel", new Vector2(-1, 0)))
                            localServer.CancelDownload();
                    }
                    else
                    {
                        ImGui.AlignTextToFramePadding();
                        ImGui.TextColored(Amber, $"Local AI needs a one-time download ({preset.DownloadSizeLabel}).");
                        ImGui.SameLine(0, 10);
                        using (ImRaii.PushColor(ImGuiCol.Button, PrimaryBtn))
                        using (ImRaii.PushColor(ImGuiCol.ButtonHovered, PrimaryBtnHover))
                        {
                            if (ImGui.Button("Set up now"))
                                _ = localServer.SetupAndStartAsync(preset);
                        }
                        ImGui.SameLine(0, 6);
                        if (ImGui.Button("Setup guide"))
                            openOnboarding();
                        ImGui.SameLine(0, 6);
                        if (ImGui.Button("Model"))
                            activePage = NavPage.Model;
                    }
                }
            }
            ImGui.Spacing();
        }

        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted("Translate a message");
        Tooltip("Translate a reply or pasted message");
        ImGui.Separator();
        ImGui.Spacing();

        // Compact target + quick pills + tone row
        using (var table = BeginFormTable("##ComposeOptions", Scale(78f)))
        {
            if (table.Success)
            {
                FormRow("To", "Target language");
                var target = config.ComposeTargetLanguage;
                ImGui.SetNextItemWidth(Scale(165f));
                if (DrawTargetLanguageCombo("##ComposeTarget", ref target, shortLabels: false))
                {
                    config.ComposeTargetLanguage = target;
                    config.Save();
                }

                foreach (var (pillLabel, pillVal) in QuickTargetPills)
                {
                    ImGui.SameLine(0, 4);
                    var active = string.Equals(config.ComposeTargetLanguage, pillVal, StringComparison.OrdinalIgnoreCase);
                    using var col = active ? ImRaii.PushColor(ImGuiCol.Button, PrimaryBtn) : null;
                    if (ImGui.Button($"{pillLabel}##qt_{pillLabel}"))
                    {
                        config.ComposeTargetLanguage = pillVal;
                        config.Save();
                    }
                }

                FormRow("Style", "Applies to incoming and outgoing chat");
                DrawToneCombo("##ComposeTone");
                if (translator.IsActiveModelHyMt())
                    ImGui.TextDisabled("HY-MT uses a fixed natural style. Pick Qwen 3B or Cloud API for tone control.");
            }
        }

        ImGui.Spacing();

        if (focusComposeInput)
        {
            ImGui.SetKeyboardFocusHere();
            focusComposeInput = false;
        }

        ImGui.SetNextItemWidth(-1);
        var enterPressed = ImGui.InputTextWithHint(
            "##ComposeInput",
            $"Type a message to translate to {config.ComposeTargetLanguage} and press Enter...",
            ref composeInput,
            512,
            ImGuiInputTextFlags.EnterReturnsTrue);

        if (enterPressed && !isComposing && !string.IsNullOrWhiteSpace(composeInput))
            StartComposeTranslate(composeInput, config.ComposeTargetLanguage);

        ImGui.Spacing();

        using (ImRaii.Disabled(isComposing || string.IsNullOrWhiteSpace(composeInput)))
        using (ImRaii.PushColor(ImGuiCol.Button, PrimaryBtn))
        using (ImRaii.PushColor(ImGuiCol.ButtonHovered, PrimaryBtnHover))
        {
            if (ImGui.Button(isComposing ? "Translating..." : "Translate", new Vector2(Scale(108f), 0)))
                StartComposeTranslate(composeInput, config.ComposeTargetLanguage);
        }

        ImGui.SameLine(0, 6);
        using (ImRaii.Disabled(string.IsNullOrEmpty(composeOutput) || isChecking))
        {
            if (ImGui.Button(isChecking ? "Checking..." : "Check meaning", new Vector2(Scale(112f), 0)))
                StartBackCheck();
        }
        Tooltip($"Translate back into {config.TargetLanguage}");

        ImGui.SameLine(0, 6);
        using (ImRaii.Disabled(string.IsNullOrEmpty(composeOutput) || isComposing))
        {
            if (ImGui.Button("⇄ Swap", new Vector2(Scale(70f), 0)))
            {
                var prevOut = composeOutput;
                composeInput = prevOut;
                composeOutput = string.Empty;
                composeCheckOutput = string.Empty;
                var readingLang = string.IsNullOrWhiteSpace(config.TargetLanguage) ? "English" : config.TargetLanguage;
                config.ComposeTargetLanguage = string.Equals(config.ComposeTargetLanguage, readingLang, StringComparison.OrdinalIgnoreCase)
                    ? "Japanese"
                    : readingLang;
                config.Save();
            }
        }
        Tooltip("Move result to input and flip languages");

        ImGui.SameLine(0, 6);
        if (ImGui.Button("Clear", new Vector2(Scale(60f), 0)))
        {
            composeInput = string.Empty;
            composeOutput = string.Empty;
            composeCheckOutput = string.Empty;
            composeStatus = string.Empty;
        }

        ImGui.Spacing();

        // Output card
        using (var bg = ImRaii.PushColor(ImGuiCol.ChildBg, new Vector4(0.06f, 0.06f, 0.08f, 0.72f)))
        using (var box = ImRaii.Child("##ComposeOutBox", new Vector2(-1, Scale(92f)), true))
        {
            if (box.Success)
            {
                if (string.IsNullOrEmpty(composeOutput))
                {
                    ImGui.TextDisabled("Translation appears here.");
                }
                else
                {
                    ImGui.PushTextWrapPos(0f);
                    ImGui.TextColored(Green, composeOutput);
                    ImGui.PopTextWrapPos();

                    if (!string.IsNullOrEmpty(composeCheckOutput))
                    {
                        ImGui.Spacing();
                        ImGui.Separator();
                        ImGui.PushTextWrapPos(0f);
                        ImGui.TextDisabled($"Meaning check ({config.TargetLanguage}): {composeCheckOutput}");
                        ImGui.PopTextWrapPos();
                    }
                }
            }
        }

        // Action row: Copy / Copy cmd / Channel dropdown / Send
        using (ImRaii.Disabled(string.IsNullOrWhiteSpace(composeOutput)))
        {
            if (ImGui.Button("Copy", new Vector2(Scale(66f), 0)))
            {
                ImGui.SetClipboardText(composeOutput);
                composeStatus = "Copied to clipboard.";
                composeStatusIsError = false;
            }

            ImGui.SameLine(0, 6);
            var cmd = config.ComposeChannelCommand;
            if (ImGui.Button("Copy + cmd", new Vector2(Scale(96f), 0)))
            {
                var line = ChatSender.FormatOutgoingLine(cmd, composeOutput);
                ImGui.SetClipboardText(line);
                composeStatus = "Copied with chat command.";
                composeStatusIsError = false;
            }
            Tooltip("Include chat prefix (like /p)");

            ImGui.SameLine(0, 10);
            ImGui.SetNextItemWidth(Scale(120f));
            if (DrawSendChannelCombo("##ComposeChannel", ref cmd))
            {
                config.ComposeChannelCommand = cmd;
                config.Save();
            }

            ImGui.SameLine(0, 6);
            if (ImGui.Button("Send", new Vector2(Scale(68f), 0)))
            {
                var lineCopy = composeOutput;
                var cmdCopy = config.ComposeChannelCommand;
                _ = Task.Run(async () =>
                {
                    var (ok, msg) = await chatSender.SendAsync(cmdCopy, lineCopy);
                    composeStatus = msg;
                    composeStatusIsError = !ok;
                });
            }
            Tooltip("Send to chosen chat channel");
        }

        if (!string.IsNullOrEmpty(composeStatus))
        {
            ImGui.Spacing();
            ImGui.TextColored(composeStatusIsError ? Red : Muted, composeStatus);
        }

        ImGui.Spacing();

        if (ImGui.CollapsingHeader("Quick phrases##QuickPhrases"))
        {
            for (var i = 0; i < QuickPhrases.Length; i++)
            {
                var (lbl, phrase) = QuickPhrases[i];
                if (i > 0 && i != 3)
                    ImGui.SameLine(0, 6);
                if (ImGui.Button($"{lbl}##qp_{i}"))
                {
                    composeInput = phrase;
                    StartComposeTranslate(phrase, config.ComposeTargetLanguage);
                }
                Tooltip(phrase);
            }
            ImGui.Spacing();
        }

        var history = translator.OutgoingHistory;
        if (ImGui.CollapsingHeader($"Recent ({history.Count})##ComposeHistory", ImGuiTreeNodeFlags.DefaultOpen))
        {
            if (history.Count == 0)
            {
                ImGui.TextDisabled("Nothing yet.");
            }
            else
            {
                if (ImGui.Button("Clear history"))
                    translator.ClearOutgoingHistory();

                ImGui.Spacing();
                foreach (var item in history)
                {
                    using var _ = ImRaii.PushId($"{item.Timestamp.Ticks}_{item.TargetLanguage}");
                    if (ImGui.SmallButton("Use"))
                    {
                        composeInput = item.SourceText;
                        composeOutput = item.TranslatedText;
                        config.ComposeTargetLanguage = item.TargetLanguage;
                        config.Save();
                        composeCheckOutput = string.Empty;
                        composeStatus = string.Empty;
                    }
                    ImGui.SameLine(0, 4);
                    if (ImGui.SmallButton("Copy"))
                    {
                        ImGui.SetClipboardText(item.TranslatedText);
                        composeStatus = "Copied.";
                        composeStatusIsError = false;
                    }
                    ImGui.SameLine(0, 8);
                    ImGui.TextDisabled($"[{item.TargetLanguage}]");
                    ImGui.SameLine(0, 6);
                    ImGui.PushTextWrapPos(0f);
                    ImGui.TextUnformatted($"{item.SourceText}  →  {item.TranslatedText}");
                    ImGui.PopTextWrapPos();
                }
            }
        }
    }

    private void DrawLanguagesPage()
    {
        if (ImGui.CollapsingHeader("Languages & Style", ImGuiTreeNodeFlags.DefaultOpen))
        {
            ImGui.Indent(8f);
            using (var table = BeginFormTable("##LangTable", 130f))
            {
                if (table.Success)
                {
                    FormRow("Translate to", "Language for incoming chat");
                    var target = config.TargetLanguage;
                    ImGui.SetNextItemWidth(-1);
                    if (DrawTargetLanguageCombo("##IncomingTarget", ref target, shortLabels: false))
                    {
                        config.TargetLanguage = target;
                        if (TranslationOptions.NormalizeTargetCode(target) != "en")
                            config.EnabledSourceLanguages.Add("en");
                        config.Save();
                        translator.ClearCache();
                    }

                    FormRow("Translate from", "Languages to auto-translate");
                    DrawSourceLanguageSelector();

                    FormRow("Style", "Tone for Qwen 3B or Cloud API");
                    DrawToneCombo("##GlobalTone");
                    if (translator.IsActiveModelHyMt())
                        ImGui.TextDisabled("HY-MT uses a fixed natural style. Pick Qwen 3B or Cloud API for tone control.");

                    FormRow("Chat context", "Uses recent lines for short replies");
                    var ctxOn = config.EnableContextWindow;
                    if (ImGui.Checkbox("Use recent messages as context", ref ctxOn))
                    {
                        config.EnableContextWindow = ctxOn;
                        config.Save();
                    }
                    if (ctxOn)
                    {
                        ImGui.SameLine(0, 10);
                        ImGui.SetNextItemWidth(Scale(90f));
                        var count = Math.Clamp(config.ContextWindowMessages, 1, 5);
                        using var ctxCombo = ImRaii.Combo("##CtxCount", $"{count} lines");
                        if (ctxCombo.Success)
                        {
                            for (var n = 1; n <= 5; n++)
                            {
                                if (ImGui.Selectable($"{n} {(n == 1 ? "line" : "lines")}", n == count))
                                {
                                    config.ContextWindowMessages = n;
                                    config.Save();
                                }
                            }
                        }
                    }
                    if (translator.IsActiveModelHyMt())
                        ImGui.TextDisabled("Used by Qwen and Cloud API models (HY-MT translates one line at a time).");
                }
            }
            ImGui.Unindent(8f);
            ImGui.Spacing();
        }

        if (ImGui.CollapsingHeader("Glossaries", ImGuiTreeNodeFlags.DefaultOpen))
        {
            ImGui.Indent(8f);

            var glossaryOn = config.IncludeFfxivGlossary;
            if (ImGui.Checkbox("Use FFXIV & custom glossaries", ref glossaryOn))
            {
                config.IncludeFfxivGlossary = glossaryOn;
                config.Save();
                glossary.BumpRevision();
                translator.ClearCache();
            }
            Tooltip("Applies FFXIV and custom terms");

            var loaded = glossary.Glossaries;
            var activeLists = loaded.Count(g => !config.DisabledGlossaryIds.Contains(g.Id));
            var activeTerms = loaded.Where(g => !config.DisabledGlossaryIds.Contains(g.Id)).Sum(g => g.Entries.Count);
            ImGui.SameLine(0, 12);
            ImGui.AlignTextToFramePadding();
            ImGui.TextDisabled($"{activeLists} active ({activeTerms} words)");

            ImGui.SameLine(0, 10);
            if (ImGui.Button("Manage words..."))
                activePage = NavPage.Glossaries;

            ImGui.Unindent(8f);
            ImGui.Spacing();
        }

        if (ImGui.CollapsingHeader("Cache & Custom Prompt"))
        {
            ImGui.Indent(8f);

            var cacheOn = config.EnablePhraseCache;
            if (ImGui.Checkbox($"Cache repeated phrases ({translator.CacheCount})", ref cacheOn))
            {
                config.EnablePhraseCache = cacheOn;
                config.Save();
            }
            ImGui.SameLine(0, 10);
            if (ImGui.Button("Clear cache"))
                translator.ClearCache();

            ImGui.Spacing();
            var customPrompt = config.CustomPrompt;
            ImGui.TextUnformatted("Custom prompt override");
            Tooltip("Optional. Supports {target} and {tone}.");
            ImGui.SetNextItemWidth(-1);
            if (ImGui.InputTextMultiline("##CustomPrompt", ref customPrompt, 1024, new Vector2(-1, 76f)))
            {
                config.CustomPrompt = customPrompt;
                config.Save();
            }

            ImGui.Unindent(8f);
        }
    }

    private void DrawGlossariesPage()
    {
        var glossaryOn = config.IncludeFfxivGlossary;
        if (ImGui.Checkbox("Use glossaries", ref glossaryOn))
        {
            config.IncludeFfxivGlossary = glossaryOn;
            config.Save();
            glossary.BumpRevision();
            translator.ClearCache();
        }
        Tooltip("Applies FFXIV and custom terms");

        ImGui.SameLine(0, 14);
        if (ImGui.Button("Reload"))
        {
            glossary.Reload();
            translator.ClearCache();
            glossaryMessage = glossary.LastStatus;
            glossaryMessageIsError = false;
        }
        ImGui.SameLine(0, 6);
        if (ImGui.Button("Open folder"))
            glossary.OpenUserFolder();
        Tooltip("Open custom glossaries folder");

        ImGui.SameLine(0, 6);
        if (ImGui.Button(showNewListForm ? "Cancel new list" : "+ New list"))
        {
            showNewListForm = !showNewListForm;
            newListName = string.Empty;
            newListLangIdx = 0;
        }

        if (showNewListForm)
        {
            ImGui.Spacing();
            using (var bg = ImRaii.PushColor(ImGuiCol.ChildBg, new Vector4(0.11f, 0.10f, 0.16f, 0.85f)))
            using (var box = BeginAutoCard("##NewGlossaryBox"))
            {
                if (box.Success)
                {
                    ImGui.SetNextItemWidth(180f);
                    var createEnter = ImGui.InputTextWithHint("##NewListName", "List name (e.g. Static Terms)", ref newListName, 64, ImGuiInputTextFlags.EnterReturnsTrue);
                    ImGui.SameLine(0, 6);
                    ImGui.SetNextItemWidth(130f);
                    using (var combo = ImRaii.Combo("##NewListLang", GlossaryLanguageOptions[newListLangIdx].Label))
                    {
                        if (combo.Success)
                        {
                            for (var i = 0; i < GlossaryLanguageOptions.Length; i++)
                            {
                                if (ImGui.Selectable(GlossaryLanguageOptions[i].Label, i == newListLangIdx))
                                    newListLangIdx = i;
                            }
                        }
                    }
                    ImGui.SameLine(0, 6);
                    using (ImRaii.Disabled(string.IsNullOrWhiteSpace(newListName)))
                    {
                        if (ImGui.Button("Create", new Vector2(68, 0)) || (createEnter && !string.IsNullOrWhiteSpace(newListName)))
                        {
                            var ok = glossary.CreateCustomGlossary(newListName, GlossaryLanguageOptions[newListLangIdx].Code, string.Empty, out var createdId, out var msg);
                            glossaryMessage = msg;
                            glossaryMessageIsError = !ok;
                            if (ok)
                            {
                                selectedGlossaryId = createdId;
                                editTargetGlossaryId = createdId;
                                showNewListForm = false;
                                newListName = string.Empty;
                                translator.ClearCache();
                            }
                        }
                    }
                }
            }
        }

        ImGui.Spacing();

        var loaded = glossary.Glossaries;
        var editableLists = loaded.Where(g => !g.IsBuiltIn).ToList();

        if (string.IsNullOrEmpty(selectedGlossaryId) || !loaded.Any(g => g.Id.Equals(selectedGlossaryId, StringComparison.OrdinalIgnoreCase)))
            selectedGlossaryId = loaded.FirstOrDefault()?.Id ?? string.Empty;

        if (!editableLists.Any(g => g.Id.Equals(editTargetGlossaryId, StringComparison.OrdinalIgnoreCase)))
            editTargetGlossaryId = editableLists.FirstOrDefault()?.Id ?? GlossaryManager.DefaultCustomGlossaryId;

        using (ImRaii.Disabled(!config.IncludeFfxivGlossary))
        {
            // Quick Add / Edit Word card
            DrawGlossaryWordForm(editableLists);

            if (!string.IsNullOrEmpty(glossaryMessage))
            {
                ImGui.TextColored(glossaryMessageIsError ? Red : Green, glossaryMessage);
                ImGui.Spacing();
            }

            // Glossary list selector
            ImGui.TextUnformatted("Glossary Lists");
            Tooltip("Check to enable; click to browse");
            ImGui.Separator();

            if (loaded.Count == 0)
            {
                ImGui.TextDisabled("No glossaries yet. Add a word above to create My Custom Words.");
            }
            else
            {
                using (var tbl = ImRaii.Table("##GlossaryListsTable", 4, ImGuiTableFlags.SizingStretchProp | ImGuiTableFlags.RowBg))
                {
                    if (tbl.Success)
                    {
                        ImGui.TableSetupColumn("On", ImGuiTableColumnFlags.WidthFixed, 28);
                        ImGui.TableSetupColumn("List", ImGuiTableColumnFlags.WidthStretch);
                        ImGui.TableSetupColumn("Type", ImGuiTableColumnFlags.WidthFixed, 82);
                        ImGui.TableSetupColumn("Words", ImGuiTableColumnFlags.WidthFixed, 54);

                        foreach (var g in loaded)
                        {
                            ImGui.TableNextRow();
                            ImGui.TableNextColumn();
                            var enabled = !config.DisabledGlossaryIds.Contains(g.Id);
                            if (ImGui.Checkbox($"##glon_{g.Id}", ref enabled))
                            {
                                if (enabled) config.DisabledGlossaryIds.Remove(g.Id);
                                else config.DisabledGlossaryIds.Add(g.Id);
                                config.Save();
                                glossary.BumpRevision();
                                translator.ClearCache();
                            }

                            ImGui.TableNextColumn();
                            var isSel = g.Id.Equals(selectedGlossaryId, StringComparison.OrdinalIgnoreCase);
                            if (ImGui.Selectable($"{g.Name}##glsel_{g.Id}", isSel))
                            {
                                selectedGlossaryId = g.Id;
                                confirmDeleteListId = string.Empty;
                                if (!g.IsBuiltIn)
                                {
                                    editTargetGlossaryId = g.Id;
                                    editingEntryIndex = null;
                                }
                            }
                            if (!string.IsNullOrEmpty(g.Description))
                                Tooltip(g.Description);

                            ImGui.TableNextColumn();
                            if (g.IsBuiltIn)
                                ImGui.TextDisabled("Built-in");
                            else if (g.OverridesBuiltIn)
                                ImGui.TextColored(Blue, "Customized");
                            else
                                ImGui.TextColored(Green, "Custom");

                            ImGui.TableNextColumn();
                            ImGui.TextDisabled($"{g.Entries.Count}");
                        }
                    }
                }
            }

            ImGui.Spacing();

            // Selected glossary words browser & editor
            var selected = loaded.FirstOrDefault(g => g.Id.Equals(selectedGlossaryId, StringComparison.OrdinalIgnoreCase));
            if (selected != null)
            {
                DrawSelectedGlossaryBrowser(selected);
            }

            ImGui.Spacing();
            if (ImGui.CollapsingHeader("Import .json file##ImportGlossarySection"))
            {
                ImGui.Indent(8f);
                ImGui.SetNextItemWidth(-76f);
                ImGui.InputTextWithHint("##ImportGlossary", "Path to .json glossary file...", ref glossaryImportPath, 512);
                ImGui.SameLine(0, 4);
                using (ImRaii.Disabled(string.IsNullOrWhiteSpace(glossaryImportPath)))
                {
                    if (ImGui.Button("Import", new Vector2(-1, 0)))
                    {
                        var ok = glossary.TryImportFile(glossaryImportPath.Trim().Trim('"'), out var msg);
                        glossaryMessage = msg;
                        glossaryMessageIsError = !ok;
                        if (ok)
                        {
                            translator.ClearCache();
                            glossaryImportPath = string.Empty;
                        }
                    }
                }
                ImGui.Unindent(8f);
            }
        }
    }

    private void DrawGlossaryWordForm(List<LoadedGlossary> editableLists)
    {
        if (!string.IsNullOrEmpty(quickAddSourceText))
        {
            using var qBg = ImRaii.PushColor(ImGuiCol.ChildBg, new Vector4(0.14f, 0.11f, 0.22f, 0.85f));
            using (var qBox = BeginAutoCard("##QuickAddBanner"))
            {
                if (qBox.Success)
                {
                    ImGui.AlignTextToFramePadding();
                    ImGui.TextColored(Blue, "From message:");
                    ImGui.SameLine(0, 6);
                    var preview = quickAddSourceText.Length > 72 ? quickAddSourceText[..72] + "..." : quickAddSourceText;
                    ImGui.TextUnformatted(preview);
                    ImGui.SameLine(0, 8);
                    if (ImGui.Button("Dismiss"))
                    {
                        quickAddSourceText = string.Empty;
                        quickAddOnSaved = null;
                        quickAddTokens = [];
                    }

                    if (quickAddTokens.Length > 0)
                    {
                        ImGui.TextDisabled("Pick:");
                        for (var i = 0; i < quickAddTokens.Length; i++)
                        {
                            ImGui.SameLine(0, 5);
                            if (ImGui.SmallButton($"{quickAddTokens[i]}##qtok_{i}"))
                                wordInput = quickAddTokens[i];
                        }
                    }
                }
            }
            ImGui.Spacing();
        }

        var isEditing = editingEntryIndex.HasValue;

        using var bg = ImRaii.PushColor(ImGuiCol.ChildBg, new Vector4(0.09f, 0.08f, 0.13f, 0.82f));
        using var box = BeginAutoCard("##AddWordCard");
        if (!box.Success)
            return;

        var targetName = editableLists.FirstOrDefault(g => g.Id.Equals(editTargetGlossaryId, StringComparison.OrdinalIgnoreCase))?.Name
            ?? "My Custom Words";

        if (isEditing)
            ImGui.TextColored(Blue, $"Editing word in {targetName}");
        else
            ImGui.TextUnformatted("Add a word or definition");
        Tooltip("Matches both ways in custom lists");

        var submit = false;
        using (var pair = ImRaii.Table("##WordPairInputs", 2, ImGuiTableFlags.SizingStretchSame))
        {
            if (pair.Success)
            {
                ImGui.TableNextRow();
                ImGui.TableNextColumn();
                ImGui.SetNextItemWidth(-1);
                if (ImGui.InputTextWithHint("##WordTerm", "Word or phrase (e.g. ナスマッチャ, 早ファイガ)", ref wordInput, 128, ImGuiInputTextFlags.EnterReturnsTrue))
                    submit = true;

                ImGui.TableNextColumn();
                ImGui.SetNextItemWidth(-1);
                if (ImGui.InputTextWithHint("##WordMeaning", "Translation / meaning (e.g. Eggplant Matcha)", ref meaningInput, 160, ImGuiInputTextFlags.EnterReturnsTrue))
                    submit = true;
            }
        }

        // Second row: optional aliases + exact-word checkbox + list picker + Save/Add button
        ImGui.SetNextItemWidth(Scale(185f));
        if (ImGui.InputTextWithHint("##WordAliases", "Extra spellings (optional)", ref aliasesInput, 200, ImGuiInputTextFlags.EnterReturnsTrue))
            submit = true;
        Tooltip("Comma-separated extra spellings");

        ImGui.SameLine(0, 8);
        ImGui.Checkbox("Whole word##WordExact", ref exactWordOnly);
        Tooltip("Match standalone words only");

        ImGui.SameLine(0, 8);
        var btnWidth = isEditing ? 128f : 86f;
        var comboWidth = Math.Max(105f, ImGui.GetContentRegionAvail().X - btnWidth - 8f);
        ImGui.SetNextItemWidth(comboWidth);
        using (var combo = ImRaii.Combo("##WordTargetList", targetName))
        {
            if (combo.Success)
            {
                if (editableLists.Count == 0)
                {
                    if (ImGui.Selectable("My Custom Words", true))
                        editTargetGlossaryId = GlossaryManager.DefaultCustomGlossaryId;
                }
                else
                {
                    foreach (var g in editableLists)
                    {
                        var sel = g.Id.Equals(editTargetGlossaryId, StringComparison.OrdinalIgnoreCase);
                        if (ImGui.Selectable($"{g.Name}##wtgt_{g.Id}", sel))
                        {
                            editTargetGlossaryId = g.Id;
                            editingEntryIndex = null;
                        }
                    }
                }
            }
        }

        ImGui.SameLine(0, 6);
        var canSave = !string.IsNullOrWhiteSpace(wordInput) && !string.IsNullOrWhiteSpace(meaningInput);
        using (ImRaii.Disabled(!canSave))
        {
            if (ImGui.Button(isEditing ? "Save" : "Add word", new Vector2(isEditing ? 62f : btnWidth, 0)) || (submit && canSave))
                SaveWordFromForm();
        }

        if (isEditing)
        {
            ImGui.SameLine(0, 4);
            if (ImGui.Button("Cancel", new Vector2(60f, 0)))
                ClearWordForm();
        }
    }

    private void SaveWordFromForm()
    {
        var targetId = editTargetGlossaryId;
        if (string.IsNullOrWhiteSpace(targetId)
            || !glossary.Glossaries.Any(g => !g.IsBuiltIn && g.Id.Equals(targetId, StringComparison.OrdinalIgnoreCase)))
        {
            targetId = glossary.EnsureDefaultUserGlossary();
            editTargetGlossaryId = targetId;
        }

        var aliases = string.IsNullOrWhiteSpace(aliasesInput)
            ? null
            : aliasesInput.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        var entry = new GlossaryEntry
        {
            Term = wordInput.Trim(),
            Meaning = meaningInput.Trim(),
            Match = exactWordOnly ? "standalone" : null,
            EnAliases = aliases,
        };

        var ok = glossary.AddOrUpdateEntry(targetId, editingEntryIndex, entry, out var msg);
        glossaryMessage = msg;
        glossaryMessageIsError = !ok;
        if (ok)
        {
            selectedGlossaryId = targetId;
            translator.ClearCache();
            ClearWordForm();
            var retranslate = quickAddOnSaved;
            quickAddSourceText = string.Empty;
            quickAddOnSaved = null;
            quickAddTokens = [];
            retranslate?.Invoke();
        }
    }

    private void ClearWordForm()
    {
        wordInput = string.Empty;
        meaningInput = string.Empty;
        aliasesInput = string.Empty;
        exactWordOnly = false;
        editingEntryIndex = null;
    }

    private void DrawSelectedGlossaryBrowser(LoadedGlossary selected)
    {
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted($"{selected.Name} ({selected.Entries.Count})");

        ImGui.SameLine(0, 10);
        if (selected.IsBuiltIn)
        {
            if (ImGui.Button("Customize list"))
            {
                var ok = glossary.DuplicateBuiltInToUser(selected.Id, out var msg);
                glossaryMessage = msg;
                glossaryMessageIsError = !ok;
                if (ok)
                {
                    editTargetGlossaryId = selected.Id;
                    translator.ClearCache();
                }
            }
            Tooltip("Make an editable copy");
        }
        else if (selected.OverridesBuiltIn)
        {
            if (ImGui.Button("Reset to default"))
            {
                var ok = glossary.ResetBuiltInOverride(selected.Id, out var msg);
                glossaryMessage = msg;
                glossaryMessageIsError = !ok;
                if (ok)
                {
                    editingEntryIndex = null;
                    translator.ClearCache();
                }
            }
            Tooltip("Restore default built-in terms");
        }
        else
        {
            if (confirmDeleteListId == selected.Id)
            {
                using (ImRaii.PushColor(ImGuiCol.Button, DangerBtn))
                {
                    if (ImGui.Button("Confirm delete"))
                    {
                        var ok = glossary.DeleteCustomGlossary(selected.Id, out var msg);
                        glossaryMessage = msg;
                        glossaryMessageIsError = !ok;
                        confirmDeleteListId = string.Empty;
                        if (ok)
                        {
                            editingEntryIndex = null;
                            selectedGlossaryId = string.Empty;
                            translator.ClearCache();
                        }
                    }
                }
                ImGui.SameLine(0, 4);
                if (ImGui.Button("Cancel"))
                    confirmDeleteListId = string.Empty;
            }
            else
            {
                using (ImRaii.PushColor(ImGuiCol.Button, DangerBtn))
                {
                    if (ImGui.Button("Delete list"))
                        confirmDeleteListId = selected.Id;
                }
            }
        }

        // Search box
        var hasSearch = !string.IsNullOrWhiteSpace(glossarySearch);
        ImGui.SetNextItemWidth(hasSearch ? -64f : -1f);
        ImGui.InputTextWithHint("##GlossarySearch", "Search words or meanings...", ref glossarySearch, 128);
        if (hasSearch)
        {
            ImGui.SameLine(0, 4);
            if (ImGui.Button("Clear", new Vector2(-1, 0)))
                glossarySearch = string.Empty;
        }

        var query = glossarySearch.Trim();
        var filtered = new List<(int Index, GlossaryEntry Entry)>();
        for (var i = 0; i < selected.Entries.Count; i++)
        {
            var e = selected.Entries[i];
            if (string.IsNullOrEmpty(query)
                || e.Term.Contains(query, StringComparison.OrdinalIgnoreCase)
                || e.Meaning.Contains(query, StringComparison.OrdinalIgnoreCase)
                || (e.EnAliases != null && e.EnAliases.Any(a => a.Contains(query, StringComparison.OrdinalIgnoreCase))))
            {
                filtered.Add((i, e));
            }
        }

        if (!string.IsNullOrEmpty(query))
            ImGui.TextDisabled($"Showing {filtered.Count} of {selected.Entries.Count}");

        var tableHeight = Math.Max(150f, ImGui.GetContentRegionAvail().Y - 34f);
        using var tableBox = ImRaii.Child("##GlossaryEntriesScroll", new Vector2(-1, tableHeight), true);
        if (!tableBox.Success)
            return;

        if (filtered.Count == 0)
        {
            ImGui.TextDisabled(selected.Entries.Count == 0 ? "No words in this list yet. Add one above." : "No matching words.");
            return;
        }

        using var tbl = ImRaii.Table("##GlossaryEntriesTable", 4, ImGuiTableFlags.RowBg | ImGuiTableFlags.BordersInnerH | ImGuiTableFlags.SizingStretchProp);
        if (!tbl.Success)
            return;

        ImGui.TableSetupColumn("Word", ImGuiTableColumnFlags.WidthStretch, 0.28f);
        ImGui.TableSetupColumn("Translation / Meaning", ImGuiTableColumnFlags.WidthStretch, 0.38f);
        ImGui.TableSetupColumn("Also matches", ImGuiTableColumnFlags.WidthStretch, 0.20f);
        ImGui.TableSetupColumn("", ImGuiTableColumnFlags.WidthFixed, selected.IsBuiltIn ? 66f : 74f);
        ImGui.TableHeadersRow();

        var deleteIdx = -1;
        foreach (var (idx, entry) in filtered)
        {
            ImGui.TableNextRow();
            using var _ = ImRaii.PushId(idx);

            ImGui.TableNextColumn();
            ImGui.TextUnformatted(entry.Term);

            ImGui.TableNextColumn();
            ImGui.TextUnformatted(entry.Meaning);

            ImGui.TableNextColumn();
            if (entry.EnAliases is { Length: > 0 })
                ImGui.TextDisabled(string.Join(", ", entry.EnAliases));

            ImGui.TableNextColumn();
            if (selected.IsBuiltIn)
            {
                if (ImGui.SmallButton("Override"))
                {
                    editTargetGlossaryId = GlossaryManager.DefaultCustomGlossaryId;
                    editingEntryIndex = null;
                    wordInput = entry.Term;
                    meaningInput = entry.Meaning;
                    aliasesInput = entry.EnAliases is { Length: > 0 } ? string.Join(", ", entry.EnAliases) : string.Empty;
                    exactWordOnly = string.Equals(entry.Match, "standalone", StringComparison.OrdinalIgnoreCase);
                    glossaryMessage = $"Loaded '{entry.Term}'. Edit it above and click Add word to override it.";
                    glossaryMessageIsError = false;
                }
                Tooltip("Copy to My Custom Words");
            }
            else
            {
                if (ImGui.SmallButton("Edit"))
                {
                    editTargetGlossaryId = selected.Id;
                    editingEntryIndex = idx;
                    wordInput = entry.Term;
                    meaningInput = entry.Meaning;
                    aliasesInput = entry.EnAliases is { Length: > 0 } ? string.Join(", ", entry.EnAliases) : string.Empty;
                    exactWordOnly = string.Equals(entry.Match, "standalone", StringComparison.OrdinalIgnoreCase);
                }
                ImGui.SameLine(0, 4);
                using (ImRaii.PushColor(ImGuiCol.Button, DangerBtn))
                {
                    if (ImGui.SmallButton("Del"))
                        deleteIdx = idx;
                }
            }
        }

        if (deleteIdx >= 0)
        {
            var ok = glossary.DeleteEntry(selected.Id, deleteIdx, out var msg);
            glossaryMessage = msg;
            glossaryMessageIsError = !ok;
            if (ok)
            {
                if (editingEntryIndex == deleteIdx)
                    ClearWordForm();
                else if (editingEntryIndex > deleteIdx)
                    editingEntryIndex--;
                translator.ClearCache();
            }
        }
    }

    private void DrawSourceLanguageSelector()
    {
        var summary = TranslationOptions.FormatSelectedSummary(config.EnabledSourceLanguages);
        ImGui.SetNextItemWidth(-1);
        using var combo = ImRaii.Combo("##SourceLangs", summary);
        if (!combo.Success)
            return;

        // Quick preset buttons
        if (ImGui.Button("All"))
        {
            config.EnabledSourceLanguages = [.. TranslationOptions.SourceLanguages.Select(l => l.Id)];
            config.Save();
        }
        ImGui.SameLine(0, 4);
        if (ImGui.Button("Foreign"))
        {
            config.EnabledSourceLanguages = [.. TranslationOptions.DefaultForeignLanguages];
            config.Save();
        }
        Tooltip("All languages except English.");
        ImGui.SameLine(0, 4);
        if (ImGui.Button("CJK"))
        {
            config.EnabledSourceLanguages = [.. TranslationOptions.CjkLanguages];
            config.Save();
        }
        ImGui.SameLine(0, 4);
        if (ImGui.Button("EU"))
        {
            config.EnabledSourceLanguages = [.. TranslationOptions.EuropeanLanguages];
            config.Save();
        }
        ImGui.SameLine(0, 4);
        if (ImGui.Button("None"))
        {
            config.EnabledSourceLanguages.Clear();
            config.Save();
        }

        ImGui.Separator();

        foreach (var group in new[] { "East Asian", "European", "SEA & Other" })
        {
            ImGui.TextDisabled(group);
            var items = TranslationOptions.SourceLanguages.Where(l => l.Group == group).ToList();
            using var tbl = ImRaii.Table($"##LangGrp_{group}", 2, ImGuiTableFlags.SizingStretchSame);
            if (tbl.Success)
            {
                foreach (var lang in items)
                {
                    ImGui.TableNextColumn();
                    var on = config.EnabledSourceLanguages.Contains(lang.Id);
                    if (ImGui.Checkbox($"{lang.Name}##sl_{lang.Id}", ref on))
                    {
                        if (on) config.EnabledSourceLanguages.Add(lang.Id);
                        else config.EnabledSourceLanguages.Remove(lang.Id);
                        config.Save();
                    }
                }
            }
            ImGui.Spacing();
        }
    }

    private void DrawToneCombo(string id)
    {
        var current = TranslationOptions.GetTone(config.Tone);
        ImGui.SetNextItemWidth(-1);
        using var combo = ImRaii.Combo(id, current.Label);
        if (!combo.Success)
            return;

        foreach (var opt in TranslationOptions.Tones)
        {
            var selected = opt.Tone == config.Tone;
            if (ImGui.Selectable(opt.Label, selected))
            {
                config.Tone = opt.Tone;
                config.Save();
                translator.ClearCache();
            }
            Tooltip(opt.Tooltip);
            if (selected)
                ImGui.SetItemDefaultFocus();
        }
    }

    internal static void ApplyPartyChannelsPreset(Configuration cfg)
    {
        cfg.EnabledChannels = [XivChatType.Say, XivChatType.Party, XivChatType.CrossParty, XivChatType.Alliance];
        cfg.Save();
    }

    internal static void ApplySocialChannelsPreset(Configuration cfg)
    {
        cfg.EnabledChannels = [XivChatType.Say, XivChatType.TellIncoming, XivChatType.Party, XivChatType.CrossParty, XivChatType.FreeCompany, XivChatType.CrossLinkShell1];
        cfg.Save();
    }

    private void DrawChannelsPage()
    {
        var ignoreSelf = config.IgnoreOwnMessages;
        if (ImGui.Checkbox("Ignore my own messages", ref ignoreSelf))
        {
            config.IgnoreOwnMessages = ignoreSelf;
            config.Save();
        }
        Tooltip("Still translatable via T in Live Chat");

        ImGui.SameLine(0, 16);
        var batchMacros = config.BatchRaidMacros;
        if (ImGui.Checkbox("Combine raid macro bursts", ref batchMacros))
        {
            config.BatchRaidMacros = batchMacros;
            config.Save();
        }
        Tooltip("Combines multi-line macros into one");

        ImGui.Spacing();
        ImGui.AlignTextToFramePadding();
        ImGui.TextDisabled("Quick presets:");
        ImGui.SameLine(0, 8);
        if (ImGui.Button("Party & Duties"))
            ApplyPartyChannelsPreset(config);
        Tooltip("Say, Party, Cross-World Party, and Alliance.");
        ImGui.SameLine(0, 6);
        if (ImGui.Button("Social & FC"))
            ApplySocialChannelsPreset(config);
        Tooltip("Say, Tells, Party, Cross-World Party, Free Company, and CWLS 1.");
        ImGui.SameLine(0, 6);
        if (ImGui.Button("All"))
        {
            foreach (var c in ModelPresets.PlayerChannels)
                config.EnabledChannels.Add(c.Type);
            config.Save();
        }
        ImGui.SameLine(0, 6);
        if (ImGui.Button("None"))
        {
            config.EnabledChannels.Clear();
            config.Save();
        }

        ImGui.Spacing();
        ImGui.Separator();
        ImGui.Spacing();

        DrawChannelGroup("General", 3, defaultOpen: true);
        DrawChannelGroup("Group", 3, defaultOpen: true);
        DrawChannelGroup("CWLS", 4, defaultOpen: false);
        DrawChannelGroup("Linkshells", 4, defaultOpen: false);
    }

    private void DrawChannelGroup(string groupName, int columns, bool defaultOpen)
    {
        var items = ModelPresets.PlayerChannels.Where(c => c.Group == groupName).ToList();
        var activeCount = items.Count(c => config.EnabledChannels.Contains(c.Type));
        var flags = defaultOpen ? ImGuiTreeNodeFlags.DefaultOpen : ImGuiTreeNodeFlags.None;

        if (!ImGui.CollapsingHeader($"{groupName} ({activeCount}/{items.Count})##ChGrp_{groupName}", flags))
            return;

        ImGui.Indent(8f);
        if (ImGui.Button($"All##{groupName}"))
        {
            foreach (var item in items)
                config.EnabledChannels.Add(item.Type);
            config.Save();
        }
        ImGui.SameLine(0, 6);
        if (ImGui.Button($"None##{groupName}"))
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

        ImGui.Unindent(8f);
        ImGui.Spacing();
    }

    private void DrawOutputPage()
    {
        if (ImGui.CollapsingHeader("In-Game Chat Box (/echo)", ImGuiTreeNodeFlags.DefaultOpen))
        {
            ImGui.Indent(8f);

            var toEcho = config.OutputToEcho;
            if (ImGui.Checkbox("Show translations in your FFXIV chat box", ref toEcho))
            {
                config.OutputToEcho = toEcho;
                config.Save();
            }
            Tooltip("Only visible to you as /echo");

            using (ImRaii.Disabled(!config.OutputToEcho))
            {
                using (var table = BeginFormTable("##EchoOpts", Scale(130f)))
                {
                    if (table.Success)
                    {
                        FormRow("Prefix");
                        var prefix = config.EchoPrefix;
                        ImGui.SetNextItemWidth(Scale(160f));
                        if (ImGui.InputText("##EchoPrefix", ref prefix, 32))
                        {
                            config.EchoPrefix = prefix;
                            config.Save();
                        }

                        FormRow("Color");
                        var echoColorId = config.EchoColorId;
                        ImGui.SetNextItemWidth(Scale(190f));
                        if (DrawEchoColorCombo("##EchoColor", ref echoColorId))
                        {
                            config.EchoColorId = echoColorId;
                            config.Save();
                        }
                    }
                }

                var showTag = config.EchoShowChannelTag;
                if (ImGui.Checkbox("Channel tag", ref showTag)) { config.EchoShowChannelTag = showTag; config.Save(); }
                ImGui.SameLine(0, 14);
                var showWorld = config.EchoShowWorld;
                if (ImGui.Checkbox("Show @World", ref showWorld)) { config.EchoShowWorld = showWorld; config.Save(); }
                ImGui.SameLine(0, 14);
                var showOrig = config.EchoShowOriginal;
                if (ImGui.Checkbox("Append original", ref showOrig)) { config.EchoShowOriginal = showOrig; config.Save(); }

                using (var bg = ImRaii.PushColor(ImGuiCol.ChildBg, new Vector4(0.06f, 0.06f, 0.08f, 0.90f)))
                using (var box = BeginAutoCard("##EchoPreview"))
                {
                    if (box.Success)
                    {
                        var colorOpt = ModelPresets.GetEchoColor(config.EchoColorId);
                        ImGui.PushTextWrapPos(0f);
                        ImGui.TextColored(ImGui.ColorConvertU32ToFloat4(colorOpt.PreviewAbgr), BuildEchoPreviewText());
                        ImGui.PopTextWrapPos();
                    }
                }

                if (ImGui.Button("Send test line to chat"))
                    chatMonitor.PrintEcho(PreviewEntry);
            }

            ImGui.Unindent(8f);
            ImGui.Spacing();
        }

        if (ImGui.CollapsingHeader("Popout Windows (Live Chat & Log)", ImGuiTreeNodeFlags.DefaultOpen))
        {
            ImGui.Indent(8f);

            if (ImGui.Button("Open Live Chat"))
                liveChatWindow.IsOpen = true;
            ImGui.SameLine(0, 6);
            if (ImGui.Button("Open Log"))
                logWindow.IsOpen = true;
            ImGui.Spacing();

            using (var table = BeginFormTable("##WindowOpts", Scale(130f)))
            {
                if (table.Success)
                {
                    FormRow("Display", "Layout for Live Chat and Log");
                    var displayIdx = config.WindowReplaceOriginal ? 1 : (config.WindowShowOriginal ? 0 : 2);
                    ImGui.SetNextItemWidth(-1);
                    if (ImGui.Combo("##DisplayMode", ref displayIdx, "Original + translation\0Replace original with translation\0Translation only\0"))
                    {
                        switch (displayIdx)
                        {
                            case 0:
                                config.WindowReplaceOriginal = false;
                                config.WindowShowOriginal = true;
                                break;
                            case 1:
                                config.WindowReplaceOriginal = true;
                                break;
                            case 2:
                                config.WindowReplaceOriginal = false;
                                config.WindowShowOriginal = false;
                                break;
                        }
                        config.Save();
                    }

                    FormRow("Opacity", "Popout window background opacity");
                    var alpha = config.WindowBgAlpha;
                    ImGui.SetNextItemWidth(-1);
                    if (ImGui.SliderFloat("##WinAlpha", ref alpha, 0.15f, 1.0f, "%.2f"))
                    {
                        config.WindowBgAlpha = alpha;
                        config.Save();
                    }

                    FormRow("Max entries", "Messages kept in popout windows");
                    var maxEntries = config.WindowMaxEntries;
                    ImGui.SetNextItemWidth(Scale(120f));
                    if (ImGui.InputInt("##MaxEntries", ref maxEntries, 50))
                    {
                        config.WindowMaxEntries = Math.Clamp(maxEntries, 50, 1000);
                        config.Save();
                    }
                }
            }

            using (var grid = ImRaii.Table("##WinChecks", 2, ImGuiTableFlags.SizingStretchSame))
            {
                if (grid.Success)
                {
                    GridRowCheck("Original on hover", config.WindowOriginalOnHoverOnly, v => config.WindowOriginalOnHoverOnly = v);
                    GridRowCheck("Open Log on launch", config.OutputToWindow, v =>
                    {
                        config.OutputToWindow = v;
                        if (v) logWindow.IsOpen = true;
                    });
                    GridRowCheck("Timestamps", config.WindowShowTimestamps, v => config.WindowShowTimestamps = v);
                    GridRowCheck("Show @World", config.WindowShowWorld, v => config.WindowShowWorld = v);
                    GridRowCheck("Compact spacing", config.WindowCompactMode, v => config.WindowCompactMode = v);
                    GridRowCheck("Auto-scroll", config.WindowAutoScroll, v => config.WindowAutoScroll = v);
                    GridRowCheck("Click-through (Log)", config.WindowClickThrough, v => config.WindowClickThrough = v, "Clicks pass through Log");
                    GridRowCheck("Reply bar (Live Chat)", config.LiveChatShowComposeBar, v => config.LiveChatShowComposeBar = v, "Show reply box at bottom");
                }
            }

            ImGui.Spacing();
            using (var bg = ImRaii.PushColor(ImGuiCol.ChildBg, new Vector4(0.08f, 0.08f, 0.10f, config.WindowBgAlpha)))
            using (var box = BeginAutoCard("##WindowPreview"))
            {
                if (box.Success)
                    LogWindow.DrawEntry(PreviewEntry, 9999, config, interactive: false);
            }

            ImGui.Unindent(8f);
            ImGui.Spacing();
        }

        var devFlags = config.DeveloperMode ? ImGuiTreeNodeFlags.DefaultOpen : ImGuiTreeNodeFlags.None;
        if (ImGui.CollapsingHeader("Developer##DevSection", devFlags))
        {
            ImGui.Indent(8f);
            var devMode = config.DeveloperMode;
            if (ImGui.Checkbox("Developer tools", ref devMode))
            {
                config.DeveloperMode = devMode;
                config.Save();
            }
            Tooltip("Adds Copy all to Live Chat and PF");
            ImGui.Unindent(8f);
        }
    }

    private void DrawModelPage()
    {
        using (var table = BeginFormTable("##BackendSelect", 100f))
        {
            if (table.Success)
            {
                FormRow("Translator", "Translation engine");
                var mode = (int)config.BackendMode;
                ImGui.SetNextItemWidth(-1);
                if (ImGui.Combo("##BackendMode", ref mode, "Local AI Model\0Other local app (Ollama / LM Studio)\0Cloud API key (OpenAI / Gemini / DeepSeek)\0"))
                {
                    config.BackendMode = (BackendMode)mode;
                    config.Save();
                    translator.ClearCache();
                }
            }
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
        DrawCleanupSection();
    }

    private void DrawCleanupSection()
    {
        var totalBytes = localServer.GetTotalDownloadedBytes();
        var sizeLabel = totalBytes >= 1073741824L
            ? $"{totalBytes / 1073741824.0:F2} GB"
            : $"{totalBytes / 1048576.0:F0} MB";

        if (!ImGui.CollapsingHeader($"Uninstall & Cleanup ({sizeLabel})##CleanupSection"))
            return;

        ImGui.Indent(8f);

        var hasFiles = localServer.HasAnyDownloadedFiles();
        if (!confirmRemoveAll)
        {
            using (ImRaii.Disabled(!hasFiles || isRemovingAll || localServer.IsDownloading))
            using (ImRaii.PushColor(ImGuiCol.Button, DangerBtn))
            {
                if (ImGui.Button(isRemovingAll ? "Removing..." : "Remove all downloaded files", new Vector2(215, 0)))
                    confirmRemoveAll = true;
            }
            Tooltip("Deletes AI engine and downloaded models");

            ImGui.SameLine(0, 8);
            if (ImGui.Button("Open data folder"))
                localServer.OpenDataFolder();
            Tooltip("Open config and downloads folder");
        }
        else
        {
            ImGui.TextColored(Amber, $"Delete the AI engine and all downloaded models ({sizeLabel})?");
            using (ImRaii.PushColor(ImGuiCol.Button, DangerBtn))
            {
                if (ImGui.Button("Yes, delete everything", new Vector2(165, 0)))
                {
                    confirmRemoveAll = false;
                    isRemovingAll = true;
                    cleanupMessage = string.Empty;
                    cleanupMessageIsError = false;
                    _ = Task.Run(async () =>
                    {
                        var (ok, msg) = await localServer.DeleteAllDownloadedFilesAsync();
                        cleanupMessage = msg;
                        cleanupMessageIsError = !ok;
                        isRemovingAll = false;
                    });
                }
            }
            ImGui.SameLine(0, 6);
            if (ImGui.Button("Cancel", new Vector2(72, 0)))
                confirmRemoveAll = false;
        }

        if (!string.IsNullOrEmpty(cleanupMessage))
        {
            ImGui.Spacing();
            ImGui.PushTextWrapPos(0f);
            ImGui.TextColored(cleanupMessageIsError ? Red : Green, cleanupMessage);
            ImGui.PopTextWrapPos();
        }

        ImGui.Unindent(8f);
    }

    private void DrawManagedLocalSection()
    {
        var currentPreset = ModelPresets.GetLocalPreset(config.SelectedLocalPresetId);
        var isRunning = localServer.State == LocalServerState.Running;
        var isStarting = localServer.State == LocalServerState.Starting;
        var isReady = localServer.HasRuntime && localServer.HasActiveModel();
        var activeModelPath = localServer.GetActiveModelPath();
        var modelMismatch = isRunning && !string.Equals(localServer.LoadedModelPath, activeModelPath, StringComparison.OrdinalIgnoreCase);

        // Top Status & Quick Action Card
        using (var bg = ImRaii.PushColor(ImGuiCol.ChildBg, new Vector4(0.10f, 0.09f, 0.15f, 0.88f)))
        using (var card = BeginAutoCard("##LocalStatusCard"))
        {
            if (card.Success)
            {
                var (statusColor, statusText) = GetBackendStatus();
                ImGui.TextColored(statusColor, $"● {statusText}");
                if (isReady && !localServer.IsDownloading)
                {
                    ImGui.SameLine(0, 12);
                    ImGui.TextDisabled($"({localServer.RuntimeModeLabel})");
                }

                ImGui.Spacing();

                if (localServer.IsDownloading)
                {
                    ImGui.ProgressBar(localServer.DownloadProgress, new Vector2(-Scale(80f), 0), localServer.DownloadLabel);
                    ImGui.SameLine(0, 6);
                    if (ImGui.Button("Cancel", new Vector2(-1, 0)))
                        localServer.CancelDownload();
                }
                else if (!isReady)
                {
                    using (ImRaii.PushColor(ImGuiCol.Button, PrimaryBtn))
                    using (ImRaii.PushColor(ImGuiCol.ButtonHovered, PrimaryBtnHover))
                    {
                        if (ImGui.Button("Download & Start (One Click)", new Vector2(Scale(220f), 0)))
                            _ = localServer.SetupAndStartAsync(currentPreset);
                    }
                    Tooltip("Downloads engine and model automatically");
                    ImGui.SameLine(0, 10);
                    ImGui.AlignTextToFramePadding();
                    ImGui.TextDisabled($"{currentPreset.DownloadSizeLabel} one-time download");
                }
                else
                {
                    using (ImRaii.Disabled(isStarting))
                    {
                        if (isRunning)
                        {
                            using (ImRaii.PushColor(ImGuiCol.Button, DangerBtn))
                            {
                                if (ImGui.Button("Stop AI", new Vector2(Scale(96f), 0)))
                                    localServer.Stop();
                            }
                            ImGui.SameLine(0, 6);
                            if (ImGui.Button(modelMismatch ? "Load selected" : "Restart", new Vector2(Scale(110f), 0)))
                            {
                                translator.ClearCache();
                                _ = localServer.RestartAsync();
                            }
                        }
                        else
                        {
                            using (ImRaii.PushColor(ImGuiCol.Button, PrimaryBtn))
                            using (ImRaii.PushColor(ImGuiCol.ButtonHovered, PrimaryBtnHover))
                            {
                                if (ImGui.Button(isStarting ? "Starting..." : "Start AI", new Vector2(Scale(110f), 0)))
                                {
                                    translator.ClearCache();
                                    _ = localServer.StartAsync();
                                }
                            }
                        }
                    }

                    ImGui.SameLine(0, 12);
                    var autoStart = config.AutoStartLocalServer;
                    if (ImGui.Checkbox("Auto-start on first message", ref autoStart))
                    {
                        config.AutoStartLocalServer = autoStart;
                        config.Save();
                    }

                    ImGui.SameLine(0, 12);
                    ImGui.SetNextItemWidth(Scale(116f));
                    var idleMin = config.LocalIdleUnloadMinutes;
                    var idleLabel = idleMin <= 0 ? "Idle stop: Off" : $"Idle stop: {idleMin}m";
                    using (var idleCombo = ImRaii.Combo("##LocalIdleUnload", idleLabel))
                    {
                        if (idleCombo.Success)
                        {
                            int[] options = [0, 5, 10, 15, 30, 60];
                            foreach (var mins in options)
                            {
                                var optLabel = mins == 0 ? "Off (stay loaded)" : $"After {mins} min";
                                if (ImGui.Selectable(optLabel, mins == idleMin))
                                {
                                    config.LocalIdleUnloadMinutes = mins;
                                    config.Save();
                                }
                            }
                        }
                    }
                    Tooltip("Stops AI when idle; wakes automatically");
                }
            }
        }

        DrawDownloadErrorBlock(localServer, currentPreset);

        var downloadedModels = localServer.GetDownloadedModels();
        var hasOldStockHyMt = downloadedModels.Any(m =>
            m.FileName.StartsWith("HY-MT1.5-1.8B.Q", StringComparison.OrdinalIgnoreCase));
        var usingOldStockHyMt = config.SelectedLocalPresetId is "hymt-q4" or "hymt-q6" or "hymt-q8";
        if (hasOldStockHyMt || usingOldStockHyMt)
        {
            ImGui.Spacing();
            using var warnBg = ImRaii.PushColor(ImGuiCol.ChildBg, new Vector4(0.22f, 0.16f, 0.08f, 0.85f));
            using var warnBox = BeginAutoCard("##OldHyMtNotice");
            if (warnBox.Success)
            {
                ImGui.PushTextWrapPos(0f);
                ImGui.TextColored(Amber, "New FFXIV-tuned HY-MT 1.8B models are available.");
                ImGui.TextDisabled("Switch to an HY-MT 1.8B FFXIV model, download it, and delete your old stock HY-MT1.5-1.8B file in Downloaded Models below to free space.");
                ImGui.PopTextWrapPos();
                if (usingOldStockHyMt)
                {
                    var mappedId = config.SelectedLocalPresetId switch
                    {
                        "hymt-q6" => "hymt-babel-q6",
                        "hymt-q8" => "hymt-babel-q8",
                        _ => "hymt-babel-q4",
                    };
                    ImGui.Spacing();
                    if (ImGui.Button("Switch to FFXIV model"))
                    {
                        config.SelectedLocalPresetId = mappedId;
                        config.CustomGgufPath = string.Empty;
                        config.Save();
                        translator.ClearCache();
                        if (localServer.State == LocalServerState.Running)
                            localServer.Stop();
                    }
                }
            }
        }

        ImGui.Spacing();

        using (var table = BeginFormTable("##LocalPresetTbl", Scale(100f)))
        {
            if (table.Success)
            {
                FormRow("AI Model", currentPreset.Note);
                ImGui.SetNextItemWidth(-1);
                using var combo = ImRaii.Combo("##ModelPreset", $"{currentPreset.Label}  ({currentPreset.VramLabel})");
                if (combo.Success)
                {
                    foreach (var preset in ModelPresets.LocalModels)
                    {
                        var selected = preset.Id == config.SelectedLocalPresetId;
                        var installedTag = localServer.HasPresetModel(preset) ? " [Downloaded]" : string.Empty;
                        if (ImGui.Selectable($"{preset.Label}  -  {preset.VramLabel}{installedTag}", selected))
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
                        Tooltip($"{preset.VramLabel}, {preset.DownloadSizeLabel} download. {preset.Note}");
                        if (selected)
                            ImGui.SetItemDefaultFocus();
                    }
                }
            }
        }

        ImGui.PushTextWrapPos(0f);
        ImGui.TextColored(Blue, $"{currentPreset.VramLabel}");
        ImGui.SameLine(0, 8);
        ImGui.TextDisabled($"({currentPreset.DownloadSizeLabel} download)  {currentPreset.Note}");
        ImGui.PopTextWrapPos();

        ImGui.Spacing();

        if (ImGui.CollapsingHeader("Model Guide##ModelGuide"))
        {
            ImGui.Indent(8f);
            ImGui.PushTextWrapPos(0f);

            ImGui.TextColored(Blue, "HY-MT 1.8B FFXIV (Balanced / Quality / High)");
            ImGui.TextDisabled("Our retrained pick for both chat and Party Finder. Gets gil amounts, schedules, and JP PF shorthand right with no prompt leakage. Uses a fixed natural tone (ignores Style).");

            ImGui.Spacing();
            ImGui.TextColored(Blue, "HY-MT 1.8B Stock");
            ImGui.TextDisabled("Original untuned HY-MT 1.8B. Still available if you already downloaded it, though the FFXIV version handles Party Finder much better.");

            ImGui.Spacing();
            ImGui.TextColored(Blue, "Qwen 2.5 3B (Tone Control)");
            ImGui.TextDisabled("Best for casual, non-raid chat when you want Style control (Casual, Friendly, Polite, Raid). Not recommended for dense Party Finder or merc listings.");

            ImGui.Spacing();
            ImGui.TextColored(Blue, "Qwen 2.5 1.5B (General)");
            ImGui.TextDisabled("Smaller tone-control option (~1.5 GB VRAM). Only needed if you want Style control on less VRAM; otherwise HY-MT 1.8B is more accurate.");

            ImGui.PopTextWrapPos();
            ImGui.Unindent(8f);
            ImGui.Spacing();
        }

        var totalGb = downloadedModels.Sum(m => m.SizeBytes) / 1073741824.0;
        if (ImGui.CollapsingHeader($"Downloaded Models ({downloadedModels.Count} · {totalGb:F2} GB)##DownloadedModels"))
        {
            ImGui.Indent(8f);
            if (downloadedModels.Count == 0)
            {
                ImGui.TextDisabled("No models downloaded yet.");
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
                    using (ImRaii.PushColor(ImGuiCol.Button, DangerBtn))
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

            if (ImGui.Button("Open folder"))
                localServer.OpenModelsFolder();

            ImGui.Unindent(8f);
            ImGui.Spacing();
        }

        var advFlags = localServer.State == LocalServerState.Error ? ImGuiTreeNodeFlags.DefaultOpen : ImGuiTreeNodeFlags.None;
        if (ImGui.CollapsingHeader("Engine & Advanced##AdvLocal", advFlags))
        {
            ImGui.Indent(8f);

            using (var table = ImRaii.Table("##LocalSetupTable", 3, ImGuiTableFlags.SizingStretchProp))
            {
                if (table.Success)
                {
                    ImGui.TableSetupColumn("Item", ImGuiTableColumnFlags.WidthFixed, Scale(100f));
                    ImGui.TableSetupColumn("Status", ImGuiTableColumnFlags.WidthStretch);
                    ImGui.TableSetupColumn("Action", ImGuiTableColumnFlags.WidthFixed, Scale(170f));

                    ImGui.TableNextRow();
                    ImGui.TableNextColumn();
                    ImGui.AlignTextToFramePadding();
                    ImGui.TextUnformatted("AI engine");
                    Tooltip("Managed by Babel; no extra install");
                    ImGui.TableNextColumn();
                    ImGui.AlignTextToFramePadding();
                    ImGui.TextColored(localServer.HasRuntime ? Green : Amber, localServer.RuntimeModeLabel);
                    ImGui.TableNextColumn();
                    using (ImRaii.Disabled(localServer.IsDownloading))
                    {
                        if (ImGui.Button(localServer.HasRuntime ? "Update engine" : "Download engine", new Vector2(-1, 0)))
                            _ = localServer.DownloadRuntimeAsync();
                    }

                    ImGui.TableNextRow();
                    ImGui.TableNextColumn();
                    ImGui.AlignTextToFramePadding();
                    ImGui.TextUnformatted("Model file");
                    ImGui.TableNextColumn();
                    ImGui.AlignTextToFramePadding();
                    ImGui.TextColored(localServer.HasActiveModel() ? Green : Amber,
                        localServer.HasActiveModel() ? Path.GetFileName(localServer.GetActiveModelPath()) : $"Not downloaded ({currentPreset.DownloadSizeLabel})");
                    ImGui.TableNextColumn();
                    using (ImRaii.Disabled(localServer.IsDownloading))
                    {
                        if (localServer.HasPresetModel(currentPreset))
                        {
                            if (ImGui.Button("Re-download", new Vector2(Scale(98f), 0)))
                                _ = localServer.DownloadModelAsync(currentPreset);
                            ImGui.SameLine(0, 4);
                            using (ImRaii.PushColor(ImGuiCol.Button, DangerBtn))
                            {
                                if (ImGui.Button("Delete", new Vector2(-1, 0)))
                                    localServer.DeleteModelFile(localServer.GetPresetModelPath(currentPreset));
                            }
                        }
                        else
                        {
                            if (ImGui.Button("Download model", new Vector2(-1, 0)))
                                _ = localServer.DownloadModelAsync(currentPreset);
                        }
                    }
                }
            }

            ImGui.Spacing();
            using (var table = BeginFormTable("##AdvLocalTbl", Scale(120f)))
            {
                if (table.Success)
                {
                    FormRow("Port");
                    var port = config.LocalPort;
                    ImGui.SetNextItemWidth(Scale(120f));
                    if (ImGui.InputInt("##LocalPort", ref port))
                    {
                        config.LocalPort = Math.Clamp(port, 1024, 65535);
                        config.Save();
                    }

                    FormRow("GPU layers", "99 = GPU (fastest), 0 = CPU only");
                    var ngl = config.GpuLayers;
                    ImGui.SetNextItemWidth(Scale(120f));
                    if (ImGui.InputInt("##GpuLayers", ref ngl))
                    {
                        config.GpuLayers = Math.Clamp(ngl, 0, 99);
                        config.Save();
                    }

                    FormRow("Context size", "Lower uses less GPU memory");
                    var ctx = config.ContextSize;
                    ImGui.SetNextItemWidth(Scale(120f));
                    if (ImGui.InputInt("##CtxSize", ref ctx, 256))
                    {
                        config.ContextSize = Math.Clamp(ctx, 512, 4096);
                        config.Save();
                    }

                    FormRow("Custom model", "Optional .gguf file override");
                    var customPath = config.CustomGgufPath;
                    ImGui.SetNextItemWidth(-1);
                    if (ImGui.InputTextWithHint("##CustomGguf", "Leave empty to use selected model", ref customPath, 512))
                    {
                        config.CustomGgufPath = customPath;
                        config.Save();
                    }
                }
            }
            ImGui.Unindent(8f);
        }
    }

    private void DrawExternalLocalSection()
    {
        if (ImGui.Button("Ollama preset"))
        {
            config.ExternalBaseUrl = "http://127.0.0.1:11434/v1";
            config.ExternalModel = "qwen2.5:1.5b";
            config.Save();
        }
        ImGui.SameLine(0, 6);
        if (ImGui.Button("LM Studio preset"))
        {
            config.ExternalBaseUrl = "http://127.0.0.1:1234/v1";
            config.ExternalModel = "local-model";
            config.Save();
        }

        ImGui.Spacing();
        using (var table = BeginFormTable("##ExtTbl", Scale(100f)))
        {
            if (table.Success)
            {
                FormRow("Base URL");
                var url = config.ExternalBaseUrl;
                ImGui.SetNextItemWidth(-1);
                if (ImGui.InputText("##ExtUrl", ref url, 256))
                {
                    config.ExternalBaseUrl = url;
                    config.Save();
                }

                FormRow("Model");
                var model = config.ExternalModel;
                ImGui.SetNextItemWidth(-1);
                if (ImGui.InputText("##ExtModel", ref model, 128))
                {
                    config.ExternalModel = model;
                    config.Save();
                }
            }
        }

        ImGui.Spacing();
        DrawConnectionTestButton();
    }

    private void DrawApiSection()
    {
        var current = ModelPresets.ApiProviders.FirstOrDefault(p => p.Id == config.ApiProviderId) ?? ModelPresets.ApiProviders[0];
        using (var table = BeginFormTable("##ApiTbl", Scale(100f)))
        {
            if (table.Success)
            {
                FormRow("Provider");
                ImGui.SetNextItemWidth(-1);
                using (var combo = ImRaii.Combo("##ApiProvider", current.Label))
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

                FormRow("Base URL");
                var apiUrl = config.ApiBaseUrl;
                ImGui.SetNextItemWidth(-1);
                if (ImGui.InputText("##ApiUrl", ref apiUrl, 256))
                {
                    config.ApiBaseUrl = apiUrl;
                    config.Save();
                }

                FormRow("Model");
                var apiModel = config.ApiModel;
                ImGui.SetNextItemWidth(-1);
                if (ImGui.InputText("##ApiModel", ref apiModel, 128))
                {
                    config.ApiModel = apiModel;
                    config.Save();
                }

                FormRow("API key");
                var apiKey = config.ApiKey;
                ImGui.SetNextItemWidth(-1);
                if (ImGui.InputTextWithHint("##ApiKey", current.KeyHint, ref apiKey, 256, ImGuiInputTextFlags.Password))
                {
                    config.ApiKey = apiKey;
                    config.Save();
                }
            }
        }

        ImGui.Spacing();
        DrawConnectionTestButton();
    }

    private void DrawConnectionTestButton()
    {
        using (ImRaii.Disabled(isTestingConnection))
        using (ImRaii.PushColor(ImGuiCol.Button, PrimaryBtn))
        using (ImRaii.PushColor(ImGuiCol.ButtonHovered, PrimaryBtnHover))
        {
            if (ImGui.Button(isTestingConnection ? "Testing..." : "Test connection", new Vector2(Scale(135f), 0)))
            {
                isTestingConnection = true;
                connectionTestMessage = string.Empty;
                connectionTestIsError = false;
                _ = Task.Run(async () =>
                {
                    var (ok, msg) = await translator.TestConnectionAsync();
                    connectionTestMessage = msg;
                    connectionTestIsError = !ok;
                    isTestingConnection = false;
                });
            }
        }

        if (!string.IsNullOrEmpty(connectionTestMessage))
        {
            ImGui.SameLine(0, 10);
            ImGui.PushTextWrapPos(0f);
            ImGui.TextColored(connectionTestIsError ? Red : Green, connectionTestMessage);
            ImGui.PopTextWrapPos();
        }
    }

    private void StartComposeTranslate(string input, string targetLang)
    {
        isComposing = true;
        composeOutput = string.Empty;
        composeCheckOutput = string.Empty;
        composeStatus = string.Empty;
        composeStatusIsError = false;

        _ = Task.Run(async () =>
        {
            var res = await translator.TranslateAsync(input, $"Compose → {targetLang}", overrideTargetLanguage: targetLang, allowSameToken: false);
            if (!string.IsNullOrEmpty(res.Error))
            {
                composeStatus = res.Error;
                composeStatusIsError = true;
            }
            else
            {
                composeOutput = res.Text;
                composeStatus = res.FromCache ? "Cached" : $"{res.LatencyMs} ms";
                composeStatusIsError = false;
                translator.RecordOutgoing(input.Trim(), res.Text, targetLang);
            }
            isComposing = false;
        });
    }

    private void StartBackCheck()
    {
        var textToCheck = composeOutput;
        var backLang = string.IsNullOrWhiteSpace(config.TargetLanguage) ? "English" : config.TargetLanguage;
        isChecking = true;
        composeCheckOutput = string.Empty;

        _ = Task.Run(async () =>
        {
            var res = await translator.TranslateAsync(textToCheck, $"Check → {backLang}", overrideTargetLanguage: backLang, allowSameToken: false);
            composeCheckOutput = !string.IsNullOrEmpty(res.Error) ? $"({res.Error})" : res.Text;
            isChecking = false;
        });
    }

    private (Vector4 Color, string Text) GetBackendStatus()
    {
        if (config.BackendMode == BackendMode.ManagedLocal)
        {
            if (localServer.IsDownloading)
                return (Amber, "Downloading...");

            if (!localServer.HasRuntime || !localServer.HasActiveModel())
                return (Amber, "Needs setup");

            return localServer.State switch
            {
                LocalServerState.Running => (Green, localServer.StatusMessage),
                LocalServerState.Starting => (Amber, "Starting..."),
                LocalServerState.Error => (Red, localServer.StatusMessage),
                _ => (Muted, localServer.StatusMessage),
            };
        }

        if (config.BackendMode == BackendMode.ExternalLocal)
            return (Blue, $"External: {config.ExternalModel}");

        return !string.IsNullOrWhiteSpace(config.ApiKey)
            ? (Green, $"API: {config.ApiModel}")
            : (Amber, "Add an API key");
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

    private void GridRowCheck(string label, bool value, Action<bool> setter, string? tooltip = null)
    {
        ImGui.TableNextColumn();
        var v = value;
        if (ImGui.Checkbox(label, ref v))
        {
            setter(v);
            config.Save();
        }
        if (tooltip != null)
            Tooltip(tooltip);
    }

    public static bool DrawTargetLanguageCombo(string id, ref string currentValue, bool shortLabels)
    {
        var current = currentValue;
        var match = TranslationOptions.TargetLanguages.FirstOrDefault(t =>
            string.Equals(t.Value, current, StringComparison.OrdinalIgnoreCase));
        var preview = match != null
            ? (shortLabels ? match.ShortTag : match.Label)
            : current;

        using var combo = ImRaii.Combo(id, preview);
        if (!combo.Success)
            return false;

        var changed = false;
        foreach (var opt in TranslationOptions.TargetLanguages)
        {
            var selected = string.Equals(opt.Value, current, StringComparison.OrdinalIgnoreCase);
            if (ImGui.Selectable(opt.Label, selected))
            {
                currentValue = opt.Value;
                current = opt.Value;
                changed = true;
            }
            if (selected)
                ImGui.SetItemDefaultFocus();
        }
        return changed;
    }

    public static bool DrawEchoColorCombo(string id, ref ushort currentColorId)
    {
        var current = currentColorId;
        var match = ModelPresets.GetEchoColor(current);

        using (ImRaii.PushColor(ImGuiCol.Text, ImGui.ColorConvertU32ToFloat4(match.PreviewAbgr)))
        using (var combo = ImRaii.Combo(id, match.Label))
        {
            if (!combo.Success)
                return false;

            var changed = false;
            foreach (var opt in ModelPresets.EchoColors)
            {
                var selected = opt.UiForegroundId == current;
                using var txtCol = ImRaii.PushColor(ImGuiCol.Text, ImGui.ColorConvertU32ToFloat4(opt.PreviewAbgr));
                if (ImGui.Selectable(opt.Label, selected))
                {
                    currentColorId = opt.UiForegroundId;
                    current = opt.UiForegroundId;
                    changed = true;
                }
                if (selected)
                    ImGui.SetItemDefaultFocus();
            }
            return changed;
        }
    }

    public static bool DrawSendChannelCombo(string id, ref string currentCommand)
    {
        var current = currentCommand;
        var match = TranslationOptions.SendChannels.FirstOrDefault(c =>
            string.Equals(c.Command, current, StringComparison.OrdinalIgnoreCase)) ?? TranslationOptions.SendChannels[0];

        using var combo = ImRaii.Combo(id, match.Label);
        if (!combo.Success)
            return false;

        var changed = false;
        foreach (var opt in TranslationOptions.SendChannels)
        {
            var selected = string.Equals(opt.Command, current, StringComparison.OrdinalIgnoreCase);
            if (ImGui.Selectable(opt.Label, selected))
            {
                currentCommand = opt.Command;
                current = opt.Command;
                changed = true;
            }
            if (selected)
                ImGui.SetItemDefaultFocus();
        }
        return changed;
    }

    private readonly struct FormTable : IDisposable
    {
        public bool Success { get; }

        public FormTable(string id, float labelWidth)
        {
            Success = ImGui.BeginTable(id, 2, ImGuiTableFlags.SizingStretchProp);
            if (Success)
            {
                ImGui.TableSetupColumn("Label", ImGuiTableColumnFlags.WidthFixed, labelWidth);
                ImGui.TableSetupColumn("Control", ImGuiTableColumnFlags.WidthStretch);
            }
        }

        public void Dispose()
        {
            if (Success)
                ImGui.EndTable();
        }
    }

    private static FormTable BeginFormTable(string id, float labelWidth)
        => new(id, labelWidth);

    private static void FormRow(string label, string? tooltip = null)
    {
        ImGui.TableNextRow();
        ImGui.TableNextColumn();
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted(label);
        if (tooltip != null)
            Tooltip(tooltip);
        ImGui.TableNextColumn();
    }

    internal readonly struct AutoCard : IDisposable
    {
        public bool Success { get; }

        public AutoCard(string id)
        {
            Success = ImGui.BeginTable(
                id,
                1,
                ImGuiTableFlags.BordersOuter | ImGuiTableFlags.PadOuterX | ImGuiTableFlags.NoSavedSettings);
            if (Success)
            {
                ImGui.TableNextRow();
                ImGui.TableSetBgColor(ImGuiTableBgTarget.RowBg0, ImGui.GetColorU32(ImGuiCol.ChildBg));
                ImGui.TableNextColumn();
                ImGui.Dummy(new Vector2(0, 2f));
            }
        }

        public void Dispose()
        {
            if (Success)
            {
                ImGui.Dummy(new Vector2(0, 2f));
                ImGui.EndTable();
            }
        }
    }

    internal static void DrawDownloadErrorBlock(LocalServerManager localServer, LocalModelPreset preset)
    {
        if (localServer.IsDownloading
            || string.IsNullOrEmpty(localServer.DownloadLabel)
            || !localServer.DownloadLabel.Contains("failed", StringComparison.OrdinalIgnoreCase))
            return;

        ImGui.Spacing();
        ImGui.PushTextWrapPos(0f);
        ImGui.TextColored(Red, localServer.DownloadLabel);
        ImGui.TextDisabled("If a gaming VPN (ExitLag, Mudfish) or firewall is blocking the game, download in your browser and drop the files in the folder.");
        ImGui.PopTextWrapPos();
        if (ImGui.SmallButton(!localServer.HasRuntime ? "Download engine in browser" : "Download model in browser"))
            localServer.OpenManualDownloadUrl(preset);
        ImGui.SameLine(0, 6);
        if (ImGui.SmallButton("Open Babel folder"))
            localServer.OpenDataFolder();
    }

    internal static AutoCard BeginAutoCard(string id) => new(id);

    internal static float Scale(float px) => px * MathF.Max(1f, ImGui.GetFontSize() / 17f);

    private static void Tooltip(string text)
    {
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip(text);
    }
}
