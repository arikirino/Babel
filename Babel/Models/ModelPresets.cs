using Dalamud.Game.Text;

namespace Babel.Models;

public enum BackendMode
{
    ManagedLocal = 0,
    ExternalLocal = 1,
    ApiKey = 2,
}

public sealed record LocalModelPreset(
    string Id,
    string Label,
    string VramLabel,
    string DownloadSizeLabel,
    string FileName,
    string DownloadUrl,
    string Note,
    bool IsHyMt = true);

public sealed record ApiProviderPreset(
    string Id,
    string Label,
    string BaseUrl,
    string DefaultModel,
    string KeyHint);

public sealed record ChatChannelOption(
    XivChatType Type,
    string Name,
    string ShortTag,
    string Group);

public sealed record EchoColorOption(
    ushort UiForegroundId,
    string Label,
    uint PreviewAbgr);

public static class ModelPresets
{
    public static readonly IReadOnlyList<LocalModelPreset> LocalModels =
    [
        new(
            "hymt-babel-q4",
            "HY-MT 1.8B FFXIV (Balanced, Recommended)",
            "~1.5 GB VRAM",
            "~1.1 GB",
            "HY-MT1.5-1.8B-Babel-PF.Q4_K_M.gguf",
            "https://github.com/arikirino/Babel/releases/download/models-v1/HY-MT1.5-1.8B-Babel-PF.Q4_K_M.gguf",
            "Retrained for FFXIV Party Finder shorthand, gil amounts, and everyday chat."),
        new(
            "hymt-babel-q6",
            "HY-MT 1.8B FFXIV (Quality)",
            "~2.0 GB VRAM",
            "~1.4 GB",
            "HY-MT1.5-1.8B-Babel-PF.Q6_K.gguf",
            "https://github.com/arikirino/Babel/releases/download/models-v1/HY-MT1.5-1.8B-Babel-PF.Q6_K.gguf",
            "Smoother retrained FFXIV model if you have 2 GB VRAM to spare."),
        new(
            "hymt-babel-q8",
            "HY-MT 1.8B FFXIV (High)",
            "~2.3 GB VRAM",
            "~1.8 GB",
            "HY-MT1.5-1.8B-Babel-PF.Q8_0.gguf",
            "https://github.com/arikirino/Babel/releases/download/models-v1/HY-MT1.5-1.8B-Babel-PF.Q8_0.gguf",
            "Best quality retrained FFXIV model if you have over 2 GB VRAM free."),
        new(
            "hymt-q4",
            "HY-MT 1.8B Stock (Balanced)",
            "~1.5 GB VRAM",
            "~1.1 GB",
            "HY-MT1.5-1.8B.Q4_K_M.gguf",
            "https://huggingface.co/mradermacher/HY-MT1.5-1.8B-GGUF/resolve/main/HY-MT1.5-1.8B.Q4_K_M.gguf",
            "Original untuned HY-MT 1.8B. Good for general chat."),
        new(
            "hymt-q6",
            "HY-MT 1.8B Stock (Quality)",
            "~2.0 GB VRAM",
            "~1.5 GB",
            "HY-MT1.5-1.8B.Q6_K.gguf",
            "https://huggingface.co/mradermacher/HY-MT1.5-1.8B-GGUF/resolve/main/HY-MT1.5-1.8B.Q6_K.gguf",
            "Original untuned HY-MT 1.8B (Q6_K)."),
        new(
            "hymt-q8",
            "HY-MT 1.8B Stock (High)",
            "~2.3 GB VRAM",
            "~1.9 GB",
            "HY-MT1.5-1.8B.Q8_0.gguf",
            "https://huggingface.co/mradermacher/HY-MT1.5-1.8B-GGUF/resolve/main/HY-MT1.5-1.8B.Q8_0.gguf",
            "Original untuned HY-MT 1.8B (Q8_0)."),
        new(
            "qwen25-3b-q4",
            "Qwen 2.5 3B (Tone Control)",
            "~2.5 GB VRAM",
            "~2.1 GB",
            "qwen2.5-3b-instruct-q4_k_m.gguf",
            "https://huggingface.co/Qwen/Qwen2.5-3B-Instruct-GGUF/resolve/main/qwen2.5-3b-instruct-q4_k_m.gguf",
            "For casual chat with Style control. Use HY-MT for Party Finder and merc listings.",
            IsHyMt: false),
        new(
            "qwen25-1.5b-q4",
            "Qwen 2.5 1.5B (General)",
            "~1.5 GB VRAM",
            "~1.1 GB",
            "qwen2.5-1.5b-instruct-q4_k_m.gguf",
            "https://huggingface.co/Qwen/Qwen2.5-1.5B-Instruct-GGUF/resolve/main/qwen2.5-1.5b-instruct-q4_k_m.gguf",
            "General small model that handles JP and CN well.",
            IsHyMt: false),
    ];

