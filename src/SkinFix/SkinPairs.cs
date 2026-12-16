using System;
using System.Collections.Generic;
using System.IO;
using HarmonyLib;
using UnityEngine.Playables;
using SkinSystem;

namespace SkinFix;

// Transform-intro adaptation: capture each personality's transformation cinematic (asset + which appearance
// it plays on), and when a skinned unit transforms, swap the cinematic args so the SKIN OWNER's intro
// plays on the SKIN's appearance.
static class IntroAdapt
{
    // personality id -> intro asset name. In-memory captures are backed by a persisted json file,
    // so once an asset name is known it can be reloaded in any later session without the owner present.
    static readonly Dictionary<int, PlayableAsset> Assets = new();
    static readonly Dictionary<int, string> AssetNames = new();
    static readonly Dictionary<IntPtr, (int skinId, string baseApp)> SkinByView = new();
    static bool _namesLoaded;

    static string StorePath
    {
        get
        {
            var dir = Path.GetDirectoryName(typeof(IntroAdapt).Assembly.Location);
            return Path.Combine(dir, "skinfix_intro_assets.json");
        }
    }

    static void LoadNames()
    {
        if (_namesLoaded) return;
        _namesLoaded = true;
        try
        {
            if (File.Exists(StorePath))
                foreach (var line in File.ReadAllLines(StorePath))
                {
                    var parts = line.Split('=');
                    if (parts.Length == 2 && int.TryParse(parts[0].Trim(), out var id) && !AssetNames.ContainsKey(id))
                        AssetNames[id] = parts[1].Trim();
                }
            if (AssetNames.Count > 0)
                Plugin.L.LogInfo($"[SkinFix] loaded {AssetNames.Count} known intro asset names");
        }
        catch (Exception e) { Plugin.L.LogWarning("[SkinFix] intro store load failed: " + e.Message); }
    }

    static void SaveNames()
    {
        try
        {
            var sb = new System.Text.StringBuilder();
            foreach (var kv in AssetNames) sb.AppendLine($"{kv.Key}={kv.Value}");
            File.WriteAllText(StorePath, sb.ToString());
        }
        catch (Exception e) { Plugin.L.LogWarning("[SkinFix] intro store save failed: " + e.Message); }
    }

    static int ScriptPersonalityId(string scriptTypeName)
    {
        // UnitScript_11016 -> 11016
        if (scriptTypeName != null && scriptTypeName.StartsWith("UnitScript_")
            && int.TryParse(scriptTypeName.Substring(11), out var id)) return id;
        return 0;
    }

    static string SafeName(UnityEngine.Object o)
    {
        if (o == null) return null;
        try { return o.name; } catch { return null; }
    }

    // capture path: any personality playing its own transformation intro
    public static void Capture(UnitScriptBase script, PlayableAsset asset)
    {
        if (asset == null) return;
        string assetName = SafeName(asset);
        if (assetName == null) return;
        int pid = ScriptPersonalityId(script?.GetIl2CppType()?.Name);
        if (pid == 0) return;
        LoadNames();
        if (!Assets.ContainsKey(pid))
        {
            Assets[pid] = asset;
            Plugin.L.LogInfo($"[SkinFix] captured transform intro asset for {pid}: {assetName}");
        }
        if (!AssetNames.TryGetValue(pid, out var known) || known != assetName)
        {
            AssetNames[pid] = assetName;
            SaveNames();
        }
    }

    public static string KnownAssetName(int skinId) { LoadNames(); return AssetNames.TryGetValue(skinId, out var n) ? n : null; }

    public static void NoteSkin(IntPtr viewPtr, int skinId, string baseAppearanceName) => SkinByView[viewPtr] = (skinId, baseAppearanceName);

    public static bool TryGetSkin(IntPtr viewPtr, out int skinId, out string baseAppearanceName)
    {
        if (SkinByView.TryGetValue(viewPtr, out var v)) { skinId = v.skinId; baseAppearanceName = v.baseApp; return true; }
        skinId = 0; baseAppearanceName = null; return false;
    }

    // The captured name identifies an embedded timeline, not necessarily an Addressables key.
    static PlayableAsset Resolve(SD.CharacterAppearance app, string name)
    {
        var motions = app.motionList;
        for (int i = 0; motions != null && i < motions.Count; ++i)
        {
            var clips = motions[i]?.timelineAssets;
            for (int j = 0; clips != null && j < clips.Count; ++j)
            {
                var clip = clips[j];
                if (clip != null && SafeName(clip) == name) return clip;
            }
        }
        if (Assets.TryGetValue(11016, out var cached) && cached != null && SafeName(cached) == name) return cached;
        var all = UnityEngine.Resources.FindObjectsOfTypeAll(Il2CppInterop.Runtime.Il2CppType.Of<UnityEngine.Timeline.TimelineAsset>());
        for (int i = 0; all != null && i < all.Length; ++i)
            if (all[i] != null && SafeName(all[i]) == name) return all[i].TryCast<PlayableAsset>();
        return null;
    }

    sealed class Replay
    {
        public UnitScript_11016 Script;
        public BattleUnitView View;
        public SD.CharacterAppearance App;
        public PlayableAsset Asset;
        public UnityEngine.Coroutine Routine;
        public float Start;
        public float StoppedAt;
        public bool Seen;
        public Il2CppSystem.Collections.Generic.List<UnitScriptBase> RegList;
        public UnitScriptBase RegScript;
        public bool Manual;
        public ViewFocusInfo ManualFocus;
        public BattleCamManager ManualCamManager;
        public CharacterAppearanceCamController ManualCam;
        public bool ManualCamStarted;
        public bool ManualActorWasActive;
        public bool ManualActorWasEnabled;
        public bool ManualWasStopMove;
        public bool ManualStoppedMove;
        public bool ManualWasFocusing;
        public bool ManualCleaned;
        public int CamProbeStage;
    }
    static readonly Dictionary<IntPtr, Replay> Active = new();

