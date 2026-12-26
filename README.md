# Babel

FFXIV Dalamud plugin for translating player chat using a small local AI model (`llama.cpp`, Ollama, LM Studio) or your own API key.

## Features
- **Local or API:** Built-in `llama-server` setup (Vulkan, works on NVIDIA, AMD, and Intel) with small 1-2 GB VRAM translation models, or connect to Ollama, LM Studio, OpenAI, Gemini, DeepSeek, or OpenRouter.
- **Reply translation:** Type a message and translate it to JP, CN (Simplified or Traditional), KR, DE, FR, ES, and more from the **Translate** tab (`/babel send`) or the bar at the bottom of Live Chat. Copy it, copy with `/p`, check it back in English, or send it directly to chat.
- **Languages and tone:** Pick which languages to auto-translate and choose a tone. Defaults to **Casual (in-game)** so translations read like normal party chat instead of textbook speech, with Friendly, Polite/Keigo, Raid shorthand, and Direct options.
- **JP and CN FFXIV glossaries:** Includes built-in JP and CN raid, PF, job, and slang glossaries, and loads any `.json` glossary you put in your config folder.
- **Player chat only:** Choose which channels to watch (Say, Yell, Shout, Tells, Party, Alliance, FC, NN, PvP, LS 1-8, CWLS 1-8). System and battle logs are ignored.
- **`/echo` or popout windows:** Print translations to `/echo`, use the Live Chat or Log windows, or turn on **Replace** to swap messages inline.

## Install in Dalamud
1. In-game, run `/xlsettings` and open the **Experimental** tab.
2. Under **Custom Plugin Repositories**, add:
   ```text
   https://raw.githubusercontent.com/arikirino/Noirons/main/repo.json
   ```
3. Click **+**, then **Save and Close**.
4. Open `/xlplugins` and install **Babel**.

## Commands
| Command | What it does |
|---|---|
| `/babel` | Open Babel |
| `/babel send` | Open the reply translator |
| `/babel chat` | Toggle the Live Chat window |
| `/babel log` | Toggle the Log window |
| `/babel on` / `/babel off` | Turn auto-translate on or off |

## Custom glossaries
Drop any `.json` file into `%APPDATA%\XIVLauncher\pluginConfigs\Babel\glossaries\` (or use **Open folder** / **New custom template** under **Languages > Glossaries**):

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
Requires [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) and Dalamud API 15.

```bat
build.bat
```

Then point **Dalamud Settings > Experimental > Dev Plugin Locations** to `Babel.dll`.
