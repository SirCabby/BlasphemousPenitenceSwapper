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
    // Blasphemous "swap penitence at the statue" mod.  --- v1.6 DIAGNOSTIC ---
    //
    // Status: the core swap works. In True Torment the statue's room (D17Z01S05) has:
    //   - ACT_PENITENCE_OBJECT : the statue FSM, idles in "Wait for event"
    //   - PenitenceGateTrigger : an FSM that, when you step toward the right exit, (a) closes the
    //                            PenitenceGateOpen gate AND (b) activates the statue / forces a pick
    //   - PenitenceGateOpen    : the gate
    // v1.5 disabled PenitenceGateTrigger to stop the gate closing - but that ALSO removed what
    // activates the statue, so the statue never became usable. The two effects are the same
    // trigger, so they must be split, not switched off wholesale.
    //
    // This build reverts the trigger-disable (so the statue works as before, via the trigger) and
    // additionally DUMPS THE FSM STRUCTURE (states -> actions -> transitions) of the statue and the
    // gate trigger to the BepInEx log, so the exact action that closes the gate can be told apart
    // from the one that activates the statue - and the next version can keep the latter, drop the
    // former.
    //
    // Runtime keeper (per level load): reset PENITENCE_EVENT_FINISHED/_PENITENCE/_NO_PENITENCE to
    // false (statue not "resolved"), clear Abandoned markers / re-activate so a penitence stays
    // active, un-consume the statue interactable. Harmony patch PenitenceCheckCurrent.OnEnter makes
    // an active statue open the CHOOSE (swap) menu instead of abandon-only.
    [BepInPlugin("local.blasphemous.penitenceswapper", "Blasphemous Penitence Swapper", "1.6.0")]
    public class PenitenceSwapper : BaseUnityPlugin
    {
        const string CheckActionName  = "Tools.Playmaker2.Action.PenitenceCheckCurrent";
        const string CoreName         = "Framework.Managers.Core";
        const string PenitentName     = "Gameplay.GameControllers.Penitent.Penitent";
        const string InteractableName = "Tools.Level.Interactable";

        static readonly string[] DecisionFlags = { "PENITENCE_EVENT_FINISHED", "PENITENCE_PENITENCE", "PENITENCE_NO_PENITENCE" };
        // Owners whose full FSM structure we dump (the statue + the gate trigger + the gate ctrl).
        static readonly string[] StructureKeywords = { "penitence", "gate" };

        internal static ManualLogSource L;

        Type penitentType, interactableType, fsmType;
        PropertyInfo pCoreEvents, pCorePenitenceMgr, pConsumed;
        PropertyInfo pFsmName, pActiveState, pFsm, pStates, pStartState, pStateName, pStateActions, pStateTransitions, pTransEvent, pTransTo;
        MethodInfo mSetFlag, mGetFlag, mGetAll, mGetCurrent, mActivateById;

        readonly HashSet<string> dumpedScenes = new HashSet<string>();

        float pollAccum;
        string lastScene;

        void Awake()
        {
            L = Logger;

            var harmony = new Harmony("local.blasphemous.penitenceswapper");
            int patched = TryPatch(harmony, CheckActionName + ":OnEnter",
                                    nameof(Patches.ForceChooseWhenPenitenceActive));

            penitentType    = AccessTools.TypeByName(PenitentName);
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

            // PlayMaker FSM reflection (state + full structure).
            fsmType = AccessTools.TypeByName("PlayMakerFSM");
            pFsmName     = fsmType?.GetProperty("FsmName", ip);
            pActiveState = fsmType?.GetProperty("ActiveStateName", ip);
            pFsm         = fsmType?.GetProperty("Fsm", ip);
            var fsmClass = pFsm?.PropertyType ?? AccessTools.TypeByName("HutongGames.PlayMaker.Fsm");
            pStates     = fsmClass?.GetProperty("States", ip);
            pStartState = fsmClass?.GetProperty("StartState", ip);
            var stateType = AccessTools.TypeByName("HutongGames.PlayMaker.FsmState");
            pStateName        = stateType?.GetProperty("Name", ip);
            pStateActions     = stateType?.GetProperty("Actions", ip);
            pStateTransitions = stateType?.GetProperty("Transitions", ip);
            var transType = AccessTools.TypeByName("HutongGames.PlayMaker.FsmTransition");
            pTransEvent = transType?.GetProperty("EventName", ip);
            pTransTo    = transType?.GetProperty("ToState", ip);

            bool flagsOk = pCoreEvents != null && mSetFlag != null && mGetFlag != null;
            L.LogInfo($"[Penitence] v1.6 ready (diagnostic: dumps statue/gate FSM structure). statuePatch={patched == 1}  flags={flagsOk}  fsm={pStates != null}.");
            if (patched != 1 || !flagsOk)
                L.LogWarning("[Penitence] some hooks didn't resolve - the game's penitence code may have changed.");
        }

        void Update()
        {
            pollAccum += Time.unscaledDeltaTime;
            if (pollAccum < 0.5f) return;
            pollAccum = 0f;

            if (penitentType == null || SafeGet(() => UnityEngine.Object.FindObjectOfType(penitentType)) == null)
                return;

            string scene = SceneManager.GetActiveScene().name;
            if (scene == lastScene) return;
            lastScene = scene;

            DumpPenitenceScene(scene);
            ResetDecisionFlags(scene);
            KeepPenitence(scene);
            ReenablePenitenceInteractables(scene);
        }

        void ResetDecisionFlags(string scene)
        {
            object events = SafeGet(() => pCoreEvents?.GetValue(null, null));
            if (events == null || mSetFlag == null || mGetFlag == null) return;
            foreach (var flag in DecisionFlags)
            {
                if (!(SafeGet(() => mGetFlag.Invoke(events, new object[] { flag })) is bool cur) || !cur) continue;
                SafeInvoke(() => mSetFlag.Invoke(events, new object[] { flag, false, false }));
                L.LogInfo($"[Penitence] reset flag '{flag}' -> false ({scene}).");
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

        // Diagnostic: once per statue scene, log penitence/gate objects, each relevant FSM's current
        // state, and the FULL structure (states -> actions -> transitions) of the penitence/gate FSMs.
        void DumpPenitenceScene(string scene)
        {
            if (fsmType == null || dumpedScenes.Contains(scene)) return;
            var fsms = SafeGet(() => Resources.FindObjectsOfTypeAll(fsmType)) as UnityEngine.Object[];
            if (fsms == null) return;

            // Only for the scene that actually holds the penitence statue.
            bool relevant = false;
            foreach (var f in fsms)
            {
                var go = (f as Component)?.gameObject;
                if (go != null && go.scene.name == scene &&
                    go.name.IndexOf("penitence", StringComparison.OrdinalIgnoreCase) >= 0) { relevant = true; break; }
            }
            if (!relevant) return;
            dumpedScenes.Add(scene);

            L.LogInfo($"[Penitence][MAP] ==== scene {scene} FSMs ====");
            foreach (var f in fsms)
            {
                var go = (f as Component)?.gameObject;
                if (go == null || go.scene.name != scene) continue;
                string owner = go.name;
                string fsmName = SafeGet(() => pFsmName?.GetValue(f, null)) as string ?? "";
                if (!Contains(owner, StructureKeywords) && !Contains(fsmName, StructureKeywords)) continue;
                string state = SafeGet(() => pActiveState?.GetValue(f, null)) as string ?? "?";
                L.LogInfo($"[Penitence][MAP] '{owner}' FSM '{fsmName}' active-state='{state}' activeInHierarchy={go.activeInHierarchy}");
                DumpFsmStructure(f, owner);
            }
            L.LogInfo($"[Penitence][MAP] ==== end {scene} ====");
        }

        void DumpFsmStructure(object fsmComp, string owner)
        {
            object fsm = SafeGet(() => pFsm?.GetValue(fsmComp, null));
            if (fsm == null || pStates == null) return;
            string start = SafeGet(() => pStartState?.GetValue(fsm, null)) as string;
            var states = SafeGet(() => pStates.GetValue(fsm, null)) as Array;
            L.LogInfo($"[Penitence][FSM] ---- '{owner}' start='{start}' ({states?.Length ?? 0} states) ----");
            if (states == null) return;
            int n = 0;
            foreach (var st in states)
            {
                if (n++ > 40) { L.LogInfo("[Penitence][FSM]   ...(truncated)"); break; }
                string sname = SafeGet(() => pStateName?.GetValue(st, null)) as string ?? "?";
                L.LogInfo($"[Penitence][FSM]   [{sname}] actions=({Join(pStateActions, st, a => a.GetType().Name)}) " +
                          $"trans=({Join(pStateTransitions, st, tr => (SafeGet(() => pTransEvent?.GetValue(tr, null)) as string ?? "?") + "->" + (SafeGet(() => pTransTo?.GetValue(tr, null)) as string ?? "?"))})");
            }
        }

        string Join(PropertyInfo arrProp, object owner, Func<object, string> fmt)
        {
            var arr = SafeGet(() => arrProp?.GetValue(owner, null)) as Array;
            if (arr == null) return "";
            var parts = new List<string>();
            foreach (var item in arr) if (item != null) { try { parts.Add(fmt(item)); } catch { } }
            return string.Join(", ", parts.ToArray());
        }

        static bool Contains(string s, string[] keys)
        {
            if (string.IsNullOrEmpty(s)) return false;
            foreach (var k in keys) if (s.IndexOf(k, StringComparison.OrdinalIgnoreCase) >= 0) return true;
            return false;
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
        internal static bool ForceChooseWhenPenitenceActive(object __instance)
        {
            try
            {
                if (CurrentPenitence() == null) return true;
                var t = __instance.GetType();
                object noPenitenceEvent = t.GetField("noPenitenceActive", BindingFlags.Public | BindingFlags.Instance)
                                           ?.GetValue(__instance);
                if (noPenitenceEvent == null) return true;
                object fsm = t.GetProperty("Fsm", BindingFlags.Public | BindingFlags.Instance | BindingFlags.FlattenHierarchy)
                              ?.GetValue(__instance, null);
                var raise = fsm?.GetType().GetMethod("Event", new[] { noPenitenceEvent.GetType() });
                if (raise == null) return true;
                raise.Invoke(fsm, new[] { noPenitenceEvent });
                t.GetMethod("Finish", BindingFlags.Public | BindingFlags.Instance | BindingFlags.FlattenHierarchy)
                 ?.Invoke(__instance, null);
                return false;
            }
            catch (Exception e)
            {
                PenitenceSwapper.L.LogWarning($"[Penitence] could not force the choose branch: {e.Message}.");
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
