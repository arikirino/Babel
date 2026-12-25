using System.Text;
using Babel.Models;
using Dalamud.Game.Chat;
using Dalamud.Game.Text;
using Dalamud.Game.Text.SeStringHandling;
using Dalamud.Game.Text.SeStringHandling.Payloads;
using Dalamud.Plugin.Services;

namespace Babel.Services;

public sealed class ChatMonitor : IDisposable
{
    private static readonly HashSet<XivChatType> AllowedPlayerChannels =
        ModelPresets.PlayerChannels.Select(c => c.Type).ToHashSet();

    private readonly Configuration config;
    private readonly IChatGui chatGui;
    private readonly IFramework framework;
    private readonly IPlayerState playerState;
    private readonly IPluginLog log;
    private readonly TranslationService translator;
    private readonly Action<TranslationEntry> onTranslated;
    private readonly Action<ChatFeedEntry> onChatFeed;
    private long nextFeedId;

    public ChatMonitor(
        Configuration config,
        IChatGui chatGui,
        IFramework framework,
        IPlayerState playerState,
        IPluginLog log,
        TranslationService translator,
        Action<TranslationEntry> onTranslated,
        Action<ChatFeedEntry> onChatFeed)
    {
        this.config = config;
        this.chatGui = chatGui;
        this.framework = framework;
        this.playerState = playerState;
        this.log = log;
        this.translator = translator;
        this.onTranslated = onTranslated;
        this.onChatFeed = onChatFeed;

        chatGui.ChatMessage += OnChatMessage;
    }

    private void OnChatMessage(IHandleableChatMessage chatMessage)
    {
        var type = chatMessage.LogKind;

        // Hard guard: never capture Echo or system/battle/NPC channels
        if (!AllowedPlayerChannels.Contains(type))
            return;

        var rawText = CleanChatText(chatMessage.Message.TextValue);
        if (string.IsNullOrWhiteSpace(rawText))
            return;

        var (senderName, senderWorld) = ExtractSender(chatMessage.Sender);
        var channelTag = ModelPresets.GetShortTag(type);

        var feedEntry = new ChatFeedEntry
        {
            Id = Interlocked.Increment(ref nextFeedId),
            Timestamp = DateTime.Now,
            ChannelType = type,
            ChannelTag = channelTag,
            SenderName = senderName,
            SenderWorld = senderWorld,
            OriginalText = rawText,
        };

        // Always record player messages into Live Chat so user can manually translate any line
        onChatFeed(feedEntry);

        if (!config.Enabled || !config.EnabledChannels.Contains(type))
            return;

        if (config.IgnoreOwnMessages && IsOwnMessage(type, senderName))
            return;

        if (!ShouldTranslate(rawText))
            return;

        TranslateFeedEntry(feedEntry, config.OutputToEcho, isAuto: true);
    }

    public void TranslateFeedEntry(ChatFeedEntry feedEntry, bool printToEcho, bool isAuto = false)
    {
        if (feedEntry.IsTranslating)
            return;

        feedEntry.IsTranslating = true;
        feedEntry.Error = null;

        var snippet = feedEntry.OriginalText.Length <= 28
            ? feedEntry.OriginalText
            : feedEntry.OriginalText[..28] + "...";
        var label = $"{feedEntry.SenderName}: {snippet}";

        _ = Task.Run(async () =>
        {
            try
            {
                var result = await translator.TranslateAsync(feedEntry.OriginalText, label);

                // In auto-detect mode, skip echoing/storing if the text was already in the target language
                if (isAuto
                    && config.LanguageFilter == LanguageFilterMode.AllLanguages
                    && string.IsNullOrEmpty(result.Error)
                    && (string.Equals(result.Text.Trim(), "[SAME]", StringComparison.OrdinalIgnoreCase)
                        || IsEffectivelySame(feedEntry.OriginalText, result.Text)))
                {
                    feedEntry.IsTranslating = false;
                    return;
                }

                // If user manually clicked translate on a message the LLM marked [SAME], show original cleanly
                var finalText = string.Equals(result.Text.Trim(), "[SAME]", StringComparison.OrdinalIgnoreCase)
                    ? feedEntry.OriginalText
                    : result.Text;

                feedEntry.TranslatedText = finalText;
                feedEntry.LatencyMs = result.LatencyMs;
                feedEntry.FromCache = result.FromCache;
                feedEntry.Error = result.Error;
                feedEntry.IsTranslating = false;

                var entry = feedEntry.ToTranslationEntry();
                onTranslated(entry);

                if (printToEcho && string.IsNullOrEmpty(result.Error) && !string.IsNullOrWhiteSpace(finalText))
                {
                    await framework.RunOnFrameworkThread(() => PrintEcho(entry));
                }
            }
            catch (Exception ex)
            {
                feedEntry.Error = ex.Message;
                feedEntry.IsTranslating = false;
                log.Warning(ex, "Unexpected error while translating chat entry.");
            }
        });
    }

