using System;
using System.Collections.Generic;
using HarmonyLib;
using SkinSystem;

namespace SkinFix;

static class SkinVoice
{
    const int Dawn = 11009, Buffet = 11016;
    static readonly HashSet<string> Logged = new();
    static readonly Dictionary<int, int> OwnerByWearer = new();
    [ThreadStatic] static bool formation;
    [ThreadStatic] static BattleUnitView selecting;

    internal static void Trace(string text)
    {
        lock (Logged)
            if (Logged.Count < 140 && Logged.Add(text)) Plugin.L.LogInfo("[SkinFix] voice trace " + text);
    }

    static void Patch(Harmony h, Type type, string name, string before = null, string after = null)
    {
        try
        {
            var method = AccessTools.DeclaredMethod(type, name) ?? throw new MissingMethodException(name);
            h.Patch(method, prefix: before == null ? null : new HarmonyMethod(typeof(SkinVoice), before),
                postfix: after == null ? null : new HarmonyMethod(typeof(SkinVoice), after));
            Trace($"hooked {type.Name}.{name}");
        }
        catch (Exception e) { Plugin.L.LogWarning($"[SkinFix] voice hook {name}: {e.Message}"); }
    }

    internal static void Install(Harmony h)
    {
        Patch(h, typeof(MainUI.FormationUIPanel), "OnClickPersonality", nameof(Click), nameof(EndClick));
        Patch(h, typeof(BattleUnitView), "SetPlayVoice", nameof(EnterVoice), nameof(LeaveVoice));
        Patch(h, typeof(UnitScript_11009), "OnEGOStartVoice", nameof(TransformVoice));
    }

    // Only called from a live UI click or battle, never from plugin startup.
    internal static void InstallAudio(Harmony h)
    {
        Patch(h, typeof(VoiceGenerator), "PlayFormationVoice", nameof(FormationVoice));
        Patch(h, typeof(VoiceGenerator), "PlayBattleSelectVoice", nameof(SelectVoice));
        // 0.4.19: skill voices baked into timelines converge on OnSkillVoice -> PlaySkillVoice.
        // TrySkinVoicePlay is gated by _skinVoiceNextAllowed/_skinVoiceCoolTime; resetting that gate
        // for the skinned appearance lets the game play the skin owner's voice event.
        Patch(h, typeof(SD.CharacterAppearance), "OnSkillVoice", nameof(BeforeOnSkillVoice));
        Patch(h, typeof(VoiceGenerator), "PlaySkillVoice", nameof(SkillVoicePrefix));
        Patch(h, typeof(VoiceGenerator), "TrySkinVoicePlay", after: nameof(AfterTrySkinVoicePlay));
        // 0.4.24: second-form non-skill voices (panic/stagger, death, kill) are requested by
        // BattleUnitView.SetPlayVoice through these static category methods, often with the skin
        // owner id and default index=1. Rewrite both id and index to the second-form voice.
        Patch(h, typeof(VoiceGenerator), "PlayBattleBreakVoice", nameof(BattleVoicePrefix));
        Patch(h, typeof(VoiceGenerator), "PlayBattleEnemyBreakVoice", nameof(BattleVoicePrefix));
        Patch(h, typeof(VoiceGenerator), "PlayBattleKillVoice", nameof(BattleVoicePrefix));
        Patch(h, typeof(VoiceGenerator), "PlayBattleDeadVoice", nameof(BattleVoicePrefix));
        Patch(h, typeof(VoiceGenerator), "PlayBattleAllyDeadVoice", nameof(BattleVoicePrefix));
        Patch(h, typeof(VoiceGenerator), "PlayBattleEndCommandVoice", nameof(BattleVoicePrefix));
    }

    internal static void Remember(int wearer, int owner)
    {
        if (wearer <= 0 || owner <= 0 || wearer == owner) return;
        lock (OwnerByWearer) OwnerByWearer[wearer] = owner;
    }

    internal static void Remember(BattleUnitModel_Player model, SkinStaticData skin)
    {
        try
        {
            if (model == null || skin == null) return;
            int owner = skin.skinId;
            if (owner <= 0) return;
            try { Remember(model.GetUnitID(), owner); } catch { }
            try { Remember(model.GetOriginUnitID(), owner); } catch { }
        }
        catch { }
    }

    internal static void Forget(BattleUnitView view)
    {
        try
        {
            var player = view?._unitModel?.TryCast<BattleUnitModel_Player>();
            if (player == null) return;
            int wearer = 0, origin = 0;
            try { wearer = player.GetUnitID(); } catch { }
            try { origin = player.GetOriginUnitID(); } catch { }
            lock (OwnerByWearer)
            {
                if (wearer > 0) OwnerByWearer.Remove(wearer);
                if (origin > 0 && origin != wearer) OwnerByWearer.Remove(origin);
            }
        }
        catch { }
    }