    static void Unregister(Replay r)
    {
        if (r == null) return;
        try { if (r.RegList != null && r.RegScript != null) r.RegList.Remove(r.RegScript); }
        catch (Exception e) { Plugin.L.LogWarning("[SkinFix] intro unregister: " + e.Message); }
        r.RegList = null;
        r.RegScript = null;
    }

    static void CleanupManual(Replay r, bool complete)
    {
        if (r == null || !r.Manual || r.ManualCleaned) return;
        r.ManualCleaned = true;
        Hooks.EndManualLock();
        try { if (r.App != null) r.App.IsRunningTimeline = false; } catch { }
        try { var pd = r.App == null ? null : r.App._playableDirector; if (pd != null && pd.state == PlayState.Playing) pd.Stop(); } catch { }
        try { Hooks.LogCamTransforms(r.App, "cleanup-pre"); } catch { }
        Hooks.FinishManualZoom();
        try
        {
            if (r.ManualCamManager != null && r.ManualFocus != null)
            {
                r.ManualCamManager.RemoveFocusingTarget(r.ManualFocus);
                Plugin.L.LogInfo("[SkinFix] manual focus removed from BattleCamManager");
            }
        }
        catch (Exception e) { Plugin.L.LogWarning("[SkinFix] manual focus removal failed: " + e.Message); }
        try { r.ManualFocus?.RemoveViewFocus(); } catch { }
        try { if (r.ManualStoppedMove && r.View != null) r.View.SetStopMove(r.ManualWasStopMove); } catch { }
        try { if (r.Script != null) { r.Script.ClearTransformIntro(); if (complete) r.Script.CompleteTransformIntro(); } } catch { }
        try
        {
            if (r.ManualCamStarted && r.ManualCam != null && r.ManualCam.isActiveCam)
            {
                r.ManualCam.OnCameraEnd();
                Plugin.L.LogInfo("[SkinFix] manual cam cleanup OnCameraEnd " + CamState(r.ManualCam));
            }
        }
        catch (Exception e) { Plugin.L.LogWarning("[SkinFix] manual cam cleanup failed: " + e.Message); }
        try
        {
            if (r.ManualCamStarted && r.ManualCam != null && r.ManualCam.camera_Actor != null)
            {
                var ac = r.ManualCam.camera_Actor;
                if (ac.gameObject != null) ac.gameObject.SetActive(r.ManualActorWasActive);
                ac.enabled = r.ManualActorWasEnabled;
                Plugin.L.LogInfo($"[SkinFix] manual cam actor restored active={r.ManualActorWasActive} enabled={r.ManualActorWasEnabled}");
            }
        }
        catch (Exception e) { Plugin.L.LogWarning("[SkinFix] manual cam actor restore failed: " + e.Message); }
        Hooks.EndManualTrace();
    }

    static MOTION_DETAIL FindIntroMotion(SD.CharacterAppearance app, PlayableAsset asset, out int timelineIndex, out bool found)
    {
        timelineIndex = 0;
        found = false;
        try
        {
            var motions = app?.motionList;
            for (int i = 0; motions != null && i < motions.Count; i++)
            {
                var mo = motions[i];
                var clips = mo?.timelineAssets;
                if (clips == null) continue;
                for (int j = 0; j < clips.Count; j++)
                {
                    var clip = clips[j];
                    if (clip != null && asset != null && clip.name == asset.name)
                    {
                        var d = mo.MotionDetail;
                        timelineIndex = j;
                        found = true;
                        Plugin.L.LogInfo($"[SkinFix] intro manual: asset {asset.name} found in motionList[{i}] motion={d} index={j}/{clips.Count}");
                        return d;
                    }
                }
            }
        }
        catch (Exception e) { Plugin.L.LogWarning("[SkinFix] intro manual motion scan failed: " + e.Message); }
        Plugin.L.LogInfo("[SkinFix] intro manual: asset not found in motionList, bind motion=Default");
        return MOTION_DETAIL.Default;
    }

    static string CamState(CharacterAppearanceCamController cam)
    {
        if (cam == null) return "null";
        bool init = false, active = false;
        string actorCam = "?", actorActive = "?", pivot = "?", pivotActive = "?", actorDepth = "?", mainDepth = "?";
        try { init = cam.isInitialized; active = cam.isActiveCam; } catch { }
        try { actorCam = cam.camera_Actor == null ? "null" : cam.camera_Actor.enabled.ToString(); } catch { }
        try { actorActive = cam.camera_Actor == null || cam.camera_Actor.gameObject == null ? "null" : cam.camera_Actor.gameObject.activeInHierarchy.ToString(); } catch { }
        try { actorDepth = cam.camera_Actor == null ? "null" : cam.camera_Actor.depth.ToString(); } catch { }
        try { mainDepth = UnityEngine.Camera.main == null ? "null" : UnityEngine.Camera.main.depth.ToString(); } catch { }
        try { pivot = cam.camPivot_Actor == null ? "null" : cam.camPivot_Actor.activeSelf.ToString(); } catch { }
        try { pivotActive = cam.camPivot_Actor_Active == null ? "null" : cam.camPivot_Actor_Active.activeSelf.ToString(); } catch { }
        return $"init={init} active={active} actorCam={actorCam} actorActive={actorActive} actorDepth={actorDepth} mainDepth={mainDepth} pivot={pivot} pivotActive={pivotActive}";
    }

