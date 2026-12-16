using System;
using System.Collections.Generic;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using BepInEx.Unity.IL2CPP;
using HarmonyLib;
using SkinSystem;

namespace SkinFix;

// v0.4: Fix A + Fix B (generic): when the wearer enters its own transformed state, swap to the skin's second-form appearance.
[BepInPlugin("com.limcode.skinfix", "Skin Fix", "0.4.22")]
public class Plugin : BasePlugin
{
    internal static ManualLogSource L;
    internal static Harmony HInstance;
    internal static ConfigEntry<bool> VariantFix;
    internal static ConfigEntry<bool> SecondFormFix;
    internal static readonly HashSet<int> Excluded = new();
    internal static readonly HashSet<int> AlwaysSecondForm = new();

    public override void Load()
    {
        L = Log;
        VariantFix = Config.Bind("SkinFix", "VariantSkillFix", true,
            "皮肤状态下放 1-2/2-2/3-2 等变体技能时，改用皮肤来源人格同档位的变体演出；找不到就保持原版逻辑");
        var excl = Config.Bind("SkinFix", "ExcludeSkinIds", "",
            "不做变体替换的皮肤 ID，逗号分隔。默认为空：所有皮肤都按同一套规则处理");
        foreach (var s in excl.Value.Split(',', StringSplitOptions.RemoveEmptyEntries))
            if (int.TryParse(s.Trim(), out var v)) Excluded.Add(v);
        var always = Config.Bind("SkinFix", "AlwaysSecondFormSkinIds", "",
            "常驻第二形态的皮肤 ID，逗号分隔。填入后该皮肤从一开始就显示第二形态外观（不依赖变身），例如：11016,11009");
        foreach (var s in always.Value.Split(',', StringSplitOptions.RemoveEmptyEntries))
            if (int.TryParse(s.Trim(), out var v)) AlwaysSecondForm.Add(v);

        var h = new Harmony("com.limcode.skinfix");
        Try(h, typeof(SkinStaticData), nameof(SkinStaticData.GetOverridingSkillData), postfix: nameof(Hooks.AfterOverride));
        SecondForm.LoadCatalog();
        Try(h, typeof(SkinStaticData), nameof(SkinStaticData.GetAppearanceId), postfix: nameof(Hooks.AfterGetAppearanceId));
        Try(h, typeof(BattleUnitView), nameof(BattleUnitView.ChangeAppearance), prefix: nameof(Hooks.BeforeChangeAppearance));
        Try(h, typeof(BattleUnitView), nameof(BattleUnitView.ChangeBloomAppearance), prefix: nameof(Hooks.BeforeBloom));
        Try(h, typeof(UnitScript_EGOTransformation), nameof(UnitScript_EGOTransformation.Transform), prefix: nameof(Hooks.BeforeTransform));
        Try(h, typeof(UnitScript_EGOTransformation), nameof(UnitScript_EGOTransformation.ReturnToOriginal), prefix: nameof(Hooks.BeforeReturn));
        // Fix B probes: second forms that do not swap appearances (e.g. 10312 reversed) likely swap Spine skins
        Try(h, typeof(Spine.Skeleton), nameof(Spine.Skeleton.SetSkin), prefix: nameof(Hooks.BeforeSpineSetSkinName), args: new[] { typeof(string) });
        Try(h, typeof(Spine.Skeleton), nameof(Spine.Skeleton.SetSkin), prefix: nameof(Hooks.BeforeSpineSetSkin), args: new[] { typeof(Spine.Skin) });
        Try(h, typeof(CharacterAppearanceAddOnDualSpineSkin), nameof(CharacterAppearanceAddOnDualSpineSkin.SetFrontSkin), prefix: nameof(Hooks.BeforeDualFrontIndex), args: new[] { typeof(int) });
        Try(h, typeof(CharacterAppearanceAddOnDualSpineSkin), nameof(CharacterAppearanceAddOnDualSpineSkin.SetFrontSkin), prefix: nameof(Hooks.BeforeDualFrontName), args: new[] { typeof(string) });
        Try(h, typeof(CharacterAppearanceAddOnDualSpineSkin), nameof(CharacterAppearanceAddOnDualSpineSkin.SwitchFrontSkin), prefix: nameof(Hooks.BeforeDualSwitch));
        SecondFormFix = Config.Bind("SkinFix", "SecondFormFix", true,
            "穿皮肤的人格自己进入变身/形态切换状态时，若皮肤有第二形态外观就切过去，变回来时切回普通皮肤");
        int n = 0;
        foreach (var t in typeof(UnitScriptBase).Assembly.GetTypes())
        {
            if (!t.IsSubclassOf(typeof(UnitScriptBase))) continue;
            // only scripts that override CheckTransform themselves (avoids HarmonyX "Could not find method" warnings)
            System.Reflection.MethodInfo m = null;
            foreach (var mi in t.GetMethods(System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.DeclaredOnly))
                if (mi.Name == "CheckTransform") { m = mi; break; }
            if (m == null) continue;
            try { h.Patch(m, postfix: new HarmonyMethod(typeof(SecondForm), nameof(SecondForm.AfterCheckTransform))); n++; }
            catch (Exception e) { L.LogWarning($"[SkinFix] patch {t.Name}.CheckTransform failed: {e.Message}"); }
        }
        // transform-intro capture: log the cinematic asset/appearance each personality uses when transforming,
        // so we can replay them adapted for skins. Hook every unit script that has PlayTransformIntro.
        foreach (var t in typeof(UnitScriptBase).Assembly.GetTypes())
        {
            if (!t.IsSubclassOf(typeof(UnitScriptBase))) continue;
            System.Reflection.MethodInfo pm = null;
            foreach (var mi in t.GetMethods(System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.DeclaredOnly))
                if (mi.Name == "PlayTransformIntro") { pm = mi; break; }
            if (pm == null) continue;
            try { h.Patch(pm, prefix: new HarmonyMethod(typeof(Hooks), nameof(Hooks.BeforePlayTransformIntro))); L.LogInfo($"[SkinFix] hooked {t.Name}.PlayTransformIntro"); }
            catch (Exception e) { L.LogWarning($"[SkinFix] patch {t.Name}.PlayTransformIntro failed: {e.Message}"); }
        }
        // NOTE: AddressableManager.LoadAssetSyncByKey cannot be patched (IL2CPP backend rejects it)
        // and is not needed anymore - intro assets are captured directly from PlayTransformIntro args.
        L.LogInfo($"[SkinFix] hooked CheckTransform on {n} unit scripts");
        Try(h, typeof(BattleUnitView), "OnDestroy", prefix: nameof(Hooks.BeforeViewDestroy));
        Try(h, typeof(BattleUnitView), "Update", postfix: nameof(Hooks.AfterViewUpdate));
        // 0.4.20: transformed 11009+11016 needs the original 1101607 viewer class, not the baked
        // BattleSkillViewSkin_11016S2. Replace the returned viewer at lookup time.
        Try(h, typeof(BattleUnitView), "GetSkillViewer", postfix: nameof(Hooks.AfterGetSkillViewerInt), args: new[] { typeof(int) });
        Try(h, typeof(BattleUnitView), "GetSkillViewer", postfix: nameof(Hooks.AfterGetSkillViewerLog), args: new[] { typeof(BattleActionLog) });
        // UnitScript_11016 intro lifecycle probes: identify the exact early-exit / cleanup path.
        Try(h, typeof(UnitScript_11016), "CompleteTransformIntro", prefix: nameof(Hooks.Before11016Complete), postfix: nameof(Hooks.After11016Complete));
        Try(h, typeof(UnitScript_11016), "ClearTransformIntro", prefix: nameof(Hooks.Before11016Clear), postfix: nameof(Hooks.After11016Clear));
        Try(h, typeof(UnitScript_11016), "CancelTransformIntro", prefix: nameof(Hooks.Before11016Cancel), postfix: nameof(Hooks.After11016Cancel));
        Try(h, typeof(UnitScript_11016), "SetTransformed", prefix: nameof(Hooks.Before11016SetTransformed));
        Try(h, typeof(UnitScript_11016), "ILimtoQueuedTransformationView_QueueTransformationView", prefix: nameof(Hooks.Before11016Queue), postfix: nameof(Hooks.After11016Queue));
        // 0.4.11 diagnostic probes: find the exact method sequence in the intro's first MoveNext.
        Try(h, typeof(UnitScript_11016), "HasTransformedAppearance", postfix: nameof(Hooks.AfterHasTransformed));
        Try(h, typeof(UnitScript_11016), "IsTransformed", postfix: nameof(Hooks.AfterIsTransformed));
        Try(h, typeof(UnitScript_11016), "IsBattleStartMove", postfix: nameof(Hooks.AfterIsBattleStartMove));
        Try(h, typeof(BattleUnitView), "SetStopMove", prefix: nameof(Hooks.BeforeSetStopMove));
        Try(h, typeof(BattleUnitView), "get_IsStopMove", postfix: nameof(Hooks.AfterGetIsStopMove));
        Try(h, typeof(ViewFocusInfo), "ActiveViewFocus", prefix: nameof(Hooks.BeforeActiveViewFocus));
        Try(h, typeof(UnitScript_11016), "EnsureSupportSkillViewer", prefix: nameof(Hooks.BeforeEnsureSupport));
        Try(h, typeof(UnitScript_11016), "CancelBeforeAttackPresentation", prefix: nameof(Hooks.BeforeCancelBeforeAttack));
        Try(h, typeof(BattleCamManager), "AddFocusingTarget", prefix: nameof(Hooks.BeforeAddFocusingTarget), args: new[] { typeof(ViewFocusInfo) });
        Try(h, typeof(BattleCamManager), "SetFocusingTarget", prefix: nameof(Hooks.BeforeSetFocusingTarget), args: new[] { typeof(ViewFocusInfo) });
        // 0.4.17: remove noisy 0.4.12 field-accessor probes (they generated Il2CppInterop warnings at startup)
        // and replace the manual actor-camera activation with the timeline's own V1 main-camera zoom,
        // guarded against BattleCamManager.ResetZoom until the intro finishes.
        Try(h, typeof(BattleUnitModel), "GetOriginUnitID", postfix: nameof(Hooks.AfterGetOriginUnitID));
        Try(h, typeof(UnitModel), "GetUnitID", postfix: nameof(Hooks.AfterGetUnitID));
        Try(h, typeof(BattleUnitModel_Player), "GetSkinData", postfix: nameof(Hooks.AfterGetSkinData));
        Try(h, typeof(UnitScriptBase), "GetView", postfix: nameof(Hooks.AfterGetView));
        // 0.4.16: keep tracing/guarding local to the manual intro; now block ALL ChangeMotion while
        // ManualLock is active (the game re-issued ChangeMotion(S5) 36 frames after start and restarted
        // the 3.5s timeline before later camera markers could play). Add read-only probes for the
        // timeline camera callbacks so we can see whether zoom/focus clips actually fire.
        Try(h, typeof(SD.CharacterAppearance), "BindTimelineTracks", prefix: nameof(Hooks.BeforeBindTimelineTracks), args: new[] { typeof(UnityEngine.Timeline.TimelineAsset), typeof(bool), typeof(MOTION_DETAIL), typeof(int) });
        Try(h, typeof(SD.CharacterAppearance), "ChangeMotion", prefix: nameof(Hooks.BeforeChangeMotion), args: new[] { typeof(MOTION_DETAIL), typeof(bool), typeof(int), typeof(bool), typeof(Il2CppSystem.Action), typeof(bool) });
        Try(h, typeof(SD.CharacterAppearance), "OnEndTimelineCallBack", prefix: nameof(Hooks.BeforeOnEndTimeline));
        Try(h, typeof(SD.CharacterAppearance), "NotifyTimelineCameraFocus", prefix: nameof(Hooks.BeforeNotifyTimelineCameraFocus));
        Try(h, typeof(SD.CharacterAppearance), "OnTimelineClip_Camera_Zoom", prefix: nameof(Hooks.BeforeCameraZoom));
        Try(h, typeof(SD.CharacterAppearance), "OnTimelineClip_Camera_ZoomV2Begin", prefix: nameof(Hooks.BeforeCameraZoomV2Begin));
        Try(h, typeof(SD.CharacterAppearance), "OnTimelineClip_Camera_ZoomV2Apply", prefix: nameof(Hooks.BeforeCameraZoomV2Apply));
        Try(h, typeof(SD.CharacterAppearance), "OnTimelineClip_Camera_ZoomV2Complete", prefix: nameof(Hooks.BeforeCameraZoomV2Complete));
        Try(h, typeof(SD.CharacterAppearance), "OnTimelineClip_Camera_Rotate", prefix: nameof(Hooks.BeforeCameraRotate));
        Try(h, typeof(BattleCamManager), "TrySetZoomActorAloneV2", prefix: nameof(Hooks.BeforeTrySetZoomActorAloneV2), postfix: nameof(Hooks.AfterTrySetZoomActorAloneV2));
        Try(h, typeof(BattleCamManager), "SetZoomActorAlone", prefix: nameof(Hooks.BeforeSetZoomActorAlone), postfix: nameof(Hooks.AfterSetZoomActorAlone));
        Try(h, typeof(BattleCamManager), "ResetZoom", prefix: nameof(Hooks.BeforeResetZoom));
        // 0.4.18: DO NOT patch _SetZoomActorAlone_b__469_0/1. They are compiler-generated tween
        // callbacks; Harmony patching them caused a fatal SEHException in il2cpp_runtime_invoke
        // (DMD<BattleCamManager::_SetZoomActorAlone_b__469_1>) whenever a skill used V1 zoom.
        // State-machine trace for the transform intro coroutine: reveals which state it exits from and the frame.
        Try(h, typeof(UnitScript_11016._PlayTransformIntro_d__41), "MoveNext", prefix: nameof(Hooks.BeforePlayIntroMoveNext), postfix: nameof(Hooks.AfterPlayIntroMoveNext));
        // voice probes: capture how transformation voices are played so we can replay them for the skin owner.
        // CRITICAL: do NOT resolve/patch VoiceGenerator at plugin load time - touching the type forces its
        // static constructor before the game's audio system exists, the cctor crashes, and the type is
        // permanently broken (all voices die). Patch it lazily on the first battle frame instead.
        HInstance = h;
        SkinVoice.Install(h);
        // presentation diagnostics (per reverse-engineering of the skin pipeline):
        // H0 - is the baked skin model in the combat viewer the entry we replaced, or the original one?
        Try(h, typeof(BattleSkillViewSkin), "Init", prefix: nameof(Hooks.BeforeSkinViewInit), postfix: nameof(Hooks.AfterSkinViewInit));
        // H2 - does playback remap origin motion -> skin motion at all?
        Try(h, typeof(BattleSkillViewSkin), "GetPlaybackMotion", postfix: nameof(Hooks.AfterGetPlaybackMotion));
        // dump the actual override-motion pairs built per skin viewer:
        // baking is confirmed correct, but remap never fires - need to see what pairs exist
        Try(h, typeof(BattleSkillViewSkin), "SetSkillMotionData", postfix: nameof(Hooks.AfterSetSkillMotionData));
        // H1 note: AddMotion cannot be patched (Il2CppInterop backend fails on this virtual method),
        // so motion-registration diagnostics are not possible via hooks.
        L.LogInfo($"[SkinFix] loaded, VariantSkillFix={VariantFix.Value}, excluded=[{string.Join(",", Excluded)}], alwaysSecondForm=[{string.Join(",", AlwaysSecondForm)}]");
    }

