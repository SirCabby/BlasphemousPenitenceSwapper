using System;
using System.Reflection;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using UnityEngine;

namespace BlasPenitenceSwapper
{
    // Blasphemous penitence swapper.
    //
    // The three penitences live on Framework.Managers.PenitenceManager (reached via the
    // static Core.PenitenceManager). The manager exposes everything we need directly:
    //   ActivatePE01() / ActivatePE02() / ActivatePE03()  -> set the current penitence
    //   DeactivateCurrentPenitence()                      -> clear it (the "no penitence" option)
    //   GetCurrentPenitence() : IPenitence  (.Id => "PE01"|"PE02"|"PE03")
    //
    // Each ActivatePExx swaps currentPenitence and runs its Activate() (which touches
    // Core.Logic.Penitent.Stats), so it only makes sense in-game. The choice is written to
    // the manager immediately and persists on the next save (rest at a Prie Dieu).
    //
    // In True Torment (New Game Plus) the Confessor statue only offers to *abandon* a chosen
    // penitence, never to pick one. Calling the manager directly sidesteps the statue's gate,
    // so you can select any of the three (or none) at any time, in any mode.
    [BepInPlugin("local.blasphemous.penitenceswapper", "Blasphemous Penitence Swapper", "1.0.0")]
    public class PenitenceSwapper : BaseUnityPlugin
    {
        const string CoreName     = "Framework.Managers.Core";
        const string PenitentName = "Gameplay.GameControllers.Penitent.Penitent";   // the player; only exists in-game
        const string MgrName      = "Framework.Managers.PenitenceManager";
        const string LocName      = "I2.Loc.ScriptLocalization+UI_Penitences";       // in-game display names

        // Option order for the menu / overlay. null id == "no penitence" (Deactivate).
        static readonly string[] Ids = { "PE01", "PE02", "PE03", null };
        // Fallbacks if the localized name can't be read. The PE0x id (authoritative) leads,
        // so the label is still correct even if the descriptor drifts.
        static readonly string[] Fallback =
        {
            "PE01  Bleeding Heart",
            "PE02  Unwavering Faith",
            "PE03  True Guilt",
            "No Penitence",
        };
        // Localization terms: PExx_NAME for the three, NO_PENITENCE for the fourth.
        static readonly string[] LocProps = { "PE01_NAME", "PE02_NAME", "PE03_NAME", "NO_PENITENCE" };

        static ManualLogSource L;

        ConfigEntry<KeyCode> cfgOverlayKey;
        ConfigEntry<KeyCode> cfgMenuKey;
        ConfigEntry<bool>    cfgOverlayOn;

        Type coreType, penitentType, locType;
        PropertyInfo pCoreMgr;   // static Core.PenitenceManager
        MethodInfo mPE01, mPE02, mPE03, mDeactivate, mGetCurrent;

        readonly string[] names = (string[])Fallback.Clone();
        bool namesResolved;

        bool overlayOn;
        bool inGame;
        float gateAccum;
        string currentId;   // cached IPenitence.Id (or null for none); refreshed on the gate tick

        bool menuOpen;
        int selected;

        GUIStyle overlayStyle, shadowStyle, panelTitle, panelHint, rowStyle;
        Texture2D panelBg, rowBg;

        void Awake()
        {
            L = Logger;
            cfgOverlayKey = Config.Bind("Keys",    "Overlay", KeyCode.F4, "Toggle the on-screen penitence overlay.");
            cfgMenuKey    = Config.Bind("Keys",    "SwapMenu", KeyCode.F5, "Open / close the penitence swap menu.");
            cfgOverlayOn  = Config.Bind("Overlay", "ShowOnStart", true,   "Show the overlay as soon as a save is loaded.");
            overlayOn = cfgOverlayOn.Value;

            coreType     = FindType(CoreName);
            penitentType = FindType(PenitentName);
            locType      = FindType(LocName);

            if (coreType != null)
                pCoreMgr = coreType.GetProperty("PenitenceManager",
                    BindingFlags.Public | BindingFlags.Static | BindingFlags.FlattenHierarchy);

            var mgrType = pCoreMgr != null ? pCoreMgr.PropertyType : FindType(MgrName);
            var ip = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
            if (mgrType != null)
            {
                mPE01       = mgrType.GetMethod("ActivatePE01", ip, null, Type.EmptyTypes, null);
                mPE02       = mgrType.GetMethod("ActivatePE02", ip, null, Type.EmptyTypes, null);
                mPE03       = mgrType.GetMethod("ActivatePE03", ip, null, Type.EmptyTypes, null);
                mDeactivate = mgrType.GetMethod("DeactivateCurrentPenitence", ip, null, Type.EmptyTypes, null);
                mGetCurrent = mgrType.GetMethod("GetCurrentPenitence", ip, null, Type.EmptyTypes, null);
            }

            bool ok = pCoreMgr != null && mPE01 != null && mPE02 != null && mPE03 != null && mDeactivate != null;
            L.LogInfo($"[Penitence] v1.0 ready (net35). manager={ok} penitent={penitentType != null} loc={locType != null}. " +
                      $"{cfgOverlayKey.Value}=overlay  {cfgMenuKey.Value}=swap menu");
            if (!ok) L.LogWarning("[Penitence] penitence manager API not fully resolved - swapping may be unavailable.");
        }