    internal static bool RememberUnit(BattleUnitView view)
    {
        try
        {
            var model = view?._unitModel;
            var player = model?.TryCast<BattleUnitModel_Player>();
            var skin = player?.GetSkinData();
            if (player == null || skin == null) return false;
            Remember(player, skin);
            return true;
        }
        catch { return false; }
    }

    internal static bool TryGetOwner(BattleUnitView view, out int wearerId, out int ownerId)
    {
        wearerId = 0; ownerId = 0;
        try
        {
            var model = view?._unitModel;
            var player = model?.TryCast<BattleUnitModel_Player>();
            var skin = player?.GetSkinData();
            if (player == null || skin == null) return false;
            wearerId = model.GetUnitID();
            ownerId = skin.skinId;
            if (wearerId <= 0 || ownerId <= 0 || wearerId == ownerId) return false;
            Remember(wearerId, ownerId);
            return true;
        }
        catch { return false; }
    }

    // voice ids look like battle_endcommand_11009_2 / battle_special_11009_5.
    internal static bool TryMapOwner(int id, out int wearerId, out int ownerId)
    {
        wearerId = 0; ownerId = 0;
        lock (OwnerByWearer)
        {
            if (OwnerByWearer.TryGetValue(id, out var mapped) && mapped > 0 && mapped != id)
            {
                wearerId = id; ownerId = mapped; return true;
            }
        }
        // GetUnitOrSkinVoiceID() can already return the skin owner id (e.g. 11016).
        if (id == Buffet) { wearerId = 0; ownerId = Buffet; return true; }
        return false;
    }

    internal static string RewriteVoiceId(string voiceId, int wearerId, int ownerId)
    {
        if (string.IsNullOrEmpty(voiceId) || wearerId <= 0 || ownerId <= 0 || wearerId == ownerId)
            return voiceId;
        string w = wearerId.ToString();
        string o = ownerId.ToString();
        string result = voiceId;
        result = result.Replace("_" + w + "_", "_" + o + "_");
        if (result.EndsWith("_" + w, StringComparison.Ordinal))
            result = result.Substring(0, result.Length - w.Length) + o;
        return result;
    }

    internal static string ForceSecondSuffix(string voiceId, int ownerId, bool transformed)
    {
        if (!transformed || ownerId != Buffet || string.IsNullOrEmpty(voiceId) || !voiceId.EndsWith("_1"))
            return voiceId;
        // Only face voice categories have _2 in Voice_Sinclair_Contem_11016; special voice suffixes
        // (battle_special_11016_5 etc.) are ability indices, not forms.
        string[] prefixes =
        {
            "battle_select_", "battle_endcommand_", "battle_enemy_break_",
            "battle_break_", "battle_kill_", "battle_dead_"
        };
        foreach (var p in prefixes)
            if (voiceId.StartsWith(p, StringComparison.Ordinal))
                return voiceId.Substring(0, voiceId.Length - 2) + "_2";
        return voiceId;
    }

    internal static void ResetSkinVoiceGate()
    {
        try
        {
            VoiceGenerator._skinVoiceCoolTime = 0f;
            var next = VoiceGenerator._skinVoiceNextAllowed;
            if (next != null) next.Clear();
        }
        catch (Exception e) { Trace("cooldown reset failed: " + e.Message); }
    }

    static void Click(int personalityId, MainUI.FormationPersonalityUI ui, out bool __state)
    {
        __state = formation;
        formation = false;
        try
        {
            if (personalityId != Dawn) return;
            var info = ui?.Info;
            formation = info?.PersonalityId == Dawn && info.SkinId == Buffet;
            Trace($"click id={personalityId} card={info?.PersonalityId} skin={info?.SkinId} match={formation}");
            Hooks.EnsureVoiceHook();
        }
        catch (Exception e) { Trace("click fallback: " + e.Message); }
    }
    static void EndClick(bool __state) => formation = __state;

    static void FormationVoice(ref int id, int index, string addID)
    {
        if (id != Dawn) return;
        bool match = formation && index == 1 && string.IsNullOrEmpty(addID);
        Trace($"formation id={id} index={index} suffix={addID} match={match}");
        if (match) id = Buffet;
    }

    static bool Matches(BattleUnitView view, string scene)
    {
        var player = view?._unitModel?.TryCast<BattleUnitModel_Player>();
        var skin = player?.GetSkinData();
        if (skin == null) { Trace($"{scene} skip view={view != null} skin="); return false; }
        Remember(player, skin);
        if (skin.skinId != Buffet) { Trace($"{scene} skip view={view != null} skin={skin.skinId}"); return false; }
        int origin = player.GetOriginUnitID(), unit = player.GetUnitID();
        bool match = origin == Dawn || unit == Dawn;
        Trace($"{scene} origin={origin} unit={unit} skin={skin.skinId} match={match}");
        return match;
    }

