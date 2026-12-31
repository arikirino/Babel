# Babel

Chat and Party Finder translator for FFXIV.

Translates player chat and PF listings with a local AI or your own API key, plus a reply box to translate back. Tuned for casual EN <-> JP chat, with built-in JP/CN FFXIV glossaries.

## Models

- **HY-MT 1.8B FFXIV (Default, Recommended):** Retrained from HY-MT 1.8B for JP Party Finder shorthand (`〆`, `1飯RC`, `ギブ解散`, Ultimate/Savage callouts, gil amounts, housing wards) while keeping everyday JP/EN/CN chat natural. Available for one-click download in **Settings > Model**, or grab the `.gguf` files directly from the [models-v1 release](https://github.com/arikirino/Babel/releases/tag/models-v1) (`Q4_K_M`, `Q6_K`, `Q8_0`).
- **Upgrading from an older version:** Open **Settings > Model**, switch to **HY-MT 1.8B FFXIV**, download the new model, and delete your old stock `HY-MT1.5-1.8B` file under **Downloaded Models** to save space.
- **HY-MT 1.8B Stock:** Original untuned HY-MT 1.8B. Still available if you already downloaded it.
- **Qwen 2.5 3B:** Best for casual, non-raid chat when you want Style control (Casual, Friendly, Polite, Raid). Not recommended for dense PF or merc listings.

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
