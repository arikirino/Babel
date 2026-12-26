# Babel

FFXIV Dalamud plugin for real-time incoming and outgoing chat translation using a small local AI model (`llama.cpp`, Ollama, LM Studio) or your own API key.

## Features
- **Local AI or API:** One-click managed `llama-server` (Vulkan — works on NVIDIA, AMD, and Intel) with curated GGUF presets (~1.0–2.3 GB VRAM), plus Ollama, LM Studio, OpenAI, Gemini, DeepSeek, OpenRouter, or any OpenAI-compatible endpoint.
- **Type-to-Translate:** Translate outgoing messages into JP, CN (Simplified & Traditional), KR, DE, FR, ES, and more from the **Translate** tab (`/babel send`) or the bottom bar in Live Chat—with Copy, Copy with `/p`, back-check, recent history, and direct chat send.
- **Language Selector & Tone Modes:** Pick exactly which languages auto-translate and choose between **Casual (in-game)** *(default)*, **Friendly**, **Polite / Keigo**, **Raid shorthand**, or **Direct / Literal**.
- **Loadable JP & CN FFXIV Glossaries:** Built-in JSON glossaries for JP and CN raid, PF, job, macro, and chat slang, plus custom `.json` glossary support.
- **Player Channels Only:** Toggle Say, Yell, Shout, Tells, Party, Alliance, FC, Novice Network, PvP Team, Linkshells 1–8, and CWLS 1–8. System and battle logs are never captured.
- **Flexible Output:** Print to `/echo` and/or use the popout **Live Chat** and **Log** windows, with a toggle to replace original messages inline with translations.

## Install (Dalamud Custom Repository)
1. In FFXIV, run `/xlsettings` and open the **Experimental** tab.
2. Under **Custom Plugin Repositories**, add:
   ```text
   https://raw.githubusercontent.com/arikirino/Babel/main/repo.json
   ```
3. Click **+** and **Save and Close**.
4. Open `/xlplugins` and install **Babel**.

## Commands
| Command | Action |
|---|---|
| `/babel` | Open main window |
| `/babel send` | Jump straight to type-to-translate |
| `/babel chat` | Toggle the Live Chat popout window |
| `/babel log` | Toggle the translations log window |
| `/babel on` / `/babel off` | Enable or pause auto-translation |

## Custom Glossaries
Drop any `.json` file into `%APPDATA%\XIVLauncher\pluginConfigs\Babel\glossaries\` (or use **Languages → Glossaries → Open folder / New custom template** in-game):

```json
{
  "id": "my-static",
  "name": "Static Terms",
  "language": "ja",
  "entries": [
    { "term": "基本散開", "meaning": "standard spread", "enAliases": ["standard spread"] },
    { "term": "草", "meaning": "lol", "match": "standalone", "enAliases": ["lol"] }
  ]
}
```

## Building from Source
Requires [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) and Dalamud API 15.

```bat
build.bat
```

Load `Babel.dll` in **Dalamud Settings → Experimental → Dev Plugin Locations**.

## Publishing a Release
Tag a commit matching the version in `Babel/Babel.csproj` and push the tag—GitHub Actions builds `latest.zip`, publishes the GitHub Release, and updates `repo.json` automatically:

```bash
git tag v0.4.2
git push origin v0.4.2
```