    static CharacterAppearanceCamController EnsureManualCam(SD.CharacterAppearance app, string phase, out bool startedByUs)
    {
        // 0.4.21: restore the actor-camera startup that 0.4.16 used. 0.4.20 already has focus
        // (AddFocusingTarget) and the V1 zoom; the missing piece for a visible close-up is the
        // appearance camera controller being marked active. Only touch an already initialized
        // controller and pair every start with an explicit OnCameraEnd in cleanup.
        startedByUs = false;
        try
        {
            var cam = app?.CamController;
            if (cam == null) { Plugin.L.LogWarning("[SkinFix] intro manual cam: no CamController"); return null; }
            Plugin.L.LogInfo($"[SkinFix] intro manual cam({phase}) before {CamState(cam)}");
            if (!cam.isInitialized)
            {
                Plugin.L.LogWarning("[SkinFix] intro manual cam: controller not initialized; skipping OnCameraStart");
                return cam;
            }
            if (!cam.isActiveCam)
            {
                cam.OnCameraStart();
                startedByUs = true;
                // 0.4.21: OnCameraStart only activates the pivot container in this build; the
                // timeline CamActor track writes to camera_Actor but a disabled/inactive Camera
                // renders nothing. Enable it explicitly and restore the recorded state in cleanup.
                try
                {
                    if (cam.camera_Actor != null)
                    {
                        if (cam.camera_Actor.gameObject != null) cam.camera_Actor.gameObject.SetActive(true);
                        cam.camera_Actor.enabled = true;
                    }
                }
                catch (Exception e) { Plugin.L.LogWarning("[SkinFix] manual cam actor enable failed: " + e.Message); }
            }
            Plugin.L.LogInfo($"[SkinFix] intro manual cam({phase}) after {CamState(cam)} startedByUs={startedByUs}");
            return cam;
        }
        catch (Exception e)
        {
            Plugin.L.LogWarning("[SkinFix] manual cam start failed: " + e.Message);
            return null;
        }
    }

