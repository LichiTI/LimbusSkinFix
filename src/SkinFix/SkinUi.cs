using System;
using System.Collections.Generic;
using HarmonyLib;
using MainUI;
using TMPro;
using UnityEngine;

namespace SkinFix;

// 0.4.26: inject a small "always second form" toggle into the skin selection view.
// The button is cloned from an existing UIButton so it keeps the game's font/style, and is
// shown only when the currently selected skin has a second-form appearance in the catalog.
static class SkinUi
{
    sealed class State
    {
        public FormationSwitchableSkinView View;
        public GameObject Root;
        public UIButton Button;
        public TextMeshProUGUI Label;
        public int LastSkinId = -1;
        public bool LastHas;
        public bool LastOn;
    }

    static readonly Dictionary<IntPtr, State> ByView = new();
    static readonly Dictionary<IntPtr, State> ByButton = new();
    static readonly HashSet<IntPtr> Warned = new();

    static void Patch(Harmony h, Type type, string name, string before = null, string after = null)
    {
        try
        {
            var m = AccessTools.DeclaredMethod(type, name) ?? throw new MissingMethodException(name);
            h.Patch(m,
                prefix: before == null ? null : new HarmonyMethod(typeof(SkinUi), before),
                postfix: after == null ? null : new HarmonyMethod(typeof(SkinUi), after));
            Plugin.L.LogInfo($"[SkinFix] skin-ui hooked {type.Name}.{name}");
        }
        catch (Exception e) { Plugin.L.LogWarning($"[SkinFix] skin-ui hook {name}: {e.Message}"); }
    }

    internal static void Install(Harmony h)
    {
        Patch(h, typeof(FormationSwitchableSkinView), "SetData", after: nameof(AfterSetData));
        Patch(h, typeof(FormationSwitchableSkinView), "UpdateInfoUI", after: nameof(AfterUpdateInfoUI));
        Patch(h, typeof(FormationSwitchableSkinView), "UpdateIllustrationPanel", after: nameof(AfterUpdateIllustrationPanel));
        Patch(h, typeof(FormationSwitchableSkinView), "OnDestroy", after: nameof(OnViewDestroy));
        Patch(h, typeof(UIButton), "OnClick", before: nameof(BeforeUiButtonClick));
        Patch(h, typeof(UIButton), "OnClickIfAvailable", before: nameof(BeforeUiButtonClick));
    }

    static void AfterSetData(FormationSwitchableSkinView __instance)
    {
        try
        {
            EnsureButton(__instance);
            Refresh(__instance);
        }
        catch (Exception e) { Plugin.L.LogWarning("[SkinFix] skin-ui SetData: " + e.Message); }
    }

    static void AfterUpdateInfoUI(FormationSwitchableSkinView __instance)
    {
        try { EnsureButton(__instance); Refresh(__instance); }
        catch (Exception e) { Plugin.L.LogWarning("[SkinFix] skin-ui UpdateInfoUI: " + e.Message); }
    }

    static void AfterUpdateIllustrationPanel(FormationSwitchableSkinView __instance)
    {
        try { EnsureButton(__instance); Refresh(__instance); }
        catch (Exception e) { Plugin.L.LogWarning("[SkinFix] skin-ui UpdateIllustrationPanel: " + e.Message); }
    }

    static void OnViewDestroy(FormationSwitchableSkinView __instance)
    {
        try
        {
            if (__instance == null) return;
            if (ByView.Remove(__instance.Pointer, out var st) && st != null)
            {
                if (st.Button != null) ByButton.Remove(st.Button.Pointer);
            }
        }
        catch { }
    }

    static UIButton PickTemplate(FormationSwitchableSkinView view)
    {
        if (view == null) return null;
        foreach (var b in new[] { view._unequipAllButton, view._closeUpButton, view._getConditionButton, view._mainButton })
        {
            if (b == null) continue;
            try { if (b.gameObject != null) return b; } catch { }
        }
        return null;
    }

