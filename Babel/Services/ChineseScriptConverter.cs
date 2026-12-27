using System.Runtime.InteropServices;

namespace Babel.Services;

public static partial class ChineseScriptConverter
{
    private const uint LcmapSimplifiedChinese = 0x02000000;
    private const uint LcmapTraditionalChinese = 0x04000000;
    private const string ChineseLocale = "zh-CN";

    // High-frequency multi-character phrases that Win32 LCMapStringEx's 1-to-1 character
    // mapping leaves ambiguous or maps to the wrong Traditional character.
    private static readonly (string Simplified, string Traditional)[] TraditionalPhraseFixes =
    [
        ("头发", "頭髮"), ("后面", "後面"), ("里面", "裡面"), ("范围", "範圍"),
        ("复杂", "複雜"), ("回复", "回覆"), ("然后", "然後"), ("以后", "以後"),
        ("之后", "之後"), ("最后", "最後"), ("身后", "身後"), ("背后", "背後"),
        ("干嘛", "幹嘛"), ("怎么", "怎麼"), ("什么", "什麼"), ("这里", "這裡"),
        ("那里", "那裡"), ("哪里", "哪裡"), ("手里", "手裡"), ("队里", "隊裡"),
        ("本里", "本裡"), ("一只", "一隻"), ("这只", "這隻"), ("那只", "那隻"),
        ("拉面", "拉麵"), ("发呆", "發呆"), ("复活", "復活"),
    ];

    [LibraryImport("kernel32.dll", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    private static partial int LCMapStringEx(
        string lpLocaleName,
        uint dwMapFlags,
        string lpSrcStr,
        int cchSrc,
        [Out] char[]? lpDestStr,
        int cchDest,
        IntPtr lpVersionInformation,
        IntPtr lpReserved,
        IntPtr sortHandle);

    public static string ToTraditional(string text)
    {
        if (string.IsNullOrEmpty(text))
            return text;

        var fixedText = text;
        foreach (var (simp, trad) in TraditionalPhraseFixes)
        {
            if (fixedText.Contains(simp, StringComparison.Ordinal))
                fixedText = fixedText.Replace(simp, trad, StringComparison.Ordinal);
        }

        return Convert(fixedText, LcmapTraditionalChinese);
    }

    public static string ToSimplified(string text) => Convert(text, LcmapSimplifiedChinese);

    private static string Convert(string text, uint mapFlags)
    {
        if (string.IsNullOrEmpty(text))
            return text;

        var needed = LCMapStringEx(ChineseLocale, mapFlags, text, text.Length, null, 0, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
        if (needed <= 0)
            return text;

        var buffer = new char[needed];
        var written = LCMapStringEx(ChineseLocale, mapFlags, text, text.Length, buffer, buffer.Length, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
        return written > 0 ? new string(buffer, 0, written) : text;
    }
}