    public void PrintEcho(TranslationEntry entry)
    {
        try
        {
            var sb = new SeStringBuilder();
            if (config.EchoColorId > 0)
                sb.AddUiForeground(config.EchoColorId);

            if (!string.IsNullOrWhiteSpace(config.EchoPrefix))
                sb.AddText(config.EchoPrefix.Trim() + " ");

            if (config.EchoShowChannelTag && !string.IsNullOrWhiteSpace(entry.ChannelTag))
                sb.AddText($"[{entry.ChannelTag}] ");

            sb.AddText($"{entry.FormatSender(config.EchoShowWorld)}: {entry.TranslatedText}");

            if (config.EchoShowOriginal && !string.IsNullOrWhiteSpace(entry.OriginalText))
                sb.AddText($" ({entry.OriginalText})");

            if (config.EchoColorId > 0)
                sb.AddUiForegroundOff();

            chatGui.Print(new XivChatEntry
            {
                Type = XivChatType.Echo,
                Message = sb.Build(),
            });
        }
        catch (Exception ex)
        {
            log.Error(ex, "Failed to print /echo translation.");
        }
    }

    private bool IsOwnMessage(XivChatType type, string senderName)
    {
        if (type == XivChatType.TellOutgoing)
            return true;

        var localName = playerState.CharacterName;
        if (string.IsNullOrWhiteSpace(localName) || string.IsNullOrWhiteSpace(senderName))
            return false;

        return string.Equals(senderName.Trim(), localName.Trim(), StringComparison.OrdinalIgnoreCase);
    }