    static void Try(Harmony h, Type t, string method, string prefix = null, string postfix = null, Type[] args = null)
    {
        try
        {
            var m = AccessTools.Method(t, method, args);
            if (m == null) { L.LogWarning($"[SkinFix] not found: {t.Name}.{method}"); return; }
            h.Patch(m,
                prefix: prefix == null ? null : new HarmonyMethod(typeof(Hooks), prefix),
                postfix: postfix == null ? null : new HarmonyMethod(typeof(Hooks), postfix));
            L.LogInfo($"[SkinFix] hooked {t.Name}.{method}");
        }
        catch (Exception e) { L.LogWarning($"[SkinFix] hook failed {t.Name}.{method}: {e.Message}"); }
    }
}

static class Hooks
{
    static readonly HashSet<int> DumpedSkins = new();
    static readonly HashSet<string> Seen = new();
    // skin skill id -> motion string, learned when each skin's table is first dumped
    internal static readonly Dictionary<int, string> MotionBySkillId = new();
    // BattleSkillViewSkin instance pointer -> baked skin skill id (recorded at viewer Init)
    internal static readonly Dictionary<IntPtr, int> BakedByViewer = new();
    static readonly Dictionary<int, SkillModel> SyntheticSkillModels = new();
    static readonly Dictionary<IntPtr, BattleSkillViewer> TransformedViewers = new();
    internal static void ForgetTransformedViewer(IntPtr viewPtr) { TransformedViewers.Remove(viewPtr); }

    static SkillModel GetOrBuildSkillModel(int skillId)
    {
        if (SyntheticSkillModels.TryGetValue(skillId, out var cached) && cached != null) return cached;
        try
        {
            var data = StaticDataManager.Instance?.SkillList?.GetData(skillId);
            if (data == null) { Plugin.L.LogWarning($"[SkinFix] synthetic skill model {skillId}: no SkillStaticData"); return null; }
            // Only the presentation layer consumes this model; level/gaksung only select the static
            // skill-data row. Use max gaksung so the entry with the skill's normal motion is chosen.
            var model = new SkillModel(data, 1, 4);
            SyntheticSkillModels[skillId] = model;
            Plugin.L.LogInfo("[SkinFix] built synthetic SkillModel " + skillId + " level=" + model.GetSkillDataLevel() + " tier=" + model.GetSkillTier());
            return model;
        }
        catch (Exception e) { Plugin.L.LogWarning($"[SkinFix] build synthetic SkillModel {skillId} failed: {e.Message}"); return null; }
    }

