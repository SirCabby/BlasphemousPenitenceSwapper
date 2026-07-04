using System;
using System.Reflection;
using BepInEx;
using BepInEx.Logging;
using HarmonyLib;
using UnityEngine;

namespace BlasPenitenceSwapper
{
    // Blasphemous "swap penitence at the statue" mod.
    //
    // The Confessor statue is a PlayMaker FSM. The action PenitenceCheckCurrent looks at your
    // current penitence and branches:
    //   - no penitence  -> fires noPenitenceActive  -> the statue opens the CHOOSE widget
    //   - has penitence -> fires penitencePExActive -> the statue opens the ABANDON widget
    // In True Torment (New Game Plus) you carry a penitence in, so the statue only ever offers to
    // abandon it - never to switch. Worse, the statue's per-save "penitence decision" state is
    // persisted (EventManager flags PENITENCE_EVENT_FINISHED / PENITENCE_PENITENCE /
    // PENITENCE_NO_PENITENCE); once you've resolved it, the statue can go dim and inert on that
    // save, so it can't be reopened at all.
    //
    // This mod does two things, using only the game's own code:
    //
    //  A) Harmony patches so an *available* statue lets you choose instead of only abandon:
    //     1) PenitenceCheckCurrent.OnEnter -> when a penitence is active, fire noPenitenceActive
    //        instead, so the statue takes its native CHOOSE branch (reusable), not the abandon
    //        branch (whose exit consumes/dims the statue). Scoped so unrelated FSMs are untouched.
    //     2) ChoosePenitenceWidget.ContinueWithNoPenitenceAndClose -> also clear the current
    //        penitence, so "No Penitence" at the statue truly removes it (no-op on a fresh pick).
    //
    //  B) A runtime reset so a statue that's already been resolved (e.g. a save where you
    //     abandoned in True Torment) becomes available again: once per level load, set the
    //     penitence-decision flags back to "unchosen" and un-dim any penitence-statue
    //     interactable. "Unchosen" (all three flags false, no current penitence) is exactly the
    //     state a normal save is in before you ever touch the statue.
    //
    // Nothing is bound to a key and there is no custom UI - you just use the statue. Changes
    // persist on the next save, exactly as choosing a penitence always did.
    [BepInPlugin("local.blasphemous.penitenceswapper", "Blasphemous Penitence Swapper", "1.1.0")]
    public class PenitenceSwapper : BaseUnityPlugin
    {
        const string CheckActionName  = "Tools.Playmaker2.Action.PenitenceCheckCurrent";
        const string ChooseWidgetName = "Gameplay.UI.Others.MenuLogic.ChoosePenitenceWidget";
        const string CoreName         = "Framework.Managers.Core";
        const string PenitentName     = "Gameplay.GameControllers.Penitent.Penitent";
        const string InteractableName = "Tools.Level.Interactable";

        // The per-save "you already made your penitence decision" flags. Clearing them returns
        // the statue to the same state a brand-new save is in before the statue is ever used.
        static readonly string[] DecisionFlags = { "PENITENCE_EVENT_FINISHED", "PENITENCE_PENITENCE", "PENITENCE_NO_PENITENCE" };

        internal static ManualLogSource L;

        Type penitentType, interactableType;
        PropertyInfo pCoreEvents, pConsumed;
        MethodInfo mSetFlag, mGetFlag;

        float pollAccum;
        string lastScene;