    private static readonly HashSet<string> CommonEnglishWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "a", "about", "after", "again", "all", "already", "also", "am", "an", "and", "any", "are", "aren't",
        "as", "at", "back", "bad", "be", "because", "been", "before", "being", "best", "better", "big", "bit",
        "bro", "brb", "afk", "but", "by", "can", "can't", "cant", "come", "cool", "could", "cuz", "damn",
        "day", "did", "didn't", "didnt", "do", "does", "doesn't", "doesnt", "doing", "don't", "dont", "done",
        "down", "even", "ever", "everyone", "feel", "fine", "first", "for", "from", "fuck", "fucking", "fun",
        "game", "get", "getting", "gg", "ggs", "give", "go", "going", "gonna", "good", "got", "great", "gtg",
        "guess", "guy", "guys", "had", "haha", "hahaha", "has", "have", "haven't", "having", "he", "he's",
        "hello", "help", "her", "here", "hey", "hi", "him", "his", "hmm", "hope", "how", "i", "i'd", "i'll",
        "i'm", "im", "i've", "ive", "idk", "if", "in", "into", "is", "isn't", "isnt", "it", "it's", "its",
        "just", "keep", "kinda", "know", "last", "later", "let", "let's", "lets", "like", "little", "lmao",
        "lmfao", "lol", "long", "look", "looking", "lot", "love", "make", "man", "maybe", "me", "mean",
        "might", "more", "most", "much", "my", "nah", "need", "never", "new", "next", "nice", "no", "nope",
        "not", "nothing", "now", "np", "of", "off", "oh", "ok", "okay", "old", "omg", "on", "once", "one",
        "only", "or", "other", "our", "out", "over", "party", "people", "please", "pls", "plz", "pretty",
        "probably", "pull", "put", "ready", "real", "really", "right", "rip", "run", "same", "say", "see",
        "she", "she's", "shit", "should", "so", "some", "someone", "something", "sorry", "sry", "still",
        "stop", "stuff", "sure", "take", "tank", "tbh", "tell", "than", "thank", "thanks", "that", "that's",
        "thats", "the", "their", "them", "then", "there", "these", "they", "they're", "thing", "things",
        "think", "this", "tho", "though", "time", "to", "today", "too", "try", "trying", "two", "ty", "tyfp",
        "uh", "um", "up", "us", "use", "very", "wait", "wanna", "want", "was", "wasn't", "watch", "way",
        "wb", "we", "we're", "well", "went", "were", "what", "what's", "whats", "when", "where", "which",
        "while", "who", "why", "will", "with", "won't", "wont", "work", "working", "would", "wow", "wtf",
        "xd", "ya", "yay", "yeah", "yep", "yes", "yet", "yo", "you", "you're", "youre", "your", "yup",
    };

    private bool ShouldTranslate(string text)
    {
        return config.LanguageFilter switch
        {
            LanguageFilterMode.JapaneseOnly => ContainsJapanese(text),
            LanguageFilterMode.NonAscii => ContainsNonAscii(text),
            LanguageFilterMode.AllLanguages => ShouldAutoTranslateAnyLanguage(text),
            _ => ShouldAutoTranslateAnyLanguage(text),
        };
    }

    private bool ShouldAutoTranslateAnyLanguage(string text)
    {
        if (text.Length < 2)
            return false;

        // Any non-ASCII script (JP, ZH, KO, RU, TH, accented EU, etc.) always translates
        if (ContainsNonAscii(text))
            return true;

        // If target isn't English, translate ASCII text too
        var targetIsEnglish = string.IsNullOrWhiteSpace(config.TargetLanguage)
            || config.TargetLanguage.Equals("English", StringComparison.OrdinalIgnoreCase)
            || config.TargetLanguage.Equals("EN", StringComparison.OrdinalIgnoreCase);
        if (!targetIsEnglish)
            return true;

        // Skip pure punctuation / numbers / kaomoji like "o/", "???", "123"
        var words = ExtractAsciiWords(text);
        if (words.Count == 0)
            return false;

        // If most words are clearly common English, skip calling the model
        var englishHits = 0;
        foreach (var w in words)
        {
            if (CommonEnglishWords.Contains(w))
                englishHits++;
        }

        var ratio = (double)englishHits / words.Count;
        return ratio < 0.55;
    }

    private static List<string> ExtractAsciiWords(string text)
    {
        var words = new List<string>();
        var sb = new StringBuilder();
        foreach (var ch in text)
        {
            if (char.IsLetter(ch) || ch == '\'')
            {
                sb.Append(ch);
            }
            else if (sb.Length > 0)
            {
                var w = sb.ToString().Trim('\'');
                if (w.Length > 0)
                    words.Add(w);
                sb.Clear();
            }
        }
        if (sb.Length > 0)
        {
            var w = sb.ToString().Trim('\'');
            if (w.Length > 0)
                words.Add(w);
        }
        return words;
    }

    private static bool IsEffectivelySame(string a, string b)
    {
        static string Norm(string s)
        {
            var sb = new StringBuilder(s.Length);
            foreach (var c in s)
            {
                if (char.IsLetterOrDigit(c))
                    sb.Append(char.ToLowerInvariant(c));
            }
            return sb.ToString();
        }

        return string.Equals(Norm(a), Norm(b), StringComparison.Ordinal);
    }

    private static bool ContainsJapanese(string text)
    {
        foreach (var ch in text)
        {
            // Hiragana, Katakana, Halfwidth Katakana, CJK Unified Ideographs
            if ((ch >= '\u3040' && ch <= '\u309F')
                || (ch >= '\u30A0' && ch <= '\u30FF')
                || (ch >= '\uFF66' && ch <= '\uFF9F')
                || (ch >= '\u4E00' && ch <= '\u9FFF'))
                return true;
        }
        return false;
    }

    private static bool ContainsNonAscii(string text)
    {
        foreach (var ch in text)
        {
            // Ignore private-use area FFXIV special icons (U+E000 - U+F8FF)
            if (ch > 0x7F && !(ch >= '\uE000' && ch <= '\uF8FF'))
                return true;
        }
        return false;
    }

    private static string CleanChatText(string text)
    {
        if (string.IsNullOrEmpty(text)) return string.Empty;
        var sb = new StringBuilder(text.Length);
        foreach (var ch in text)
        {
            // Strip FFXIV Private Use Area glyphs (auto-translate arrows, HQ/HQ icons, party numbers)
            if (ch >= '\uE000' && ch <= '\uF8FF')
                continue;
            sb.Append(ch);
        }
        return sb.ToString().Trim();
    }

    private static (string Name, string World) ExtractSender(SeString sender)
    {
        foreach (var payload in sender.Payloads)
        {
            if (payload is PlayerPayload player)
            {
                var worldName = player.World.ValueNullable?.Name.ToString() ?? string.Empty;
                return (player.PlayerName, worldName);
            }
        }

        var fallback = CleanChatText(sender.TextValue);
        return (fallback, string.Empty);
    }

    public void Dispose()
    {
        chatGui.ChatMessage -= OnChatMessage;
    }
}
