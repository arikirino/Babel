# Babel

Chat and Party Finder translator for FFXIV.

Translates player chat and PF listings with a local AI or your own API key, plus a reply box to translate back. Tuned for casual EN <-> JP chat, with built-in JP/CN FFXIV glossaries.

## Install

Add this in `/xlsettings` > **Experimental** > **Custom Plugin Repositories**, then install **Babel** from `/xlplugins`:

```text
https://raw.githubusercontent.com/arikirino/Noirons/main/repo.json
```

## Commands

| Command | What it does |
|---|---|
| `/babel` | Open settings |
| `/babel send` | Open reply translator |
| `/babel chat` | Toggle Live Chat |
| `/babel pf` | Toggle Party Finder translator |
| `/babel log` | Toggle Log |
| `/babel on` / `/babel off` / `/babel toggle` | Turn auto-translate on or off |
| `/babel guide` | Replay setup guide |

## Build from source

Requires [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) and Dalamud API 15. Run `build.bat`, then point Dalamud's **Dev Plugin Locations** to `Babel.dll`.