    // 0.4.20: viewers are baked once at battle start, so GetOverridingSkillData never runs again after
    // the wearer transforms. Swap the cached tier-2 skin model (1101602) to the transformed one
    // (1101607) right before the skin view initializes; this makes PerfectForm play 2-2 again.
    public static void BeforeSkinViewInit(BattleSkillViewSkin __instance, BattleSkillViewer viewer)
    {
        try
        {
            if (viewer == null) return;
            var current = viewer.CurrentSkinSkillModel;
            if (current == null) return;
            int baked = current.GetID();
            if (baked != 1101602) return;
            var actor = viewer.GetModel()?.TryCast<BattleUnitModel_Player>();
            var skin = actor?.GetSkinData();
            if (actor == null || skin == null || skin.skinId != 11016 || actor.GetOriginUnitID() != 11009) return;
            if (!SkinPairs.IsTransformed(11016)) return;
            var origin = viewer.GetSkillModel();
            int originId = origin == null ? 0 : origin.GetID();
            if (originId != 0 && originId != 1100902) return;
            var replacement = GetOrBuildSkillModel(1101607);
            if (replacement == null) return;
            viewer._currentSkinSkillModel = replacement;
            Plugin.L.LogInfo($"[SkinFix] transformed 2-2 viewer swap baked={baked} -> {replacement.GetID()} origin={originId} view={__instance?.GetIl2CppType()?.Name}");
        }
        catch (Exception e) { Plugin.L.LogWarning("[SkinFix] BeforeSkinViewInit swap failed: " + e.Message); }
    }

    // 0.4.20: GetSkillViewer is the runtime lookup point. The viewer baked at battle start has the
    // wrong component class (BattleSkillViewSkin_11016S2), so build an original 1101607 viewer once
    // and return it for the transformed tier-2 slot instead.
    static BattleSkillViewer GetOrBuildTransformedViewer(BattleUnitView view)
    {
        if (view == null) return null;
        var key = view.Pointer;
        if (TransformedViewers.TryGetValue(key, out var cached) && cached != null) return cached;
        var model = GetOrBuildSkillModel(1101607);
        if (model == null) return null;
        try
        {
            var v = new BattleSkillViewer(view, "1101607", model, null, "1101607", null);
            TransformedViewers[key] = v;
            Plugin.L.LogInfo($"[SkinFix] built transformed 2-2 viewer 1101607 class={v.GetIl2CppType()?.Name} model={model.GetID()} tier={model.GetSkillTier()}");
            return v;
        }
        catch (Exception e) { Plugin.L.LogWarning("[SkinFix] build transformed viewer failed: " + e.Message); return null; }
    }

    static BattleSkillViewer ReplaceTransformedViewer(BattleUnitView view, int skillID, BattleSkillViewer original)
    {
        try
        {
            if (view == null) return original;
            var actor = view._unitModel?.TryCast<BattleUnitModel_Player>();
            var skin = actor?.GetSkinData();
            if (actor == null || skin == null || skin.skinId != 11016 || actor.GetOriginUnitID() != 11009) return original;
            if (!SkinPairs.IsTransformed(11016)) return original;
            int baked = 0;
            try { baked = original?.CurrentSkinSkillModel?.GetID() ?? 0; } catch { }
            if (baked != 1101602 && skillID != 1100902 && skillID != 1101602 && skillID != 1101607) return original;
            var replacement = GetOrBuildTransformedViewer(view);
            if (replacement == null) return original;
            try
            {
                var dict = view._battleSkillViewers;
                if (dict != null)
                {
                    foreach (var dictKey in new[] { "1100902", "1101602", "11016S2" })
                        if (dict.ContainsKey(dictKey)) dict[dictKey] = replacement;
                }
            }
            catch (Exception e) { Plugin.L.LogWarning("[SkinFix] replace viewer dictionary failed: " + e.Message); }
            Once($"gv:{view.Pointer}", $"[SkinFix] GetSkillViewer replace skillID={skillID} baked={baked} oldClass={original?.GetIl2CppType()?.Name ?? "null"} -> {replacement.GetIl2CppType()?.Name}");
            return replacement;
        }
        catch (Exception e) { Plugin.L.LogWarning("[SkinFix] replace transformed viewer failed: " + e.Message); return original; }
    }

    public static void AfterGetSkillViewerInt(BattleUnitView __instance, int skillID, ref BattleSkillViewer __result)
    {
        var replaced = ReplaceTransformedViewer(__instance, skillID, __result);
        if (replaced != __result) __result = replaced;
    }

    public static void AfterGetSkillViewerLog(BattleUnitView __instance, BattleActionLog actionLog, ref BattleSkillViewer __result)
    {
        var replaced = ReplaceTransformedViewer(__instance, 0, __result);
        if (replaced != __result) __result = replaced;
    }

    static void Safe(Action a) { try { a(); } catch (Exception e) { Plugin.L.LogWarning("[SkinFix] error: " + e.Message); } }
    static void Once(string key, string msg) { if (Seen.Add(key)) Plugin.L.LogInfo(msg); }

    // Fix A. The game maps a wearer's skill to the skin's BASE skill of the same tier (S1/S2/S3),
    // so variant skills (index >= 05) never reach the skin's own variant animations.
    public static void AfterOverride(SkinStaticData __instance, SkillModel originSkill, ref SkinSkillData __result)
    {
        try
        {
            int skinId = __instance.skinId;
            var list = __instance.skillDataList;
            if (DumpedSkins.Add(skinId))
            {
                Plugin.L.LogInfo($"[SkinFix] SKIN {skinId} character={__instance.characterId} appearance={__instance.GetAppearanceId()}");
                SkinPairs.Learn(skinId, list);
                if (list != null)
                    for (int i = 0; i < list.Count; i++)
                    {
                        var s = list[i];
                        MotionBySkillId[s.skillId] = s.skillMotion;
                        Plugin.L.LogInfo($"[SkinFix]   skinSkill {s.skillId} tier={SkinStaticData.GetSkillTier(s.skillId)} index={SkinStaticData.GetSkillIndex(s.skillId)} motion={s.skillMotion} defType='{s.defType}' actionScript='{s.actionScript}'");
                    }
            }
            if (originSkill == null || __result == null) return;

            int sid = originSkill.GetID();
            int idx = sid % 100;
            int baseIdx = __result.skillId % 100;
            bool attack = originSkill.IsAttack();
            SkinSkillData chosen = null;
            string why;

            // The game already uses this personality's own skill table when no foreign skin is worn.
            // Do not re-map its variant entries back to another tier slot (this broke original 11016
            // 2-2 -> 1101608 and similar self-skin cases).
            if (sid / 100 == skinId) return;

            // Transformed wearer (e.g. 11009 wearing skin 11016): the base tier-2 slot must switch to
            // the skin's transformed tier-2 attack (1101607), not stay on the untransformed 1101602.
            // The PerfectForm appearance has the transformed viewer/motion set; keeping the base
            // viewer causes the 2-2 attack presentation to be skipped.
            if (Plugin.VariantFix.Value && attack && SkinPairs.IsTransformed(skinId)
                && baseIdx == 2 && idx < 5 && list != null)
            {
                for (int i = 0; i < list.Count; i++)
                {
                    var e = list[i];
                    var dt = e.defType;
                    bool isDefense = dt == "EVADE" || dt == "GUARD" || dt == "COUNTER";
                    if (isDefense || e.skillMotion == "Default") continue;
                    if (e.skillId % 100 >= 5 && SkinStaticData.GetSkillTier(e.skillId) == 2)
                    {
                        chosen = e;
                        break;
                    }
                }
                if (chosen != null)
                {
                    Once($"{skinId}:{sid}:T2", $"[SkinFix] skin={skinId} skill={sid} (transformed) default={__result.skillId}({__result.skillMotion}) -> USE {chosen.skillId}({chosen.skillMotion}) via transformed tier-2");
                    __result = chosen;
                    return;
                }
            }

            // Transformed wearer: use the skin's own transformed counterpart of this tier (from the skin's unit script skill pairs)
            if (Plugin.VariantFix.Value && attack && SkinPairs.IsTransformed(skinId)
                && SkinPairs.TryGetTransformed(skinId, __result.skillId, out int tid) && list != null)
            {
                for (int i = 0; i < list.Count; i++)
                    if (list[i].skillId == tid) { chosen = list[i]; break; }
                if (chosen != null)
                {
                    Once($"{skinId}:{sid}:T", $"[SkinFix] skin={skinId} skill={sid} (transformed) default={__result.skillId}({__result.skillMotion}) -> USE {chosen.skillId}({chosen.skillMotion}) via skin skill pairs");
                    __result = chosen;
                    return;
                }
            }

            if (!Plugin.VariantFix.Value) why = "fix disabled";
            else if (!attack) why = "not attack";
            else if (idx < 5) why = "base skill";
            else if (baseIdx < 1 || baseIdx > 3) why = "default is not S1-S3";
            else if (Plugin.Excluded.Contains(skinId)) why = "skin excluded";
            else
            {
                // v0.2 bug: defense skills (e.g. 1031408) were picked as variants. Exclude the skin's defense list.
                // v0.4 bug: DefenseList also contained attack variants (e.g. 1011605), so every variant was skipped.
                // Treat an entry as defense only if it declares a defense type.
                if (list != null)
                {
                    // 0.4.18: follow the documented variant fallback order:
                    //   3-3 -> 3-2 -> normal 3-1 (likewise 1-3 -> 1-2 -> 1-1).
                    // Collect same-tier attack variants sorted by skill index; the first two variants
                    // are variant #2 and #3 (e.g. 3-2 and 3-3). Prefer the highest one that exists,
                    // and ignore later special variants (e.g. 1101611 = 3-4 La Castration).
                    var variants = new List<(int idx, SkinSkillData data)>();
                    for (int i = 0; i < list.Count; i++)
                    {
                        var e = list[i];
                        var dt = e.defType;
                        bool isDefense = dt == "EVADE" || dt == "GUARD" || dt == "COUNTER";
                        if (isDefense || e.skillMotion == "Default") continue;
                        if (e.skillId % 100 >= 5 && SkinStaticData.GetSkillTier(e.skillId) == baseIdx)
                            variants.Add((e.skillId % 100, e));
                    }
                    variants.Sort((a, b) => a.idx.CompareTo(b.idx));
                    int usable = Math.Min(variants.Count, 2);
                    if (usable > 0) chosen = variants[usable - 1].data;
                }
                why = chosen == null ? "skin has no distinct variant of this tier" : "variant matched";
            }

            Once($"{skinId}:{sid}:{SkinPairs.IsTransformed(skinId)}",
                $"[SkinFix] skin={skinId} skill={sid} default={__result.skillId}({__result.skillMotion}) -> " +
                (chosen == null ? $"keep ({why})" : $"USE {chosen.skillId}({chosen.skillMotion})"));
            if (chosen != null) __result = chosen;
        }
        catch (Exception e) { Plugin.L.LogWarning("[SkinFix] override error: " + e.Message); }
    }

