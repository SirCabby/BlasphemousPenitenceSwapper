# Blasphemous Penitence Swapper

A BepInEx plugin that lets you **switch between penitences at the Confessor statue at any time** —
including in **True Torment** (New Game Plus), where the statue normally only lets you *abandon*
the penitence you already have, never switch to a different one.

The three penitences are:

- **PE01 — Penitence of the Bleeding Heart**
- **PE02 — Penitence of the Unwavering Faith**
- **PE03 — Penitence of the True Guilt**

With this mod installed, walking up to the statue always opens the game's normal **choose
penitence** menu, so you can switch to any of the three — or pick **No Penitence** to remove yours
entirely. The statue stays usable in either state.

## How it works (discovered)

The Confessor penitence statue (in True Torment it's the object `ACT_PENITENCE_OBJECT` in scene
`d17z01s05`) is a PlayMaker FSM gated by **EventManager flags**. Once you resolve the
penitence-selection event, the game sets **`PENITENCE_EVENT_FINISHED = true`** (and
`PENITENCE_PENITENCE = true`) and the statue goes **inert** — it can't be reopened, even though
the interactable isn't "consumed" and you still have a penitence. A brand-new save has those flags
`false` and an available statue that opens the **choose** menu. That flag is the True Torment
lock, and it stays set on the save, which is why a game that already used the statue loads with it
still disabled.

The statue's room also has an object **`PenitenceGateTrigger`** — an FSM that, when you walk
toward the right exit, closes the **`PenitenceGateOpen`** gate and forces you to (re)choose a
penitence. That is vanilla True Torment's "pick one before you can leave" mechanic.

When the statue *is* available it branches on `PenitenceCheckCurrent`: no penitence → choose menu;
has a penitence → abandon-only menu. And if you ever **abandon** a penitence you're left with none
(plus an `Abandoned = true` marker) — another state the statue won't operate in.

### What the mod does

It changes **no game files**, only in-memory behaviour while running:

1. **Runtime keeper (every ~0.5s in a gameplay level).**
   - Keeps `PENITENCE_EVENT_FINISHED` / `PENITENCE_PENITENCE` / `PENITENCE_NO_PENITENCE` at
     `false`, so the statue's FSM stays in its usable **`Wait for event`** state and can be used
     **again right away — no room re-entry**. Your current penitence is left **active**; only the
     event flags change.
   - Disables **`PenitenceGateTrigger`** in the statue room, so the gate never closes and you're
     **never forced to choose** — you just walk up and use the statue when you want.
   - (Per level load) clears any `Abandoned` marker and re-activates a penitence if you were left
     with none, and un-consumes/reactivates the statue interactable — repair for already-stuck
     saves. A save that never used the statue is otherwise left untouched.

2. **Harmony patch — `PenitenceCheckCurrent.OnEnter`.** When a penitence is active, the mod raises
   the action's own `noPenitenceActive` event so the statue opens the *choose* menu (a swap)
   instead of the abandon-only menu. The menu's buttons call the real
   `Core.PenitenceManager.ActivatePExx()` — a direct swap that never marks anything abandoned.
   Scoped so other FSMs are untouched.

   > The choose menu's **"No Penitence"** button now actually removes your penitence — the mod
   > patches `ChoosePenitenceWidget.ContinueWithNoPenitenceAndClose` to call
   > `DeactivateCurrentPenitence()`. This is safe because the statue is force-woken by the mod, so
   > being penitence-less no longer disables it (it did in older versions, which is why this was a
   > no-op before).

Changes are written by the game itself and serialized on the next save — so **rest at a Prie Dieu
to make a swap permanent**. There's no custom UI and nothing bound to a key: you just use the
statue.

> Earlier versions redirected `UIController.ShowAbandonPenitenceWidget`, or reset the gating flag
> only on level load. The first kept the FSM on its abandon branch (which dims the statue); the
> second re-armed the exit gate and needed a room re-entry after each swap. Keeping the flags clear
> continuously *and* disabling the exit trigger is what makes the statue always-on with no gate.

## Build & install

- Game: Steam Blasphemous, Unity 2017.4 (**Mono CLR 2.0**) → plugin targets **net35**.
- Requires BepInEx 5.x (x64, Mono) installed in the game folder — it also provides the Harmony
  (`0Harmony.dll`) this mod uses.
- Copy `GameDir.local.props.example` to `GameDir.local.props` and set `<GameDir>` to your
  install (this file is gitignored), then `dotnet build -c Release`.
- Copy `bin/Release/BlasPenitenceSwapper.dll` to `Blasphemous/BepInEx/plugins/`.

## Usage

1. Load your save (any mode, including True Torment).
2. Walk up to the **Confessor penitence statue** — it stays lit and ready. Interact with it.
3. The **choose penitence** menu opens. Pick PE01 / PE02 / PE03. Swap as often as you like; you're
   never forced to choose and the exit gate stays open.
4. **Rest at a Prie Dieu** afterwards to save the change.

On startup the BepInEx console logs `[Penitence] v1.5 ready ...`. If it logs a warning instead,
the game's penitence code didn't match what the mod expects (e.g. after a game update). The keeper
also logs each time it resets a flag, clears an abandoned marker, or re-activates a penitence.
