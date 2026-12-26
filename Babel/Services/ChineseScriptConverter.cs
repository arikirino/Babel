using System.Runtime.InteropServices;

namespace Babel.Services;

public static partial class ChineseScriptConverter
{
    private const uint LcmapSimplifiedChinese = 0x02000000;
    private const uint LcmapTraditionalChinese = 0x04000000;
    private const string ChineseLocale = "zh-CN";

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

    public static string ToTraditional(string text) => Convert(text, LcmapTraditionalChinese);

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