    static void EnterVoice(BattleUnitView __instance, Voice.BattleCharacterVoiceType key, out BattleUnitView __state)
    {
        __state = selecting;
        selecting = null;
        try
        {
            RememberUnit(__instance);
            if (key == Voice.BattleCharacterVoiceType.Select && Matches(__instance, "select"))
            {
                selecting = __instance;
                Hooks.EnsureVoiceHook();
            }
            else if (key == Voice.BattleCharacterVoiceType.S1
                || key == Voice.BattleCharacterVoiceType.S2
                || key == Voice.BattleCharacterVoiceType.S3
                || key == Voice.BattleCharacterVoiceType.EndCommand)
            {
                Trace($"setplay key={key} view={(__instance != null)}");
            }
        }
        catch (Exception e) { Trace("select fallback: " + e.Message); }
    }
    static void LeaveVoice(BattleUnitView __state) => selecting = __state;

    static void SelectVoice(ref int id, ref int index, string addID)
    {
        try
        {
            if (id != Dawn && id != Buffet) return;
            Trace($"battle-select id={id} index={index} suffix={addID} scoped={selecting != null}");
            if (selecting == null || !string.IsNullOrEmpty(addID)) return;
            // The game can ask for the select voice while the transform intro is still finishing,
            // before SecondForm has swapped _curAppearance to Perfect. Trust the owner's transform
            // state too, otherwise we request first-form battle_select_11016_1 after transforming.
            bool second = selecting._curAppearance?.name?.StartsWith("11016_Sinclair_Buffet_PerfectAppearance") == true
                || SkinPairs.IsTransformed(Buffet);
            index = second ? 2 : 1;
            id = Buffet;
            Trace($"battle-select second={second} app={selecting._curAppearance?.name} transformed={SkinPairs.IsTransformed(Buffet)} request=battle_select_{id}_{index}");
        }
        catch (Exception e) { Trace("battle-select fallback: " + e.Message); }
    }

    static void BeforeOnSkillVoice(SD.CharacterAppearance __instance)
    {
        try
        {
            string name = null;
            try { name = __instance?.name; } catch { }
            if (string.IsNullOrEmpty(name)) return;
            // Only touch the red-god / Dawn appearances (and any currently mapped skinned unit).
            if (name.StartsWith("11016_", StringComparison.Ordinal)
                || name.StartsWith("11009_", StringComparison.Ordinal))
            {
                ResetSkinVoiceGate();
                Trace($"onskill app={name} ownerMap={OwnerByWearer.Count}");
            }
        }
        catch (Exception e) { Trace("onskill fallback: " + e.Message); }
    }

    static void SkillVoicePrefix(ref int id, bool isSpecial)
    {
        try
        {
            int owner;
            bool mapped;
            lock (OwnerByWearer) mapped = OwnerByWearer.TryGetValue(id, out owner);
            if (mapped)
            {
                Trace($"skill-voice id={id} -> {owner} special={isSpecial}");
                id = owner;
                ResetSkinVoiceGate();
            }
            else if (id == Buffet)
            {
                ResetSkinVoiceGate();
            }
        }
        catch (Exception e) { Trace("skill-voice fallback: " + e.Message); }
    }

    // Prefix shared by PlayBattle{Break,EnemyBreak,Kill,Dead,AllyDead,EndCommand}Voice.
    // All pass (int id, bool isSpecial, int index, ...): id may be the wearer id (11009) or
    // already the skin owner id (11016); index is 1-based and defaults to 1.
    static void BattleVoicePrefix(ref int id, ref int index)
    {
        try
        {
            if (!TryMapOwner(id, out int wearerId, out int ownerId)) return;
            if (wearerId > 0 && wearerId != ownerId) id = ownerId;
            bool second = ownerId == Buffet && SkinPairs.IsTransformed(ownerId);
            if (second && index == 1)
            {
                index = 2;
                Trace($"battle-voice {wearerId}->{ownerId} index=2 transformed=True");
            }
            else if (wearerId > 0 && wearerId != ownerId)
                Trace($"battle-voice {wearerId}->{ownerId} index={index} transformed={second}");
        }
        catch (Exception e) { Trace("battle-voice fallback: " + e.Message); }
    }

    static void AfterTrySkinVoicePlay(int ownerId, bool __result)
    {
        try { Trace($"try-skin-voice owner={ownerId} result={__result}"); }
        catch { }
    }

    static bool TransformVoice(UnitScript_11009 __instance)
    {
        try
        {
            var view = __instance.GetView();
            if (!Matches(view, "ego-start")) return true;
            Hooks.EnsureVoiceHook();
            const string key = "battle_special_11016_12_b";
            var evt = VoiceGenerator.PlayMultiVoice(Buffet, key, view, false, false, 2f);
            bool valid = evt != null && evt.instance_Voice.isValid();
            Trace($"ego-start request={key} returned={evt?.voiceId} valid={valid} fallback={!valid}");
            return !valid;
        }
        catch (Exception e) { Trace("ego-start fallback: " + e.Message); return true; }
    }
}
