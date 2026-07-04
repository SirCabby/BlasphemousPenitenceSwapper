using System;
using System.Collections;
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
    // The Confessor statue (in True Torment: object ACT_PENITENCE_OBJECT, scene d17z01s05) is a
    // PlayMaker FSM gated by EventManager flags. Once you've resolved the penitence-selection
    // event, the game sets PENITENCE_EVENT_FINISHED = true (and PENITENCE_PENITENCE = true), and
    // the statue goes inert - it can't be reopened, even though the interactable isn't "consumed"
    // and you still have a penitence. A brand-new save has those flags false and an available
    // statue that offers the CHOOSE menu.
    //
    // If you additionally *abandon* a penitence, that penitence keeps an Abandoned=true marker and
    // you're left with none; the statue must always have a penitence to work with.
    //
    // In True Torment the statue's room (D17Z01S05) also has an object 'PenitenceGateTrigger' - an
    // FSM that, when you step toward the right exit, closes the 'PenitenceGateOpen' gate and forces
    // you to (re)choose a penitence. That is the vanilla "pick before you can leave" mechanic.
    //
    // The mod, using only the game's own code:
    //
    //  A) Runtime keeper (every ~0.5s in a gameplay level):
    //     - Keep PENITENCE_EVENT_FINISHED / PENITENCE_PENITENCE / PENITENCE_NO_PENITENCE at false,
    //       so the statue's FSM stays in its usable "Wait for event" state and can be used again
    //       right away - no room re-entry needed. Your current penitence is left ACTIVE.
    //     - Disable 'PenitenceGateTrigger' in the statue room so the gate never closes and you are
    //       never forced to choose; you just walk up and use the statue when you want.
    //     - (Per level load) clear any Abandoned marker and re-activate a penitence if you were
    //       left with none, and un-consume/reactivate the statue interactable, as repair for
    //       already-stuck saves.
    //
    //  B) Harmony patch PenitenceCheckCurrent.OnEnter: when a penitence is active, fire the
    //     action's noPenitenceActive event so the statue opens the CHOOSE menu (swap) instead of
    //     the abandon-only menu. Scoped so unrelated FSMs are untouched. (The choose menu's
    //     "No Penitence" button is deliberately left a harmless no-op - removing your penitence is
    //     what bricks the statue.)
    //
    // Rest at a Prie Dieu to save a swap.
    [BepInPlugin("local.blasphemous.penitenceswapper", "Blasphemous Penitence Swapper", "1.5.0")]
    public class PenitenceSwapper : BaseUnityPlugin
    {
        const string CheckActionName  = "Tools.Playmaker2.Action.PenitenceCheckCurrent";
        const string CoreName         = "Framework.Managers.Core";
        const string PenitentName     = "Gameplay.GameControllers.Penitent.Penitent";
        const string InteractableName = "Tools.Level.Interactable";

        // The per-save "penitence decision already made" flags. Clearing them returns the statue
        // to the same available state a brand-new save is in, without touching the active penitence.
        static readonly string[] DecisionFlags = { "PENITENCE_EVENT_FINISHED", "PENITENCE_PENITENCE", "PENITENCE_NO_PENITENCE" };

        internal static ManualLogSource L;

        Type penitentType, interactableType, fsmType, gateType;
        PropertyInfo pCoreEvents, pCorePenitenceMgr, pConsumed, pFsmName, pActiveState, pGateLocked;
        FieldInfo fGateOpen;
        MethodInfo mSetFlag, mGetFlag, mGetAll, mGetCurrent, mActivateById;

        // Diagnostic: map the statue/gate scene once so the wiring can be decoupled precisely.
        static readonly string[] DumpKeywords = { "penitence", "gate", "confessor", "kneel", "guilt", "blocker", "trigger", "exit", "door" };
        readonly System.Collections.Generic.HashSet<string> dumpedScenes = new System.Collections.Generic.HashSet<string>();

        float pollAccum;
        string lastScene;
        bool gateTriggerHandled;

        void Awake()
        {
            L = Logger;

            // ---- B) Harmony patch: statue offers "choose" instead of "abandon" ----
            var harmony = new Harmony("local.blasphemous.penitenceswapper");
            int patched = TryPatch(harmony, CheckActionName + ":OnEnter",
                                    nameof(Patches.ForceChooseWhenPenitenceActive));

            // ---- A) runtime keeper plumbing ---------------------------------------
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

            // Diagnostic reflection: PlayMakerFSM state + Gate open/lock.
            fsmType = AccessTools.TypeByName("PlayMakerFSM");
            pFsmName     = fsmType?.GetProperty("FsmName", ip);
            pActiveState = fsmType?.GetProperty("ActiveStateName", ip);
            gateType = AccessTools.TypeByName("Tools.Level.Actionables.Gate");
            pGateLocked = gateType?.GetProperty("Locked", ip);
            fGateOpen   = gateType?.GetField("open", BindingFlags.NonPublic | BindingFlags.Instance);

            bool flagsOk = pCoreEvents != null && mSetFlag != null && mGetFlag != null;
            L.LogInfo($"[Penitence] v1.5 ready (statue always usable; exit gate never forces a choice). statuePatch={patched == 1}  flags={flagsOk}  penitent={penitentType != null}. " +
                      "The Confessor statue now lets you swap penitence, including in True Torment.");
            if (patched != 1 || !flagsOk)
                L.LogWarning("[Penitence] some hooks didn't resolve - the game's penitence code may have changed; swapping may be partial.");
        }

        void Update()
        {
            pollAccum += Time.unscaledDeltaTime;
            if (pollAccum < 0.5f) return;
            pollAccum = 0f;

            if (penitentType == null || SafeGet(() => UnityEngine.Object.FindObjectOfType(penitentType)) == null)
                return;                                        // not in a gameplay level yet

            string scene = SceneManager.GetActiveScene().name;
            if (scene != lastScene)                            // once per level load
            {
                lastScene = scene;
                gateTriggerHandled = false;
                DumpPenitenceScene(scene);                     // diagnostic: map the statue/gate wiring
                KeepPenitence(scene);                          // clear abandoned / keep a penitence active
                ReenablePenitenceInteractables(scene);
            }

            // Kill the exit trigger that closes the gate / forces a choice (once per scene, as soon
            // as it's found), and keep the statue's "not yet resolved" flags false every tick so it
            // stays in its usable "Wait for event" state - no room re-entry needed to swap again.
            if (!gateTriggerHandled) NeutralizeGateTrigger(scene);
            ResetDecisionFlags(scene);
        }

        // The forced penitence choice comes from the object 'PenitenceGateTrigger' (an FSM in
        // "Wait for trigger enter"): stepping into it closes 'PenitenceGateOpen' and forces a
        // selection. Disabling that object leaves the gate open and the statue free to use on foot.
        void NeutralizeGateTrigger(string scene)
        {
            var go = FindInScene("PenitenceGateTrigger", scene);
            if (go == null) { gateTriggerHandled = true; return; }   // not in this scene
            if (go.activeSelf)
            {
                SafeInvoke(() => go.SetActive(false));
                L.LogInfo($"[Penitence] disabled 'PenitenceGateTrigger' - the exit gate won't close or force a choice ({scene}).");
            }
            gateTriggerHandled = true;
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

        // Diagnostic (once per scene): if this scene holds the penitence statue, log every
        // penitence/gate/trigger object with its live PlayMaker FSM state, so the statue and the
        // forced-choice gate can be told apart and decoupled in a follow-up.
        void DumpPenitenceScene(string scene)
        {
            if (interactableType == null || dumpedScenes.Contains(scene)) return;
            var interactables = SafeGet(() => Resources.FindObjectsOfTypeAll(interactableType)) as UnityEngine.Object[];
            bool hasPenitence = false;
            if (interactables != null)
                foreach (var o in interactables)
                {
                    var go = (o as Component)?.gameObject;
                    if (go != null && go.scene.name == scene &&
                        go.name.IndexOf("penitence", StringComparison.OrdinalIgnoreCase) >= 0) { hasPenitence = true; break; }
                }
            if (!hasPenitence) return;                         // not the statue scene; don't spam
            dumpedScenes.Add(scene);

            L.LogInfo($"[Penitence][MAP] ==== scene {scene}: penitence/gate/trigger objects ====");
            int lines = 0;

            // Interactables + Gates (state fields)
            void DumpComp(UnityEngine.Object[] arr, Func<object, string> fields)
            {
                if (arr == null) return;
                foreach (var o in arr)
                {
                    if (lines >= 60) return;
                    var go = (o as Component)?.gameObject;
                    if (go == null || go.scene.name != scene) continue;
                    string n = go.name;
                    if (!Matches(n)) continue;
                    L.LogInfo($"[Penitence][MAP]   {o.GetType().Name} '{n}' active={go.activeInHierarchy} {fields(o)}");
                    lines++;
                }
            }
            DumpComp(SafeGet(() => Resources.FindObjectsOfTypeAll(interactableType)) as UnityEngine.Object[],
                     o => $"Consumed={SafeGet(() => pConsumed?.GetValue(o, null))} enabled={(o as Behaviour)?.enabled}");
            if (gateType != null)
                DumpComp(SafeGet(() => Resources.FindObjectsOfTypeAll(gateType)) as UnityEngine.Object[],
                         o => $"open={SafeGet(() => fGateOpen?.GetValue(o))} Locked={SafeGet(() => pGateLocked?.GetValue(o, null))}");

            // PlayMaker FSMs (name + current state) - the real logic
            if (fsmType != null)
            {
                var fsms = SafeGet(() => Resources.FindObjectsOfTypeAll(fsmType)) as UnityEngine.Object[];
                if (fsms != null)
                    foreach (var f in fsms)
                    {
                        if (lines >= 90) break;
                        var go = (f as Component)?.gameObject;
                        if (go == null || go.scene.name != scene) continue;
                        string fsmName = SafeGet(() => pFsmName?.GetValue(f, null)) as string ?? "";
                        if (!Matches(go.name) && !Matches(fsmName)) continue;
                        string state = SafeGet(() => pActiveState?.GetValue(f, null)) as string ?? "?";
                        L.LogInfo($"[Penitence][MAP]   FSM '{fsmName}' state='{state}' on '{go.name}' active={go.activeInHierarchy}");
                        lines++;
                    }
            }
            L.LogInfo($"[Penitence][MAP] ==== end {scene} ({lines} objects) ====");
        }

        static bool Matches(string s)
        {
            if (string.IsNullOrEmpty(s)) return false;
            foreach (var k in DumpKeywords) if (s.IndexOf(k, StringComparison.OrdinalIgnoreCase) >= 0) return true;
            return false;
        }

        // Put the "penitence decision" flags back to their fresh/unresolved values so the statue
        // stays available. Only writes a flag that's actually set; the active penitence is untouched.
        void ResetDecisionFlags(string scene)
        {
            object events = SafeGet(() => pCoreEvents?.GetValue(null, null));
            if (events == null || mSetFlag == null || mGetFlag == null) return;
            foreach (var flag in DecisionFlags)
            {
                if (!(SafeGet(() => mGetFlag.Invoke(events, new object[] { flag })) is bool cur) || !cur) continue;
                SafeInvoke(() => mSetFlag.Invoke(events, new object[] { flag, false, false }));
                L.LogInfo($"[Penitence] reset flag '{flag}' -> false to keep the statue available ({scene}).");
            }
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
                if (abProp == null || !(SafeGet(() => abProp.GetValue(p, null)) is bool ab) || !ab) continue;

                SafeInvoke(() => abProp.SetValue(p, false, null));
                abandonedId = SafeGet(() => p.GetType().GetProperty("Id", BindingFlags.Public | BindingFlags.Instance)
                                             ?.GetValue(p, null)) as string;
                L.LogInfo($"[Penitence] cleared 'abandoned' marker on {abandonedId ?? "?"} ({scene}).");
            }
            if (abandonedId == null) return;                   // nothing was abandoned

            object current = mGetCurrent == null ? null : SafeGet(() => mGetCurrent.Invoke(mgr, null));
            if (current != null) return;                       // already have a penitence; keep it
            if (mActivateById == null) return;

            string id = abandonedId;
            SafeInvoke(() => mActivateById.Invoke(mgr, new object[] { id }));
            L.LogInfo($"[Penitence] no active penitence; re-activated {id} so the statue stays usable ({scene}).");
        }

        // Belt-and-braces: un-consume / reactivate any penitence statue a stuck save disabled.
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
                if (raise == null) return true;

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
