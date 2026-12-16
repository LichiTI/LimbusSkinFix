using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Text.RegularExpressions;
using HarmonyLib;
using SkinSystem;

namespace SkinFix;

// Fix B (generic). No per-personality code:
//  1. second-form appearance of a skin = another "<skinId>_*Appearance" asset in the Addressables catalog
//     (prefer names containing "Awaken"), e.g. 10314 -> 10314_Donquixote_Index_Disciple_AwakenAppearance
//  2. "transformed" = the wearer's own unit script reports it (_isTransformed / IsTransformed()), checked
//     after every CheckTransform on any UnitScriptBase subclass
//  3. the actual swap is done on the next BattleUnitView.Update (main thread, view ready)
static class SecondForm
{
    static readonly Dictionary<int, List<string>> AppearancesById = new();
    static readonly string[] SecondFormHints = { "Awaken", "Perfect", "Transform", "Phase2", "2nd", "Second" };
    static readonly Dictionary<Type, Func<object, bool?>> StateReaders = new();
    static readonly Dictionary<IntPtr, bool> LastState = new();
    static readonly Dictionary<IntPtr, (string target, bool requested, int waitFrames)> Pending = new();
    // After a successful switch, keep guarding: the wearer's own transform intro can re-activate
    // the first-form GameObject directly (without going through ChangeAppearance), so we re-assert
    // the target appearance whenever the active one is wrong.
    static readonly Dictionary<IntPtr, (string target, int cooldown)> Guarded = new();
    static readonly HashSet<IntPtr> Preloaded = new();
    static readonly HashSet<IntPtr> IntroRequests = new();
    static readonly HashSet<IntPtr> IdleResetPending = new();

    internal static void Forget(BattleUnitView view)
    {
        var key = view.Pointer;
        IntroRequests.Remove(key);
        LastState.Remove(key);
        Pending.Remove(key);
        Guarded.Remove(key);
        Preloaded.Remove(key);
        IdleResetPending.Remove(key);
        IntroAdapt.Forget(view);
    }

    public static void LoadCatalog()
    {
        try
        {
            var root = Path.GetDirectoryName(Path.GetDirectoryName(Path.GetDirectoryName(typeof(SecondForm).Assembly.Location)));
            var cat = Path.Combine(root, "LimbusCompany_Data", "StreamingAssets", "aa", "catalog.bin");
            var text = System.Text.Encoding.ASCII.GetString(File.ReadAllBytes(cat));
            foreach (Match m in Regex.Matches(text, @"(\d{5})_[A-Za-z0-9_]+?Appearance(?![A-Za-z0-9_])"))
            {
                int id = int.Parse(m.Groups[1].Value);
                if (!AppearancesById.TryGetValue(id, out var l)) AppearancesById[id] = l = new List<string>();
                if (!l.Contains(m.Value)) l.Add(m.Value);
            }
            int multi = 0;
            foreach (var kv in AppearancesById) if (kv.Value.Count > 1) multi++;
            Plugin.L.LogInfo($"[SkinFix] appearance catalog: {AppearancesById.Count} ids, {multi} have more than one appearance");
            foreach (var id in new[] { 10314, 11009, 11016 })
                if (AppearancesById.TryGetValue(id, out var l)) Plugin.L.LogInfo($"[SkinFix]   {id}: {string.Join(", ", l)}");
        }
        catch (Exception e) { Plugin.L.LogWarning("[SkinFix] catalog load failed: " + e.Message); }
    }

    // Generic: the skin's second form is another appearance under the same id.
    // Prefer a name with a second-form hint; otherwise accept it only if it is the single alternative.
    internal static bool HasSecondFormId(int skinId)
    {
        return skinId > 0 && AppearancesById.TryGetValue(skinId, out var list) && list != null && list.Count > 1;
    }

    internal static string PickSecondForm(SkinStaticData skin)
    {
        if (!AppearancesById.TryGetValue(skin.skinId, out var all)) return null;
        var baseId = skin.GetAppearanceId();
        var alts = all.FindAll(n => n != baseId);
        if (alts.Count == 0) return null;
        foreach (var hint in SecondFormHints)
        {
            var hit = alts.Find(n => n.Contains(hint));
            if (hit != null) return hit;
        }
        return alts.Count == 1 ? alts[0] : null;
    }