        void Awake()
        {
            L = Logger;

            // ---- A) Harmony patches ------------------------------------------------
            var harmony = new Harmony("local.blasphemous.penitenceswapper");
            int patched = 0;
            patched += TryPatch(harmony, CheckActionName + ":OnEnter",
                                 nameof(Patches.ForceChooseWhenPenitenceActive));
            patched += TryPatch(harmony, ChooseWidgetName + ":ContinueWithNoPenitenceAndClose",
                                 nameof(Patches.ClearPenitenceWhenNoneChosen));

            // ---- B) runtime reset plumbing ----------------------------------------
            penitentType    = AccessTools.TypeByName(PenitentName);
            interactableType = AccessTools.TypeByName(InteractableName);
            var coreType = AccessTools.TypeByName(CoreName);
            pCoreEvents = coreType?.GetProperty("Events", BindingFlags.Public | BindingFlags.Static);
            var eventMgrType = pCoreEvents?.PropertyType;
            mSetFlag = eventMgrType?.GetMethod("SetFlag", new[] { typeof(string), typeof(bool), typeof(bool) });
            mGetFlag = eventMgrType?.GetMethod("GetFlag", new[] { typeof(string) });
            if (interactableType != null)
                pConsumed = interactableType.GetProperty("Consumed", BindingFlags.Public | BindingFlags.Instance);

            bool resetOk = pCoreEvents != null && mSetFlag != null && mGetFlag != null;
            L.LogInfo($"[Penitence] v1.1 ready. patches={patched}/2  flagReset={resetOk}  penitent={penitentType != null}. " +
                      "The Confessor statue now lets you choose any penitence (or none), including in True Torment.");
            if (patched < 2 || !resetOk)
                L.LogWarning("[Penitence] some hooks didn't resolve - the game's penitence code may have changed; statue swapping may be partial.");
        }

        // Once per level load, while in a gameplay level, put the penitence statue back into its
        // "available / unchosen" state so it can be used (again). Cheap and idempotent.
        void Update()
        {
            pollAccum += Time.unscaledDeltaTime;
            if (pollAccum < 0.5f) return;
            pollAccum = 0f;

            object penitent = SafeGet(() => penitentType == null ? null : UnityEngine.Object.FindObjectOfType(penitentType));
            if (penitent == null) return;                      // not in a gameplay level yet

            string scene = (penitent as Component)?.gameObject.scene.name ?? "";
            if (scene == lastScene) return;                    // already handled this level
            lastScene = scene;

            ResetDecisionFlags(scene);
            ReenablePenitenceInteractables(scene);
        }

        void ResetDecisionFlags(string scene)
        {
            object events = SafeGet(() => pCoreEvents?.GetValue(null, null));
            if (events == null || mSetFlag == null || mGetFlag == null) return;
            foreach (var flag in DecisionFlags)
            {
                bool cur = SafeGet(() => mGetFlag.Invoke(events, new object[] { flag })) is bool b && b;
                if (!cur) continue;
                SafeInvoke(() => mSetFlag.Invoke(events, new object[] { flag, false, false }));
                L.LogInfo($"[Penitence] flag '{flag}' was set; reset to unchosen ({scene}).");
            }
        }

        void ReenablePenitenceInteractables(string scene)
        {
            if (interactableType == null) return;
            var all = SafeGet(() => Resources.FindObjectsOfTypeAll(interactableType)) as UnityEngine.Object[];
            if (all == null) return;
            int fixes = 0;
            foreach (var o in all)
            {
                var go = (o as Component)?.gameObject;
                if (go == null || !go.scene.IsValid()) continue;                 // skip prefab assets
                if (go.name.IndexOf("penitence", StringComparison.OrdinalIgnoreCase) < 0) continue;

                if (pConsumed != null && SafeGet(() => pConsumed.GetValue(o, null)) is bool consumed && consumed)
                { SafeInvoke(() => pConsumed.SetValue(o, false, null)); fixes++; }
                if (!go.activeSelf) { SafeInvoke(() => go.SetActive(true)); fixes++; }
            }
            if (fixes > 0) L.LogInfo($"[Penitence] re-enabled {fixes} penitence-statue state(s) in {scene}.");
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

        internal static object SafeGet(Func<object> f) { try { return f(); } catch { return null; } }
        internal static void SafeInvoke(Action a) { try { a(); } catch (Exception e) { L.LogWarning($"[Penitence] action failed: {e.Message}"); } }
    }

    static class Patches
    {
        // A1) At the penitence statue, when you already have a penitence the FSM would branch to
        //     the abandon-only widget. Fire the action's own "noPenitenceActive" event instead so
        //     it branches to the CHOOSE widget - the native, reusable "pick a penitence" flow.
        //     Bails out (runs original) unless a penitence is active and this action wires the
        //     no-penitence branch, so unrelated FSMs are never affected.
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

        // A2) "No Penitence" confirmed at the statue -> actually deactivate the current penitence.
        //     Runs before the widget's own close/continue. No-op when nothing is active, so the
        //     normal first-time new-game selection is unaffected.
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
