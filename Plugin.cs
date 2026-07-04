using System;
using System.Collections;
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
    // abandon it - never to switch.
    //
    // Key rule (found by testing): the statue must always have a penitence to work with. If you
    // *abandon* a penitence, that penitence keeps an Abandoned=true marker and you're left with
    // none - and in that state the statue deactivates and can't be reopened. Swapping must never
    // pass through that abandoned/none state.
    //
    // So the mod:
    //
    //  A) Harmony-patches PenitenceCheckCurrent.OnEnter: when a penitence is active, fire
    //     noPenitenceActive instead, so the statue opens the reusable CHOOSE widget (pick
    //     PE01/PE02/PE03) rather than the abandon widget. The widget's buttons call the game's
    //     real Core.PenitenceManager.ActivatePExx(), which swaps without ever marking anything
    //     abandoned. (We deliberately do NOT turn the widget's "No Penitence" button into a real
    //     removal - leaving it a harmless no-op keeps you from bricking the statue.)
    //
    //  B) Runtime keeper: once per level load, clear any Abandoned marker on the three penitences
    //     and, if you've been left with no penitence because one was abandoned, re-activate it.
    //     This repairs a save that's already stuck (e.g. abandoned in True Torment before the mod)
    //     and guarantees the statue always has a penitence to swap. A brand-new save that has
    //     simply never chosen is left untouched.
    //
    // Nothing is bound to a key and there is no custom UI - you just use the statue. Changes
    // persist on the next save, exactly as choosing a penitence always did.
    [BepInPlugin("local.blasphemous.penitenceswapper", "Blasphemous Penitence Swapper", "1.2.0")]
    public class PenitenceSwapper : BaseUnityPlugin
    {
        const string CheckActionName  = "Tools.Playmaker2.Action.PenitenceCheckCurrent";
        const string CoreName         = "Framework.Managers.Core";
        const string PenitentName     = "Gameplay.GameControllers.Penitent.Penitent";
        const string InteractableName = "Tools.Level.Interactable";

        internal static ManualLogSource L;

        Type penitentType, interactableType;
        PropertyInfo pCorePenitenceMgr, pConsumed;
        MethodInfo mGetAll, mGetCurrent, mActivateById;

        float pollAccum;
        string lastScene;

        void Awake()
        {
            L = Logger;

            // ---- A) Harmony patch: statue offers "choose" instead of "abandon" ----
            var harmony = new Harmony("local.blasphemous.penitenceswapper");
            int patched = TryPatch(harmony, CheckActionName + ":OnEnter",
                                    nameof(Patches.ForceChooseWhenPenitenceActive));

            // ---- B) runtime keeper plumbing ---------------------------------------
            penitentType    = AccessTools.TypeByName(PenitentName);
            interactableType = AccessTools.TypeByName(InteractableName);
            var coreType = AccessTools.TypeByName(CoreName);
            pCorePenitenceMgr = coreType?.GetProperty("PenitenceManager", BindingFlags.Public | BindingFlags.Static);
            var mgrType = pCorePenitenceMgr?.PropertyType;
            var ip = BindingFlags.Public | BindingFlags.Instance;
            mGetAll       = mgrType?.GetMethod("GetAllPenitences", ip, null, Type.EmptyTypes, null);
            mGetCurrent   = mgrType?.GetMethod("GetCurrentPenitence", ip, null, Type.EmptyTypes, null);
            mActivateById = mgrType?.GetMethod("ActivatePenitence", ip, null, new[] { typeof(string) }, null);
            if (interactableType != null)
                pConsumed = interactableType.GetProperty("Consumed", ip);

            bool keeperOk = mGetAll != null && mGetCurrent != null && mActivateById != null;
            L.LogInfo($"[Penitence] v1.2 ready. statuePatch={patched == 1}  keeper={keeperOk}  penitent={penitentType != null}. " +
                      "The Confessor statue now lets you swap penitence, including in True Torment.");
            if (patched != 1 || !keeperOk)
                L.LogWarning("[Penitence] some hooks didn't resolve - the game's penitence code may have changed; swapping may be partial.");
        }

        // Once per level load, while in a gameplay level, make sure we're never stuck in the
        // abandoned/none state that deactivates the statue.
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

            KeepPenitence(scene);
            ReenablePenitenceInteractables(scene);
        }

        // Clear Abandoned markers; if that left us with no penitence, re-activate the one that was
        // abandoned so the statue always has something to swap.
        void KeepPenitence(string scene)
        {
            object mgr = SafeGet(() => pCorePenitenceMgr?.GetValue(null, null));
            if (mgr == null || mGetAll == null) return;
            var all = SafeGet(() => mGetAll.Invoke(mgr, null)) as IEnumerable;
            if (all == null) return;

            string abandonedId = null;
            foreach (object p in all)
            {
                if (p == null) continue;
                var abProp = p.GetType().GetProperty("Abandoned", BindingFlags.Public | BindingFlags.Instance);
                if (abProp == null) continue;
                if (!(SafeGet(() => abProp.GetValue(p, null)) is bool ab) || !ab) continue;

                SafeInvoke(() => abProp.SetValue(p, false, null));
                abandonedId = SafeGet(() => p.GetType().GetProperty("Id", BindingFlags.Public | BindingFlags.Instance)
                                             ?.GetValue(p, null)) as string;
                L.LogInfo($"[Penitence] cleared 'abandoned' marker on {abandonedId ?? "?"} ({scene}).");
            }
            if (abandonedId == null) return;                   // nothing was abandoned; leave as-is

            object current = mGetCurrent == null ? null : SafeGet(() => mGetCurrent.Invoke(mgr, null));
            if (current != null) return;                       // already have a penitence; keep it

            if (mActivateById != null)
            {
                string id = abandonedId;
                SafeInvoke(() => mActivateById.Invoke(mgr, new object[] { id }));
                L.LogInfo($"[Penitence] no active penitence; re-activated {id} so the statue stays usable. Swap it at the statue.");
            }
        }

        // Belt-and-braces: if a penitence statue in this scene got consumed/deactivated on a stuck
        // save, un-consume and reactivate it so it can be used again.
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
        // At the penitence statue, when you already have a penitence the FSM would branch to the
        // abandon-only widget. Fire the action's own "noPenitenceActive" event instead so it
        // branches to the CHOOSE widget - the native, reusable "pick a penitence" flow, which
        // swaps via ActivatePExx() without ever marking a penitence abandoned.
        //
        // Bails out (runs original) unless a penitence is active and this action wires the
        // no-penitence branch, so unrelated FSMs are never affected.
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

        static object CurrentPenitence()
        {
            var coreType = AccessTools.TypeByName("Framework.Managers.Core");
            var mgr = coreType?.GetProperty("PenitenceManager", BindingFlags.Public | BindingFlags.Static)
                             ?.GetValue(null, null);
            return mgr?.GetType().GetMethod("GetCurrentPenitence", BindingFlags.Public | BindingFlags.Instance)
                       ?.Invoke(mgr, null);
        }
    }
}