        void Update()
        {
            gateAccum += Time.unscaledDeltaTime;
            if (gateAccum >= 0.5f)
            {
                gateAccum = 0f;
                inGame = IsInGame();
                if (!inGame && menuOpen) menuOpen = false;
                currentId = inGame ? CurrentId() : null;
            }

            if (Input.GetKeyDown(cfgOverlayKey.Value)) { overlayOn = !overlayOn; L.LogInfo($"[Penitence] overlay {(overlayOn ? "ON" : "OFF")}."); }
            if (Input.GetKeyDown(cfgMenuKey.Value))    ToggleMenu();
        }

        // ---- features -----------------------------------------------------------

        void ToggleMenu()
        {
            if (!menuOpen && !inGame) { L.LogInfo("[Penitence] swap menu only available in-game."); return; }
            menuOpen = !menuOpen;
            if (menuOpen)
            {
                ResolveNames();
                currentId = CurrentId();
                selected = IndexOfCurrent();   // start on the active penitence
            }
        }

        void Apply(int idx)
        {
            object mgr = GetManager();
            if (mgr == null) { L.LogWarning("[Penitence] cannot swap - penitence manager not found."); return; }

            MethodInfo m = idx == 0 ? mPE01 : idx == 1 ? mPE02 : idx == 2 ? mPE03 : mDeactivate;
            if (m == null) { L.LogWarning("[Penitence] that option is unavailable (method not resolved)."); return; }

            string before = CurrentName();
            SafeInvoke(() => m.Invoke(mgr, null));
            currentId = CurrentId();   // reflect the change in the overlay right away
            L.LogInfo($"[Penitence] {before} -> {names[idx]}. Rest at a Prie Dieu to save.");
        }

        int IndexOfCurrent()
        {
            for (int i = 0; i < 3; i++) if (Ids[i] == currentId) return i;
            return 3;   // none / unrecognised -> "No Penitence"
        }

        string CurrentId()
        {
            object mgr = GetManager();
            if (mgr == null || mGetCurrent == null) return null;
            object cur = SafeGet(() => mGetCurrent.Invoke(mgr, null));
            if (cur == null) return null;
            var p = cur.GetType().GetProperty("Id", BindingFlags.Public | BindingFlags.Instance);
            return p == null ? null : SafeGet(() => p.GetValue(cur, null)) as string;
        }

        string CurrentName() => names[IndexOfCurrent()];

        // Best-effort: pull the real localized names from the game; keep fallbacks on failure.
        void ResolveNames()
        {
            if (namesResolved || locType == null) return;
            bool any = false;
            for (int i = 0; i < LocProps.Length; i++)
            {
                var p = locType.GetProperty(LocProps[i], BindingFlags.Public | BindingFlags.Static);
                var v = p == null ? null : SafeGet(() => p.GetValue(null, null)) as string;
                if (!string.IsNullOrEmpty(v)) { names[i] = v; any = true; }
            }
            if (any) namesResolved = true;   // retry next open until localization is actually loaded
        }

        bool IsInGame()
        {
            if (penitentType == null) return false;
            return SafeGet(() => UnityEngine.Object.FindObjectOfType(penitentType)) != null;
        }

        // ---- UI -----------------------------------------------------------------

        void OnGUI()
        {
            if (!inGame) return;
            EnsureStyles();
            if (overlayOn) DrawOverlay();
            if (menuOpen) DrawMenu();
        }

        void DrawOverlay()
        {
            string text = "Penitence  " + CurrentName();
            GUI.Label(new Rect(13, 11, 720, 30), text, shadowStyle);
            GUI.Label(new Rect(12, 10, 720, 30), text, overlayStyle);
        }

