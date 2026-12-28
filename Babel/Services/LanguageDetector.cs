using System.Text;
using Babel.Models;

namespace Babel.Services;

public sealed record LanguageDetectionResult(bool ShouldTranslate, string? DetectedLanguageId);

public sealed class LanguageDetector
{
    private readonly Configuration config;
    private readonly GlossaryManager glossary;

    // Distinct Simplified-only Chinese characters (never standard Japanese Joyo Kanji or Traditional)
    public static readonly HashSet<char> SimplifiedOnlyChars =
    [
        '们', '这', '为', '说', '时', '动', '产', '发', '经', '电', '实', '长', '问', '对', '过',
        '开', '么', '个', '请', '谢', '没', '吗', '还', '进', '给', '让', '现', '应', '该',
        '从', '关', '击', '伤', '灭', '团', '队', '离', '紧', '难', '换', '转', '线', '药', '觉',
        '简', '单', '认', '识', '练', '习', '错', '试', '欢', '迎', '刚', '样', '听', '废', '话',
        '网', '级', '优', '顺', '钢', '铁', '环', '脑', '摊', '减', '导', '机', '绝', '极', '见',
        '确', '计', '牵', '复', '骑', '战', '枪', '贤', '龙', '镰', '诗', '唤', '术', '师',
    ];

    private static readonly HashSet<char> TraditionalOnlyChars =
    [
        '們', '這', '為', '說', '時', '動', '產', '發', '經', '電', '實', '長', '問', '對', '過', '開',
        '麼', '個', '請', '謝', '沒', '嗎', '還', '進', '點', '頭', '給', '讓', '現', '應', '該', '會',
        '著', '從', '關', '擊', '傷', '滅', '團', '隊', '穩', '離', '緊', '難', '換', '轉', '線', '藥',
        '覺', '簡', '單', '認', '識', '練', '習', '錯', '試', '歡', '迎', '剛', '別', '樣', '幫', '記',
        '聽', '廢', '話', '網', '級', '優', '順', '鋼', '鐵', '環', '腦', '攤', '減', '導', '機', '絕',
        '極', '見', '畫', '確', '計', '爆', '牽', '亂', '復', '騎', '戰', '槍', '學', '賢', '龍', '鐮',
        '詩', '喚', '術', '師', '喔', '欸',
    ];

    // JP-preferred Kanji (shinjitai forms rarely used in CN)
    private static readonly HashSet<char> JapaneseOnlyKanji =
    [
        '気', '変', '楽', '読', '売', '帰', '広', '絵', '駅', '価', '残', '沢', '昼', '歩', '図', '団',
        '転', '伝', '払', '訳', '桜', '遅', '辺', '満', '挙', '薬', '撃', '線', '絶', '極', '験', '続',
        '厳', '処', '鉄', '覚', '観', '関', '権', '県', '声', '体', '点', '届', '拝', '豊',
        '毎', '黙', '戻', '揺', '頼', '礼', '錬', '労', '録',
    ];

    private static readonly HashSet<string> CommonEnglishWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "cute", "adorable", "awesome", "amazing", "cheers", "chill", "coffee", "congrats", "dinner", "gl", "glhf",
        "gm", "gn", "grats", "gratz", "gz", "hehe", "hf", "home", "hungry", "irl", "lunch", "mb", "morning",
        "night", "omw", "oof", "rn", "sleep", "sleepy", "smh", "tea", "tired", "tysm", "welcome", "yw",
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

