# Babel

FFXIV Dalamud plugin for translating player chat using a small local AI model (`llama.cpp`, Ollama, LM Studio) or your own API key.

## What it does
- **Local or API:** One-click local `llama-server` setup (Vulkan — works on NVIDIA, AMD, and Intel) with ~1–2 GB VRAM translation models, or hook it up to Ollama, LM Studio, OpenAI, Gemini, DeepSeek, or OpenRouter.
- **Type to translate:** Write a reply and translate it to JP, CN (Simplified/Traditional), KR, DE, FR, ES, etc. from the **Translate** tab (`/babel send`) or the bar at the bottom of Live Chat. Copy it, copy with `/p`, double-check it back in English, or send straight to chat.
- **Pick your languages & tone:** Choose exactly which languages get auto-translated, and pick a tone — **Casual (in-game)** by default so it reads like normal party chat instead of a textbook, plus Friendly, Polite/Keigo, Raid shorthand, and Direct.
- **JP & CN FFXIV glossaries:** Ships with built-in JP and CN raid/PF/job/slang glossaries (only matching terms get injected so prompts stay tiny), and loads any `.json` glossary you drop in your config folder.
- **Player chat only:** Pick which channels to watch (Say, Yell, Shout, Tells, Party, Alliance, FC, NN, PvP, LS 1–8, CWLS 1–8). System and battle logs are ignored.
- **`/echo` or popout windows:** Print translations to `/echo`, open the Live Chat or Log popout windows, or flip **Replace** to swap original messages inline with translations.

## Install in Dalamud
1. In-game, run `/xlsettings` → **Experimental**.
2. Under **Custom Plugin Repositories**, add:
   ```text
   https://raw.githubusercontent.com/arikirino/Babel/main/repo.json
   ```
3. Hit **+**, then **Save and Close**.
4. Open `/xlplugins` and install **Babel**.

## Commands
| Command | What it does |
|---|---|
| `/babel` | Open Babel |
| `/babel send` | Open type-to-translate |
| `/babel chat` | Toggle the Live Chat window |
| `/babel log` | Toggle the Log window |
| `/babel on` / `/babel off` | Turn auto-translate on or off |

## Custom glossaries
Drop any `.json` file into `%APPDATA%\XIVLauncher\pluginConfigs\Babel\glossaries\` (or click **Open folder** / **New custom template** under **Languages → Glossaries**):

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

## Build from source
Needs [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) and Dalamud API 15.

```bat
build.bat
```

Point **Dalamud Settings → Experimental → Dev Plugin Locations** to `Babel.dll`.