    public static bool TryReplayIntro(BattleUnitView view)
    {
        try
        {
            Hooks.EndManualTrace();
            var player = view._unitModel?.TryCast<BattleUnitModel_Player>();
            if (player == null || player.GetOriginUnitID() != 11009 || player.GetSkinData()?.skinId != 11016) return false;
            const string first = "11016_Sinclair_BuffetAppearance";
            var app = view._curAppearance;
            if (app == null || !app.name.StartsWith(first, StringComparison.Ordinal) || !app.gameObject.activeInHierarchy)
            {
                Plugin.L.LogInfo($"[SkinFix] intro fallback: first form inactive, current={app?.name}");
                return false;
            }
            string name = KnownAssetName(11016) ?? "Sinclair_Buffet_Special_Timeline_1";
            var asset = Resolve(app, name);
            if (asset == null)
            {
                Plugin.L.LogInfo($"[SkinFix] intro fallback: no loaded timeline {name}");
                return false;
            }
            // 0.4.11: 0.4.10 完全镜像了入口字段但仍首帧 Clear/Complete，说明差异在宿主初始化/注册或外部入口。
            // 先按原生初始化流程 Init→Init_After→SetTransformed，再依次尝试直接调用、Queue 入口、注册进 model._unitScripts。
            bool viewActive = false, appActive = false, hasDirector = false, hasTransformed = false;
            try { viewActive = view.enabled && view.gameObject.activeInHierarchy; } catch { }
            try { appActive = app.enabled && app.gameObject.activeInHierarchy; } catch { }
            try { hasDirector = app._playableDirector != null; } catch { }
            try { hasTransformed = UnitScript_11016.HasTransformedAppearance(view); } catch { }
            string assetType = null;
            try { assetType = asset.GetIl2CppType()?.Name; } catch { }
            string viewState = "?";
            try
            {
                var pd = app._playableDirector;
                string dirAsset = "null";
                try { dirAsset = pd?.playableAsset?.name ?? "null"; } catch { }
                string dirState = "?";
                try { dirState = pd?.state.ToString() ?? "null"; } catch { }
                bool runningTl = false;
                try { runningTl = app.IsRunningTimeline; } catch { }
                viewState = $"runningTimeline={runningTl} dirAsset={dirAsset} dirState={dirState} stop={view._isStopMove} moving={view._isMoving} focusCam={view._focusByCam} focusUI={view.focusByUI} disMotion={view._isDisableMotion}";
            }
            catch (Exception e) { viewState = "err:" + e.Message; }
            Plugin.L.LogInfo($"[SkinFix] intro host prepared viewActive={viewActive} appActive={appActive} focus=False director={hasDirector} hasTransformedAppearance={hasTransformed} asset={asset.name} assetType={assetType} {viewState}");

            // 0.4.12: native caller may bind the timeline to the appearance's PlayableDirector before
            // PlayTransformIntro. Try pre-binding; if the guard checks playableAsset != null it will pass.
            var pd0 = app._playableDirector;
            if (pd0 != null)
            {
                try
                {
                    string beforeAsset = pd0.playableAsset?.name ?? "null";
                    if (pd0.playableAsset != asset) pd0.playableAsset = asset;
                    string afterAsset = pd0.playableAsset?.name ?? "null";
                    Plugin.L.LogInfo($"[SkinFix] intro prebind director {beforeAsset} -> {afterAsset} state={pd0.state}");
                }
                catch (Exception e) { Plugin.L.LogWarning("[SkinFix] intro prebind failed: " + e.Message); }
            }

            UnitScript_11016 MakeHost(string tag, bool initBase, bool setArgs)
            {
                var h = new UnitScript_11016();
                if (initBase)
                {
                    int serial0 = Hooks.PlayIntroCallSerial;
                    try { h.Init(player); } catch (Exception e) { Plugin.L.LogWarning($"[SkinFix] host init({tag}) Init threw: {e.Message}"); }
                    try { h.Init_After(player, view); } catch (Exception e) { Plugin.L.LogWarning($"[SkinFix] host init({tag}) Init_After threw: {e.Message}"); }
                    h._model = player;
                    h._battleUnitView = view;
                    try { h.SetTransformed(); } catch (Exception e) { Plugin.L.LogWarning($"[SkinFix] host init({tag}) SetTransformed threw: {e.Message}"); }
                    Plugin.L.LogInfo($"[SkinFix] host init({tag}) done playIntroDelta={Hooks.PlayIntroCallSerial - serial0} model={(h._model != null)} view={(h._battleUnitView != null)}");
                }
                h._model = player;
                h._battleUnitView = view;
                h._isTransformed = true;
                h._playedTransformIntro = true;
                h._transformIntroQueued = true;
                h._transformIntroCancelled = false;
                h._transformIntroCallbackProcessed = false;
                h._transformIntroAppearance = setArgs ? app : null;
                h._transformIntroAsset = setArgs ? asset : null;
                h._transformIntroFocus = null;
                return h;
            }

            bool TryDirect(UnitScript_11016 h, string tag, Il2CppSystem.Collections.Generic.List<UnitScriptBase> regList = null)
            {
                if (regList != null)
                {
                    try { regList.Add(h); Plugin.L.LogInfo($"[SkinFix] intro host registered({tag}) scripts={regList.Count}"); }
                    catch (Exception e) { Plugin.L.LogWarning($"[SkinFix] host register({tag}) failed: {e.Message}"); regList = null; }
                }
                Hooks.ArmProbe(view, h, app);
                Il2CppSystem.Collections.IEnumerator iterator = null;
                try { iterator = h.PlayTransformIntro(view, app, asset); }
                catch (Exception e) { Plugin.L.LogWarning($"[SkinFix] intro iterator build threw({tag}): {e.Message}"); }
                Plugin.L.LogInfo($"[SkinFix] intro iterator({tag})={(iterator != null)} started={h._transformIntroStarted} camera={h._transformIntroCameraStarted} cancelled={h._transformIntroCancelled} callback={h._transformIntroCallbackProcessed} queued={h._transformIntroQueued} transformed={h._isTransformed} played={h._playedTransformIntro}");
                if (iterator == null)
                {
                    if (regList != null) { try { regList.Remove(h); } catch { } }
                    Hooks.DisarmProbe();
                    return false;
                }
                var r = new Replay { Script = h, App = app, Asset = asset, Start = UnityEngine.Time.unscaledTime, RegList = regList, RegScript = regList != null ? h : null };
                Active[view.Pointer] = r;
                UnityEngine.Coroutine routine = null;
                bool startThrew = false;
                try { routine = view.StartCoroutine(iterator); }
                catch (Exception e) { startThrew = true; Plugin.L.LogWarning($"[SkinFix] intro StartCoroutine(view,{tag}) threw: {e.Message}"); }
                Plugin.L.LogInfo($"[SkinFix] intro coroutine(view,{tag})={(routine != null)} started={h._transformIntroStarted} camera={h._transformIntroCameraStarted} cancelled={h._transformIntroCancelled} callback={h._transformIntroCallbackProcessed} queued={h._transformIntroQueued} transformed={h._isTransformed} played={h._playedTransformIntro}");
                r.Routine = routine;
                bool started = h._transformIntroStarted || h._transformIntroCameraStarted;
                bool immediateExit = startThrew || h._transformIntroCancelled || (h._transformIntroCallbackProcessed && !started);
                if (immediateExit)
                {
                    Unregister(r);
                    Active.Remove(view.Pointer);
                    Hooks.DisarmProbe();
                    Plugin.L.LogInfo($"[SkinFix] intro fallback({tag}): immediate exit");
                    return false;
                }
                if (routine == null)
                    Plugin.L.LogInfo($"[SkinFix] intro({tag}) yielded without coroutine handle; keeping monitor");
                Plugin.L.LogInfo($"[SkinFix] intro requested {name} on {app.name} ({tag})");
                return true;
            }

            UnitScript_11016 MakeQueueHost(string tag)
            {
                var h = MakeHost(tag, true, false);
                h._playedTransformIntro = false;
                h._transformIntroQueued = false;
                h._transformIntroAppearance = null;
                h._transformIntroAsset = null;
                h._transformIntroFocus = null;
                return h;
            }

            bool TryQueue(UnitScript_11016 h, string tag)
            {
                Hooks.ArmProbe(view, h, app);
                var r = new Replay { Script = h, App = app, Asset = asset, Start = UnityEngine.Time.unscaledTime };
                Active[view.Pointer] = r;
                int serialBefore = Hooks.PlayIntroCallSerial;
                IntPtr hostPtr = h.Pointer;
                try { h.ILimtoQueuedTransformationView_QueueTransformationView(); }
                catch (Exception e) { Plugin.L.LogWarning($"[SkinFix] intro queue({tag}) threw: {e.Message}"); }
                bool calledPlay = Hooks.PlayIntroCallSerial != serialBefore && Hooks.LastPlayHost == hostPtr;
                bool started = h._transformIntroStarted || h._transformIntroCameraStarted;
                bool immediateExit = h._transformIntroCancelled || (h._transformIntroCallbackProcessed && !started);
                bool populated = h._transformIntroQueued || h._playedTransformIntro || h._transformIntroFocus != null || h._transformIntroAsset != null || h._transformIntroAppearance != null;
                Plugin.L.LogInfo($"[SkinFix] intro queue({tag}) calledPlay={calledPlay} started={started} camera={h._transformIntroCameraStarted} callback={h._transformIntroCallbackProcessed} cancelled={h._transformIntroCancelled} played={h._playedTransformIntro} queued={h._transformIntroQueued} focus={(h._transformIntroFocus != null)} asset={(h._transformIntroAsset != null)} appearance={(h._transformIntroAppearance != null)} populated={populated}");
                if (!immediateExit && (started || calledPlay || populated))
                {
                    Plugin.L.LogInfo($"[SkinFix] intro requested {name} on {app.name} ({tag})");
                    return true;
                }
                Active.Remove(view.Pointer);
                Hooks.DisarmProbe();
                Plugin.L.LogInfo($"[SkinFix] intro fallback({tag}): queue did not start");
                return false;
            }

            bool TryManual(UnitScript_11016 h, string tag)
            {
                var pd = app._playableDirector;
                if (pd == null) { Plugin.L.LogWarning("[SkinFix] manual fallback: no director"); return false; }
                bool wasStop = false, wasFocus = false;
                try { wasStop = view._isStopMove; } catch { }
                try { wasFocus = view._focusByCam || view.focusByUI; } catch { }
                ViewFocusInfo focus = null;
                try
                {
                    // 0.4.22: match the native 11016 intro's ViewFocusInfo shape. The native log shows
                    // target=-1 (null target list); passing an empty list made BattleCam focus on an
                    // invalid/empty target and produced the wrong framing.
                    try { focus = new ViewFocusInfo(view, null, null); }
                    catch (Exception e1)
                    {
                        Plugin.L.LogWarning("[SkinFix] manual focus null-list build failed: " + e1.Message);
                        var targets = new Il2CppSystem.Collections.Generic.List<BattleUnitView>();
                        var others = new Il2CppSystem.Collections.Generic.List<BattleUnitView>();
                        focus = new ViewFocusInfo(view, targets, others);
                    }
                }
                catch (Exception e) { Plugin.L.LogWarning("[SkinFix] manual focus build failed: " + e.Message); focus = null; }
                Plugin.L.LogInfo($"[SkinFix] manual focus shape main={(focus?.mainActor != null)} focusViews={focus?.focusingViews?.Count ?? -1} target={(focus?.targetViews == null ? -1 : focus.targetViews.Count)} actor={focus?.actorView?.Count ?? -1}");
                if (focus != null)
                {
                    try { focus.ActiveViewFocus(); }
                    catch (Exception e) { Plugin.L.LogWarning("[SkinFix] manual ActiveViewFocus failed: " + e.Message); }
                }
                BattleCamManager camMgr = null;
                try { camMgr = Hooks.GetBattleCamManager(); }
                catch (Exception e) { Plugin.L.LogWarning("[SkinFix] manual get BattleCamManager failed: " + e.Message); }
                if (camMgr != null && focus != null)
                {
                    try
                    {
                        camMgr.AddFocusingTarget(focus);
                        Plugin.L.LogInfo("[SkinFix] manual focus added to BattleCamManager");
                    }
                    catch (Exception e) { Plugin.L.LogWarning("[SkinFix] manual AddFocusingTarget failed: " + e.Message); camMgr = null; }
                }
                else Plugin.L.LogInfo($"[SkinFix] manual focus not attached (bcm={(camMgr != null)} focus={(focus != null)})");
                bool stopped = false;
                try { if (!wasStop) { view.SetStopMove(true); stopped = true; } }
                catch (Exception e) { Plugin.L.LogWarning("[SkinFix] manual SetStopMove failed: " + e.Message); }
                bool started = false;
                bool viaMotion = false;
                CharacterAppearanceCamController camStarted = null;
                bool camStartedByUs = false;
                bool actorWasActive = false, actorWasEnabled = false;
                try
                {
                    var ac0 = app?.CamController?.camera_Actor;
                    if (ac0 != null)
                    {
                        actorWasActive = ac0.gameObject != null && ac0.gameObject.activeSelf;
                        actorWasEnabled = ac0.enabled;
                    }
                }
                catch { }
                string postState = "?", postAsset = "null";
                double postTime = -1, postDuration = -1;
                Hooks.BeginManualTrace(app);
                try
                {
                    string preAsset = "null", preState = "?";
                    try { preAsset = pd.playableAsset?.name ?? "null"; preState = pd.state.ToString(); } catch { }
                    Plugin.L.LogInfo($"[SkinFix] intro manual setup preAsset={preAsset} preState={preState}");
                    camStarted = EnsureManualCam(app, "pre-motion", out camStartedByUs);
                    try { app.ResetTimeline(); } catch (Exception e) { Plugin.L.LogWarning("[SkinFix] manual ResetTimeline failed: " + e.Message); }
                    MOTION_DETAIL motion = FindIntroMotion(app, asset, out int timelineIndex, out bool motionFound);
                    if (motionFound)
                    {
                        try
                        {
                            app.ChangeMotion(motion, true, timelineIndex, false, null, false);
                            string aNow = pd.playableAsset?.name ?? "null";
                            bool playingNow = pd.state == PlayState.Playing;
                            viaMotion = playingNow && aNow == asset.name;
                            Plugin.L.LogInfo($"[SkinFix] intro manual ChangeMotion motion={motion} index={timelineIndex} -> state={pd.state} asset={aNow} playing={playingNow} match={aNow == asset.name}");
                        }
                        catch (Exception e) { Plugin.L.LogWarning("[SkinFix] manual ChangeMotion failed: " + e.Message); }
                    }
                    if (!viaMotion)
                    {
                        try { app.ResetTimeline(); } catch { }
                        try { pd.playableAsset = asset; } catch (Exception e) { Plugin.L.LogWarning("[SkinFix] manual assign asset failed: " + e.Message); }
                        var tl = asset?.TryCast<UnityEngine.Timeline.TimelineAsset>();
                        int pickVoice = 0;
                        if (tl != null)
                        {
                            try { app.BindTimelineTracks(tl, false, motion, pickVoice); } catch (Exception e) { Plugin.L.LogWarning("[SkinFix] manual BindTimelineTracks failed: " + e.Message); }
                        }
                        else Plugin.L.LogWarning("[SkinFix] manual asset is not TimelineAsset: " + (asset?.GetIl2CppType()?.Name ?? "null"));
                        try { app.IsRunningTimeline = true; } catch { }
                        try { pd.time = 0.0; } catch { }
                        try { pd.Play(); } catch (Exception e) { Plugin.L.LogWarning("[SkinFix] manual director play failed: " + e.Message); }
                        started = pd.state == PlayState.Playing;
                    }
                    else
                    {
                        started = true;
                    }
                    if (started)
                    {
                        Hooks.BeginManualLock();
                        try { Hooks.DumpDirectorBindings(pd, asset?.TryCast<UnityEngine.Timeline.TimelineAsset>(), app); }
                        catch (Exception e) { Plugin.L.LogWarning("[SkinFix] binding dump failed: " + e.Message); }
                    }
                    postState = pd.state.ToString();
                    postAsset = pd.playableAsset?.name ?? "null";
                    postTime = pd.time;
                    postDuration = pd.duration;
                }
                catch (Exception e) { Plugin.L.LogWarning("[SkinFix] manual timeline setup failed: " + e.Message); }
                if (!started)
                {
                    try { if (camStartedByUs && camStarted != null && camStarted.isActiveCam) camStarted.OnCameraEnd(); } catch { }
                    try
                    {
                        if (camStartedByUs && camStarted != null && camStarted.camera_Actor != null)
                        {
                            var ac = camStarted.camera_Actor;
                            if (ac.gameObject != null) ac.gameObject.SetActive(actorWasActive);
                            ac.enabled = actorWasEnabled;
                        }
                    }
                    catch { }
                    try { if (camMgr != null && focus != null) camMgr.RemoveFocusingTarget(focus); } catch { }
                    try { if (stopped) view.SetStopMove(wasStop); } catch { }
                    try { focus?.RemoveViewFocus(); } catch { }
                    Hooks.EndManualTrace();
                    Plugin.L.LogWarning($"[SkinFix] manual playback did not enter Playing: state={postState} asset={postAsset} time={postTime:F2} duration={postDuration:F2}");
                    return false;
                }
                h._model = player;
                h._battleUnitView = view;
                h._isTransformed = true;
                h._playedTransformIntro = true;
                h._transformIntroQueued = false;
                h._transformIntroCancelled = false;
                h._transformIntroCallbackProcessed = false;
                h._transformIntroAppearance = app;
                h._transformIntroAsset = asset;
                h._transformIntroFocus = focus;
                h._transformIntroWasStopMove = wasStop;
                h._transformIntroStoppedMove = stopped;
                h._transformIntroWasFocusing = wasFocus;
                h._transformIntroStarted = true;
                h._transformIntroCameraStarted = true;
                var r = new Replay
                {
                    Script = h, View = view, App = app, Asset = asset, Start = UnityEngine.Time.unscaledTime,
                    Manual = true, ManualFocus = focus, ManualCamManager = camMgr, ManualCam = camStarted, ManualCamStarted = camStartedByUs, ManualActorWasActive = actorWasActive, ManualActorWasEnabled = actorWasEnabled, ManualWasStopMove = wasStop,
                    ManualStoppedMove = stopped, ManualWasFocusing = wasFocus,
                    CamProbeStage = 0
                };
                Active[view.Pointer] = r;
                Hooks.DisarmProbe();
                Plugin.L.LogInfo($"[SkinFix] intro manual start({tag}) viaMotion={viaMotion} pdState={postState} time={postTime:F2} duration={postDuration:F2} assetName={postAsset} wasStop={wasStop} stopped={stopped} focus={(focus != null)} wasFocus={wasFocus} camStarted={camStartedByUs} asset={asset?.name}");
                return true;
            }

            // Experiment 1: native Init/Init_After + SetTransformed, let coroutine populate appearance/asset fields.
            if (TryDirect(MakeHost("init-noargs", true, false), "init-noargs")) return true;

            // Experiment 2: native Init, pre-populated appearance/asset fields (0.4.10 mirror plus init).
            if (TryDirect(MakeHost("init-args", true, true), "init-args")) return true;

            // Experiment 3: native QueueTransformationView entry now that Perfect is preloaded.
            if (TryQueue(MakeQueueHost("queue-init"), "queue-init")) return true;

            // Experiment 4: register the temporary host in the model's unit-script list during the intro.
            Il2CppSystem.Collections.Generic.List<UnitScriptBase> scripts = null;
            try { scripts = player._unitScripts; }
            catch (Exception e) { Plugin.L.LogWarning("[SkinFix] unitScripts access failed: " + e.Message); }
            if (TryDirect(MakeHost("init-reg", true, true), "init-reg", scripts)) return true;

            // Experiment 5: manual visible-step fallback (bypasses PlayTransformIntro guard).
            if (TryManual(MakeHost("manual", true, true), "manual")) return true;

            Hooks.DisarmProbe();
            Plugin.L.LogWarning("[SkinFix] intro fallback: all host entry attempts failed");
            return false;
        }
        catch (Exception e) { Cancel(view); Plugin.L.LogWarning("[SkinFix] intro fallback: " + e.Message); return false; }
    }