    static void EnsureButton(FormationSwitchableSkinView view)
    {
        if (view == null) return;
        var vp = view.Pointer;
        if (ByView.TryGetValue(vp, out var existing) && existing != null)
        {
            bool alive = false;
            try { alive = existing.Root != null && existing.Button != null; } catch { }
            if (alive) return;
            if (existing.Button != null) ByButton.Remove(existing.Button.Pointer);
            ByView.Remove(vp);
        }

        var template = PickTemplate(view);
        if (template == null)
        {
            if (Warned.Add(vp)) Plugin.L.LogWarning("[SkinFix] skin-ui: no template UIButton found on FormationSwitchableSkinView");
            return;
        }

        try
        {
            var tgo = template.gameObject;
            if (tgo == null) return;
            var parent = tgo.transform.parent;
            UnityEngine.Object obj = UnityEngine.Object.Instantiate((UnityEngine.Object)tgo);
            var go = obj == null ? null : obj.TryCast<GameObject>();
            if (go == null) { Plugin.L.LogWarning("[SkinFix] skin-ui: clone returned null"); return; }
            go.name = "SkinFixAlwaysSecondFormButton";
            go.transform.SetParent(parent, false);
            go.SetActive(true);

            var tr = tgo.GetComponent<RectTransform>();
            var cr = go.GetComponent<RectTransform>();
            if (tr != null && cr != null)
            {
                cr.anchorMin = tr.anchorMin;
                cr.anchorMax = tr.anchorMax;
                cr.pivot = tr.pivot;
                cr.sizeDelta = tr.sizeDelta;
                float dy = Mathf.Max(48f, tr.sizeDelta.y + 8f);
                cr.anchoredPosition = new Vector2(tr.anchoredPosition.x, tr.anchoredPosition.y + dy);
                Plugin.L.LogInfo($"[SkinFix] skin-ui template={tgo.name} pos={tr.anchoredPosition} size={tr.sizeDelta} -> injected pos={cr.anchoredPosition}");
            }

            var btn = go.GetComponent<UIButton>();
            if (btn != null)
            {
                try { btn._onClick?.RemoveAllListeners(); } catch { }
                try { btn._onLongClick?.RemoveAllListeners(); } catch { }
            }
            var label = go.GetComponentInChildren<TextMeshProUGUI>();
            if (label == null)
                Plugin.L.LogWarning("[SkinFix] skin-ui: cloned button has no TextMeshProUGUI label");

            var st = new State { View = view, Root = go, Button = btn, Label = label };
            ByView[vp] = st;
            if (btn != null) ByButton[btn.Pointer] = st;
            Plugin.L.LogInfo($"[SkinFix] skin-ui injected button view=0x{vp.ToInt64():X} btn={(btn != null)} label={(label != null)}");
        }
        catch (Exception e) { Plugin.L.LogWarning("[SkinFix] skin-ui create button failed: " + e.Message); }
    }

    static int SelectedSkinId(FormationSwitchableSkinView view)
    {
        try
        {
            var data = view?._currentSelectSkin;
            return data == null ? 0 : data.SkinId;
        }
        catch { return 0; }
    }

    static void Refresh(FormationSwitchableSkinView view)
    {
        if (view == null) return;
        if (!ByView.TryGetValue(view.Pointer, out var st) || st == null) return;
        bool alive = false;
        try { alive = st.Root != null; } catch { }
        if (!alive) return;

        int skinId = SelectedSkinId(view);
        bool has = skinId > 0 && Plugin.SkinHasSecondForm(skinId);
        bool on = has && Plugin.IsAlwaysSecondForm(skinId);

        try { if (st.Root.activeSelf != has) st.Root.SetActive(has); } catch { }
        if (st.Label != null)
        {
            try { st.Label.text = on ? "常驻第二形态：开" : "常驻第二形态：关"; } catch { }
        }
        if (st.LastSkinId != skinId || st.LastHas != has || st.LastOn != on)
        {
            st.LastSkinId = skinId;
            st.LastHas = has;
            st.LastOn = on;
            Plugin.L.LogInfo($"[SkinFix] skin-ui refresh skin={skinId} hasSecond={has} alwaysSecond={on}");
        }
    }

    static void Toggle(FormationSwitchableSkinView view)
    {
        if (view == null) return;
        int skinId = SelectedSkinId(view);
        if (skinId <= 0 || !Plugin.SkinHasSecondForm(skinId))
        {
            Plugin.L.LogInfo($"[SkinFix] skin-ui click ignored skin={skinId} (no second form)");
            return;
        }
        bool next = !Plugin.IsAlwaysSecondForm(skinId);
        Plugin.SetAlwaysSecondForm(skinId, next);
        Plugin.L.LogInfo($"[SkinFix] skin-ui toggle skin={skinId} alwaysSecond={next}");
        Refresh(view);
    }

    static bool BeforeUiButtonClick(UIButton __instance, bool isLong)
    {
        try
        {
            if (__instance == null) return true;
            if (!ByButton.TryGetValue(__instance.Pointer, out var st) || st == null) return true;
            Toggle(st.View);
            return false; // suppress the cloned template's original click handler
        }
        catch (Exception e)
        {
            Plugin.L.LogWarning("[SkinFix] skin-ui click: " + e.Message);
            return true;
        }
    }
}