    // Persistent second form: skins listed in AlwaysSecondFormSkinIds report their second-form appearance
    // as their main appearance, so the game loads and uses it from the start.
    [ThreadStatic] static bool _inAppearanceHook;
    public static void AfterGetAppearanceId(SkinStaticData __instance, ref string __result)
    {
        try
        {
            if (_inAppearanceHook) return; // PickSecondForm re-enters GetAppearanceId; avoid infinite recursion
            if (__instance == null || string.IsNullOrEmpty(__result)) return;
            if (!Plugin.AlwaysSecondForm.Contains(__instance.skinId)) return;
            _inAppearanceHook = true;
            var second = SecondForm.PickSecondForm(__instance);
            _inAppearanceHook = false;
            if (second != null && second != __result)
            {
                Once($"asf:{__instance.skinId}", $"[SkinFix] skin {__instance.skinId} always-second-form: {__result} -> {second}");
                __result = second;
            }
        }
        catch (Exception e) { Plugin.L.LogWarning("[SkinFix] always-second-form error: " + e.Message); }
    }

    // Fix B probe, generic: every unit's appearance switch, with all appearances it has loaded
    public static void BeforeChangeAppearance(BattleUnitView __instance, string appearanceId, bool isMain) => Safe(() =>
    {
        var apps = __instance?.GetAllAppearances();
        var names = new List<string>();
        if (apps != null) for (int i = 0; i < apps.Count; i++) names.Add(apps[i]?.name);
        Plugin.L.LogInfo($"[SkinFix] ChangeAppearance unit={__instance?.name} id={appearanceId} isMain={isMain} loaded=[{string.Join(", ", names)}]");
    });

    // Logged to spot conflicts: a wearer with its own bloom form (e.g. 11009) may switch to ITS OWN second form
    public static void BeforeBloom(BattleUnitView __instance, UnitScript_EGOTransformation unitScript) => Safe(() =>
        Plugin.L.LogInfo($"[SkinFix] ChangeBloomAppearance (game) appearance={unitScript?.GetAppearanceID()} unit={__instance?.name}"));

    public static void BeforeTransform(UnitScript_EGOTransformation __instance) => Safe(() =>
        Plugin.L.LogInfo($"[SkinFix] EGO Transform -> {__instance.GetAppearanceID()}"));

    public static void BeforeReturn(UnitScript_EGOTransformation __instance) => Safe(() =>
        Plugin.L.LogInfo("[SkinFix] EGO ReturnToOriginal"));

    static string SkelName(Spine.Skeleton s) { try { return s?.Data?.Name; } catch { return "?"; } }

    public static void BeforeSpineSetSkinName(Spine.Skeleton __instance, string skinName) => Safe(() =>
        Once($"ss:{SkelName(__instance)}:{skinName}", $"[SkinFix] Spine SetSkin(name) skeleton={SkelName(__instance)} skin={skinName}"));

    public static void BeforeSpineSetSkin(Spine.Skeleton __instance, Spine.Skin newSkin) => Safe(() =>
    {
        string n = newSkin == null ? "null" : newSkin.Name;
        Once($"sk:{SkelName(__instance)}:{n}", $"[SkinFix] Spine SetSkin(skin) skeleton={SkelName(__instance)} skin={n}");
    });

    public static void BeforeDualFrontIndex(CharacterAppearanceAddOnDualSpineSkin __instance, int index) => Safe(() =>
        Plugin.L.LogInfo($"[SkinFix] DualSpine SetFrontSkin({index}) on={__instance?.name} cur={__instance?._currentFrontSkinIndex}"));

    public static void BeforeDualFrontName(CharacterAppearanceAddOnDualSpineSkin __instance, string skinName) => Safe(() =>
        Plugin.L.LogInfo($"[SkinFix] DualSpine SetFrontSkin(\"{skinName}\") on={__instance?.name}"));

    public static void BeforeDualSwitch(CharacterAppearanceAddOnDualSpineSkin __instance) => Safe(() =>
        Plugin.L.LogInfo($"[SkinFix] DualSpine SwitchFrontSkin on={__instance?.name} cur={__instance?._currentFrontSkinIndex}"));

    static bool _voiceHooked;

    // Lazy-patch VoiceGenerator on the first battle frame: by then the game itself has already run its
    // static constructor (voices work), so resolving/patching the type is safe.
    internal static void EnsureVoiceHook()
    {
        if (_voiceHooked || Plugin.HInstance == null) return;
        _voiceHooked = true;
        SkinVoice.InstallAudio(Plugin.HInstance);
        try
        {
            var m = AccessTools.Method(typeof(VoiceGenerator), nameof(VoiceGenerator.PlayMultiVoice));
            if (m != null)
            {
                Plugin.HInstance.Patch(m, prefix: new HarmonyMethod(typeof(Hooks), nameof(BeforePlayMultiVoice)));
                Plugin.L.LogInfo("[SkinFix] hooked VoiceGenerator.PlayMultiVoice (lazy)");
            }
        }
        catch (Exception e) { Plugin.L.LogWarning("[SkinFix] lazy voice hook failed: " + e.Message); }
    }

    public static void BeforeViewDestroy(BattleUnitView __instance) => Safe(() => SecondForm.Forget(__instance));

    internal static void Log11016State(string tag, UnitScript_11016 s)
    {
        if (s == null) return;
        ProbeSuppress++;
        try
        {
            string focusInfo = "null";
            var focus = s._transformIntroFocus;
            if (focus != null)
            {
                try { focusInfo = $"main={(focus.mainActor != null)} focusViews={focus.focusingViews?.Count ?? -1} target={focus.targetViews?.Count ?? -1} actor={focus.actorView?.Count ?? -1} active={focus.onlyActiveViews?.Count ?? -1}"; }
                catch (Exception e) { focusInfo = "err:" + e.Message; }
            }
            string hasTransformed = "?";
            try { hasTransformed = (s._battleUnitView != null && UnitScript_11016.HasTransformedAppearance(s._battleUnitView)).ToString(); } catch { }
            string viewInfo = "null";
            var v = s._battleUnitView;
            if (v != null)
            {
                try { viewInfo = $"stop={v._isStopMove} moving={v._isMoving} focusCam={v._focusByCam} focusUI={v.focusByUI} disMotion={v._isDisableMotion}"; }
                catch (Exception e) { viewInfo = "err:" + e.Message; }
            }
            int originId = -1, unitId = -1, skinId = -1;
            try
            {
                var m = v?._unitModel;
                if (m != null)
                {
                    originId = m.GetOriginUnitID();
                    unitId = m.GetUnitID();
                    var pl = m.TryCast<BattleUnitModel_Player>();
                    if (pl != null) { var sk = pl.GetSkinData(); if (sk != null) skinId = sk.skinId; }
                }
            }
            catch { }
            string dirInfo = "null";
            try
            {
                var ap = s._transformIntroAppearance;
                if (ap != null)
                {
                    var pd = ap._playableDirector;
                    string da = "null"; try { da = pd?.playableAsset?.name ?? "null"; } catch { }
                    string ds = "?"; try { ds = pd?.state.ToString() ?? "null"; } catch { }
                    bool rt = false; try { rt = ap.IsRunningTimeline; } catch { }
                    dirInfo = $"appDirAsset={da} appDirState={ds} appRunningTimeline={rt}";
                }
            }
            catch (Exception e) { dirInfo = "err:" + e.Message; }
            Plugin.L.LogInfo($"[SkinFix] 11016 {tag} transformed={s._isTransformed} played={s._playedTransformIntro} queued={s._transformIntroQueued} cancelled={s._transformIntroCancelled} callback={s._transformIntroCallbackProcessed} started={s._transformIntroStarted} camera={s._transformIntroCameraStarted} focus={(focus != null)} [{focusInfo}] hasTransformed={hasTransformed} view={(v != null)} model={(s._model != null)} asset={(s._transformIntroAsset != null)} appearance={(s._transformIntroAppearance != null)} wasStop={s._transformIntroWasStopMove} stopped={s._transformIntroStoppedMove} wasFocus={s._transformIntroWasFocusing} view:[{viewInfo}] model:[origin={originId} unit={unitId} skin={skinId}] dir:[{dirInfo}]");
        }
        catch (Exception e) { Plugin.L.LogWarning("[SkinFix] 11016 state log: " + e.Message); }
        finally { if (ProbeSuppress > 0) ProbeSuppress--; }
    }
    internal static int PlayIntroCallSerial;
    internal static IntPtr LastPlayHost;
    internal static bool Probe;
    internal static IntPtr ProbeView;
    internal static IntPtr ProbeHost;
    internal static IntPtr ProbeModel;
    internal static IntPtr ProbeApp;
    internal static int ProbeSuppress;
    internal static bool ManualTrace;
    internal static IntPtr ManualApp;
    internal static bool ManualLock;
    static int ZoomApplyLogged;
    static int ZoomTweenLogged;
    static int ResetZoomBlocked;
    internal static bool ManualZoomStarted;
    internal static BattleCamManager ManualZoomManager;
    static readonly HashSet<IntPtr> DumpedTracks = new();

