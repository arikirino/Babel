using Dalamud.Configuration;
using Dalamud.Game.Text;
using Dalamud.Plugin;
using Babel.Models;

namespace Babel;

public enum LanguageFilterMode
{
    AllLanguages = 0,
    NonAscii = 1,
    JapaneseOnly = 2,
}

[Serializable]
public sealed class Configuration : IPluginConfiguration
{
    public int Version { get; set; } = 1;

    // Master switch
    public bool Enabled { get; set; } = true;
    public bool HasCompletedOnboarding { get; set; } = false;

    // Backend selection
    public BackendMode BackendMode { get; set; } = BackendMode.ManagedLocal;

    // Managed local llama-server settings
    public string SelectedLocalPresetId { get; set; } = "hymt-babel-q4";
    public string CustomGgufPath { get; set; } = string.Empty;
    public int LocalPort { get; set; } = 18421;
    public int GpuLayers { get; set; } = 99;
    public int ContextSize { get; set; } = 1024;
    public bool AutoStartLocalServer { get; set; } = true;
    public int LocalIdleUnloadMinutes { get; set; } = 0;

    // External local server (Ollama / LM Studio)
    public string ExternalBaseUrl { get; set; } = "http://127.0.0.1:11434/v1";
    public string ExternalModel { get; set; } = "qwen2.5:1.5b";

    // API key backend
    public string ApiProviderId { get; set; } = "openai";
    public string ApiBaseUrl { get; set; } = "https://api.openai.com/v1";
    public string ApiKey { get; set; } = string.Empty;
    public string ApiModel { get; set; } = "gpt-4o-mini";

    // Translation behavior
    public string TargetLanguage { get; set; } = "English";
    public TranslationTone Tone { get; set; } = TranslationTone.Casual;
    public LanguageFilterMode LanguageFilter { get; set; } = LanguageFilterMode.AllLanguages;
    public HashSet<string> EnabledSourceLanguages { get; set; } = [];
    public bool OnlyTranslateJapanese { get; set; } = false;
    public bool SkipAsciiOnly { get; set; } = true;
    public bool IncludeFfxivGlossary { get; set; } = true;
    public HashSet<string> DisabledGlossaryIds { get; set; } = [];
    public bool IgnoreOwnMessages { get; set; } = true;
    public bool BatchRaidMacros { get; set; } = true;
    public bool EnableContextWindow { get; set; } = true;
    public int ContextWindowMessages { get; set; } = 3;
    public string CustomPrompt { get; set; } = string.Empty;
    public bool EnablePhraseCache { get; set; } = true;
    public int MaxConcurrentRequests { get; set; } = 2;

    // Party Finder translator
    public bool PartyFinderForeignOnly { get; set; } = true;
    public bool PartyFinderAutoTranslate { get; set; } = false;
    public bool PartyFinderShowPartyStatus { get; set; } = true;
    public bool PartyFinderShowTags { get; set; } = true;

    // Outgoing type-to-translate
    public string ComposeTargetLanguage { get; set; } = "Japanese";
    public string ComposeChannelCommand { get; set; } = "/p";
    public bool LiveChatShowComposeBar { get; set; } = true;
    public bool LiveChatAutoScroll { get; set; } = true;
    public bool LiveChatEchoManual { get; set; } = true;

    // Enabled player chat channels (never system messages)
    public HashSet<XivChatType> EnabledChannels { get; set; } =
    [
        XivChatType.Say,
        XivChatType.Party,
        XivChatType.CrossParty,
        XivChatType.Alliance,
        XivChatType.FreeCompany,
        XivChatType.CrossLinkShell1,
    ];

    // Output: Chat /echo
    public bool OutputToEcho { get; set; } = true;
    public string EchoPrefix { get; set; } = "[Babel]";
    public bool EchoShowChannelTag { get; set; } = true;
    public bool EchoShowWorld { get; set; } = true;
    public bool EchoShowOriginal { get; set; } = false;
    public ushort EchoColorId { get; set; } = 35; // Soft Sky Blue

    // Output: Dedicated translation window & Live Chat popout
    public bool OutputToWindow { get; set; } = false;
    public bool WindowShowTimestamps { get; set; } = true;
    public bool WindowShowWorld { get; set; } = true;
    public bool WindowReplaceOriginal { get; set; } = false;
    public bool WindowShowOriginal { get; set; } = true;
    public bool WindowOriginalOnHoverOnly { get; set; } = false;
    public bool WindowCompactMode { get; set; } = false;
    public bool WindowAutoScroll { get; set; } = true;
    public bool WindowClickThrough { get; set; } = false;
    public float WindowBgAlpha { get; set; } = 0.85f;
    public int WindowMaxEntries { get; set; } = 200;

    // Developer tools
    public bool DeveloperMode { get; set; } = false;

    [NonSerialized]
    private IDalamudPluginInterface? pluginInterface;

    public void Initialize(IDalamudPluginInterface pi)
    {
        pluginInterface = pi;
        Migrate();
    }

    public void Migrate()
    {
        var changed = false;

        EnabledSourceLanguages ??= [];
        DisabledGlossaryIds ??= [];

        if (Version < 2)
        {
            EnabledSourceLanguages = LanguageFilter switch
            {
                LanguageFilterMode.JapaneseOnly => ["ja"],
                LanguageFilterMode.NonAscii => [.. TranslationOptions.NonAsciiLanguages],
                _ => [.. TranslationOptions.DefaultForeignLanguages],
            };
            Tone = TranslationTone.Casual;
            Version = 2;
            changed = true;
        }

        if (Version < 3)
        {
            EchoColorId = EchoColorId switch
            {
                37 => 35,  // Soft Sky Blue
                43 => 72,  // Mint Green
                54 => 48,  // Soft Lavender
                57 => 74,  // Warm Sand
                48 => 579, // Crisp Cyan
                _ => EchoColorId,
            };
            Version = 3;
            changed = true;
        }

        if (changed)
            Save();
    }

    public void Save()
    {
        pluginInterface?.SavePluginConfig(this);
    }
}
