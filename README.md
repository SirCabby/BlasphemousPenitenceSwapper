# Blasphemous Penitence Swapper

A BepInEx plugin that lets you **switch between penitences at the Confessor statue at any time** —
including in **True Torment** (New Game Plus), where the statue normally only lets you *abandon*
the penitence you already have, never switch to a different one.

The three penitences are:

- **PE01 — Penitence of the Bleeding Heart**
- **PE02 — Penitence of the Unwavering Faith**
- **PE03 — Penitence of the True Guilt**

With this mod installed, walking up to the statue always opens the game's normal **choose
penitence** menu so you can switch to any of the three. You always keep a penitence active — see
"the abandoned trap" below for why.

## How it works (discovered)

The Confessor statue is a PlayMaker FSM. `PenitenceCheckCurrent` checks your current penitence
and branches:

- **no penitence** → opens the **choose** widget (pick PE01 / PE02 / PE03)
- **has a penitence** → opens the **abandon** widget (give up the one you have — nothing else)

That second branch is the lock: once you've committed to a penitence, the statue only offers to
drop it, and in True Torment you can never re-pick one.

### The abandoned trap

The statue must always have a penitence to work with. If you **abandon** a penitence, that
penitence keeps an `Abandoned = true` marker and you're left with **none** — and in that state
the statue **deactivates and can't be reopened**. So swapping must never pass through the
abandoned/none state.

### What the mod does

It changes **no game files**, only in-memory behaviour while running:

1. **Harmony patch — `PenitenceCheckCurrent.OnEnter`.** When a penitence is active, the mod
   raises the action's own `noPenitenceActive` event, so the statue opens the *choose* menu
   instead of the abandon menu. This reuses the game's native first-time-selection path (which
   leaves the statue reusable), and the menu's buttons call the real
   `Core.PenitenceManager.ActivatePExx()` — a direct swap that never marks anything abandoned.
   It's scoped to only act when a penitence is active *and* the action wires the no-penitence
   branch, so any other FSM that uses `PenitenceCheckCurrent` is untouched.

   > The choose menu still has a "No Penitence" button. The mod intentionally leaves it a
   > harmless no-op (it keeps your current penitence) rather than making it a real removal —
   > removing your penitence is exactly what bricks the statue.

2. **Runtime keeper (once per level load).** Clears any `Abandoned` marker on the three
   penitences, and if that left you with none because one had been abandoned, re-activates it.
   This repairs a save that's already stuck (e.g. you abandoned in True Torment before installing
   the mod) and guarantees the statue always has a penitence to swap. A brand-new save that has
   simply never chosen a penitence is left untouched. It also un-consumes/reactivates any
   penitence-statue object that a stuck save had disabled.

Changes are written by the game itself and serialized on the next save — so **rest at a Prie Dieu
to make a swap permanent**, exactly like choosing a penitence has always worked.

There's no custom UI and nothing bound to a key: you just use the statue.

> Earlier versions tried redirecting `UIController.ShowAbandonPenitenceWidget` to the choose
> widget. That kept the FSM on its *abandon* branch, whose "after abandoning" exit consumes/dims
> the statue — so it couldn't be reopened. Driving the choose branch (and keeping a penitence
> active) avoids that.

## Build & install

- Game: Steam Blasphemous, Unity 2017.4 (**Mono CLR 2.0**) → plugin targets **net35**.
- Requires BepInEx 5.x (x64, Mono) installed in the game folder — it also provides the Harmony
  (`0Harmony.dll`) this mod uses.
- Copy `GameDir.local.props.example` to `GameDir.local.props` and set `<GameDir>` to your
  install (this file is gitignored), then `dotnet build -c Release`.
- Copy `bin/Release/BlasPenitenceSwapper.dll` to `Blasphemous/BepInEx/plugins/`.

## Usage

1. Load your save (any mode, including True Torment). If the statue was stuck from an earlier
   abandon, change level once — the keeper repairs the penitence state on level load.
2. Walk up to a **Confessor statue** and interact with it as normal.
3. The **choose penitence** menu opens. Pick PE01 / PE02 / PE03.
4. **Rest at a Prie Dieu** afterwards to save the change.

On startup the BepInEx console logs `[Penitence] v1.2 ready ...`. If it logs a warning instead,
the game's penitence code didn't match what the mod expects (e.g. after a game update). The
keeper also logs when it clears an abandoned marker or re-activates a penitence.