        void DrawMenu()
        {
            // Keyboard only (no mouse in-game): arrows move, Enter applies, Esc cancels,
            // number keys jump straight to an option. Consume handled keys.
            var e = Event.current;
            bool apply = false, cancel = false;
            if (e != null && e.type == EventType.KeyDown)
            {
                switch (e.keyCode)
                {
                    case KeyCode.UpArrow:     selected = (selected + 3) % 4; e.Use(); break;
                    case KeyCode.DownArrow:   selected = (selected + 1) % 4; e.Use(); break;
                    case KeyCode.Return:
                    case KeyCode.KeypadEnter: apply = true; e.Use(); break;
                    case KeyCode.Escape:      cancel = true; e.Use(); break;
                    case KeyCode.Alpha1: case KeyCode.Keypad1: selected = 0; apply = true; e.Use(); break;
                    case KeyCode.Alpha2: case KeyCode.Keypad2: selected = 1; apply = true; e.Use(); break;
                    case KeyCode.Alpha3: case KeyCode.Keypad3: selected = 2; apply = true; e.Use(); break;
                    case KeyCode.Alpha0: case KeyCode.Keypad0: selected = 3; apply = true; e.Use(); break;
                }
            }

            int current = IndexOfCurrent();
            const float x = 12f, y = 44f, w = 460f, rowH = 26f, pad = 10f;
            float titleH = 26f, hintH = 20f;
            float h = 8f + titleH + 4f + 4 * rowH + 6f + hintH + 8f;
            bool repaint = e != null && e.type == EventType.Repaint;

            if (repaint) GUI.DrawTexture(new Rect(x, y, w, h), panelBg);

            float ry = y + 8f;
            GUI.Label(new Rect(x + pad, ry, w - 2 * pad, titleH), "Swap Penitence", panelTitle);
            ry += titleH + 4f;

            for (int i = 0; i < 4; i++)
            {
                bool sel = i == selected;
                var row = new Rect(x + pad, ry, w - 2 * pad, rowH);
                if (sel && repaint) GUI.DrawTexture(row, rowBg);
                string prefix = sel ? "> " : "    ";
                string suffix = i == current ? "   (current)" : "";
                rowStyle.normal.textColor = sel ? Color.cyan : (i == current ? new Color(0.85f, 0.85f, 0.6f) : Color.white);
                GUI.Label(new Rect(row.x + 4f, row.y + 3f, row.width - 8f, rowH), prefix + names[i] + suffix, rowStyle);
                ry += rowH;
            }
            ry += 6f;
            GUI.Label(new Rect(x + pad, ry, w - 2 * pad, hintH), "Up/Down + Enter = apply    Esc = cancel", panelHint);

            if (apply) { Apply(selected); menuOpen = false; }
            else if (cancel) menuOpen = false;
        }

        void EnsureStyles()
        {
            if (overlayStyle != null) return;
            shadowStyle = new GUIStyle(GUI.skin.label) { fontSize = 20, fontStyle = FontStyle.Bold };
            shadowStyle.normal.textColor = Color.black;
            overlayStyle = new GUIStyle(shadowStyle);
            overlayStyle.normal.textColor = Color.white;

            panelTitle = new GUIStyle(GUI.skin.label) { fontSize = 15, fontStyle = FontStyle.Bold };
            panelTitle.normal.textColor = Color.white;
            panelHint = new GUIStyle(GUI.skin.label) { fontSize = 12 };
            panelHint.normal.textColor = new Color(0.78f, 0.78f, 0.82f);
            rowStyle = new GUIStyle(GUI.skin.label) { fontSize = 15 };
            rowStyle.normal.textColor = Color.white;

            panelBg = MakeTex(new Color(0.10f, 0.10f, 0.13f, 1f));   // fully opaque
            rowBg   = MakeTex(new Color(0.20f, 0.22f, 0.30f, 1f));
        }

        static Texture2D MakeTex(Color c)
        {
            var t = new Texture2D(1, 1, TextureFormat.RGBA32, false);
            t.SetPixel(0, 0, c);
            t.Apply();
            return t;
        }

        // ---- manager resolution -------------------------------------------------

        // Core.PenitenceManager is a static property returning the process-lifetime singleton;
        // the getter is trivial, so fetch live rather than caching a reference that could go stale.
        object GetManager()
        {
            return pCoreMgr == null ? null : SafeGet(() => pCoreMgr.GetValue(null, null));
        }

        // ---- helpers ------------------------------------------------------------

        static object SafeGet(Func<object> f) { try { return f(); } catch { return null; } }
        static void SafeInvoke(Action a) { try { a(); } catch (Exception e) { L.LogWarning($"[Penitence] invoke failed: {e.Message}"); } }

        static Type FindType(string fullName)
        {
            foreach (var asm in AppDomain.CurrentDomain.GetAssemblies())
            {
                Type t; try { t = asm.GetType(fullName, false); } catch { continue; }
                if (t != null) return t;
            }
            return null;
        }
    }
}
