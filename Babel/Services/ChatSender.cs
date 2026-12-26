using System.Text;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.System.String;
using FFXIVClientStructs.FFXIV.Client.UI;

namespace Babel.Services;

public sealed class ChatSender
{
    private const int MaxChatBytes = 480;

    private readonly IFramework framework;
    private readonly IPluginLog log;

    public ChatSender(IFramework framework, IPluginLog log)
    {
        this.framework = framework;
        this.log = log;
    }

    public static string FormatOutgoingLine(string channelCommand, string text)
    {
        var clean = SanitizeText(text);
        if (string.IsNullOrEmpty(clean))
            return string.Empty;

        var cmd = channelCommand?.Trim() ?? string.Empty;
        return string.IsNullOrEmpty(cmd) ? clean : $"{cmd} {clean}";
    }

    public async Task<(bool Ok, string Message)> SendAsync(string channelCommand, string text)
    {
        var line = FormatOutgoingLine(channelCommand, text);
        if (string.IsNullOrEmpty(line))
            return (false, "Nothing to send.");

        try
        {
            var result = await framework.RunOnFrameworkThread(() => SendUnsafe(line));
            return result
                ? (true, $"Sent: {Truncate(line, 40)}")
                : (false, "Chat box unavailable.");
        }
        catch (Exception ex)
        {
            log.Warning(ex, "Failed to send chat line.");
            return (false, ex.Message);
        }
    }

    private static unsafe bool SendUnsafe(string line)
    {
        var uiModule = UIModule.Instance();
        if (uiModule == null)
            return false;

        var utf8 = Utf8String.FromString(line);
        if (utf8 == null)
            return false;

        try
        {
            utf8->SanitizeString(
                AllowedEntities.UppercaseLetters
                | AllowedEntities.LowercaseLetters
                | AllowedEntities.Numbers
                | AllowedEntities.SpecialCharacters
                | AllowedEntities.CharacterList
                | AllowedEntities.OtherCharacters
                | AllowedEntities.CJK);

            uiModule->ProcessChatBoxEntry(utf8);
            return true;
        }
        finally
        {
            utf8->Dtor(true);
        }
    }

    private static string SanitizeText(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return string.Empty;

        var sb = new StringBuilder(text.Length);
        foreach (var ch in text)
        {
            if (ch is '\r' or '\n' or '\t')
                sb.Append(' ');
            else if (!char.IsControl(ch))
                sb.Append(ch);
        }

        var clean = sb.ToString().Trim();
        // Trim cleanly on char boundary so UTF-8 byte length stays within FFXIV's chat limit
        while (clean.Length > 0 && Encoding.UTF8.GetByteCount(clean) > MaxChatBytes)
            clean = clean[..^1];

        return clean;
    }

    private static string Truncate(string s, int max)
        => s.Length <= max ? s : s[..max] + "...";
}
