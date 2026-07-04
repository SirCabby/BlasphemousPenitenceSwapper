# Blasphemous Penitence Swapper

A BepInEx plugin that lets you **change your penitence at the Confessor statue at any time** —
including in **True Torment** (New Game Plus), where the statue normally only lets you *abandon*
the penitence you already have, never switch to a different one.

There are three penitences plus a "no penitence" option:

- **PE01 — Penitence of the Bleeding Heart**
- **PE02 — Penitence of the Unwavering Faith**
- **PE03 — Penitence of the True Guilt**
- **No Penitence**

With this mod installed, walking up to the statue always opens the game's normal **choose
penitence** menu, so you can pick any of the three or clear it entirely.

## How it works (discovered)

The Confessor statue is a PlayMaker FSM. `PenitenceCheckCurrent` checks your current penitence
and branches:

- **no penitence** → opens the **choose** widget (pick PE01 / PE02 / PE03, or none)
- **has a penitence** → opens the **abandon** widget (give up the one you have — nothing else)

That second branch is the lock: once you've committed to a penitence, the statue only offers to
drop it, and in True Torment you can never re-pick one.

This mod applies two small Harmony patches — it changes **no game files**, only in-memory
behaviour while running:

1. **`PenitenceCheckCurrent.OnEnter` → take the *choose* branch even when a penitence is
   active.** When you already have a penitence, the mod raises the action's own
   `noPenitenceActive` event, so the statue opens the *choose* menu instead of the abandon menu.
   This reuses the game's native first-time-selection path (which leaves the statue reusable),
   and the menu's own buttons call the real `Core.PenitenceManager.ActivatePExx()`. It's scoped
   to only act when a penitence is active *and* the action actually wires the no-penitence
   branch, so any other FSM that uses `PenitenceCheckCurrent` is left untouched.

   > An earlier version instead redirected `UIController.ShowAbandonPenitenceWidget` to the
   > choose widget. That worked, but it kept the FSM on its *abandon* branch, whose "after
   > abandoning" exit consumes/dims the statue — so it couldn't be reopened. Driving the choose
   > branch avoids that.

2. **`ChoosePenitenceWidget.ContinueWithNoPenitenceAndClose` → also clears the current
   penitence.** So picking "No Penitence" at the statue truly removes it. This is a no-op during
   a normal first-time selection (there's nothing active to clear).

The change is written by the game itself and is serialized on the next save — so **rest at a
Prie Dieu to make it permanent**, exactly like choosing a penitence has always worked.

There's no custom UI and nothing bound to a key: you just use the statue.

## Build & install

- Game: Steam Blasphemous, Unity 2017.4 (**Mono CLR 2.0**) → plugin targets **net35**.
- Requires BepInEx 5.x (x64, Mono) installed in the game folder — it also provides the Harmony
  (`0Harmony.dll`) this mod uses.
- Copy `GameDir.local.props.example` to `GameDir.local.props` and set `<GameDir>` to your
  install (this file is gitignored), then `dotnet build -c Release`.
- Copy `bin/Release/BlasPenitenceSwapper.dll` to `Blasphemous/BepInEx/plugins/`.

## Usage

1. Load your save (any mode, including True Torment).
2. Walk up to a **Confessor statue** and interact with it as normal.
3. The **choose penitence** menu opens. Pick PE01 / PE02 / PE03, or "No Penitence" to clear it.
4. **Rest at a Prie Dieu** afterwards to save the change.

On startup the BepInEx console logs `[Penitence] ready ...` once both patches apply. If it logs
a warning instead, the game's penitence code didn't match what the mod expects (e.g. after a
game update).

## Notes

- Redirecting the abandon widget means the statue's old "abandon" screen is no longer shown; the
  choose menu's "No Penitence" replaces it (and actually removes the penitence, per patch #2).
- The mod only touches the penitence widgets, so it won't interfere with anything else the
  statue does.