    public static void Cancel(BattleUnitView view)
    {
        if (!Active.Remove(view.Pointer, out var r)) return;
        try { if (r.Routine != null) view.StopCoroutine(r.Routine); }
        catch (Exception e) { Plugin.L.LogWarning("[SkinFix] intro stop: " + e.Message); }
        if (r.Manual) CleanupManual(r, false);
        try { r.Script.CancelTransformIntro(); }
        catch (Exception e) { Plugin.L.LogWarning("[SkinFix] intro cancel: " + e.Message); }
        Unregister(r);
        Hooks.DisarmProbe();
        Hooks.EndManualTrace();
    }

    public static void Forget(BattleUnitView view)
    {
        Cancel(view);
        SkinByView.Remove(view.Pointer);
    }

    public static bool Waiting(BattleUnitView view)
    {
        if (!Active.TryGetValue(view.Pointer, out var r)) return false;
        try
        {
            var d = r.App == null ? null : r.App._playableDirector;
            bool running = r.App != null && r.App.IsRunningTimeline;
            bool directorPlaying = d != null && d.playableAsset != null && d.state == PlayState.Playing;
            double directorTime = -1, directorDuration = -1;
            try
            {
                if (d != null)
                {
                    directorTime = d.time;
                    directorDuration = d.duration;
                }
            }
            catch { }
            // PlayableDirector with hold extrapolation can keep state==Playing after time reaches
            // duration. Detect that directly instead of waiting for the 8s timeout.
            bool directorAtEnd = directorPlaying && directorDuration > 0.01 && directorTime >= directorDuration - 0.05;
            // In manual mode the game's IsRunningTimeline flag can stay true after the PlayableDirector stops.
            // Trust the director state/time so cleanup / Perfect switch always happens.
            bool playing = r.Manual ? (directorPlaying && !directorAtEnd) : (directorPlaying || running);
            bool started = r.Script._transformIntroStarted || r.Script._transformIntroCameraStarted;
            if (r.Manual && r.Seen && directorAtEnd)
                Plugin.L.LogInfo($"[SkinFix] intro manual director reached end time={directorTime:F2} duration={directorDuration:F2} state={(d?.state.ToString() ?? "?")}");
            if (r.Manual)
            {
                if (playing && !r.Seen)
                {
                    r.Seen = true;
                    string manualName = null, dirState = "?";
                    double dirTime = -1, dirDuration = -1;
                    try
                    {
                        manualName = d?.playableAsset?.name;
                        dirState = d?.state.ToString();
                        dirTime = d?.time ?? -1;
                        dirDuration = d?.duration ?? -1;
                    }
                    catch { }
                    Plugin.L.LogInfo($"[SkinFix] intro manual playing {r.Asset.name} directorAsset={manualName ?? "null"} state={dirState} time={dirTime:F2} duration={dirDuration:F2} running={running}");
                }
                if (r.Seen)
                {
                    if (playing)
                    {
                        if (r.CamProbeStage == 0 && directorTime >= 0.10) { r.CamProbeStage = 1; Hooks.LogCamTransforms(r.App, "t=0.10"); }
                        if (r.CamProbeStage == 1 && directorTime >= 0.60) { r.CamProbeStage = 2; Hooks.LogCamTransforms(r.App, "t=0.60"); }
                        if (r.CamProbeStage == 2 && directorTime >= 2.50) { r.CamProbeStage = 3; Hooks.LogCamTransforms(r.App, "t=2.50"); }
                        if (r.ManualStoppedMove && r.View != null)
                        {
                            try { if (!r.View._isStopMove) r.View.SetStopMove(true); } catch { }
                        }
                        if (UnityEngine.Time.unscaledTime - r.Start > 8f)
                        {
                            Plugin.L.LogWarning($"[SkinFix] intro manual timeout while director still playing time={directorTime:F2} duration={directorDuration:F2}; forcing cleanup");
                            CleanupManual(r, true);
                            Unregister(r);
                            Active.Remove(view.Pointer);
                            return false;
                        }
                        return true;
                    }
                    CleanupManual(r, true);
                    Unregister(r);
                    Active.Remove(view.Pointer);
                    Hooks.EndManualTrace();
                    Plugin.L.LogInfo("[SkinFix] intro manual timeline ended");
                    return false;
                }
                if (UnityEngine.Time.unscaledTime - r.Start < 5f) return true;
                Plugin.L.LogWarning("[SkinFix] intro manual never started playing within 5s");
                Cancel(view);
                return false;
            }
            if (playing && !r.Seen)
            {
                r.Seen = true;
                r.StoppedAt = 0;
                string playingName = null;
                try { playingName = d?.playableAsset?.name; } catch { }
                Plugin.L.LogInfo($"[SkinFix] intro playing {r.Asset.name} directorAsset={playingName} running={running} camera={r.Script._transformIntroCameraStarted}");
            }
            if (r.Script._transformIntroCancelled)
            {
                Unregister(r);
                Active.Remove(view.Pointer);
                Plugin.L.LogInfo($"[SkinFix] intro cancelled seen={r.Seen}");
                return false;
            }
            if (r.Script._transformIntroCallbackProcessed && !playing)
            {
                Unregister(r);
                Active.Remove(view.Pointer);
                Plugin.L.LogInfo($"[SkinFix] intro callback finished before playing seen={r.Seen}");
                return false;
            }
            if (r.Seen && !playing)
            {
                // The director can stop a frame or two before the native callback restores camera/movement.
                if (r.StoppedAt == 0) r.StoppedAt = UnityEngine.Time.unscaledTime;
                bool done = r.Script._transformIntroCallbackProcessed;
                float stoppedFor = UnityEngine.Time.unscaledTime - r.StoppedAt;
                if (done)
                {
                    Unregister(r);
                    Active.Remove(view.Pointer);
                    Plugin.L.LogInfo("[SkinFix] intro timeline ended callback=True");
                    return false;
                }
                if (stoppedFor > 0.75f)
                {
                    Plugin.L.LogWarning($"[SkinFix] intro stopped without callback after {stoppedFor:F2}s, cancelling");
                    Cancel(view);
                    return false;
                }
                return true;
            }
            float elapsed = UnityEngine.Time.unscaledTime - r.Start;
            // If the native coroutine has already entered its running state (started/camera), give it
            // more time to bring the PlayableDirector up instead of cancelling after the short 3s gate.
            float limit = r.Seen ? 20f : (started ? 12f : 3f);
            if (elapsed < limit) return true;
            Plugin.L.LogInfo($"[SkinFix] intro timeout seen={r.Seen} started={started} director={directorPlaying} running={running}");
        }
        catch (Exception e) { Plugin.L.LogWarning("[SkinFix] intro monitor: " + e.Message); }
        Cancel(view);
        return false;
    }

