using System;
using System.Reflection;
using BepInEx;
using BepInEx.Logging;
using HarmonyLib;

namespace BlasPenitenceSwapper
{
    // Blasphemous "swap penitence at the statue" mod.
    //
    // The Confessor statue is a PlayMaker FSM. PenitenceCheckCurrent branches on whether you
    // already have a penitence:
    //   - no penitence  -> it opens the CHOOSE widget (pick PE01 / PE02 / PE03, or none)
    //   - has penitence -> it opens the ABANDON widget (give up the one you have, nothing else)
    // That second branch is why, once you've committed to a penitence - and always in True
    // Torment (New Game Plus) - the statue only ever lets you drop it, never switch.
    //
    // Both widgets are opened through Gameplay.UI.UIController. Two small Harmony patches turn
    // the statue into a full penitence swapper, using only the game's own code to apply changes:
    //
    //   1) UIController.ShowAbandonPenitenceWidget -> redirect to ShowChoosePenitenceWidget, so
    //      the statue ALWAYS opens the choose menu even when a penitence is already active. The
    //      choose menu's buttons call the real Core.PenitenceManager.ActivatePExx(), so the swap
    //      is done entirely by native game code.
    //
    //   2) ChoosePenitenceWidget.ContinueWithNoPenitenceAndClose -> also clear the current
    //      penitence, so picking "No Penitence" at the statue truly removes it. This is a no-op
    //      during a normal new-game selection (there is nothing active to clear yet).
    //
    // Nothing is bound to a key and there is no custom UI - you just walk up to the statue and
    // use it. The change persists on the next save, exactly as the statue always did.
    [BepInPlugin("local.blasphemous.penitenceswapper", "Blasphemous Penitence Swapper", "1.0.0")]
    public class PenitenceSwapper : BaseUnityPlugin
    {
        const string UIControllerName = "Gameplay.UI.UIController";
        const string ChooseWidgetName  = "Gameplay.UI.Others.MenuLogic.ChoosePenitenceWidget";

        internal static ManualLogSource L;

        void Awake()
        {
            L = Logger;
            var harmony = new Harmony("local.blasphemous.penitenceswapper");

            int patched = 0;
            patched += TryPatch(harmony, UIControllerName + ":ShowAbandonPenitenceWidget",
                                 nameof(Patches.RedirectAbandonToChoose));
            patched += TryPatch(harmony, ChooseWidgetName + ":ContinueWithNoPenitenceAndClose",
                                 nameof(Patches.ClearPenitenceWhenNoneChosen));

            if (patched == 2)
                L.LogInfo("[Penitence] ready - the Confessor statue now lets you choose any penitence (or none), including in True Torment.");
            else
                L.LogWarning($"[Penitence] only {patched}/2 patches applied - the game's penitence API may have changed; statue swapping may not work.");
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
        // 1) The statue asked to show the abandon-only widget -> show the choose widget instead.
        //    __0 / __1 are the FSM continuation callbacks the statue passed in (fired after the
        //    player acts / backs out). Forward them unchanged so the statue interaction still
        //    closes correctly whichever option is picked.
        internal static bool RedirectAbandonToChoose(object __instance, Action __0, Action __1)
        {
            var show = __instance.GetType().GetMethod("ShowChoosePenitenceWidget",
                BindingFlags.Public | BindingFlags.Instance, null,
                new[] { typeof(Action), typeof(Action) }, null);
            if (show == null)
            {
                PenitenceSwapper.L.LogWarning("[Penitence] ShowChoosePenitenceWidget not found; leaving the abandon widget as-is.");
                return true;   // couldn't redirect - fall back to the original abandon flow
            }
            show.Invoke(__instance, new object[] { __0, __1 });
            return false;      // skip the original: don't open the abandon widget
        }

        // 2) "No Penitence" confirmed at the statue -> actually deactivate the current penitence.
        //    Runs before the widget's own close/continue. No-op when nothing is active, so the
        //    normal first-time new-game selection is unaffected.
        internal static void ClearPenitenceWhenNoneChosen()
        {
            try
            {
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
