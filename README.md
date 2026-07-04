# Blasphemous Penitence Swapper

A BepInEx plugin that lets you **change your active penitence at any time** — including in
**True Torment** (New Game Plus), where the Confessor statue normally only lets you *abandon*
a penitence, never pick one.

There are three penitences plus a fourth "no penitence" option:

- **PE01 — Penitence of the Bleeding Heart**
- **PE02 — Penitence of the Unwavering Faith**
- **PE03 — Penitence of the True Guilt**
- **No Penitence**

## How it works (discovered)

The penitences live on `Framework.Managers.PenitenceManager`, reached via the static
`Core.PenitenceManager`. The manager already exposes everything needed:

```
ActivatePE01() / ActivatePE02() / ActivatePE03()   // set the current penitence
DeactivateCurrentPenitence()                        // clear it  -> "no penitence"
GetCurrentPenitence() : IPenitence                  // .Id => "PE01" | "PE02" | "PE03"
```

Each `ActivatePExx` swaps `currentPenitence` and runs that penitence's `Activate()` (which
touches `Core.Logic.Penitent.Stats`), so it only makes sense **in-game**. The choice is written
to the manager immediately and is serialized on the next save — so **rest at a Prie Dieu to make
it permanent**, exactly like the game's own statue does.

### Why True Torment is different

In True Torment the Confessor statue runs its *abandon* flow (`AbandonPenitenceWidget`) instead
of the *choose* flow (`ChoosePenitenceWidget`): you can only give up the penitence you started
with, not select a new one. This mod calls the manager directly, so it sidesteps that gate — you
can switch to any of the three, or clear it entirely, in any mode. (An alternative would be to
force the statue to always open the choose widget; calling the manager is simpler, needs no
Harmony patching, and works anywhere, not just at the statue.)

## Build & install

- Game: Steam Blasphemous, Unity 2017.4 (**Mono CLR 2.0**) → plugin targets **net35**.
- Requires BepInEx 5.x (x64, Mono) installed in the game folder.
- Copy `GameDir.local.props.example` to `GameDir.local.props` and set `<GameDir>` to your
  install (this file is gitignored), then `dotnet build -c Release`.
- Copy `bin/Release/BlasPenitenceSwapper.dll` to `Blasphemous/BepInEx/plugins/`.

## Controls (rebind in `BepInEx/config/local.blasphemous.penitenceswapper.cfg`)

The overlay (`Penitence  <name>`, top-left) shows only during gameplay.

- **F4** — toggle the overlay.
- **F5** — open / close the swap menu. It lists all four options and marks your current one.
  - **Up / Down** move the cursor, **Enter** applies, **Esc** cancels.
  - Or press **1 / 2 / 3** to pick a penitence directly, **0** for no penitence.
  - Keyboard only — no mouse needed in-game.

After swapping, **rest at a Prie Dieu** (which saves) to make the change permanent.