    internal static void BeginManualTrace(SD.CharacterAppearance app)
    {
        ManualTrace = true;
        ManualLock = false;
        ManualApp = app?.Pointer ?? IntPtr.Zero;
        ZoomApplyLogged = 0;
        ZoomTweenLogged = 0;
        ResetZoomBlocked = 0;
        ManualZoomStarted = false;
        ManualZoomManager = null;
    }
    internal static void BeginManualLock() { ManualLock = true; }
    internal static void EndManualLock() { ManualLock = false; }
    internal static void FinishManualZoom()
    {
        var mgr = ManualZoomManager;
        bool started = ManualZoomStarted;
        ManualZoomStarted = false;
        ManualZoomManager = null;
        if (!started || mgr == null) return;
        try
        {
            TraceLog($"BattleCam.ResetZoom cleanup invoke blockedCount={ResetZoomBlocked}");
            mgr.ResetZoom();
        }
        catch (Exception e) { Plugin.L.LogWarning("[SkinFix] manual zoom cleanup failed: " + e.Message); }
    }
    internal static void EndManualTrace()
    {
        ManualTrace = false;
        ManualLock = false;
        ManualApp = IntPtr.Zero;
        ManualZoomStarted = false;
        ManualZoomManager = null;
    }
    static bool IsManualApp(SD.CharacterAppearance a)
    {
        try { return ManualTrace && a != null && a.Pointer == ManualApp; }
        catch { return false; }
    }
    static bool IsRedGodApp(SD.CharacterAppearance a)
    {
        try { return a != null && a.name != null && a.name.StartsWith("11016_Sinclair_BuffetAppearance", StringComparison.Ordinal); }
        catch { return false; }
    }
    static void TraceLog(string msg) => Plugin.L.LogInfo($"[SkinFix] trace {msg} frame={UnityEngine.Time.frameCount}");

    internal static void ArmProbe(BattleUnitView view, UnitScript_11016 host, SD.CharacterAppearance app)
    {
        ProbeSuppress++;
        try
        {
            Probe = true;
            ProbeView = view?.Pointer ?? IntPtr.Zero;
            ProbeHost = host?.Pointer ?? IntPtr.Zero;
            ProbeApp = app?.Pointer ?? IntPtr.Zero;
            BattleUnitModel m = null;
            try { m = view?._unitModel; } catch { }
            ProbeModel = m?.Pointer ?? IntPtr.Zero;
        }
        finally { if (ProbeSuppress > 0) ProbeSuppress--; }
    }
    internal static void DisarmProbe() { Probe = false; }
    static void ProbeLog(string msg) { if (Probe && ProbeSuppress == 0) Plugin.L.LogInfo($"[SkinFix] PROBE {msg} frame={UnityEngine.Time.frameCount}"); }
    static bool ProbeViewMatch(BattleUnitView v) => Probe && ProbeSuppress == 0 && v != null && v.Pointer == ProbeView;
    static bool ProbeHostMatch(UnitScript_11016 s) => Probe && ProbeSuppress == 0 && s != null && s.Pointer == ProbeHost;
    static bool ProbeModelMatch(IntPtr ptr) => Probe && ProbeSuppress == 0 && ptr != IntPtr.Zero && ptr == ProbeModel;
    static bool ProbeAppMatch(SD.CharacterAppearance a) => Probe && ProbeSuppress == 0 && a != null && a.Pointer == ProbeApp;
    static string CurrentType(UnitScript_11016._PlayTransformIntro_d__41 it)
    {
        try { return it?.__2__current == null ? "null" : it.__2__current.GetIl2CppType()?.Name; }
        catch { return "?"; }
    }

    public static void Before11016Complete(UnitScript_11016 __instance) => Safe(() => Log11016State("CompleteTransformIntro", __instance));
    public static void After11016Complete(UnitScript_11016 __instance) => Safe(() => Log11016State("CompleteTransformIntro after", __instance));
    public static void Before11016Clear(UnitScript_11016 __instance) => Safe(() => Log11016State("ClearTransformIntro", __instance));
    public static void After11016Clear(UnitScript_11016 __instance) => Safe(() => Log11016State("ClearTransformIntro after", __instance));
    public static void Before11016Cancel(UnitScript_11016 __instance) => Safe(() => Log11016State("CancelTransformIntro", __instance));
    public static void After11016Cancel(UnitScript_11016 __instance) => Safe(() => Log11016State("CancelTransformIntro after", __instance));
    public static void Before11016SetTransformed(UnitScript_11016 __instance) => Safe(() => Log11016State("SetTransformed", __instance));
    public static void Before11016Queue(UnitScript_11016 __instance) => Safe(() => Log11016State("QueueTransformationView", __instance));
    public static void After11016Queue(UnitScript_11016 __instance) => Safe(() => Log11016State("QueueTransformationView after", __instance));

