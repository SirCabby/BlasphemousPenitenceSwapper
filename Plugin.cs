using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using BepInEx;
using BepInEx.Logging;
using HarmonyLib;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace BlasPenitenceSwapper
{
    // Blasphemous "swap penitence at the statue" mod.
    //
    // True Torment penitence room (D17Z01S05), learnt from the live PlayMaker FSMs:
    //
    //   PenitenceGateTrigger (FSM): on TRIGGER ENTER -> Raise flag -> Block player -> Close gate
    //     -> Wait -> "Enable altar" (SendEvent) -> Return control. i.e. one trigger both closes the
    //     gate/blocks you AND wakes the statue by sending it the event "altar event completed".
    //
    //   ACT_PENITENCE_OBJECT (statue FSM): idles in "Wait for event"; on "altar event completed" it
    //     lights up and enables interaction, then waits for you to interact. The choose-vs-abandon
    //     menu is chosen by a flag (PENITENCE_PENITENCE) - not by the interaction itself.
    //
    // So the two effects are separable. This mod:
    //   1) Sends "altar event completed" to the statue FSM itself whenever it's idling, so the
    //      statue is always lit and interactable - no gate, no block, no forced walk-into-trigger.
    //   2) Disables PenitenceGateTrigger so it never closes the gate or forces a choice.
    //   3) Keeps PENITENCE_EVENT_FINISHED / PENITENCE_PENITENCE / PENITENCE_NO_PENITENCE at false,
    //      so the statue stays "unresolved" (idles in Wait for event) and its menu is the CHOOSE
    //      (swap) menu with a "No Penitence" option.
    //   4) Blocks the penitence exit gate from ever closing (Harmony on Gate.Open), so the statue's
    //      post-choice "Open door" toggle can't shut you in.
    //   5) Makes the menu's "No Penitence" option actually deactivate the current penitence (Harmony
    //      on ChoosePenitenceWidget.ContinueWithNoPenitenceAndClose) so you can choose to have none.
    //      It uses DeactivateCurrentPenitence (no Abandoned marker), so the keeper won't undo it.
    //   Plus: clear any lingering Abandoned marker / re-activate only when a penitence was abandoned
    //   the vanilla way and you'd otherwise be stuck (repairs old stuck saves).
    //
    // NOTE: the choose-vs-abandon menu is driven purely by the PENITENCE_PENITENCE flag above; the
    // statue does NOT use the PenitenceCheckCurrent action. We must not patch PenitenceCheckCurrent -
    // the game's ENDING uses it to pick which penitence skin to unlock, so overriding it there stops
    // the completion skin reward. (An earlier version patched it and broke exactly that.)
    //
    // Walk up to the statue and choose whenever you like; rest at a Prie Dieu to save the swap.
    //
    // Scope: the entire mod only acts in True Torment (New Game Plus), detected via
    // Core.GameModeManager.CheckGameModeActive("NEW_GAME_PLUS"). In a regular New Game the
    // penitence statue is meant to stay dormant, so everything here is left vanilla.
    [BepInPlugin("local.blasphemous.penitenceswapper", "Blasphemous Penitence Swapper", "1.11.0")]
    public class PenitenceSwapper : BaseUnityPlugin
    {
        const string CoreName         = "Framework.Managers.Core";
        const string PenitentName     = "Gameplay.GameControllers.Penitent.Penitent";
        const string InteractableName = "Tools.Level.Interactable";

        const string StatueObject  = "ACT_PENITENCE_OBJECT";
        const string StatueIdleState = "Wait for event";
        const string WakeEvent     = "altar event completed";
        const string GateTrigger   = "PenitenceGateTrigger";

        static readonly string[] DecisionFlags = { "PENITENCE_EVENT_FINISHED", "PENITENCE_PENITENCE", "PENITENCE_NO_PENITENCE" };

        internal static ManualLogSource L;

        Type penitentType, interactableType, fsmType;
        PropertyInfo pCoreEvents, pCorePenitenceMgr, pConsumed, pActiveState;
        MethodInfo mSetFlag, mGetFlag, mGetAll, mGetCurrent, mActivateById, mSendEvent;

        float pollAccum;
        string lastScene;
        object statueFsm;          // cached PlayMakerFSM on the statue, per scene
        GameObject triggerGo;      // cached PenitenceGateTrigger, per scene
        bool loggedActivate;

        // True Torment (New Game Plus) detection - the whole mod is scoped to it; in a regular New
        // Game the penitence statue is meant to stay dormant, so we leave everything vanilla.
        static PropertyInfo sCoreGameMode;
        static MethodInfo sCheckGameMode;
        static bool gameModeResolved;

        internal static bool IsTrueTorment()
        {
            if (!gameModeResolved)
            {
                gameModeResolved = true;
                var coreType = AccessTools.TypeByName(CoreName);
                sCoreGameMode = coreType?.GetProperty("GameModeManager", BindingFlags.Public | BindingFlags.Static);
                sCheckGameMode = sCoreGameMode?.PropertyType?.GetMethod("CheckGameModeActive", new[] { typeof(string) });
            }
            object gm = SafeGet(() => sCoreGameMode?.GetValue(null, null));
            if (gm == null || sCheckGameMode == null) return false;
            return SafeGet(() => sCheckGameMode.Invoke(gm, new object[] { "NEW_GAME_PLUS" })) is bool b && b;
        }

        void Awake()
        {
            L = Logger;

            var harmony = new Harmony("local.blasphemous.penitenceswapper");
            // The statue's post-choice "Open door" step toggles the gate; with the gate already
            // open (trigger disabled) that toggle would CLOSE it. Block the penitence gate from
            // ever closing so a swap never shuts you in.
            int patched = TryPatch(harmony, "Tools.Level.Actionables.Gate:Open",
                                   nameof(Patches.BlockPenitenceGateClose));
            // The statue's "No Penitence" option doesn't remove your penitence on its own; make it
            // actually deactivate the current one so you can choose to have none. Safe now that the
            // mod force-wakes the statue regardless of penitence state.
            patched += TryPatch(harmony, "Gameplay.UI.Others.MenuLogic.ChoosePenitenceWidget:ContinueWithNoPenitenceAndClose",
                                nameof(Patches.ClearPenitenceWhenNoneChosen));

            penitentType     = AccessTools.TypeByName(PenitentName);
            interactableType = AccessTools.TypeByName(InteractableName);
            var coreType = AccessTools.TypeByName(CoreName);
            var pub = BindingFlags.Public | BindingFlags.Static;
            var ip  = BindingFlags.Public | BindingFlags.Instance;

            pCoreEvents = coreType?.GetProperty("Events", pub);
            var evMgrType = pCoreEvents?.PropertyType;
            mSetFlag = evMgrType?.GetMethod("SetFlag", new[] { typeof(string), typeof(bool), typeof(bool) });
            mGetFlag = evMgrType?.GetMethod("GetFlag", new[] { typeof(string) });

            pCorePenitenceMgr = coreType?.GetProperty("PenitenceManager", pub);
            var mgrType = pCorePenitenceMgr?.PropertyType;
            mGetAll       = mgrType?.GetMethod("GetAllPenitences", ip, null, Type.EmptyTypes, null);
            mGetCurrent   = mgrType?.GetMethod("GetCurrentPenitence", ip, null, Type.EmptyTypes, null);
            mActivateById = mgrType?.GetMethod("ActivatePenitence", ip, null, new[] { typeof(string) }, null);

            if (interactableType != null) pConsumed = interactableType.GetProperty("Consumed", ip);

            fsmType = AccessTools.TypeByName("PlayMakerFSM");
            pActiveState = fsmType?.GetProperty("ActiveStateName", ip);
            mSendEvent   = fsmType?.GetMethod("SendEvent", new[] { typeof(string) });

            bool coreOk = pCoreEvents != null && mSetFlag != null && mGetFlag != null;
            bool fsmOk  = fsmType != null && pActiveState != null && mSendEvent != null;
            L.LogInfo($"[Penitence] v1.11 ready (True Torment only). patches={patched}/2  flags={coreOk}  fsm={fsmOk}. " +
                      "Statue stays lit; swap or remove your penitence; exit gate never closes.");
            if (patched != 2 || !coreOk || !fsmOk)
                L.LogWarning("[Penitence] some hooks didn't resolve - the game's penitence code may have changed; behaviour may be partial.");
        }

        void Update()
        {
            pollAccum += Time.unscaledDeltaTime;
            if (pollAccum < 0.5f) return;
            pollAccum = 0f;

            if (penitentType == null || SafeGet(() => UnityEngine.Object.FindObjectOfType(penitentType)) == null)
                return;

            // Only touch the penitence statue in True Torment; a regular New Game is left vanilla.
            if (!IsTrueTorment()) { lastScene = null; return; }

            string scene = SceneManager.GetActiveScene().name;
            if (scene != lastScene)
            {
                lastScene = scene;
                statueFsm = FindFsmOnObject(StatueObject, scene);
                triggerGo = FindInScene(GateTrigger, scene);
                loggedActivate = false;
                if (statueFsm != null) L.LogInfo($"[Penitence] found statue FSM + gate trigger in {scene}.");
                KeepPenitence(scene);
                ReenablePenitenceInteractables(scene);
            }

            // Keep the room in the "walk up and choose" state, every tick:
            ResetDecisionFlags(scene);   // menu = choose; statue stays "unresolved"
            DisableGateTrigger();        // never close the gate / force a pick
            WakeStatue();                // keep the statue lit and interactable
        }

        // Send the statue its own "altar event completed" event while it's idling, so it lights up
        // and enables interaction without the gate trigger. Guarded to the idle state so it isn't
        // re-fired mid-interaction.
        void WakeStatue()
        {
            var fsmObj = statueFsm as UnityEngine.Object;
            if (fsmObj == null) { statueFsm = null; return; }          // null or destroyed (Unity ==)
            if (pActiveState == null || mSendEvent == null) return;
            string state = SafeGet(() => pActiveState.GetValue(statueFsm, null)) as string;
            if (state != StatueIdleState) return;
            SafeInvoke(() => mSendEvent.Invoke(statueFsm, new object[] { WakeEvent }));
            if (!loggedActivate) { L.LogInfo("[Penitence] woke the penitence statue (lit + interactable)."); loggedActivate = true; }
        }

        void DisableGateTrigger()
        {
            if (triggerGo == null) return;                             // null or destroyed (Unity ==)
            if (triggerGo.activeSelf)
            {
                SafeInvoke(() => triggerGo.SetActive(false));
                L.LogInfo("[Penitence] disabled 'PenitenceGateTrigger' - gate won't close and won't force a choice.");
            }
        }

        void ResetDecisionFlags(string scene)
        {
            object events = SafeGet(() => pCoreEvents?.GetValue(null, null));
            if (events == null || mSetFlag == null || mGetFlag == null) return;
            foreach (var flag in DecisionFlags)
            {
                if (!(SafeGet(() => mGetFlag.Invoke(events, new object[] { flag })) is bool cur) || !cur) continue;
                SafeInvoke(() => mSetFlag.Invoke(events, new object[] { flag, false, false }));
            }
        }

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
                if (abProp == null || !(SafeGet(() => abProp.GetValue(p, null)) is bool ab) || !ab) continue;
                SafeInvoke(() => abProp.SetValue(p, false, null));
                abandonedId = SafeGet(() => p.GetType().GetProperty("Id", BindingFlags.Public | BindingFlags.Instance)
                                             ?.GetValue(p, null)) as string;
                L.LogInfo($"[Penitence] cleared 'abandoned' marker on {abandonedId ?? "?"} ({scene}).");
            }
            if (abandonedId == null) return;
            object current = mGetCurrent == null ? null : SafeGet(() => mGetCurrent.Invoke(mgr, null));
            if (current != null || mActivateById == null) return;
            string id = abandonedId;
            SafeInvoke(() => mActivateById.Invoke(mgr, new object[] { id }));
            L.LogInfo($"[Penitence] re-activated {id} so a penitence stays active ({scene}).");
        }

        void ReenablePenitenceInteractables(string scene)
        {
            if (interactableType == null) return;
            var all = SafeGet(() => Resources.FindObjectsOfTypeAll(interactableType)) as UnityEngine.Object[];
            if (all == null) return;
            foreach (var o in all)
            {
                var go = (o as Component)?.gameObject;
                if (go == null || !go.scene.IsValid()) continue;
                if (go.name.IndexOf("penitence", StringComparison.OrdinalIgnoreCase) < 0) continue;
                if (pConsumed != null && SafeGet(() => pConsumed.GetValue(o, null)) is bool consumed && consumed)
                    SafeInvoke(() => pConsumed.SetValue(o, false, null));
            }
        }

        object FindFsmOnObject(string ownerName, string scene)
        {
            if (fsmType == null) return null;
            var fsms = SafeGet(() => Resources.FindObjectsOfTypeAll(fsmType)) as UnityEngine.Object[];
            if (fsms == null) return null;
            foreach (var f in fsms)
            {
                var go = (f as Component)?.gameObject;
                if (go != null && go.name == ownerName && go.scene.name == scene) return f;
            }
            return null;
        }

        static GameObject FindInScene(string name, string scene)
        {
            var all = SafeGet(() => Resources.FindObjectsOfTypeAll(typeof(Transform))) as UnityEngine.Object[];
            if (all == null) return null;
            foreach (var t in all)
            {
                var go = (t as Component)?.gameObject;
                if (go != null && go.name == name && go.scene.name == scene) return go;
            }
            return null;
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
        // Gate.Open(doOpen, ...): skip any attempt to CLOSE the penitence gate. Other gates (and
        // opening this one) are untouched. Keeps a swap from toggling the exit gate shut.
        internal static bool BlockPenitenceGateClose(object __instance, bool doOpen)
        {
            if (doOpen) return true;                                  // opening -> allow
            if (!PenitenceSwapper.IsTrueTorment()) return true;      // only hold the gate open in True Torment
            var go = (__instance as Component)?.gameObject;
            if (go != null && go.name.IndexOf("PenitenceGate", StringComparison.OrdinalIgnoreCase) >= 0)
                return false;                                        // closing the penitence gate -> block
            return true;
        }

        // "No Penitence" chosen at the statue -> actually deactivate the current penitence, so you
        // can end up with none. Uses DeactivateCurrentPenitence (which does NOT set the Abandoned
        // marker), so the keeper won't re-activate it. No-op if nothing is active.
        internal static void ClearPenitenceWhenNoneChosen()
        {
            try
            {
                if (!PenitenceSwapper.IsTrueTorment()) return;
                var coreType = AccessTools.TypeByName("Framework.Managers.Core");
                var mgr = coreType?.GetProperty("PenitenceManager", BindingFlags.Public | BindingFlags.Static)
                                 ?.GetValue(null, null);
                mgr?.GetType().GetMethod("DeactivateCurrentPenitence", BindingFlags.Public | BindingFlags.Instance)
                             ?.Invoke(mgr, null);
            }
            catch (Exception e) { PenitenceSwapper.L.LogWarning($"[Penitence] could not clear penitence: {e.Message}"); }
        }
    }
}
