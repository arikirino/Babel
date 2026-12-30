# Babel

I'm sick of going back and forth Gemini, ChatGPT or Claude to translate my messages into JP and asking it to "make it sound friendly!" or "make it not so formal!". So with (a lot of) help from AI, I made Babel to provide accurate-ish translations using a local AI model that runs on your PC. Easy one click installs/removal, and it's mostly fine tuned for making your translations not sound too clinical. It's mainly built /tuned for EN <-> JP, but it works with other languages with limited fine tuning.

## Features
- **Local or API:** Built-in `llama-server` setup (Vulkan, works on NVIDIA, AMD, and Intel) with small 1-2 GB VRAM translation models, or connect to Ollama, LM Studio, OpenAI, Gemini, DeepSeek, or OpenRouter.
- **Reply translation:** Type a message and translate it to JP, CN (Simplified or Traditional), KR, DE, FR, ES, and more from the **Translate** tab (`/babel send`) or the bar at the bottom of Live Chat. Copy it, copy with `/p`, check it back in English, or send it directly to chat.
- **Languages and tone:** Pick which languages to auto-translate and choose a tone. Defaults to **Casual (in-game)** so translations read like normal party chat instead of textbook speech, with Friendly, Polite/Keigo, Raid shorthand, and Direct options.
- **JP and CN FFXIV glossaries:** Includes built-in JP and CN raid, PF, job, and slang glossaries, and loads any `.json` glossary you put in your config folder.
- **Player chat only:** Choose which channels to watch (Say, Yell, Shout, Tells, Party, Alliance, FC, NN, PvP, LS 1-8, CWLS 1-8). System and battle logs are ignored.
- **`/echo` or popout windows:** Print translations to `/echo`, use the Live Chat, Party Finder (`/babel pf`), or Log windows, or turn on **Replace** to swap messages inline.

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
| `/babel pf` | Toggle the Party Finder translator |
| `/babel log` | Toggle the Log window |
| `/babel guide` | Replay the first-time setup guide |
| `/babel on` / `/babel off` / `/babel toggle` | Turn auto-translate on, off, or toggle it |
| `/babel help` | Print available commands in chat |

## Custom glossaries
Add, edit, search, or override words directly in-game from the **Glossaries** tab, no JSON editing required. You can also import or drop `.json` files into `%APPDATA%\XIVLauncher\pluginConfigs\Babel\glossaries\` (via **Open folder**):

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
