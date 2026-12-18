# Decreased Ram Usage

![Decreased Ram Usage](media/thumbnail.jpg)

Big ships take a fraction of the memory, in single player, in a joined game and on a dedicated server.

**Things changed:**
- A ship's rooms, air and hull are stored far smaller
- People walking around in a big ship cost the server much less
- Meshes of cables that are gone are freed
- The small texts on parts are drawn in fewer steps

Results from my tests took ram usage from 18gb (or highest it could get) to 32gb all the way down to 2 gb used out of 32 gb. 

## Nothing about a ship changes, and nothing is sent or saved differently. Performance generally improves, no known drawbacks. It will work even if the host doesn't have it, but it helps on both client and host.

**- Dedicated Server compatible: HIGHLY recommended, performance on server jumps a lot.**

Only you need this mod. It works whether or not the others have it.

## Install

The easy way is [Stellar Mod Manager](https://github.com/jollyname/StellarModManager). By hand: install [MelonLoader](https://melonwiki.xyz/) for StellarDrive, then put `Decreased Ram Usage.dll` from the [releases](https://github.com/3ndl3ssSkys/StellarDrive-DecreasedRamUsage/releases) into the game's `Mods` folder.

Tested on StellarDrive Demo 0.8.3.

## Build it yourself

You need the [.NET SDK](https://dotnet.microsoft.com/download) (8 or newer) and the game with MelonLoader in it. The project uses the game's own DLLs from your copy, so none are included here.

1. Copy `GameDir.props.example` to `GameDir.props` and put your StellarDrive Demo folder in it.
2. Run `dotnet build -c Release`.

The DLL ends up in `bin/Release`.

## Licence

MIT, see [LICENSE](LICENSE).