    private static readonly (string LangId, HashSet<string> Words)[] LatinLanguageMarkers =
    [
        ("de", new(StringComparer.OrdinalIgnoreCase)
        {
            "ich", "bist", "nicht", "und", "das", "der", "die", "ein", "eine", "mein", "dein", "mir", "dir",
            "wir", "ihr", "ist", "kann", "tut", "aber", "oder", "auch", "schon", "noch", "sehr", "bitte", "danke",
            "hallo", "dich", "mich", "sich", "bis", "warum", "wann", "weil", "wenn", "habe", "hast", "sind",
            "guten", "gute", "morgen", "nacht", "abend", "zusammen", "alles", "klar", "gerne", "servus", "moin", "tschuss",
        }),
        ("es", new(StringComparer.OrdinalIgnoreCase)
        {
            "que", "por", "para", "con", "una", "uno", "los", "las", "del", "pero", "como", "esta", "esto",
            "vamos", "tengo", "quiero", "puedo", "hola", "gracias", "bueno", "mucho", "todo", "nada", "algo",
            "siempre", "nunca", "aqui", "donde", "eres", "estoy", "bien",
            "buenas", "buenos", "noches", "dias", "tardes", "todos", "hasta", "luego", "manana", "encanta", "genial",
        }),
        ("fr", new(StringComparer.OrdinalIgnoreCase)
        {
            "je", "tu", "il", "elle", "nous", "vous", "ils", "les", "des", "est", "sont", "dans", "pour",
            "avec", "mais", "pas", "plus", "tout", "tres", "bonjour", "merci", "salut", "oui", "quoi", "faire",
            "suis", "avoir", "cest", "etre", "chez",
            "bonne", "bonsoir", "nuit", "demain", "monde", "beaucoup", "bien", "coucou", "allez", "va", "ca",
        }),
        ("pt", new(StringComparer.OrdinalIgnoreCase)
        {
            "voce", "nao", "sim", "muito", "obrigado", "obrigada", "tudo", "bem", "isso", "agora", "fazer",
            "tambem", "entao", "mano", "bora", "valeu", "galera", "aqui", "comigo", "pra",
            "bom", "boa", "dia", "tarde", "noite", "ola", "oi", "tchau", "flw",
        }),
        ("it", new(StringComparer.OrdinalIgnoreCase)
        {
            "ciao", "grazie", "prego", "sono", "siamo", "cosa", "perche", "tutto", "molto", "bene", "anche",
            "questo", "quello", "voglio", "posso", "raga", "bella",
            "buongiorno", "buonasera", "buonanotte", "notte", "domani", "tutti", "perfetto",
        }),
        ("nl", new(StringComparer.OrdinalIgnoreCase)
        {
            "ik", "jij", "wij", "jullie", "niet", "het", "een", "van", "voor", "maar", "met", "goed",
            "dank", "hallo", "hoi", "doei", "echt", "nog", "ook", "wel", "waar", "wat",
            "goedemorgen", "goedenacht", "bedankt", "alsjeblieft", "lekker", "prima",
        }),
        ("pl", new(StringComparer.OrdinalIgnoreCase)
        {
            "nie", "tak", "jest", "jak", "sie", "czy", "ale", "tylko", "bardzo", "dzieki", "czesc", "siema",
            "dobrze", "kurwa", "mozna", "trzeba", "jestem",
            "dobranoc", "hej", "super", "spoko",
        }),
        ("vi", new(StringComparer.OrdinalIgnoreCase)
        {
            "khong", "duoc", "nhung", "cua", "cho", "minh", "ban", "anh", "em", "cam", "xin", "chao",
            "roi", "nhe", "nha", "vay", "lam", "ngon", "ngu",
        }),
        ("id", new(StringComparer.OrdinalIgnoreCase)
        {
            "yang", "dan", "ini", "itu", "tidak", "bisa", "saya", "aku", "kamu", "ada", "untuk", "dengan",
            "dari", "tapi", "kalau", "mau", "sudah", "belum", "lagi", "aja", "sih", "banget", "makasih", "terima",
            "kasih", "halo", "apa", "kabar",
            "selamat", "pagi", "siang", "sore", "malam", "semua", "mantap", "keren", "tidur", "makan",
        }),
        ("tl", new(StringComparer.OrdinalIgnoreCase)
        {
            "ang", "mga", "ito", "yan", "ko", "mo", "siya", "kami", "tayo", "sila", "hindi", "kasi", "naman",
            "lang", "talaga", "sobra", "salamat", "kamusta", "kumusta", "opo",
            "magandang", "umaga", "gabi", "ingat", "kain", "tulog",
        }),
    ];

    public LanguageDetector(Configuration config, GlossaryManager glossary)
    {
        this.config = config;
        this.glossary = glossary;
    }

