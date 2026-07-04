[size=6][b]Blasphemous Penitence Swapper[/b][/size]

A lightweight mod for [b]True Torment[/b] (New Game Plus) that lets you [b]freely change your penitence[/b] at the penitence statue — as often as you like. Normally, once you begin True Torment your penitence is locked in and the statue only ever lets you [i]abandon[/i] it. This mod turns that statue into a proper "swap" station.

This mod is open source!  Check it out at [url=https://github.com/SirCabby/BlasphemousPenitenceSwapper]https://github.com/SirCabby/BlasphemousPenitenceSwapper[/url]

[size=5][b]What it does[/b][/size]
In [b]True Torment[/b], the penitence statue is [b]always lit and ready[/b]. Walk up to it and the game's normal [b]choose penitence[/b] menu opens, so you can switch between:
[list]
[*][b]Penitence of the Bleeding Heart[/b] (PE01)
[*][b]Penitence of the Unwavering Faith[/b] (PE02)
[*][b]Penitence of the True Guilt[/b] (PE03)
[/list]
[list]
[*][b]Swap as often as you want[/b] — no need to leave and re-enter the room.
[*][b]No forced choice[/b] — the gate never closes behind you and you're never trapped into picking one.
[*]The change saves like any normal penitence choice — just [b]rest at a Prie Dieu[/b] afterwards.
[/list]
There are no keybinds and no custom menus — you just use the statue.

[size=5][b]Important: True Torment only[/b][/size]
This mod only does anything in [b]True Torment / New Game Plus[/b]. In a regular New Game the penitence statue is meant to stay dormant, so the mod deliberately leaves it — and everything else — completely vanilla. Nothing to toggle; it detects the mode for you.

[size=5][b]Requirements[/b][/size]
[list]
[*]Blasphemous
[*]BepInEx 5.4.x (x64 / Mono) — installed in Step 1 below. It also provides the Harmony library this mod uses.
[/list]

[size=5][b]Step 1 — Install BepInEx (the mod loader)[/b][/size]
[list=1]
[*]Open the [url=https://github.com/BepInEx/BepInEx/releases]BepInEx releases page[/url] and download the latest [b]BepInEx 5.4.x[/b] for [b]x64 Windows[/b] — the file is named like [i]BepInEx_win_x64_5.4.x.zip[/i]. [b]Do not[/b] use the 6.x (BepInEx 6 / IL2CPP) builds.
[*]Find your game folder: in Steam, right-click [b]Blasphemous[/b] → [b]Manage[/b] → [b]Browse local files[/b]. It looks like:
[code]C:\Program Files (x86)\Steam\steamapps\common\Blasphemous[/code]
[*]Extract the contents of the zip [b]directly into that folder[/b] (next to [i]Blasphemous.exe[/i]). You should now see a [i]BepInEx[/i] folder, plus [i]winhttp.dll[/i] and [i]doorstop_config.ini[/i].
[*]Launch the game once, then quit. This first run creates the [i]BepInEx\plugins[/i] and [i]BepInEx\config[/i] folders.
[/list]

[size=5][b]Step 2 — Install this mod[/b][/size]
[list=1]
[*]Drop [b]BlasPenitenceSwapper.dll[/b] into the plugins folder:
[code]...\Blasphemous\BepInEx\plugins\[/code]
[*]Launch the game and load your [b]True Torment[/b] save.
[/list]

[size=5][b]How to use it[/b][/size]
[list=1]
[*]Load a [b]True Torment[/b] save.
[*]Go to the penitence statue and interact with it — it's lit and ready.
[*]The [b]choose penitence[/b] menu opens. Pick the penitence you want.
[*][i]Rest at a Prie Dieu afterwards to make the change permanent.[/i]
[*]Come back and swap again any time — the statue stays open for business.
[/list]

[size=5][b]Uninstall[/b][/size]
Delete [b]BlasPenitenceSwapper.dll[/b] from [i]BepInEx\plugins[/i]. Your last-saved penitence stays as-is and the statue returns to its normal behaviour. To remove the loader as well, delete the BepInEx files you added in Step 1.

[size=5][b]Troubleshooting[/b][/size]
[list]
[*][b]Statue isn't lit / nothing happens?[/b] Make sure you're in [b]True Torment[/b] (this mod does nothing in a regular New Game). Then open [i]BepInEx\LogOutput.log[/i] and look for [b][Penitence] v1.9 ready (True Torment only). patches=2/2[/b]. A warning there means the game's penitence code didn't match what the mod expects (e.g. after a game update).
[*][b]Nothing loads at all?[/b] Double-check you used BepInEx [b]5.4.x x64 (Mono)[/b], extracted it into the game folder (not a subfolder), and ran the game once before adding the DLL.
[/list]

[size=5][b]Compatibility & safety[/b][/size]
[list]
[*]The mod changes [b]no game files[/b] — it only adjusts behaviour in memory while the game runs, using the game's own penitence code. Removing the DLL fully reverts it.
[*]Everything is scoped to the True Torment penitence room, so it won't interfere with the rest of the game.
[/list]