    public static void AfterHasTransformed(BattleUnitView view, bool __result) => Safe(() => { if (ProbeViewMatch(view)) ProbeLog($"HasTransformedAppearance result={__result}"); });
    public static void AfterIsTransformed(UnitScript_11016 __instance, bool __result) => Safe(() => { if (ProbeHostMatch(__instance)) ProbeLog($"IsTransformed result={__result}"); });
    public static void AfterIsBattleStartMove(UnitScript_11016 __instance, bool __result) => Safe(() => { if (ProbeHostMatch(__instance)) ProbeLog($"IsBattleStartMove result={__result}"); });
    public static void BeforeSetStopMove(BattleUnitView __instance, bool value) => Safe(() => { if (ProbeViewMatch(__instance)) { bool before = false; try { before = __instance._isStopMove; } catch { } ProbeLog($"SetStopMove({value}) before={before}"); } });
    public static void AfterGetIsStopMove(BattleUnitView __instance, bool __result) => Safe(() => { if (ProbeViewMatch(__instance)) ProbeLog($"IsStopMove result={__result}"); });
    public static void BeforeActiveViewFocus(ViewFocusInfo __instance) => Safe(() => { if (ManualTrace) TraceLog($"ActiveViewFocus main={( __instance?.mainActor != null)} focusViews={__instance?.focusingViews?.Count ?? -1}"); else if (Probe && ProbeSuppress == 0) ProbeLog($"ActiveViewFocus main={( __instance?.mainActor != null)} focusViews={__instance?.focusingViews?.Count ?? -1}"); });
    public static void BeforeEnsureSupport(UnitScript_11016 __instance, BattleUnitView view) => Safe(() => { if (Probe || ProbeHostMatch(__instance)) ProbeLog($"EnsureSupportSkillViewer view={(view != null)}"); });
    public static void BeforeCancelBeforeAttack(UnitScript_11016 __instance) => Safe(() => { if (Probe || ProbeHostMatch(__instance)) ProbeLog("CancelBeforeAttackPresentation"); });
    internal static BattleCamManager CachedCamManager;
    internal static BattleCamManager GetBattleCamManager()
    {
        try { if (CachedCamManager != null) return CachedCamManager; } catch { CachedCamManager = null; }
        try
        {
            var all = UnityEngine.Resources.FindObjectsOfTypeAll(Il2CppInterop.Runtime.Il2CppType.Of<BattleCamManager>());
            for (int i = 0; all != null && i < all.Length; i++)
            {
                var m = all[i] == null ? null : all[i].TryCast<BattleCamManager>();
                if (m != null && m.gameObject != null && m.isActiveAndEnabled)
                {
                    CachedCamManager = m;
                    Plugin.L.LogInfo("[SkinFix] found BattleCamManager via Resources.FindObjectsOfTypeAll");
                    return m;
                }
            }
        }
        catch (Exception e) { Plugin.L.LogWarning("[SkinFix] find BattleCamManager failed: " + e.Message); }
        return null;
    }
    public static void BeforeAddFocusingTarget(BattleCamManager __instance, ViewFocusInfo viewInfo) => Safe(() => { if (__instance != null) CachedCamManager = __instance; if (ManualTrace) TraceLog($"BattleCam.AddFocusingTarget main={(viewInfo?.mainActor != null)}"); else if (Probe && ProbeSuppress == 0) ProbeLog($"BattleCam.AddFocusingTarget main={(viewInfo?.mainActor != null)}"); });
    public static void BeforeSetFocusingTarget(BattleCamManager __instance, ViewFocusInfo targetInfo) => Safe(() => { if (__instance != null) CachedCamManager = __instance; if (ManualTrace) TraceLog($"BattleCam.SetFocusingTarget main={(targetInfo?.mainActor != null)}"); else if (Probe && ProbeSuppress == 0) ProbeLog($"BattleCam.SetFocusingTarget main={(targetInfo?.mainActor != null)}"); });
    public static void BeforeGetViewUnitModel(BattleUnitView __instance) => Safe(() => { if (ProbeViewMatch(__instance)) ProbeLog("get:view._unitModel"); });
    public static void BeforeGetViewCurAppearance(BattleUnitView __instance) => Safe(() => { if (ProbeViewMatch(__instance)) ProbeLog("get:view._curAppearance"); });
    public static void BeforeGetViewIsMovingInternal(BattleUnitView __instance) => Safe(() => { if (ProbeViewMatch(__instance)) ProbeLog("get:view._isMoving"); });
    public static void BeforeGetViewIsMoving(BattleUnitView __instance) => Safe(() => { if (ProbeViewMatch(__instance)) ProbeLog("get:view.IsMoving"); });
    public static void BeforeGetViewIsStopMoveInternal(BattleUnitView __instance) => Safe(() => { if (ProbeViewMatch(__instance)) ProbeLog("get:view._isStopMove"); });
    public static void BeforeGetViewFocusByCam(BattleUnitView __instance) => Safe(() => { if (ProbeViewMatch(__instance)) ProbeLog("get:view._focusByCam"); });
    public static void BeforeGetViewFocusByUI(BattleUnitView __instance) => Safe(() => { if (ProbeViewMatch(__instance)) ProbeLog("get:view.focusByUI"); });
    public static void BeforeGetViewIsDisableMotion(BattleUnitView __instance) => Safe(() => { if (ProbeViewMatch(__instance)) ProbeLog("get:view._isDisableMotion"); });
    public static void BeforeGetIsRunningTimeline(SD.CharacterAppearance __instance) => Safe(() => { if (ProbeAppMatch(__instance)) ProbeLog("get:appearance.IsRunningTimeline"); });
    public static void BeforeGetPlayableDirector(SD.CharacterAppearance __instance) => Safe(() => { if (ProbeAppMatch(__instance)) ProbeLog("get:appearance._playableDirector"); });
    public static void AfterGetOriginUnitID(BattleUnitModel __instance, int __result) => Safe(() => { if (__instance != null && ProbeModelMatch(__instance.Pointer)) ProbeLog($"GetOriginUnitID={__result}"); });
    public static void AfterGetUnitID(UnitModel __instance, int __result) => Safe(() => { if (__instance != null && ProbeModelMatch(__instance.Pointer)) ProbeLog($"GetUnitID={__result}"); });
    public static void AfterGetSkinData(BattleUnitModel_Player __instance, SkinStaticData __result)
    {
        Safe(() =>
        {
            SkinVoice.Remember(__instance, __result);
            if (__instance != null && ProbeModelMatch(__instance.Pointer)) ProbeLog($"GetSkinData={( __result != null ? (__result.skinId.ToString()) : "null")}");
        });
    }
    public static void AfterGetView(UnitScriptBase __instance, BattleUnitView __result) => Safe(() => { if (Probe && ProbeSuppress == 0 && __instance != null && __instance.Pointer == ProbeHost) ProbeLog($"UnitScript.GetView={( __result != null)}"); });
    static void DumpTimelineTracks(UnityEngine.Timeline.TimelineAsset tl)
    {
        try
        {
            int count = tl.outputTrackCount;
            Plugin.L.LogInfo($"[SkinFix] timeline tracks {tl.name} count={count}");
            for (int i = 0; i < count; i++)
            {
                try
                {
                    var tr = tl.GetOutputTrack(i);
                    string tn = "null", tt = "?", parent = "null";
                    try { tn = tr?.name ?? "null"; } catch { }
                    try { tt = tr?.GetIl2CppType()?.Name ?? "?"; } catch { }
                    try { parent = tr?.parent?.name ?? "null"; } catch { }
                    Plugin.L.LogInfo($"[SkinFix]   track[{i}] name={tn} type={tt} parent={parent}");
                }
                catch (Exception e) { Plugin.L.LogWarning($"[SkinFix]   track[{i}] dump failed: {e.Message}"); }
            }
        }
        catch (Exception e) { Plugin.L.LogWarning("[SkinFix] timeline track dump failed: " + e.Message); }
    }

    public static void BeforeBindTimelineTracks(SD.CharacterAppearance __instance, UnityEngine.Timeline.TimelineAsset asset, bool muteSound, MOTION_DETAIL motiondetail, int pickVoice)
    {
        Safe(() =>
        {
            bool special = asset != null && asset.name != null && asset.name.Contains("Sinclair_Buffet_Special");
            if (special && asset != null && DumpedTracks.Add(asset.Pointer)) DumpTimelineTracks(asset);
            if (IsManualApp(__instance) || special)
                TraceLog($"BindTimelineTracks app={__instance?.name} asset={asset?.name} mute={muteSound} motion={motiondetail} pickVoice={pickVoice} manual={IsManualApp(__instance)}");
        });
    }
    public static bool BeforeChangeMotion(SD.CharacterAppearance __instance, MOTION_DETAIL motiondetail)
    {
        try
        {
            if (ManualLock && IsManualApp(__instance))
            {
                // While our manual intro owns the appearance, any ChangeMotion (Idle recovery or the
                // game re-issuing the intro S5) would ResetTimeline/restart the 3.5s timeline and
                // prevent camera clips later in the asset from ever firing. Block all of them.
                TraceLog($"ChangeMotion {motiondetail} BLOCKED app={__instance?.name} frame={UnityEngine.Time.frameCount}");
                return false;
            }
            if (ManualTrace && IsManualApp(__instance)) TraceLog($"ChangeMotion app={__instance?.name} motion={motiondetail}");
        }
        catch { }
        return true;
    }

    public static void BeforeOnEndTimeline(SD.CharacterAppearance __instance, UnityEngine.Playables.PlayableDirector aDirector)
    {
        Safe(() =>
        {
            string asset = "null";
            try { asset = aDirector?.playableAsset?.name ?? "null"; } catch { }
            bool special = asset != null && asset.Contains("Sinclair_Buffet_Special");
            if (ManualTrace || special)
                TraceLog($"OnEndTimelineCallBack app={__instance?.name} asset={asset} dirState={(aDirector == null ? "null" : aDirector.state.ToString())}");
        });
    }

    public static void BeforeNotifyTimelineCameraFocus(SD.CharacterAppearance __instance, float actorTargetBetween)
    {
        Safe(() => { if (ManualTrace) TraceLog($"NotifyTimelineCameraFocus app={__instance?.name} between={actorTargetBetween}"); });
    }
    public static void BeforeCameraZoom(SD.CharacterAppearance __instance, OnBattleCamZoomInfo info, float duration, OnBattleCamOverridePovInfo povinfo)
    {
        Safe(() => { if (ManualTrace) TraceLog($"Camera.Zoom app={__instance?.name} duration={duration:F2} pov={(povinfo != null)} {ZoomInfo(info)}"); });
    }
    public static void BeforeCameraZoomV2Begin(SD.CharacterAppearance __instance, OnBattleCamZoomInfoV2 info, float independentDuration, float startNormalizedTime, Il2CppSystem.Object owner)
    {
        Safe(() => { if (ManualTrace) TraceLog($"Camera.ZoomV2Begin app={__instance?.name} info={(info != null)} duration={independentDuration:F2} startNorm={startNormalizedTime:F2} owner={(owner != null)}"); });
    }
    public static void BeforeCameraZoomV2Apply(SD.CharacterAppearance __instance, OnBattleCamZoomSampleV2 sample, Il2CppSystem.Object owner)
    {
        Safe(() =>
        {
            if (!ManualTrace) return;
            int n = ++ZoomApplyLogged;
            if (n <= 5 || n % 30 == 0)
                TraceLog($"Camera.ZoomV2Apply n={n} app={__instance?.name} sample=struct owner={(owner != null)}");
        });
    }
    public static void BeforeCameraZoomV2Complete(SD.CharacterAppearance __instance, Il2CppSystem.Object owner)
    {
        Safe(() => { if (ManualTrace) TraceLog($"Camera.ZoomV2Complete app={__instance?.name} owner={(owner != null)}"); });
    }
    public static void BeforeCameraRotate(SD.CharacterAppearance __instance, OnBattleCamRotateInfo info, float duration)
    {
        Safe(() => { if (ManualTrace) TraceLog($"Camera.Rotate app={__instance?.name} info={(info != null)} duration={duration:F2}"); });
    }
    public static void BeforeManualCameraStart(CharacterAppearanceCamController __instance)
    {
        Safe(() => { if (ManualTrace) TraceLog($"Cam.OnCameraStart app={__instance?._appearance?.name} {CamProbeState(__instance)}"); });
    }
    public static void BeforeManualCameraEnd(CharacterAppearanceCamController __instance)
    {
        Safe(() => { TraceLog($"Cam.OnCameraEnd app={__instance?._appearance?.name} {CamProbeState(__instance)}"); });
    }
    static string CamProbeState(CharacterAppearanceCamController cam)
    {
        if (cam == null) return "null";
        bool init = false, active = false;
        string actorCam = "?", actorActive = "?", actorDepth = "?", mainDepth = "?";
        try { init = cam.isInitialized; active = cam.isActiveCam; } catch { }
        try { actorCam = cam.camera_Actor == null ? "null" : cam.camera_Actor.enabled.ToString(); } catch { }
        try { actorActive = cam.camera_Actor == null || cam.camera_Actor.gameObject == null ? "null" : cam.camera_Actor.gameObject.activeInHierarchy.ToString(); } catch { }
        try { actorDepth = cam.camera_Actor == null ? "null" : cam.camera_Actor.depth.ToString(); } catch { }
        try { mainDepth = UnityEngine.Camera.main == null ? "null" : UnityEngine.Camera.main.depth.ToString(); } catch { }
        return $"init={init} active={active} actorCam={actorCam} actorActive={actorActive} actorDepth={actorDepth} mainDepth={mainDepth}";
    }
    public static void BeforeTrySetZoomActorAloneV2(OnBattleCamZoomInfoV2 zoomInfo, CharacterAppearanceCamController appearanceCamController, float fallbackDuration, bool useDuelViewerSmoothReturn, bool requireActorAlone, float moveOffsetDirectionX)
    {
        Safe(() =>
        {
            if (ManualTrace || (appearanceCamController != null && IsRedGodApp(appearanceCamController._appearance)))
                TraceLog($"BattleCam.TrySetZoomActorAloneV2 info={(zoomInfo != null)} cam={(appearanceCamController != null)} fallback={fallbackDuration:F2} smooth={useDuelViewerSmoothReturn} requireAlone={requireActorAlone} moveX={moveOffsetDirectionX:F2}");
        });
    }
    public static void AfterTrySetZoomActorAloneV2(bool __result)
    {
        Safe(() => { if (ManualTrace) TraceLog($"BattleCam.TrySetZoomActorAloneV2 result={__result}"); });
    }