    public LanguageDetectionResult Evaluate(string text)
    {
        if (config.EnabledSourceLanguages.Count == 0)
            return new(false, null);

        var trimmed = text.Trim();
        if (string.IsNullOrEmpty(trimmed))
            return new(false, null);

        // Skip URLs
        if (trimmed.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
            || trimmed.StartsWith("https://", StringComparison.OrdinalIgnoreCase)
            || trimmed.StartsWith("www.", StringComparison.OrdinalIgnoreCase))
        {
            return new(false, null);
        }

        var targetCode = TranslationOptions.NormalizeTargetCode(config.TargetLanguage);

        // Script scan (single pass)
        bool hasKana = false, hasHan = false, hasHangul = false, hasCyrillic = false,
             hasThai = false, hasVietnamese = false, hasPolish = false, hasOtherNonLatin = false,
             hasGermanChars = false, hasSpanishChars = false, hasPortugueseChars = false,
             hasFrenchChars = false, hasGenericAccent = false;
        int simpScore = 0, tradScore = 0, jpKanjiScore = 0;

        foreach (var ch in trimmed)
        {
            if (ch >= '\uE000' && ch <= '\uF8FF')
                continue; // FFXIV PUA icon

            if ((ch >= '\u3040' && ch <= '\u309F') || (ch >= '\u30A0' && ch <= '\u30FF') || (ch >= '\uFF66' && ch <= '\uFF9F'))
                hasKana = true;
            else if ((ch >= '\u4E00' && ch <= '\u9FFF') || (ch >= '\u3400' && ch <= '\u4DBF'))
            {
                hasHan = true;
                if (SimplifiedOnlyChars.Contains(ch)) simpScore++;
                if (TraditionalOnlyChars.Contains(ch)) tradScore++;
                if (JapaneseOnlyKanji.Contains(ch)) jpKanjiScore++;
            }
            else if ((ch >= '\uAC00' && ch <= '\uD7AF') || (ch >= '\u1100' && ch <= '\u11FF') || (ch >= '\u3130' && ch <= '\u318F'))
                hasHangul = true;
            else if (ch >= '\u0400' && ch <= '\u04FF')
                hasCyrillic = true;
            else if (ch >= '\u0E00' && ch <= '\u0E7F')
                hasThai = true;
            else if (ch > 0x7F)
            {
                if (ch is 'ă' or 'â' or 'đ' or 'ê' or 'ô' or 'ơ' or 'ư' or 'Ă' or 'Â' or 'Đ' or 'Ê' or 'Ô' or 'Ơ' or 'Ư'
                    || (ch >= '\u1EA0' && ch <= '\u1EF9'))
                    hasVietnamese = true;
                else if (ch is 'ą' or 'ć' or 'ę' or 'ł' or 'ń' or 'ś' or 'ź' or 'ż' or 'Ą' or 'Ć' or 'Ę' or 'Ł' or 'Ń' or 'Ś' or 'Ź' or 'Ż')
                    hasPolish = true;
                else if (ch is 'ä' or 'ö' or 'ü' or 'ß' or 'Ä' or 'Ö' or 'Ü')
                    hasGermanChars = true;
                else if (ch is 'ñ' or 'Ñ' or '¿' or '¡')
                    hasSpanishChars = true;
                else if (ch is 'ã' or 'õ' or 'Ã' or 'Õ')
                    hasPortugueseChars = true;
                else if (ch is 'œ' or 'Œ' or 'æ' or 'Æ' or 'ç' or 'Ç')
                    hasFrenchChars = true;
                else if (ch is >= '\u00C0' and <= '\u024F')
                    hasGenericAccent = true;
                else if (!char.IsPunctuation(ch) && !char.IsSymbol(ch) && !char.IsWhiteSpace(ch))
                {
                    // Skip fullwidth ASCII punctuation/digits like ！？　ｗ
                    if (ch is >= '\uFF01' and <= '\uFF5E')
                        continue;
                    hasOtherNonLatin = true;
                }
            }
        }

        // Single-char guard: only allow 1-char messages if they're a known JP/CN chat term (e.g. の, 草, 乙, 〆)
        if (trimmed.Length < 2)
        {
            if (hasKana || hasHan)
            {
                if (glossary.ContainsKnownTermForLanguage(trimmed, "ja") && IsAllowed("ja", targetCode))
                    return new(true, "ja");
                if (glossary.ContainsKnownTermForLanguage(trimmed, "zh") && (IsAllowed("zh-hans", targetCode) || IsAllowed("zh-hant", targetCode)))
                    return new(true, "zh-hans");
            }
            return new(false, null);
        }

        // Non-Latin scripts (highest confidence)
        if (hasKana)
            return ResultFor("ja", targetCode);

        if (hasHangul)
            return ResultFor("ko", targetCode);

        if (hasCyrillic)
            return ResultFor("ru", targetCode);

        if (hasThai)
            return ResultFor("th", targetCode);

        if (hasHan)
        {
            // Disambiguate Han-only text between JP, CN-Simplified, and CN-Traditional
            var hasJpTerm = glossary.ContainsKnownTermForLanguage(trimmed, "ja");
            var hasZhTerm = glossary.ContainsKnownTermForLanguage(trimmed, "zh");

            if (simpScore > 0 && simpScore >= tradScore && !(hasJpTerm && !hasZhTerm && jpKanjiScore > 0))
                return ResultFor("zh-hans", targetCode);

            if (tradScore > 0 && tradScore > simpScore && !(hasJpTerm && !hasZhTerm && jpKanjiScore > 0))
                return ResultFor("zh-hant", targetCode);

            if (jpKanjiScore > 0 || (hasJpTerm && !hasZhTerm))
                return ResultFor("ja", targetCode);

            if (hasZhTerm && !hasJpTerm)
            {
                if (IsAllowed("zh-hans", targetCode)) return new(true, "zh-hans");
                if (IsAllowed("zh-hant", targetCode)) return new(true, "zh-hant");
                return new(false, "zh-hans");
            }

            // Ambiguous shared Han phrase (e.g. "初見", "火山", "確認"): trigger if any enabled CJK Han language differs from target
            if (IsAllowed("ja", targetCode)) return new(true, "ja");
            if (IsAllowed("zh-hans", targetCode)) return new(true, "zh-hans");
            if (IsAllowed("zh-hant", targetCode)) return new(true, "zh-hant");
            return new(false, "zh-hans");
        }

        if (hasOtherNonLatin)
            return ResultFor("other", targetCode);

        // Distinctive Latin diacritics
        if (hasVietnamese) return ResultFor("vi", targetCode);
        if (hasPolish) return ResultFor("pl", targetCode);
        if (hasSpanishChars) return ResultFor("es", targetCode);
        if (hasPortugueseChars) return ResultFor("pt", targetCode);
        if (hasGermanChars) return ResultFor("de", targetCode);

        // Pure or lightly accented Latin text: score marker words
        var words = ExtractWords(trimmed);
        if (words.Count == 0)
            return new(false, null);

        var hasEnglishContraction = false;
        var englishHits = 0;
        var bestLang = (string?)null;
        var bestScore = 0;

        foreach (var raw in words)
        {
            var c1 = CollapseRepeats(raw, 1);
            var c2 = CollapseRepeats(raw, 2);

            if (IsEnglishContraction(raw))
                hasEnglishContraction = true;

            if (CommonEnglishWords.Contains(raw) || CommonEnglishWords.Contains(c2) || CommonEnglishWords.Contains(c1) || LooksLikeEnglishWord(raw))
                englishHits++;
        }

        foreach (var (langId, markers) in LatinLanguageMarkers)
        {
            var hits = 0;
            foreach (var raw in words)
            {
                var c2 = CollapseRepeats(raw, 2);
                if (markers.Contains(raw) || markers.Contains(c2))
                    hits++;
            }

            if (hits > bestScore)
            {
                bestScore = hits;
                bestLang = langId;
            }
        }

        // Foreign Latin language clearly detected
        if (bestLang != null && bestScore > 0 && bestScore >= englishHits)
            return ResultFor(bestLang, targetCode);

        if (hasFrenchChars || hasGenericAccent)
        {
            if (bestLang != null && bestScore > 0)
                return ResultFor(bestLang, targetCode);
            if (IsAllowed("fr", targetCode)) return new(true, "fr");
            if (IsAllowed("es", targetCode)) return new(true, "es");
            if (IsAllowed("pt", targetCode)) return new(true, "pt");
            if (IsAllowed("it", targetCode)) return new(true, "it");
            if (IsAllowed("de", targetCode)) return new(true, "de");
            return new(false, null);
        }

        // Plain English text
        if (hasEnglishContraction || englishHits >= 1)
            return ResultFor("en", targetCode);

        // Single short sound/interjection (e.g. "ohh", "psss", "hmm")
        if (words.Count == 1 && CollapseRepeats(words[0], 1).Length <= 2)
            return new(false, null);

        // Unrecognized plain ASCII: only translate if English or an explicit Latin language is not clearly ruled out
        // Wait: if the user only checked CJK languages (e.g. JP/CN/KR), skip plain ASCII entirely!
        var anyLatinEnabled = config.EnabledSourceLanguages.Any(id =>
            id is "en" or "fr" or "de" or "es" or "pt" or "it" or "pl" or "nl" or "vi" or "id" or "tl");
        if (!anyLatinEnabled)
            return new(false, null);

        // If user explicitly enabled English and target isn't English, translate ASCII words
        if (IsAllowed("en", targetCode))
            return new(true, "en");

        return new(false, null);
    }

    public static bool IsEffectivelySame(string a, string b)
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

    public static bool HasHighWordOverlap(string original, string translated)
    {
        var origWords = ExtractWords(original);
        var transWords = ExtractWords(translated);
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

    public static bool ContainsNonAscii(string text)
    {
        foreach (var ch in text)
        {
            if (ch > 0x7F && !(ch >= '\uE000' && ch <= '\uF8FF'))
                return true;
        }
        return false;
    }

    private LanguageDetectionResult ResultFor(string langId, string targetCode)
        => IsAllowed(langId, targetCode) ? new(true, langId) : new(false, langId);

    private bool IsAllowed(string langId, string targetCode)
    {
        if (!config.EnabledSourceLanguages.Contains(langId))
            return false;

        if (string.Equals(langId, targetCode, StringComparison.OrdinalIgnoreCase))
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

    private static string CollapseRepeats(string word, int maxRun)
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

    private static List<string> ExtractWords(string text)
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
}