    public static readonly IReadOnlyList<ApiProviderPreset> ApiProviders =
    [
        new("openai", "OpenAI", "https://api.openai.com/v1", "gpt-4o-mini", "sk-..."),
        new("gemini", "Google Gemini", "https://generativelanguage.googleapis.com/v1beta/openai", "gemini-2.5-flash-lite", "AIza..."),
        new("deepseek", "DeepSeek", "https://api.deepseek.com/v1", "deepseek-chat", "sk-..."),
        new("openrouter", "OpenRouter", "https://openrouter.ai/api/v1", "google/gemini-2.5-flash-lite", "sk-or-..."),
        new("custom", "Custom (OpenAI-compatible)", "https://your-endpoint/v1", "model-name", "API key"),
    ];

    public static readonly IReadOnlyList<ChatChannelOption> PlayerChannels =
    [
        // Local & Direct
        new(XivChatType.Say, "Say", "Say", "General"),
        new(XivChatType.Yell, "Yell", "Yell", "General"),
        new(XivChatType.Shout, "Shout", "Shout", "General"),
        new(XivChatType.TellIncoming, "Tell (Incoming)", "Tell", "General"),
        new(XivChatType.TellOutgoing, "Tell (Outgoing)", "Tell>", "General"),
        new(XivChatType.CustomEmote, "Custom Emote", "Emote", "General"),

        // Group & Community
        new(XivChatType.Party, "Party", "Party", "Group"),
        new(XivChatType.CrossParty, "Cross-World Party", "Party", "Group"),
        new(XivChatType.Alliance, "Alliance", "Alliance", "Group"),
        new(XivChatType.FreeCompany, "Free Company", "FC", "Group"),
        new(XivChatType.NoviceNetwork, "Novice Network", "NN", "Group"),
        new(XivChatType.PvPTeam, "PvP Team", "PvP", "Group"),

        // Cross-World Linkshells
        new(XivChatType.CrossLinkShell1, "CWLS 1", "CWLS1", "CWLS"),
        new(XivChatType.CrossLinkShell2, "CWLS 2", "CWLS2", "CWLS"),
        new(XivChatType.CrossLinkShell3, "CWLS 3", "CWLS3", "CWLS"),
        new(XivChatType.CrossLinkShell4, "CWLS 4", "CWLS4", "CWLS"),
        new(XivChatType.CrossLinkShell5, "CWLS 5", "CWLS5", "CWLS"),
        new(XivChatType.CrossLinkShell6, "CWLS 6", "CWLS6", "CWLS"),
        new(XivChatType.CrossLinkShell7, "CWLS 7", "CWLS7", "CWLS"),
        new(XivChatType.CrossLinkShell8, "CWLS 8", "CWLS8", "CWLS"),

        // Linkshells
        new(XivChatType.Ls1, "Linkshell 1", "LS1", "Linkshells"),
        new(XivChatType.Ls2, "Linkshell 2", "LS2", "Linkshells"),
        new(XivChatType.Ls3, "Linkshell 3", "LS3", "Linkshells"),
        new(XivChatType.Ls4, "Linkshell 4", "LS4", "Linkshells"),
        new(XivChatType.Ls5, "Linkshell 5", "LS5", "Linkshells"),
        new(XivChatType.Ls6, "Linkshell 6", "LS6", "Linkshells"),
        new(XivChatType.Ls7, "Linkshell 7", "LS7", "Linkshells"),
        new(XivChatType.Ls8, "Linkshell 8", "LS8", "Linkshells"),
    ];

    public static readonly IReadOnlyList<EchoColorOption> EchoColors =
    [
        new(0, "Default (Echo Gray)", 0xFFD0D0D0),
        new(35, "Soft Sky Blue", 0xFFECC779),
        new(72, "Mint Green", 0xFFC0FFC0),
        new(48, "Soft Lavender", 0xFFFF81AA),
        new(74, "Warm Sand", 0xFF97DCFC),
        new(579, "Crisp Cyan", 0xFFF0F080),
        new(1, "Pure White", 0xFFFFFFFF),
    ];

    public static LocalModelPreset GetLocalPreset(string id)
        => LocalModels.FirstOrDefault(m => m.Id == id) ?? LocalModels[0];

    public static EchoColorOption GetEchoColor(ushort uiForegroundId)
        => EchoColors.FirstOrDefault(c => c.UiForegroundId == uiForegroundId) ?? EchoColors[0];

    public static string GetShortTag(XivChatType type)
        => PlayerChannels.FirstOrDefault(c => c.Type == type)?.ShortTag ?? type.ToString();
}
