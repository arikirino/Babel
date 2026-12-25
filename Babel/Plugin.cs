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
    private readonly WindowSystem windowSystem = new("Babel");

    private readonly Configuration config;
    private readonly LocalServerManager localServer;
    private readonly TranslationService translator;
    private readonly ChatMonitor chatMonitor;
    private readonly LogWindow logWindow;
    private readonly LiveChatWindow liveChatWindow;
    private readonly ConfigWindow configWindow;

    public Plugin(
        IDalamudPluginInterface pluginInterface,
        ICommandManager commandManager,
        IChatGui chatGui,
        IFramework framework,
        IPlayerState playerState,
        IPluginLog pluginLog)
    {
        this.pluginInterface = pluginInterface;
        this.commandManager = commandManager;

        config = pluginInterface.GetPluginConfig() as Configuration ?? new Configuration();
        config.Initialize(pluginInterface);

        localServer = new LocalServerManager(config, pluginLog, pluginInterface.GetPluginConfigDirectory());
        translator = new TranslationService(config, localServer, pluginLog);

        logWindow = new LogWindow(config, translator, localServer, () => configWindow!.IsOpen = true, () => liveChatWindow!.IsOpen = true);
        liveChatWindow = new LiveChatWindow(config, translator, localServer, (entry, echo) => chatMonitor!.TranslateFeedEntry(entry, echo), () => configWindow!.IsOpen = true);
        chatMonitor = new ChatMonitor(
            config,
            chatGui,
            framework,
            playerState,
            pluginLog,
            translator,
            entry => logWindow.AddEntry(entry),
            feed => liveChatWindow.AddEntry(feed));
        configWindow = new ConfigWindow(config, localServer, translator, chatMonitor, logWindow, liveChatWindow);

        windowSystem.AddWindow(configWindow);
        windowSystem.AddWindow(logWindow);
        windowSystem.AddWindow(liveChatWindow);

        if (config.OutputToWindow)
            logWindow.IsOpen = true;

        commandManager.AddHandler(CommandName, new CommandInfo(OnCommand)
        {
            HelpMessage = "Open Babel settings. Subcommands: /babel chat, /babel log, /babel on, /babel off",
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
            case "log":
            case "window":
                logWindow.Toggle();
                break;
            case "on":
                config.Enabled = true;
                config.Save();
                break;
            case "off":
                config.Enabled = false;
                config.Save();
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

        chatMonitor.Dispose();
        translator.Dispose();
        localServer.Dispose();
    }
}