    // adaptation path: if this unit wears a skin whose owner has a captured intro, swap asset+appearance
    public static void Adapt(BattleUnitView view, ref SD.CharacterAppearance appearance, ref PlayableAsset asset)
    {
        if (view == null || !SkinByView.TryGetValue(view.Pointer, out var info)) return;
        int skinId = info.skinId;
        if (!Assets.TryGetValue(skinId, out var skinAsset)) return;      // skin owner has no captured cinematic
        // find the skin's first-form appearance among the view's loaded appearances
        SD.CharacterAppearance skinApp = null;
        string skinBaseName = info.baseApp;
        var apps = view.GetAllAppearances();
        if (apps != null)
            for (int i = 0; i < apps.Count; i++)
            {
                var a = apps[i];
                if (a == null) continue;
                string an = SafeName(a);
                if (an != null && skinBaseName != null && an.StartsWith(skinBaseName)) { skinApp = a; break; }
            }
        if (skinApp == null)
        {
            Plugin.L.LogInfo($"[SkinFix] intro adapt: skin {skinId} base appearance not loaded yet, keeping original intro");
            return;
        }
        string skinAssetName = SafeName(skinAsset);
        string skinAppName = SafeName(skinApp);
        if (skinAssetName == null || skinAppName == null)
        {
            Plugin.L.LogInfo("[SkinFix] intro adapt: cached skin asset/appearance is no longer valid; keeping original intro");
            return;
        }
        Plugin.L.LogInfo($"[SkinFix] intro adapt: swapping to skin {skinId} cinematic {skinAssetName} on {skinAppName}");
        asset = skinAsset;
        appearance = skinApp;
    }
}

