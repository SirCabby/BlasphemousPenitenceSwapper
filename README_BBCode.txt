[size=6][b]Blasphemous Penitence Swapper[/b][/size]

A lightweight mod that lets you [b]change your active penitence at any time[/b] — including in [b]True Torment[/b] (New Game Plus), where the Confessor statue normally only lets you [i]abandon[/i] a penitence, never pick a new one.

This mod is open source!  Check it out at [url=https://github.com/SirCabby/BlasphemousPenitenceSwapper]https://github.com/SirCabby/BlasphemousPenitenceSwapper[/url]

[size=5][b]Features[/b][/size]
[list]
[*]Switch between all three penitences — [b]Bleeding Heart[/b], [b]Unwavering Faith[/b], [b]True Guilt[/b] — or choose [b]no penitence[/b].
[*]Works in [b]True Torment[/b], bypassing the statue's abandon-only restriction.
[*]In-game overlay showing your current penitence.
[*]The change is permanent once you save (rest at a Prie Dieu).
[/list]

[size=5][b]Requirements[/b][/size]
[list]
[*]Blasphemous
[*]BepInEx 5.4.x (x64 / Mono) — installed in Step 1 below.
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
[*]Launch the game and load a save. You'll see [b]Penitence  <name>[/b] in the top-left corner.
[/list]

[size=5][b]Controls[/b][/size]
[list]
[*][b]F4[/b] — show / hide the overlay.
[*][b]F5[/b] — open / close the swap menu. Use [b]Up/Down[/b] then [b]Enter[/b] to apply, or press [b]1[/b] / [b]2[/b] / [b]3[/b] for a penitence and [b]0[/b] for none. [b]Esc[/b] cancels.
[/list]
[i]After swapping, rest at a Prie Dieu (which saves) to make the change permanent.[/i]

[size=5][b]Changing the keybinds[/b][/size]
Edit this file (created after the first run with the mod installed) in any text editor:
[code]...\Blasphemous\BepInEx\config\local.blasphemous.penitenceswapper.cfg[/code]

[size=5][b]Uninstall[/b][/size]
Delete [b]BlasPenitenceSwapper.dll[/b] from [i]BepInEx\plugins[/i]. Your last-saved penitence stays as-is. To remove the loader as well, delete the BepInEx files you added in Step 1.

[size=5][b]Troubleshooting[/b][/size]
[list]
[*][b]No overlay?[/b] It only appears while you're actually in a level — not on the main menu or during loading. Press [b]F4[/b] to make sure it's enabled.
[*][b]Menu won't open?[/b] The swap menu is in-game only; open it after a save is loaded and you're in a level.
[*][b]Nothing happens at all?[/b] Double-check you used BepInEx [b]5.4.x x64 (Mono)[/b], extracted it into the game folder (not a subfolder), and ran the game once before adding the DLL.
[/list]
