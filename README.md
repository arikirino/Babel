# Babel

Minimal FFXIV Dalamud plugin for real-time chat translation using a small local AI model (`llama.cpp` / Ollama / LM Studio) or your own API key.

## Features
- **Local AI or API Key:** One-click managed `llama-server` (Vulkan, works on NVIDIA/AMD/Intel) with curated JP→EN GGUF presets (~1.0 / 1.5 / 2.0 GB VRAM), plus Ollama, LM Studio, OpenAI, Gemini, DeepSeek, OpenRouter, or any OpenAI-compatible endpoint.
- **Player-only Chat Channels:** Toggleable Say, Yell, Shout, Tells, Party, Alliance, FC, Novice Network, PvP Team, Linkshells 1–8, and CWLS 1–8. System/battle/NPC channels are always ignored.
- **Dual Output:** Print directly to chat as `/echo` (`[Babel] [Party] Name@World: <translation>`) and/or view in a minimal translation log window.
- **Live Previews:** Preview `/echo` formatting, colors, and the translation window right inside settings, plus a built-in Test Translate box.

## Commands
- `/babel` — Open settings
- `/babel chat` — Toggle the Live Chat window (all player chat with manual translate buttons)
- `/babel log` — Toggle the translations log window
- `/babel on` / `/babel off` — Enable or pause auto-translation

## Building
Requires [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) and Dalamud API 15.

```bat
build.bat
```

Load `Babel.dll` (copied to the root folder after building) in **Dalamud Settings → Experimental → Dev Plugin Locations**.