    static string ZoomInfo(OnBattleCamZoomInfo info)
    {
        if (info == null) return "info=null";
        try
        {
            return $"info[attacker={info.SetZoomAttacker} targets={info.SetZoomTargets} between={info.SetZoomBetweenPoint:F2} axisY={info.AxizY:F2} size={info.size:F2} duration={info.duration:F2} relative={info.isRelative} speed={info.focusSpeed:F2} ease={info.easeType}]";
        }
        catch (Exception e) { return "infoErr=" + e.Message; }
    }

    static string ZoomState(BattleCamManager m)
    {
        if (m == null) return "bcm=null";
        var s = new System.Text.StringBuilder();
        try { s.Append($" overrideZoom={m._isOverrideZoom}"); } catch { }
        try { s.Append($" actorAloneV2={m._isZoomActorAloneV2Active}"); } catch { }
        try { s.Append($" curScroll={m._curDefaultScroll.ToString()}"); } catch { }
        try { s.Append($" zoomCmd={m._curZoom_Command.ToString()}"); } catch { }
        try { s.Append($" selectView={(m._selectView == null ? "null" : m._selectView.name)}"); } catch { }
        try { s.Append($" targetViews={m._targetViewList?.Count ?? -1}"); } catch { }
        try { s.Append($" mainCam={(m.MainCam == null ? "null" : $"ortho={m.MainCam.orthographicSize:F2},fov={m.MainCam.fieldOfView:F1}")}"); } catch { }
        try { s.Append($" curCam={(m.CurCam == null ? "null" : $"ortho={m.CurCam.orthographicSize:F2},fov={m.CurCam.fieldOfView:F1}")}"); } catch { }
        return "bcm[" + s.ToString().Trim() + "]";
    }

    public static void BeforeSetZoomActorAlone(BattleCamManager __instance, float size, float duration, OnBattleCamZoomInfo zoomInfo, OnBattleCamOverridePovInfo povinfo)
    {
        Safe(() =>
        {
            if (!ManualTrace) return;
            ManualZoomManager = __instance;
            TraceLog($"BattleCam.SetZoomActorAlone size={size:F2} duration={duration:F2} pov={(povinfo != null)} {ZoomInfo(zoomInfo)}");
        });
    }
    public static void AfterSetZoomActorAlone(BattleCamManager __instance)
    {
        Safe(() =>
        {
            if (!ManualTrace) return;
            ManualZoomStarted = true;
            TraceLog($"BattleCam.SetZoomActorAlone after {ZoomState(__instance)}");
        });
    }
    public static bool BeforeResetZoom(BattleCamManager __instance)
    {
        try
        {
            if (__instance != null) CachedCamManager = __instance;
            if (ManualLock && ManualZoomStarted)
            {
                ManualZoomManager = __instance;
                ResetZoomBlocked++;
                if (ResetZoomBlocked <= 5 || ResetZoomBlocked % 60 == 0)
                    TraceLog($"BattleCam.ResetZoom BLOCKED count={ResetZoomBlocked} {ZoomState(__instance)}");
                return false;
            }
            if (ManualTrace) TraceLog($"BattleCam.ResetZoom allowed lock={ManualLock} started={ManualZoomStarted}");
        }
        catch { }
        return true;
    }
    public static void BeforeZoomTween0(float x)
    {
        Safe(() => { if (!ManualTrace) return; int n = ++ZoomTweenLogged; if (n <= 8 || n % 30 == 0) TraceLog($"BattleCam.ZoomTween0 n={n} x={x:F2}"); });
    }
    public static void BeforeZoomTween1(float x)
    {
        Safe(() => { if (!ManualTrace) return; int n = ++ZoomTweenLogged; if (n <= 8 || n % 30 == 0) TraceLog($"BattleCam.ZoomTween1 n={n} x={x:F2}"); });
    }
    public static void BeforeStartFocusing(BattleCamManager __instance) => Safe(() => { if (ManualTrace) TraceLog($"BattleCam.StartFocusing {ZoomState(__instance)}"); });
    public static void BeforeStopFocusing(BattleCamManager __instance) => Safe(() => { if (ManualTrace) TraceLog($"BattleCam.StopFocusing {ZoomState(__instance)}"); });

    internal static void LogCamTransforms(SD.CharacterAppearance app, string phase)
    {
        try
        {
            var cam = app?.CamController;
            if (cam == null) { TraceLog($"cam[{phase}] null"); return; }
            string s = CamProbeState(cam);
            try { if (cam.camera_Actor != null && cam.camera_Actor.transform != null) s += $" actorPos={cam.camera_Actor.transform.localPosition.ToString()} actorRot={cam.camera_Actor.transform.localEulerAngles.ToString()} fov={cam.camera_Actor.fieldOfView:F1}"; } catch { }
            try { if (cam.camPivot_Actor != null && cam.camPivot_Actor.transform != null) s += $" pivotPos={cam.camPivot_Actor.transform.localPosition.ToString()} pivotRot={cam.camPivot_Actor.transform.localEulerAngles.ToString()}"; } catch { }
            try { s += $" pivotAnim={(cam.camPivot_Actor_Anim == null ? "null" : cam.camPivot_Actor_Anim.enabled.ToString())}"; } catch { }
            TraceLog($"cam[{phase}] {s} {ZoomState(ManualZoomManager)}");
        }
        catch (Exception e) { TraceLog($"cam[{phase}] err={e.Message}"); }
    }

    static string ObjRef(UnityEngine.Object o)
    {
        if (o == null) return "null";
        try { return $"{(o.name ?? "?")}({o.GetIl2CppType()?.Name ?? "?"},0x{o.Pointer.ToInt64():X})"; }
        catch (Exception e) { return "err:" + e.Message; }
    }

    internal static void DumpDirectorBindings(UnityEngine.Playables.PlayableDirector pd, UnityEngine.Timeline.TimelineAsset tl, SD.CharacterAppearance app)
    {
        if (pd == null || tl == null) return;
        try
        {
            string camInfo = "cam=null";
            try
            {
                var cam = app?.CamController;
                if (cam != null)
                    camInfo = $"camActor={ObjRef(cam.camera_Actor)} camPivotAnim={ObjRef(cam.camPivot_Actor_Anim)} camPivot={ObjRef(cam.camPivot_Actor)} pivotObject={ObjRef(cam.pivotObject)}";
            }
            catch (Exception e) { camInfo = "camErr=" + e.Message; }
            Plugin.L.LogInfo($"[SkinFix] director bindings asset={tl.name} {camInfo}");
            int n = tl.outputTrackCount;
            for (int i = 0; i < n; i++)
            {
                try
                {
                    var tr = tl.GetOutputTrack(i);
                    if (tr == null) continue;
                    string tn = "?", tt = "?";
                    try { tn = tr.name; tt = tr.GetIl2CppType()?.Name ?? "?"; } catch { }
                    UnityEngine.Object bind = null;
                    try { bind = pd.GetGenericBinding(tr); }
                    catch (Exception e) { Plugin.L.LogWarning($"[SkinFix]   bind[{i}] {tn} error: {e.Message}"); }
                    Plugin.L.LogInfo($"[SkinFix]   bind[{i}] {tn}({tt}) -> {ObjRef(bind)}");
                }
                catch (Exception e) { Plugin.L.LogWarning($"[SkinFix]   bind[{i}] failed: {e.Message}"); }
            }
        }
        catch (Exception e) { Plugin.L.LogWarning("[SkinFix] director binding dump failed: " + e.Message); }
    }