    static Func<object, bool?> Reader(Type t)
    {
        if (StateReaders.TryGetValue(t, out var r)) return r;
        r = null;
        foreach (var name in new[] { "_isTransformed", "isTransformed", "IsTransformed" })
        {
            // plain reflection instead of AccessTools: misses are expected and should not log HarmonyX warnings
            var p = t.GetProperty(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            if (p != null && p.PropertyType == typeof(bool)) { r = o => (bool)p.GetValue(o); break; }
            var m = t.GetMethod(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic, null, Type.EmptyTypes, null);
            if (m != null && m.ReturnType == typeof(bool)) { r = o => (bool)m.Invoke(o, null); break; }
        }
        StateReaders[t] = r;
        Plugin.L.LogInfo($"[SkinFix] {t.Name}: transform state reader {(r == null ? "NOT FOUND" : "ok")}");
        return r;
    }

    public static void AfterCheckTransform(UnitScriptBase __instance, object[] __args)
    {
        try
        {
            if (!Plugin.SecondFormFix.Value || __instance == null) return;
            var unit = (__args != null && __args.Length > 0 ? __args[0] as BattleUnitModel : null);
            var player = unit?.TryCast<BattleUnitModel_Player>();
            var skin = player?.GetSkinData();
            if (skin == null) return;                                        // not wearing a skin
            var second = PickSecondForm(skin);
            if (second == null) return;                                      // skin has no second form

            var typed = Il2CppObjectCast(__instance);
            var read = Reader(typed.GetType());
            var state = read?.Invoke(typed);
            if (state == null) return;

            var view = __instance.GetView();
            if (view == null) return;
            ApplyState(view, skin, typed, state.Value);
        }
        catch (Exception e) { Plugin.L.LogWarning("[SkinFix] second-form check error: " + e.Message); }
    }

    // Shared by CheckTransform and the per-frame poll. The 11016 script can flip _isTransformed
    // without another CheckTransform callback (e.g. 11016 wearing 11009 skin); polling catches it.
    static void ApplyState(BattleUnitView view, SkinStaticData skin, object typed, bool transformed)
    {
        if (view == null || skin == null || typed == null) return;
        var second = PickSecondForm(skin);
        if (second == null) return;
        var key = view.Pointer;
        SkinPairs.SetTransformed(skin.skinId, transformed);
        IntroAdapt.NoteSkin(key, skin.skinId, skin.GetAppearanceId());

        // preload the second-form appearance as early as possible: appearances added mid-transformation
        // miss battle-start initialization (animation rig setup) and the unit freezes.
        // 0.4.10: restore preload for 11009+11016 too. Native 11016 PlayTransformIntro enters with
        // hasTransformedAppearance=True; deferring Perfect made the intro coroutine exit on its first frame.
        if (!Preloaded.Contains(key))
        {
            Preloaded.Add(key);
            bool has = false;
            var apps = view.GetAllAppearances();
            if (apps != null)
                for (int i = 0; i < apps.Count; i++)
                    if (apps[i] != null && apps[i].name.StartsWith(second)) { has = true; break; }
            if (!has)
            {
                Plugin.L.LogInfo($"[SkinFix] preloading second-form appearance {second}");
                try { view.AddSubAppearance(second); } catch (Exception e) { Plugin.L.LogWarning("[SkinFix] preload failed: " + e.Message); }
            }
        }

        if (LastState.TryGetValue(key, out var prev) && prev == transformed) return;
        LastState[key] = transformed;

        string target = transformed ? second : skin.GetAppearanceId();
        Pending[key] = (target, false, 0);
        Guarded.Remove(key);
        IntroRequests.Remove(key);
        if (transformed && skin.skinId == 11016 && typed is UnitScript_11009 && !Plugin.AlwaysSecondForm.Contains(11016))
            IntroRequests.Add(key);
        else IntroAdapt.Cancel(view);
        Plugin.L.LogInfo($"[SkinFix] {typed.GetType().Name} transformed={transformed} skin={skin.skinId} -> queue appearance {target} intro={IntroRequests.Contains(key)}");
    }

    // Lightweight per-frame fallback for a red-god wearer (11016) with a foreign skin. This is
    // required for 11016 wearing 11009 (Dawn) skin: 11016's _isTransformed can change during its
    // own transform presentation without CheckTransform running again, so the skin's Awaken
    // appearance must be queued from the actual field value.
    static void PollWearerState(BattleUnitView view)
    {
        try
        {
            var player = view?._unitModel?.TryCast<BattleUnitModel_Player>();
            var skin = player?.GetSkinData();
            if (player == null || skin == null) return;
            int origin = 0, unit = 0;
            try { origin = player.GetOriginUnitID(); unit = player.GetUnitID(); } catch { }
            if (origin != 11016 && unit != 11016) return;
            var scripts = player._unitScripts;
            if (scripts == null) return;
            for (int i = 0; i < scripts.Count; i++)
            {
                var s = scripts[i]?.TryCast<UnitScript_11016>();
                if (s == null) continue;
                bool state = false;
                try { state = s._isTransformed; } catch { return; }
                ApplyState(view, skin, s, state);
                return;
            }
        }
        catch { }
    }

    // Interop returns the base wrapper; re-wrap as the most derived interop type so fields are visible.
    static object Il2CppObjectCast(UnitScriptBase o)
    {
        var il2cppType = o.GetIl2CppType();
        var full = il2cppType.FullName;
        var managed = typeof(UnitScriptBase).Assembly.GetType(full);
        if (managed == null || managed == typeof(UnitScriptBase)) return o;
        return Activator.CreateInstance(managed, o.Pointer);
    }

    static string ActiveAppearanceName(BattleUnitView view)
    {
        var apps = view.GetAllAppearances();
        if (apps == null) return null;
        for (int i = 0; i < apps.Count; i++)
        {
            var a = apps[i];
            if (a == null) continue;
            try { if (a.gameObject != null && a.gameObject.activeSelf) return a.name; } catch { }
        }
        return null;
    }

    static void ResetMotionToIdle(BattleUnitView view, string why)
    {
        try
        {
            var app = view?._curAppearance;
            if (app == null) return;
            try { app.IsRunningTimeline = false; } catch { }
            try { app.ResetTimeline(); } catch { }
            try { if (view._isStopMove) view.SetStopMove(false); } catch { }
            try
            {
                app.ChangeMotion(MOTION_DETAIL.Idle, true, 0, false, null, false);
                Plugin.L.LogInfo($"[SkinFix] post-transform idle reset app={app.name} ({why})");
            }
            catch (Exception e) { Plugin.L.LogWarning("[SkinFix] post-transform idle reset failed: " + e.Message); }
        }
        catch (Exception e) { Plugin.L.LogWarning("[SkinFix] reset motion helper failed: " + e.Message); }
    }

    public static void ApplyPending(BattleUnitView view)
    {
        if (view == null) return;
        try
        {
            var key = view.Pointer;
            PollWearerState(view);
            if (IdleResetPending.Remove(key)) ResetMotionToIdle(view, "post-switch");

            // guard pass: the wearer's transform intro / timeline may re-activate the first form
            // without any ChangeAppearance call; re-assert the desired appearance
            if (Guarded.TryGetValue(key, out var g) && !Pending.ContainsKey(key))
            {
                if (g.cooldown > 0) { Guarded[key] = (g.target, g.cooldown - 1); }
                else
                {
                    var active = ActiveAppearanceName(view);
                    if (active != null && !active.StartsWith(g.target))
                    {
                        bool targetLoaded = false;
                        var apps = view.GetAllAppearances();
                        if (apps != null)
                            for (int i = 0; i < apps.Count; i++)
                                if (apps[i] != null && apps[i].name.StartsWith(g.target)) { targetLoaded = true; break; }
                        if (targetLoaded)
                        {
                            Plugin.L.LogInfo($"[SkinFix] guard: active appearance is {active}, re-applying {g.target}");
                            view.ChangeAppearance(g.target, true);
                            IdleResetPending.Add(key);
                            Guarded[key] = (g.target, 30); // don't fight every frame if something reverts it again
                        }
                    }
                }
            }

            if (!Pending.TryGetValue(key, out var p)) return;

            if (IntroAdapt.Waiting(view)) return;

            bool loaded = false;
            var apps2 = view.GetAllAppearances();
            if (apps2 != null)
                for (int i = 0; i < apps2.Count; i++)
                    if (apps2[i] != null && apps2[i].name.StartsWith(p.target)) { loaded = true; break; }

            if (!loaded)
            {
                if (!p.requested)
                {
                    Plugin.L.LogInfo($"[SkinFix] loading appearance {p.target}");
                    view.AddSubAppearance(p.target);
                    Pending[key] = (p.target, true, 0);
                }
                else if (++p.waitFrames > 600)
                {
                    Plugin.L.LogWarning($"[SkinFix] appearance {p.target} did not load, giving up");
                    Pending.Remove(key);
                }
                else Pending[key] = p;
                return;
            }

            // Native 11016 enters PlayTransformIntro with hasTransformedAppearance=True, so run the intro
            // only after the second-form appearance is loaded (and preloaded at battle start).
            if (IntroRequests.Remove(key) && IntroAdapt.TryReplayIntro(view)) return;
            if (p.target.StartsWith("11016_") && view._curAppearance?.name?.StartsWith(p.target) == true
                && view._curAppearance.gameObject.activeInHierarchy)
            {
                Pending.Remove(key);
                Guarded[key] = (p.target, 0);
                return;
            }
            view.ChangeAppearance(p.target, true);
            Plugin.L.LogInfo($"[SkinFix] switched to {p.target}");
            IdleResetPending.Add(key);
            Pending.Remove(key);
            Guarded[key] = (p.target, 0);
        }
        catch (Exception e)
        {
            Plugin.L.LogWarning("[SkinFix] apply second form failed: " + e.Message);
            IntroRequests.Remove(view.Pointer);
            IntroAdapt.Cancel(view);
            Pending.Remove(view.Pointer);
        }
    }
}