// SkinSkillData.originSkillId links a variant/transformed skill to the base skill it replaces
// (e.g. red-banquet Sinclair's 1101606 has originSkillId 1101601). No reflection on Il2Cpp
// unit script instances is needed (instantiating them yields null-backed objects).
static class SkinPairs
{
    static readonly Dictionary<int, Dictionary<int, int>> Cache = new();
    static readonly Dictionary<int, bool> Transformed = new();

    public static void SetTransformed(int skinId, bool value) => Transformed[skinId] = value;
    public static bool IsTransformed(int skinId) => Transformed.TryGetValue(skinId, out var v) && v;

    public static bool TryGetTransformed(int skinId, int baseSkill, out int transformed)
    {
        transformed = 0;
        var map = Cache.TryGetValue(skinId, out var m) ? m : null;
        return map != null && map.TryGetValue(baseSkill, out transformed);
    }

    // Called when a skin's skill table is first dumped: build base-skill -> variant-skill pairs from originSkillId.
    public static void Learn(int skinId, Il2CppSystem.Collections.Generic.List<SkinSkillData> list)
    {
        if (Cache.ContainsKey(skinId) || list == null) return;
        var map = new Dictionary<int, int>();
        var dump = new List<string>();
        for (int i = 0; i < list.Count; i++)
        {
            var e = list[i];
            int org = e.originSkillId;
            dump.Add($"{e.skillId}(org={org})");
            if (org > 0 && org != e.skillId && e.skillId % 100 >= 5 && !map.ContainsKey(org))
                map[org] = e.skillId;
        }
        Cache[skinId] = map;
        Plugin.L.LogInfo($"[SkinFix] skin {skinId} originSkillIds: {string.Join(" ", dump)}");
        if (map.Count > 0)
            foreach (var kv in map) Plugin.L.LogInfo($"[SkinFix]   pair {kv.Key} -> {kv.Value}");
        else
            Plugin.L.LogInfo($"[SkinFix]   (no pairs - originSkillId may not encode them; check log next run)");
    }
}
