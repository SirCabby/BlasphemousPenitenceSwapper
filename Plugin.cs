using System;
using System.Reflection;
using BepInEx;
using BepInEx.Logging;
using HarmonyLib;

namespace BlasPenitenceSwapper
{
    // Blasphemous "swap penitence at the statue" mod.
    //
    // The Confessor statue is a PlayMaker FSM. The action PenitenceCheckCurrent looks at your
    // current penitence and branches the FSM:
    //   - no penitence  -> fires noPenitenceActive  -> the statue opens the CHOOSE widget
    //                       (pick PE01 / PE02 / PE03, or none)
    //   - has penitence -> fires penitencePExActive -> the statue opens the ABANDON widget
    //                       (give up the one you have - nothing else)
    // That second branch is why, once you've committed to a penitence - and always in True
    // Torment (New Game Plus) - the statue only ever lets you drop it, never switch.
    //
    // We can't just redirect the abandon widget to the choose widget: the FSM would still be on
    // its abandon branch and its "after abandoning" exit consumes/dims the statue, so it can't be
    // reopened. Instead we push the FSM down its CHOOSE branch - the exact native path used when
    // you first pick a penitence at game start, which leaves the statue healthy and reusable.
    //
    // Two Harmony patches (via BepInEx's bundled 0Harmony), resolved by name so the build needs
    // no reference to the game assemblies:
    //
    //   1) PenitenceCheckCurrent.OnEnter -> when a penitence is active, fire the action's
    //      noPenitenceActive event instead, so the statue opens the CHOOSE widget. Scoped to only
    //      act when a penitence is active AND this action wires the no-penitence branch, so any
    //      other FSM that happens to use PenitenceCheckCurrent is left untouched. The choose
    //      widget's buttons call the game's real Core.PenitenceManager.ActivatePExx().
    //
    //   2) ChoosePenitenceWidget.ContinueWithNoPenitenceAndClose -> also clear the current
    //      penitence, so picking "No Penitence" at the statue truly removes it. No-op during a
    //      normal first-time selection (nothing is active to clear).
    //
    // Nothing is bound to a key and there is no custom UI - you just use the statue. The change
    // persists on the next save, exactly as choosing a penitence always did.
    [BepInPlugin("local.blasphemous.penitenceswapper", "Blasphemous Penitence Swapper", "1.0.0")]
    public class PenitenceSwapper : BaseUnityPlugin
    {
        const string CheckActionName = "Tools.Playmaker2.Action.PenitenceCheckCurrent";
        const string ChooseWidgetName = "Gameplay.UI.Others.MenuLogic.ChoosePenitenceWidget";

        internal static ManualLogSource L;

        void Awake()
        {
            L = Logger;
            var harmony = new Harmony("local.blasphemous.penitenceswapper");

            int patched = 0;
            patched += TryPatch(harmony, CheckActionName + ":OnEnter",
                                 nameof(Patches.ForceChooseWhenPenitenceActive));
            patched += TryPatch(harmony, ChooseWidgetName + ":ContinueWithNoPenitenceAndClose",
                                 nameof(Patches.ClearPenitenceWhenNoneChosen));

            if (patched == 2)
                L.LogInfo("[Penitence] ready - the Confessor statue now lets you choose any penitence (or none), including in True Torment.");
            else
                L.LogWarning($"[Penitence] only {patched}/2 patches applied - the game's penitence code may have changed; statue swapping may not work.");
        }

        static int TryPatch(Harmony harmony, string targetId, string prefixName)
        {
            try
            {
                var target = AccessTools.Method(targetId);
                if (target == null) { L.LogWarning($"[Penitence] patch target not found: {targetId}"); return 0; }
                var prefix = new HarmonyMethod(typeof(Patches).GetMethod(prefixName,
                    BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public));
                harmony.Patch(target, prefix: prefix);
                return 1;
            }
            catch (Exception e) { L.LogError($"[Penitence] failed to patch {targetId}: {e}"); return 0; }
        }
    }

    static class Patches
    {
        // 1) At the penitence statue, when you already have a penitence the FSM would branch to
        //    the abandon-only widget. Fire the action's own "noPenitenceActive" event instead so
        //    it branches to the CHOOSE widget - the native, reusable "pick a penitence" flow.
        //
        //    Returning false skips the original OnEnter (we've raised the event + Finished in its
        //    place). We bail out (return true, run original) unless a penitence is actually active
        //    and this action wires the no-penitence branch, so unrelated FSMs are never affected.
        internal static bool ForceChooseWhenPenitenceActive(object __instance)
        {
            try
            {
                if (CurrentPenitence() == null) return true;   // no penitence -> already the choose branch

                var t = __instance.GetType();
                object noPenitenceEvent = t.GetField("noPenitenceActive", BindingFlags.Public | BindingFlags.Instance)
                                           ?.GetValue(__instance);
                if (noPenitenceEvent == null) return true;     // not the penitence-statue action; leave it be

                object fsm = t.GetProperty("Fsm", BindingFlags.Public | BindingFlags.Instance | BindingFlags.FlattenHierarchy)
                              ?.GetValue(__instance, null);
                var raise = fsm?.GetType().GetMethod("Event", new[] { noPenitenceEvent.GetType() });
                if (raise == null) return true;                // couldn't drive the FSM; fall back to vanilla

                raise.Invoke(fsm, new[] { noPenitenceEvent });
                t.GetMethod("Finish", BindingFlags.Public | BindingFlags.Instance | BindingFlags.FlattenHierarchy)
                 ?.Invoke(__instance, null);
                return false;
            }
            catch (Exception e)
            {
                PenitenceSwapper.L.LogWarning($"[Penitence] could not force the choose branch: {e.Message}; leaving statue as-is.");
                return true;
            }
        }

        // 2) "No Penitence" confirmed at the statue -> actually deactivate the current penitence.
        //    Runs before the widget's own close/continue. No-op when nothing is active, so the
        //    normal first-time new-game selection is unaffected.
        internal static void ClearPenitenceWhenNoneChosen()
        {
            try
            {
                var mgr = PenitenceManager();
                mgr?.GetType().GetMethod("DeactivateCurrentPenitence", BindingFlags.Public | BindingFlags.Instance)
                             ?.Invoke(mgr, null);
            }
            catch (Exception e) { PenitenceSwapper.L.LogWarning($"[Penitence] could not clear penitence: {e.Message}"); }
        }

        static object PenitenceManager()
        {
            var coreType = AccessTools.TypeByName("Framework.Managers.Core");
            return coreType?.GetProperty("PenitenceManager", BindingFlags.Public | BindingFlags.Static)
                           ?.GetValue(null, null);
        }

        static object CurrentPenitence()
        {
            var mgr = PenitenceManager();
            return mgr?.GetType().GetMethod("GetCurrentPenitence", BindingFlags.Public | BindingFlags.Instance)
                       ?.Invoke(mgr, null);
        }
    }
}
