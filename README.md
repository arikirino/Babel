# Babel

Minimal FFXIV Dalamud plugin for real-time chat translation using a small local AI model (`llama.cpp` / Ollama / LM Studio) or your own API key.

## Features
- **Local AI or API Key:** One-click managed `llama-server` (Vulkan, works on NVIDIA/AMD/Intel) with curated GGUF presets (~1.0 / 1.5 / 2.0 GB VRAM), plus Ollama, LM Studio, OpenAI, Gemini, DeepSeek, OpenRouter, or any OpenAI-compatible endpoint.
- **Type-to-Translate:** Translate outgoing messages into JP, CN, KR, DE, FR, ES, and more from the **Translate** tab or the bottom bar in Live Chat, with copy, `/p` command copy, back-check, and direct chat send.
- **Language Selector & Tone Modes:** Pick exactly which languages auto-translate, and choose between Casual (default), Friendly, Polite/Keigo, Raid shorthand, or Direct/Literal.
- **Loadable JP & CN FFXIV Glossaries:** Built-in JSON glossaries for real JP and CN raid, PF, job, macro, and chat slang, plus support for custom `.json` glossaries in your plugin config folder.
- **Player-only Chat Channels:** Toggleable Say, Yell, Shout, Tells, Party, Alliance, FC, Novice Network, PvP Team, Linkshells 1–8, and CWLS 1–8. System/battle/NPC channels are always ignored.
- **Dual Output & Replace Toggle:** Print to `/echo` and/or popout Live Chat & Log windows, with a toggle to replace original messages inline with translations.

## Commands
- `/babel` — Open Babel
- `/babel send` — Jump straight to type-to-translate
- `/babel chat` — Toggle the Live Chat window
- `/babel log` — Toggle the translations log window
- `/babel on` / `/babel off` — Enable or pause auto-translation

## Building
Requires [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) and Dalamud API 15.

```bat
build.bat
```

Load `Babel.dll` (copied to the root folder after building) in **Dalamud Settings → Experimental → Dev Plugin Locations**.
