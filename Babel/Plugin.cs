using Babel.Services;
using Babel.Windows;
using Dalamud.Game.Command;
using Dalamud.Interface.Windowing;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;

namespace Babel;

public sealed class Plugin : IDalamudPlugin
{
    private const string CommandName = "/babel";

    private readonly IDalamudPluginInterface pluginInterface;
    private readonly ICommandManager commandManager;
    private readonly IChatGui chatGui;
    private readonly WindowSystem windowSystem = new("Babel");

    private readonly Configuration config;
    private readonly LocalServerManager localServer;
    private readonly GlossaryManager glossary;
    private readonly LanguageDetector detector;
    private readonly ChatSender chatSender;
    private readonly TranslationService translator;
    private readonly ChatMonitor chatMonitor;
    private readonly PartyFinderMonitor pfMonitor;
    private readonly LogWindow logWindow;
    private readonly LiveChatWindow liveChatWindow;
    private readonly PartyFinderWindow pfWindow;
    private readonly ConfigWindow configWindow;
    private readonly OnboardingWindow onboardingWindow;

    public Plugin(
        IDalamudPluginInterface pluginInterface,
        ICommandManager commandManager,
        IChatGui chatGui,
        IPartyFinderGui partyFinderGui,
        IFramework framework,
        IPlayerState playerState,
        IPluginLog pluginLog)
    {
        this.pluginInterface = pluginInterface;
        this.commandManager = commandManager;
        this.chatGui = chatGui;

        var configDir = pluginInterface.GetPluginConfigDirectory();
        config = pluginInterface.GetPluginConfig() as Configuration ?? new Configuration();
        config.Initialize(pluginInterface);

        var pluginInstallDir = pluginInterface.AssemblyLocation.DirectoryName;
        localServer = new LocalServerManager(config, pluginLog, configDir);
        glossary = new GlossaryManager(config, pluginLog, configDir, pluginInstallDir);
        detector = new LanguageDetector(config, glossary);
        chatSender = new ChatSender(framework, pluginLog);
        translator = new TranslationService(config, localServer, glossary, pluginLog);

        logWindow = new LogWindow(config, translator, localServer, () => configWindow!.IsOpen = true, () => liveChatWindow!.IsOpen = true);
        liveChatWindow = new LiveChatWindow(
            config,
            translator,
            localServer,
            chatSender,
            (entry, echo) => chatMonitor!.TranslateFeedEntry(entry, echo),
            () => configWindow!.IsOpen = true,
            (text, onSaved) => configWindow!.OpenGlossaryQuickAdd(text, onSaved));
        chatMonitor = new ChatMonitor(
            config,
            chatGui,
            framework,
            playerState,
            pluginLog,
            translator,
            detector,
            entry => logWindow.AddEntry(entry),
            feed => liveChatWindow.AddEntry(feed));
        pfMonitor = new PartyFinderMonitor(
            config,
            partyFinderGui,
            framework,
            pluginLog,
            translator,
            detector,
            () => pfWindow?.IsOpen == true);
        pfWindow = new PartyFinderWindow(
            config,
            pfMonitor,
            translator,
            localServer,
            () => configWindow!.IsOpen = true,
            (text, onSaved) => configWindow!.OpenGlossaryQuickAdd(text, onSaved));
        configWindow = new ConfigWindow(config, localServer, glossary, translator, chatMonitor, chatSender, logWindow, liveChatWindow, pfWindow, () => onboardingWindow!.OpenFromStart());
        onboardingWindow = new OnboardingWindow(config, localServer, translator, chatMonitor, () => configWindow.IsOpen = true, () => liveChatWindow.IsOpen = true);

        windowSystem.AddWindow(configWindow);
        windowSystem.AddWindow(logWindow);
        windowSystem.AddWindow(liveChatWindow);
        windowSystem.AddWindow(pfWindow);
        windowSystem.AddWindow(onboardingWindow);

        if (config.OutputToWindow)
            logWindow.IsOpen = true;

        // Auto-open the first-time setup guide for brand-new users; existing configured users can replay it anytime
        if (!config.HasCompletedOnboarding)
        {
            var alreadyConfigured = localServer.HasRuntime || !string.IsNullOrWhiteSpace(config.ApiKey);
            if (alreadyConfigured)
            {
                config.HasCompletedOnboarding = true;
                config.Save();
            }
            else
            {
                onboardingWindow.OpenFromStart();
            }
        }

        commandManager.AddHandler(CommandName, new CommandInfo(OnCommand)
        {
            HelpMessage = "Open Babel. Subcommands: /babel chat, /babel pf, /babel log, /babel send, /babel guide, /babel on, /babel off, /babel toggle, /babel help",
        });

        pluginInterface.UiBuilder.Draw += windowSystem.Draw;
        pluginInterface.UiBuilder.OpenConfigUi += OpenConfigUi;
        pluginInterface.UiBuilder.OpenMainUi += OpenConfigUi;
    }

    private void OnCommand(string command, string args)
    {
        var arg = args.Trim().ToLowerInvariant();
        switch (arg)
        {
            case "chat":
            case "live":
                liveChatWindow.Toggle();
                break;
            case "pf":
            case "partyfinder":
                pfWindow.Toggle();
                break;
            case "log":
            case "window":
                logWindow.Toggle();
                break;
            case "send":
            case "compose":
                configWindow.OpenCompose();
                break;
            case "guide":
            case "setup":
            case "onboarding":
                onboardingWindow.OpenFromStart();
                break;
            case "on":
                config.Enabled = true;
                config.Save();
                chatGui.Print("[Babel] Auto-translate enabled.");
                break;
            case "off":
                config.Enabled = false;
                config.Save();
                chatGui.Print("[Babel] Auto-translate paused.");
                break;
            case "toggle":
                config.Enabled = !config.Enabled;
                config.Save();
                chatGui.Print(config.Enabled ? "[Babel] Auto-translate enabled." : "[Babel] Auto-translate paused.");
                break;
            case "help":
            case "?":
                chatGui.Print("[Babel] Commands: /babel (settings), /babel send (reply box), /babel chat (Live Chat), /babel pf (Party Finder), /babel log (Log), /babel guide (setup guide), /babel on|off|toggle.");
                break;
            default:
                configWindow.Toggle();
                break;
        }
    }

    private void OpenConfigUi() => configWindow.IsOpen = true;

    public void Dispose()
    {
        pluginInterface.UiBuilder.Draw -= windowSystem.Draw;
        pluginInterface.UiBuilder.OpenConfigUi -= OpenConfigUi;
        pluginInterface.UiBuilder.OpenMainUi -= OpenConfigUi;

        commandManager.RemoveHandler(CommandName);
        windowSystem.RemoveAllWindows();

        pfMonitor.Dispose();
        chatMonitor.Dispose();
        translator.Dispose();
        localServer.Dispose();
    }
}
