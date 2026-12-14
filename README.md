# KORRIDOR Co-op

Online co-op mod for [KORRIDOR](https://store.steampowered.com/app/3739580/KORRIDOR/) for any number of players, built on BepInEx 6 (IL2CPP).

## Features
- Steam lobbies with a short join code (CO-OP menu in the top right of the main menu, F6 during a run)
- Host-authoritative enemies, damage and bosses, including the team kill stack on bosses
- Downed state with a respawn timer, team wipe when everyone is down
- Shared gold income with separate wallets, individual buffs
- Damage is split between overlapping players
- Synced rune choices, catacomb door voting, READY counters on doors
- Party knights in the main menu and catacombs, editable name and color, own-character highlight
- Difficulty scaling (enemy HP, boss toughness, respawn) set by the lobby leader
- Shared pause

## Installation
1. Download the latest archive from [Releases](../../releases).
2. Extract it into the game folder (next to `KORRIDOR.exe`).
3. Launch the game. The first launch takes longer while BepInEx prepares itself.

Already have BepInEx 6 Bleeding Edge (IL2CPP)? Just put `KorridorCoop.dll` into `BepInEx/plugins/KorridorCoop/`.

## Building from source (developers only)
Players don't need this — just use the Installation steps above.

1. Install BepInEx 6 Bleeding Edge IL2CPP (build 793) into the game and run the game once, so `BepInEx/interop` is generated.
2. Install the .NET 8 SDK.
3. Build:
   ```
   dotnet build -c Release -p:GameDir="C:\path\to\KORRIDOR"
   ```
   If this repository sits next to the game folder (`...\common\KORRIDOR\KorridorCoop` and `...\common\KORRIDOR\KORRIDOR`), `GameDir` can be omitted.

Game files and generated interop assemblies are not part of this repository.

## Credits
- [BepInEx](https://github.com/BepInEx/BepInEx), [Il2CppInterop](https://github.com/BepInEx/Il2CppInterop), [HarmonyX](https://github.com/BepInEx/HarmonyX)

## License
MIT
