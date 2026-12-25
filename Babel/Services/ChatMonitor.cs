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
                        || IsEffectivelySame(feedEntry.OriginalText, result.Text)
                        || (!ContainsNonAscii(feedEntry.OriginalText) && HasHighWordOverlap(feedEntry.OriginalText, result.Text))))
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
        "about", "actually", "afk", "after", "again", "alive", "all", "almost", "already", "also", "always",
        "am", "an", "and", "annoying", "another", "any", "are", "aren't", "arent", "around", "arse", "as", "ask",
        "ass", "at", "away", "back", "bad", "basically", "battle", "be", "because", "been", "before", "being", "best",
        "better", "between", "big", "bit", "both", "brb", "bro", "btw", "busy", "but", "by", "bye", "came",
        "can", "can't", "cant", "come", "cool", "could", "couldn't", "couldnt", "coz", "crazy", "cuz", "damn",
        "day", "dead", "did", "didn't", "didnt", "died", "do", "does", "doesn't", "doesnt", "doing", "don't",
        "dont", "done", "down", "dude", "dun", "dunno", "each", "easy", "empty", "enough", "even", "ever",
        "every", "everyone", "false", "fast", "fck", "fcking", "feel", "few", "find", "fine", "first", "for",
        "found", "free", "from", "fuck", "fucking", "full", "fun", "funny", "game", "gave", "get", "getting",
        "gg", "ggs", "give", "go", "going", "gone", "gonna", "good", "got", "gotta", "great", "gtg", "guess",
        "guy", "guys", "had", "haha", "hahaha", "hand", "hard", "has", "hasn't", "hasnt", "hate", "have",
        "haven't", "havent", "having", "he", "he's", "hear", "hell", "hello", "help", "her", "here", "hey",
        "hi", "high", "him", "his", "hm", "hmm", "hope", "how", "i", "i'd", "i'll", "i'm", "i've", "id",
        "idea", "ideas", "idk", "if", "im", "imo", "impossible", "improve", "into", "is", "isn't", "isnt",
        "it", "it's", "its", "ive", "just", "keep", "kinda", "know", "last", "later", "let", "let's", "lets",
        "like", "literally", "little", "lmao", "lmfao", "lock", "lol", "long", "longer", "look", "looking", "lose",
        "losing", "lost", "lot", "lots", "love", "low", "made", "make", "man", "many", "may", "maybe", "mean",
        "means", "meow", "might", "more", "most", "much", "must", "my", "nah", "need", "never", "new", "next", "ngl",
        "nice", "nope", "not", "nothing", "now", "np", "nvm", "of", "off", "oh", "ok", "okay", "old", "omg", "on",
        "once", "one", "only", "oo", "or", "other", "our", "out", "over", "own", "owo", "party", "people", "play",
        "please", "pls", "plz", "pose", "poses", "possible", "pretty", "probably", "pull", "put", "quite", "r",
        "rather", "ready", "real", "really", "right", "rip", "rofl", "run", "said", "same", "say", "see",
        "seem", "seems", "she", "she's", "shit", "short", "should", "shouldn't", "shouldnt", "slow", "small",
        "some", "someone", "something", "soon", "sorry", "sorta", "sry", "still", "stop", "stuff", "such",
        "suck", "sucks", "sure", "take", "tank", "tbh", "tell", "than", "thank", "thanks", "that", "that's",
        "thats", "the", "their", "them", "then", "there", "there's", "these", "they", "they're", "theyre",
        "thing", "things", "think", "this", "tho", "those", "though", "through", "thx", "till", "time", "to",
        "today", "told", "too", "took", "tried", "true", "try", "trying", "two", "ty", "tyfp", "u", "uh",
        "uhm", "um", "under", "up", "update", "ur", "us", "use", "used", "very", "wait", "wanna", "want",
        "was", "wasn't", "wasnt", "wat", "watch", "way", "wb", "we", "we're", "weba", "weird", "well", "went",
        "were", "weren't", "werent", "what", "what's", "whats", "when", "where", "which", "while", "who",
        "whoa", "why", "wild", "will", "with", "woah", "won't", "wont", "work", "working", "worst", "would",
        "wouldn't", "wouldnt", "wow", "wrong", "wtf", "wut", "xd", "ya", "yay", "yeah", "yep", "yes", "yet",
        "yo", "you", "you're", "youre", "your", "yup",
    };

    private static readonly HashSet<string> ForeignMarkerWords = new(StringComparer.OrdinalIgnoreCase)
    {
        // German
        "ich", "bist", "nicht", "und", "das", "der", "die", "ein", "eine", "mein", "dein", "mir", "dir",
        "wir", "ihr", "ist", "kann", "tut", "aber", "oder", "auch", "schon", "noch", "sehr", "bitte", "danke",
        "hallo", "dich", "mich", "sich", "bis", "warum", "wann", "weil", "wenn", "habe", "hast", "sind",
        // Spanish
        "que", "por", "para", "con", "una", "uno", "los", "las", "del", "pero", "como", "esta", "esto",
        "vamos", "tengo", "quiero", "puedo", "hola", "gracias", "bueno", "mucho", "todo", "nada", "algo",
        "siempre", "nunca", "aqui", "donde", "eres", "estoy", "bien",
        // French
        "je", "tu", "il", "elle", "nous", "vous", "ils", "les", "des", "est", "sont", "dans", "pour",
        "avec", "mais", "pas", "plus", "tout", "tres", "bonjour", "merci", "salut", "oui", "quoi", "faire",
        "suis", "avoir", "cest", "etre", "chez",
        // Indonesian / Malay
        "yang", "dan", "ini", "itu", "tidak", "bisa", "saya", "aku", "kamu", "ada", "untuk", "dengan",
        "dari", "tapi", "kalau", "mau", "sudah", "belum", "lagi", "aja", "sih", "banget", "makasih", "terima",
        "kasih", "halo", "apa", "kabar",
        // Tagalog
        "ang", "mga", "ito", "yan", "ko", "mo", "siya", "kami", "tayo", "sila", "hindi", "kasi", "naman",
        "lang", "talaga", "sobra", "salamat", "kamusta", "kumusta", "opo",
        // Italian
        "ciao", "grazie", "prego", "sono", "siamo", "cosa", "perche", "tutto", "molto", "bene", "anche",
        "questo", "quello", "voglio", "posso",
        // Portuguese
        "voce", "nao", "sim", "muito", "obrigado", "obrigada", "tudo", "bem", "isso", "agora", "fazer",
        "tambem", "entao", "mano",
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

        // Skip URLs (e.g. https://..., http://..., www....)
        var trimmed = text.Trim();
        if (trimmed.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
            || trimmed.StartsWith("https://", StringComparison.OrdinalIgnoreCase)
            || trimmed.StartsWith("www.", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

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

        // Any English contraction (she's, don't, I'm, we're, you've, they'll, I'd) with no foreign markers -> English
        var hasEnglishContraction = false;
        var englishHits = 0;
        var foreignHits = 0;
        foreach (var raw in words)
        {
            var collapsed1 = CollapseRepeats(raw, maxRun: 1);
            var collapsed2 = CollapseRepeats(raw, maxRun: 2);

            if (IsEnglishContraction(raw))
                hasEnglishContraction = true;

            if (ForeignMarkerWords.Contains(raw) || ForeignMarkerWords.Contains(collapsed2))
                foreignHits++;

            if (CommonEnglishWords.Contains(raw)
                || CommonEnglishWords.Contains(collapsed2)
                || CommonEnglishWords.Contains(collapsed1)
                || LooksLikeEnglishWord(raw))
            {
                englishHits++;
            }
        }

        // Unambiguous foreign words win unless clearly outweighed by English
        if (foreignHits > 0 && foreignHits >= englishHits)
            return true;

        // Any clear English word/contraction with zero foreign markers -> skip
        if (foreignHits == 0 && (hasEnglishContraction || englishHits >= 1))
            return false;

        // Single short interjection / sound effect (e.g. "ohh", "pssss", "hmm", "ooo", "yaaa")
        if (words.Count == 1 && CollapseRepeats(words[0], maxRun: 1).Length <= 2)
            return false;

        return true;
    }

    private static bool IsEnglishContraction(string word)
    {
        var idx = word.IndexOf('\'');
        if (idx <= 0 || idx >= word.Length - 1)
            return false;
        var suffix = word[(idx + 1)..];
        return suffix.Equals("t", StringComparison.OrdinalIgnoreCase)
            || suffix.Equals("s", StringComparison.OrdinalIgnoreCase)
            || suffix.Equals("m", StringComparison.OrdinalIgnoreCase)
            || suffix.Equals("re", StringComparison.OrdinalIgnoreCase)
            || suffix.Equals("ve", StringComparison.OrdinalIgnoreCase)
            || suffix.Equals("ll", StringComparison.OrdinalIgnoreCase)
            || suffix.Equals("d", StringComparison.OrdinalIgnoreCase);
    }

    private static bool LooksLikeEnglishWord(string word)
    {
        if (word.Length < 5)
            return false;
        return word.EndsWith("ing", StringComparison.OrdinalIgnoreCase)
            || word.EndsWith("tion", StringComparison.OrdinalIgnoreCase)
            || word.EndsWith("ment", StringComparison.OrdinalIgnoreCase)
            || word.EndsWith("ness", StringComparison.OrdinalIgnoreCase)
            || word.EndsWith("ould", StringComparison.OrdinalIgnoreCase)
            || word.EndsWith("n't", StringComparison.OrdinalIgnoreCase)
            || word.EndsWith("ight", StringComparison.OrdinalIgnoreCase)
            || word.EndsWith("atch", StringComparison.OrdinalIgnoreCase);
    }

    private static string CollapseRepeats(string word, int maxRun = 2)
    {
        if (word.Length <= maxRun) return word;
        var sb = new StringBuilder(word.Length);
        char prev = '\0';
        var run = 0;
        foreach (var ch in word)
        {
            var lower = char.ToLowerInvariant(ch);
            if (lower == prev)
            {
                run++;
                if (run < maxRun) sb.Append(ch);
            }
            else
            {
                prev = lower;
                run = 0;
                sb.Append(ch);
            }
        }
        return sb.ToString();
    }

    private static bool HasHighWordOverlap(string original, string translated)
    {
        var origWords = ExtractAsciiWords(original);
        var transWords = ExtractAsciiWords(translated);
        if (origWords.Count == 0 || transWords.Count == 0)
            return false;

        var transSet = new HashSet<string>(transWords, StringComparer.OrdinalIgnoreCase);
        var matches = 0;
        foreach (var w in origWords)
        {
            if (transSet.Contains(w))
                matches++;
        }

        return (double)matches / origWords.Count >= 0.50;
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