    public static void BeforePlayIntroMoveNext(UnitScript_11016._PlayTransformIntro_d__41 __instance)
    {
        Safe(() =>
        {
            var s = __instance?.__4__this;
            Plugin.L.LogInfo($"[SkinFix] 11016 MoveNext enter state={__instance?.__1__state} frame={UnityEngine.Time.frameCount} cur={CurrentType(__instance)} played={s?._playedTransformIntro} queued={s?._transformIntroQueued} callback={s?._transformIntroCallbackProcessed} started={s?._transformIntroStarted} camera={s?._transformIntroCameraStarted} focus={(s?._transformIntroFocus != null)} wasStop={s?._transformIntroWasStopMove} stopped={s?._transformIntroStoppedMove} wasFocus={s?._transformIntroWasFocusing}");
        });
    }

    public static void AfterPlayIntroMoveNext(UnitScript_11016._PlayTransformIntro_d__41 __instance, bool __result)
    {
        Safe(() =>
        {
            Plugin.L.LogInfo($"[SkinFix] 11016 MoveNext leave state={__instance?.__1__state} result={__result} frame={UnityEngine.Time.frameCount} cur={CurrentType(__instance)}");
            if (!__result) DisarmProbe();
        });
    }

    public static void AfterViewUpdate(BattleUnitView __instance)
    {
        EnsureVoiceHook();
        SecondForm.ApplyPending(__instance);
    }

    // capture + adapt: transformation cinematics. Logs the original, then swaps to the skin owner's
    // cinematic/appearance when the unit wears a skin whose owner has a captured intro.
    public static void BeforePlayTransformIntro(UnitScriptBase __instance, BattleUnitView view, ref SD.CharacterAppearance appearance, ref UnityEngine.Playables.PlayableAsset asset)
    {
        try
        {
            Plugin.L.LogInfo($"[SkinFix] PlayTransformIntro script={__instance?.GetIl2CppType()?.Name} asset={asset?.name} appearance={appearance?.name}");
            var s16 = __instance?.TryCast<UnitScript_11016>();
            if (s16 != null)
            {
                PlayIntroCallSerial++;
                LastPlayHost = s16.Pointer;
                Log11016State("PlayTransformIntro", s16);
            }
            IntroAdapt.Capture(__instance, asset);
            IntroAdapt.Adapt(view, ref appearance, ref asset);
            if (s16 != null) ArmProbe(view, s16, appearance);
        }
        catch (Exception e) { Plugin.L.LogWarning("[SkinFix] intro hook error: " + e.Message); }
    }

    // capture: addressable keys being loaded synchronously (filter for cinematic-ish names)
    public static void BeforeLoadAssetSyncByKey(string key) => Safe(() =>
    {
        if (string.IsNullOrEmpty(key)) return;
        var k = key.ToLowerInvariant();
        if (k.Contains("transform") || k.Contains("intro") || k.Contains("timeline") || k.Contains("playable"))
            Plugin.L.LogInfo($"[SkinFix] LoadAssetSyncByKey key={key}");
    });

    // Explicit special keys are not interchangeable between Dawn and Buffet.
    public static void BeforePlayMultiVoice(ref int personalityId, ref string voiceId, BattleUnitView view, bool isSpecial)
    {
        try
        {
            if (personalityId is 11009 or 11016)
                SkinVoice.Trace($"multi id={personalityId} key={voiceId} view={view != null} special={isSpecial}");
            // Keep the old wearer->skin mapping for `view`-less paths as well.
            if (view != null) SkinVoice.RememberUnit(view);
            int wearerId = 0, ownerId = 0;
            if (view != null && !SkinVoice.TryGetOwner(view, out wearerId, out ownerId))
                return;
            if (view == null) return;
            if (personalityId != wearerId) return;
            // 0.4.19: do not special-case 11009->11016 anymore. Rewrite BOTH the personality id and
            // the embedded voice key, otherwise the game plays/attempts a 11009 key and the skin
            // owner's attack/special voice is missing.
            string oldKey = voiceId;
            string newKey = SkinVoice.RewriteVoiceId(voiceId, wearerId, ownerId);
            newKey = SkinVoice.ForceSecondSuffix(newKey, ownerId, SkinPairs.IsTransformed(ownerId));
            personalityId = ownerId;
            voiceId = newKey;
            if (oldKey != newKey || wearerId != ownerId)
                SkinVoice.Trace($"multi skin-swap {wearerId}->{ownerId} {oldKey} -> {newKey}");
        }
        catch (Exception e) { Plugin.L.LogWarning("[SkinFix] voice swap error: " + e.Message); }
    }

    // dump the override-motion pairs (defaultMotion -> skinMotion) built when a skin viewer initializes
    public static void AfterSetSkillMotionData(BattleSkillViewSkin __instance)
    {
        try
        {
            var t = __instance.GetType();
            var sb = new System.Text.StringBuilder();
            foreach (var f in t.GetFields(System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic))
            {
                var n = f.Name.ToLowerInvariant();
                if (!n.Contains("motion") && !n.Contains("skin")) continue;
                object v;
                try { v = f.GetValue(__instance); } catch { continue; }
                if (v == null) { sb.Append($" {f.Name}=null"); continue; }
                var vt = v.GetType();
                var countProp = vt.GetProperty("Count");
                if (countProp != null)
                {
                    int cnt;
                    try { cnt = (int)countProp.GetValue(v); } catch { continue; }
                    var itemProp = vt.GetProperty("Item");
                    sb.Append($" {f.Name}[{cnt}]=");
                    for (int i = 0; i < cnt && i < 8; i++)
                    {
                        object item;
                        try { item = itemProp.GetValue(v, new object[] { i }); } catch { break; }
                        sb.Append("{" + DumpStruct(item) + "}");
                    }
                }
                else sb.Append($" {f.Name}={DumpStruct(v)}");
            }
            Plugin.L.LogInfo($"[SkinFix] motion data {__instance.GetIl2CppType()?.Name}:{sb}");
        }
        catch (Exception e) { Plugin.L.LogWarning("[SkinFix] motion dump error: " + e.Message); }
    }

    static string DumpStruct(object o)
    {
        if (o == null) return "null";
        var t = o.GetType();
        if (t.IsPrimitive || t.IsEnum || o is string) return o.ToString();
        var parts = new List<string>();
        foreach (var f in t.GetFields(System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic))
        {
            if (f.Name.StartsWith("NativeFieldInfoPtr")) continue;
            object val;
            try { val = f.GetValue(o); } catch { continue; }
            if (val == null || val.GetType().IsPrimitive || val is string || val.GetType().IsEnum)
                parts.Add($"{f.Name}={(val == null ? "null" : val.ToString())}");
        }
        foreach (var p in t.GetProperties(System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public))
        {
            if (p.GetIndexParameters().Length > 0) continue;
            object val;
            try { val = p.GetValue(o); } catch { continue; }
            if (val == null || val.GetType().IsPrimitive || val is string || val.GetType().IsEnum)
                parts.Add($"{p.Name}={(val == null ? "null" : val.ToString())}");
        }
        return string.Join(",", parts);
    }

    // --- presentation diagnostics ---
    // H0: which skin skill model is actually baked into the combat viewer
    public static void AfterSkinViewInit(BattleSkillViewSkin __instance, BattleActionLog actionLog, BattleSkillViewer viewer) => Safe(() =>
    {
        int baked = 0;
        try { baked = viewer?._currentSkinSkillModel?.GetID() ?? 0; } catch { }
        if (baked != 0) BakedByViewer[__instance.Pointer] = baked;
        Plugin.L.LogInfo($"[SkinFix] SkinView.Init bakedSkinModel={baked} class={__instance?.GetIl2CppType()?.Name}");
    });

    // H2 + FIX: the vanilla remap never fires for skinned wearers at all (confirmed: even base skills
    // log NO-REMAP), so we force it ourselves. If the viewer baked a skin skill whose motion differs
    // from the base motion of its tier (variant skill like 1011605/S4 over tier-3 S3), rewrite the
    // requested base motion to the skin skill's motion.
    public static void AfterGetPlaybackMotion(BattleSkillViewSkin __instance, MOTION_DETAIL motion, ref MOTION_DETAIL __result)
    {
        try
        {
            var res = __result;
            if ((int)motion > 40) return;
            string cls = __instance?.GetIl2CppType()?.Name;

            if (Plugin.VariantFix.Value && __instance != null
                && BakedByViewer.TryGetValue(__instance.Pointer, out int baked)
                && MotionBySkillId.TryGetValue(baked, out string skinMotion)
                && !string.IsNullOrEmpty(skinMotion) && skinMotion != "Default")
            {
                int tier = SkinStaticData.GetSkillTier(baked);
                string baseMotion = "S" + tier;
                // only remap requests for the base motion of this tier, and only when they actually differ
                if (skinMotion != baseMotion && motion.ToString() == baseMotion
                    && Enum.TryParse(skinMotion, out MOTION_DETAIL want))
                {
                    if (res != want)
                    {
                        Once($"fix:{baked}:{motion}->{want}", $"[SkinFix] FORCE playback motion {motion} -> {want} for baked skin skill {baked} ({cls})");
                        __result = want;
                        res = want;
                    }
                }
            }

            if (motion != res)
                Once($"pm:{cls}:{motion}->{res}", $"[SkinFix] playback motion remap {motion} -> {res} ({cls})");
            else
                Once($"pmx:{cls}:{motion}", $"[SkinFix] playback motion NO-REMAP requested={motion} ({cls})");
        }
        catch (Exception e) { Plugin.L.LogWarning("[SkinFix] playback probe error: " + e.Message); }
    }

}
