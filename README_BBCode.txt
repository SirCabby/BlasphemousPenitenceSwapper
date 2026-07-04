[size=6][b]Blasphemous Penitence Swapper[/b][/size]

A lightweight mod that lets you [b]change your penitence at the Confessor statue at any time[/b] — including in [b]True Torment[/b] (New Game Plus), where the statue normally only lets you [i]abandon[/i] the penitence you already have, never switch to a different one.

This mod is open source!  Check it out at [url=https://github.com/SirCabby/BlasphemousPenitenceSwapper]https://github.com/SirCabby/BlasphemousPenitenceSwapper[/url]

[size=5][b]What it does[/b][/size]
With the mod installed, walking up to a Confessor statue always opens the game's normal [b]choose penitence[/b] menu, so you can:
[list]
[*]Switch to any of the three penitences — [b]Bleeding Heart[/b], [b]Unwavering Faith[/b], or [b]True Guilt[/b].
[*]Do this in [b]True Torment[/b], where the statue would otherwise only let you abandon.
[/list]
You always keep a penitence active — the mod deliberately avoids the "abandoned/none" state, because that's what deactivates the statue. If a save is already stuck from a previous abandon, the mod repairs it automatically on level load. There are no keybinds and no custom menus — you just use the statue, and the change saves like any normal statue choice (rest at a Prie Dieu).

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
[*]Launch the game and load a save.
[/list]

[size=5][b]How to use it[/b][/size]
[list=1]
[*]Load your save (any mode, including True Torment).
[*]Walk up to a [b]Confessor statue[/b] and interact with it as normal.
[*]The [b]choose penitence[/b] menu opens — pick the penitence you want.
[*][i]Rest at a Prie Dieu afterwards to save the change.[/i]
[/list]

[size=5][b]Uninstall[/b][/size]
Delete [b]BlasPenitenceSwapper.dll[/b] from [i]BepInEx\plugins[/i]. Your last-saved penitence stays as-is; the statue goes back to its normal behaviour. To remove the loader as well, delete the BepInEx files you added in Step 1.

[size=5][b]Troubleshooting[/b][/size]
[list]
[*][b]Statue still only offers to abandon?[/b] Open [i]BepInEx\LogOutput.log[/i] and look for a line starting with [b][Penitence][/b]. "ready" means the patches applied; a warning means the game's penitence code didn't match (e.g. after a game update).
[*][b]Nothing happens at all?[/b] Double-check you used BepInEx [b]5.4.x x64 (Mono)[/b], extracted it into the game folder (not a subfolder), and ran the game once before adding the DLL.
[/list]
