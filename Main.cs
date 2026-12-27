using System;

using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;
using SkyHook;
using UnityEngine;
using UnityModManagerNet;

namespace FingerLab
{
    public class Settings : UnityModManager.ModSettings
    {
        public bool auto = false;
        // 키 순서. 전부 "누르는 순서대로" 적는다.
        public string rightFingers = "Num9,Num/,=,PgDn";            // 새끼→검지 (1~4키는 뒤에서부터 필요한 만큼)
        public string rightAdd = "Up,Down";                      // 5·6키(12키)일 때 검지 다음에 치는 키
        public string rightSeq7 = "Num9,Num6,Num/,Num.,=,PgDn,Down";     // 7키(14키): 아랫줄은 3개만
        public string rightSeq8 = "Num9,Num6,Num/,Num.,=,Up,PgDn,Down"; // 7·8키(16키)일 때 순서: 윗줄·아랫줄 번갈아
        public bool rightMain = true;        // 주손(정박 담당)이 오른손
        public string leftFingers = "Tab,1,2,E";
        public string leftThumbs = "C,Space";
        public string left14 = "Tab,Caps,1,LCtrl,2,E,Space";
        public string left16 = "Tab,Caps,1,LCtrl,2,C,E,Space";
        public float baseMaxBpm = 1000f;     // 양손 검지 교대(2키 기반)로 칠 수 있는 최대 BPM
        public float oneKeyBpm = 400f;       // 이 체감 BPM 이하는 주손 검지 1키로만 친다 (0 = 끔)
        public float burstBpm = 1200f;       // 순간 손속 천장: 잠깐은 2키 한계보다 이만큼까지 빠르게 쳐도 된다 (0 = 끔)
        public float fixedSlotBpm = 0f;      // 기준 손속을 직접 고정 (0 = 자동)
        public int maxChord = 5;             // 한 손으로 치는 동타 최대 개수 (넘으면 양손으로 나눔)
        public int maxSubRun = 2;            // 부손만 연속으로 칠 수 있는 횟수 (넘으면 주손으로 복귀, -1 = 끔)
        public float minRepeatMs = 80f;     // 같은 키 재입력 최소 간격 (키보드 채터 차단 간격 이상으로)
        public float jitterMs = 0f;
        public float driftMs = 0f;
        public float maxErrMs = 0f;
        public float holdMs = 55f;
        public float offsetMs = 0f;
        public bool overlay = true;
        public float ovX = 180f, ovY = 10f;  // 타법 표 위치(화면 픽셀, -1 = 왼쪽 위 기본 자리)
        public float ovSize = 120f;          // 타법 표 크기(%)
        public bool rollRelease = true;
        public float repGuardMs = 2f;        // 보호 지연(ms): 같은 키 재입력 간격이 한계에 딱 붙은 타격은 이만큼까지 늦춰 눌러 간격을 그만큼 벌린다 (0 = 끔)
        public int triMode = 0;              // 셋잇단 연타: 0 = 자동(치던 손속을 유지하는 쪽), 1 = 셋잇단 3키(박에 맞으면 항상 셋잇단으로), 2 = 셋잇단 4키(항상 2타·4타씩)
        public int handMode = 1;             // 손 배정 방식: 0 = 기존(규칙), 1 = 새 방식(벌점 최소화)
        public int restMode = 2;             // 쉰 뒤 손: 0 = 주손부터(기존), 1 = 박 유지(한 칸 쉰 엇박은 부손이 이어 침 + 수평 타일이 정박인 구간은 박 격자에 맞춰 손을 고정),
                                             //           2 = 박 엔진(1 에 더해, 주손 판별 엔진(Beat.cs)이 확신하는 칸은 정박 = 주손으로 맞춘다)
        [System.Xml.Serialization.XmlIgnore] public string handPins = "";        // 손 지정 목록: "8591R 8695L" (타일 번호 + R/L)
        public bool viewOnly = false;        // 보기 전용: 키를 보내지 않고 화면 타법 표와 기록 파일(last_keys.csv 등)만 만든다 (보기 전용 빌드는 항상 켜짐)
        public bool beatAuto = true;         // 개박 구간 자동 적용: 자동으로 찾은 후보 구간을 한 박 = 한 손으로 끊는다(끄면 후보만 보여 줌)
        public bool pitchKeep = true;        // 피치를 바꿔도 100% 때의 타법 그대로: 100% 기준으로 짠 뒤 시간만 피치만큼 늘린다(끄면 느려진 속도에 맞춰 새로 짬)
        public bool recordInput = false;     // 실제 입력 기록: 레벨을 치는 동안 누른 키의 누름·뗌 시각을 last_input.csv 에 저장

        public override void Save(UnityModManager.ModEntry modEntry) => Save(this, modEntry);
    }

    public static class Main
    {
        public static Settings settings;
        private static UnityModManager.ModEntry mod;
        private static bool enabled;

        /// <summary>보기 전용(키를 보내지 않음). 보기 전용 빌드(dotnet build -c ViewOnly)는 설정과 상관없이 항상 참.</summary>
#if VIEWONLY
        internal static bool ViewOnly => true;
#else
        internal static bool ViewOnly => settings.viewOnly;
#endif

        // 동기화
        private static long ownOffset; private static bool ownInit;
        private static long domainShift;              // SkyHook 시각 - 우리 시계 (15분 단위 반올림)
        private static string status = "";
        private static float lastErrLog;

        private static bool hooked;

        // 손 지정 목록은 맵마다 따로 둔다(타일 수로 맵을 구분). Mods/FingerMacro/pins.txt 에 "타일수<탭>목록" 한 줄씩.
        private static readonly Dictionary<int, string> pinMap = new Dictionary<int, string>();
        private static int curFloors;
        private static string PinPath => Path.Combine(mod.Path, "pins.txt");
        // 셋잇단 구간 지정도 맵마다 따로 둔다. Mods/FingerMacro/tri.txt, 같은 형식("타일수<탭>목록").
        private static readonly Dictionary<int, string> triMap = new Dictionary<int, string>();
        private static string TriPath => Path.Combine(mod.Path, "tri.txt");
        // 자동으로 찾은 개박 구간 후보(점검 목록과 설정 화면에 보여 준다)
        private static string BeatAutoText()
        {
            var f = Planner.BeatAutoFound;
            return "\n[개박 구간 후보(박 안의 굴림이 박마다 달라 칸이 흔들린 곳)] " + (f == null ? 0 : f.Count) + "곳\n" + (f != null && f.Count > 0 ? "  " + string.Join(" ", f.ToArray()) + "\n  설정의 개박 구간 자동 적용이 켜져 있으면 이 구간들을 한 박 = 한 손으로 끊습니다. 구간 지정 줄에 자동 / 끔 이라고 적으면 이 맵만 따로 켜고 끕니다.\n" : "");
        }
        private static void LoadMapFile(string path, Dictionary<int, string> map)
        {
            map.Clear();
            try
            {
                if (!File.Exists(path)) return;
                foreach (var ln in File.ReadAllLines(path))
                {
                    int p = ln.IndexOf('	'); int n;
                    if (p > 0 && int.TryParse(ln.Substring(0, p), out n)) map[n] = ln.Substring(p + 1).Trim();
                }
            }
            catch { }
        }
        private static void SaveMapFile(string path, Dictionary<int, string> map)
        {
            try
            {
                var sb = new StringBuilder();
                foreach (var kv in map) if (!string.IsNullOrWhiteSpace(kv.Value)) sb.Append(kv.Key).Append('	').AppendLine(kv.Value.Trim());
                File.WriteAllText(path, sb.ToString(), new UTF8Encoding(false));
            }
            catch { }
        }
        private static void LoadPins() { LoadMapFile(PinPath, pinMap); LoadMapFile(TriPath, triMap); }
        private static void SavePins() { SaveMapFile(PinPath, pinMap); SaveMapFile(TriPath, triMap); }

        public static bool Load(UnityModManager.ModEntry modEntry)
        {
            mod = modEntry;
            settings = UnityModManager.ModSettings.Load<Settings>(modEntry);
            settings.auto = false;   // 게임을 켤 때는 항상 꺼진 상태로 시작
            settings.recordInput = false; settings.handMode = 1; settings.rollRelease = true;
            settings.driftMs = 0; settings.maxErrMs = 0;   // 흔들림 설정은 "흔들림(ms)" 하나만 남겼다(사용자 결정 2026-12-07). 흐름 흔들림·오차 한계는 쓰지 않는다
#if !VIEWONLY
            // 화면에서 뺀 항목: 보기 전용·실제 입력 기록은 쓰지 않고, 손 배정은 항상 새 방식이다(사용자 결정 2026-12-07).
            settings.viewOnly = false;
            Engine.viewOnly = settings.viewOnly;
#endif
            Clock.Calibrate();
            LoadPins();
            // 곡을 예약하는 메서드(scrConductor.StartMusic) 바로 앞에서 타법을 다 짜 둔다: 시작을 누르면 다 짤 때까지 멈췄다가 그 뒤에 카운트가 시작된다(사용자 2026-12-07).
            try
            {
                var sm = HarmonyLib.AccessTools.Method(typeof(scrConductor), "StartMusic");
                if (sm != null) { new HarmonyLib.Harmony("FingerMacro.Prebuild").Patch(sm, prefix: new HarmonyLib.HarmonyMethod(typeof(Main), nameof(StartMusicPrefix))); modEntry.Logger.Log("시작 전 타법 준비: 켜짐"); }
                else modEntry.Logger.Log("시작 전 타법 준비: StartMusic 을 찾지 못해 끔(예전처럼 시작할 때 짬)");
            }
            catch (Exception ex) { modEntry.Logger.Log("시작 전 타법 준비 실패: " + ex.Message); }
#if !VIEWONLY
            if (Native.IsMac) modEntry.Logger.Log("맥 키 번호: " + Mac.Resolve());
            if (Native.IsMac) modEntry.Logger.Log("맥: SkyHook 키 이벤트로 입력합니다 (게임 설정에서 비동기 입력이 켜져 있어야 함). 점검: " + Mac.SelfCheck());
#endif
            modEntry.OnToggle = OnToggle;
            modEntry.OnUpdate = OnUpdate;
            modEntry.OnGUI = OnGUI;
            modEntry.OnSaveGUI = e => { settings.Save(e); SavePins(); };
            modEntry.OnFixedGUI = OnFixedGUI;
            return true;
        }

        private static bool OnToggle(UnityModManager.ModEntry e, bool value)
        {
            enabled = value;
            if (value)
            {
                Engine.Start();
                if (!hooked)
                {
                    try { SkyHookManager.KeyUpdated.AddListener(OnSkyKey); hooked = true; }
                    catch (Exception ex) { mod.Logger.Log("SkyHook 연결 실패: " + ex.Message); }
                }
            }
            else
            {
                Engine.Shutdown();
                if (holding) { holdFrames = 99; HoldTick(); }   // 끄는 순간 붙잡아 둔 시작이 있으면 바로 이어 준다(꺼진 모드는 OnUpdate 가 안 불릴 수 있다)
            }
            return true;
        }

        // 채보 내용 요약값: 타일 수가 같아도 각도·속도·쉼·홀드·자동 타일이 바뀌면 달라진다(에디터에서 채보를 고친 뒤 옛 타법을 다시 쓰지 않게 캐시 키에 넣는다).
        private static ulong ChartSig(List<scrFloor> floors)
        {
            ulong h = 1469598103934665603UL;
            try
            {
                unchecked
                {
                    for (int i = 0; i < floors.Count; i++)
                    {
                        var f = floors[i];
                        h = (h ^ (ulong)BitConverter.DoubleToInt64Bits(f.entryTime)) * 1099511628211UL;
                        h = (h ^ (ulong)(long)(f.holdLength + 2) ^ (f.midSpin ? 0x10000UL : 0UL) ^ (f.auto ? 0x20000UL : 0UL)) * 1099511628211UL;
                    }
                }
            }
            catch { return 0; }
            return h;
        }

        private static Schedule sumSch, cachedSch;
        private static string PlanKey(List<scrFloor> floors, int planStart, double realPitch, string pinTxt, string triTxt)
        {
            int curFloors = floors.Count;
            return $"{curFloors}|{ChartSig(floors)}|{planStart}|{realPitch:R}|{settings.pitchKeep}|{settings.rightMain}|{settings.rightFingers}|{settings.rightAdd}|{settings.rightSeq7}|{settings.rightSeq8}|{settings.leftFingers}|{settings.leftThumbs}|{settings.left14}|{settings.left16}|{settings.baseMaxBpm:R}|{settings.oneKeyBpm:R}|{settings.burstBpm:R}|{settings.fixedSlotBpm:R}|{settings.maxChord}|{settings.maxSubRun}|{settings.minRepeatMs:R}|{settings.holdMs:R}|{settings.repGuardMs:R}|{settings.triMode}|{settings.restMode}|{settings.beatAuto}|{pinTxt}|{triTxt}";
        }
        /// <summary>곡 예약 시점의 시작 타일. 중간 시작(체크포인트·에디터에서 고른 타일)은 게임이 곡 예약 뒤에야 그 타일로 옮겨 가므로(OnMusicScheduled → Scrub),
        /// 그 전에는 서 있는 타일이 아니라 GCS.checkpointNum 을 봐야 한다. 전에는 0번 타일 기준으로 짜 놓고 카운트다운에서 다시 짜느라 렉이 걸려 죽었다(사용자 2026-12-08).</summary>
        private static int StartTile(scrController c, scrLevelMaker lm)
        {
            try { int n = GCS.checkpointNum; if (n > 0 && lm != null && lm.listFloors != null && n < lm.listFloors.Count) return n; } catch { }
            return c.currFloor != null ? c.currFloor.seqID : 0;
        }
        /// <summary>지금 시작하면 쓸 타법이 이미 짜여 있는가(캐시).</summary>
        private static bool PlanCached(scrController c, scrLevelMaker lm, double realPitch)
        {
            if (settings.jitterMs != 0 || cachedSch == null || cachedSch.level != (object)lm) return false;
            var floors = lm.listFloors; int start = StartTile(c, lm);
            string pinTxt, triTxt; if (!pinMap.TryGetValue(floors.Count, out pinTxt)) pinTxt = ""; if (!triMap.TryGetValue(floors.Count, out triTxt)) triTxt = "";
            return cachedKey == PlanKey(floors, start, realPitch, pinTxt, triTxt);
        }
        // 시작 보류: 타법이 아직 없으면 곡 예약(StartMusic)을 잠깐 붙잡아 두고, 화면 가운데에 "짜는 중"을 띄운 뒤 짜고 나서 예약을 이어 한다.
        // musicReady: StartMusic 코루틴(StartMusicCo)이 실제 dspTimeSong 을 갱신하고 onSongScheduled 를 부른 뒤에만 참이 된다.
        // 재시작 직후 카운트다운 첫 프레임에 이전 판의 옛 dspTimeSong 으로 Engine 이 먼저 돌아 앞 타격 수백 개를 늦음 처리해 버리고 죽던 문제 방지.
        private static bool holding, startBypass, musicReady = true; private static int holdFrames, startGen; private static scrConductor holdCd; private static Action holdA, holdB;
        private static Action WrapScheduled(Action orig, int gen) => () => { try { orig?.Invoke(); } finally { if (gen == startGen) musicReady = true; } };
        /// <summary>게임이 곡을 예약하기 직전에 불린다. 타법이 준비돼 있으면 그대로 진행하고, 없으면 예약을 미뤄 둔다(OnUpdate 가 짠 뒤 다시 부른다).</summary>
        public static bool StartMusicPrefix(scrConductor __instance, Action __0, ref Action __1)
        {
            try
            {
                if (startBypass)
                {
                    int g = ++startGen;
                    musicReady = false;
                    Engine.Stop();
                    __1 = WrapScheduled(__1, g);
                    return true;
                }
                holding = false; holdCd = null; holdA = null; holdB = null;   // 붙잡아 둔 시작이 있는데 게임이 또 시작을 불렀다: 새 호출이 앞의 것을 대신한다(두 번 시작 방지)
                int gen = ++startGen;
                musicReady = false;
                Engine.Stop();
                if (!enabled || settings == null || !settings.auto || settings.jitterMs != 0) { __1 = WrapScheduled(__1, gen); return true; }
                var c = scrController.instance; var lm = scrLevelMaker.instance;
                if (c == null || !c.gameworld || lm == null || __instance == null || __instance.song == null || lm.listFloors == null || lm.listFloors.Count < 2) { __1 = WrapScheduled(__1, gen); return true; }
                double p = __instance.song.pitch; if (p <= 0) p = 1;
                if (PlanCached(c, lm, p)) { __1 = WrapScheduled(__1, gen); return true; }
                holdCd = __instance; holdA = __0; holdB = __1; holdFrames = 0; holding = true;
                return false;
            }
            catch (Exception ex) { LogOnce("시작 전 타법 준비 오류: " + ex.Message); holding = false; musicReady = true; return true; }
        }
        /// <summary>보류해 둔 시작을 처리한다: "짜는 중" 표시가 화면에 그려지도록 두 프레임 기다린 뒤 짜고, 곡 예약을 이어 한다.</summary>
        private static void HoldTick()
        {
            if (!holding || ++holdFrames < 3) return;
            holding = false;
            var cd = holdCd; var a = holdA; var b = holdB; holdCd = null; holdA = null; holdB = null;
            try
            {
                var c = scrController.instance; var lm = scrLevelMaker.instance;
                if (cd == null || c == null || !c.gameworld || lm == null) return;   // 그 사이 레벨을 나갔다: 짜지는 않고, 게임이 부른 시작만 그대로 이어 준다
                if (enabled && settings.auto)
                {
                    double p = cd.song != null ? cd.song.pitch : 1; if (p <= 0) p = 1;
                    try { BuildSchedule(c, lm, p, StartTile(c, lm)); Engine.Stop(); sumSch = null; }
                    catch (Exception ex) { LogOnce("시작 전 타법 준비 오류: " + ex.Message); }
                }
            }
            finally
            {
                if (cd != null) { startBypass = true; try { cd.StartMusic(a, b); } catch (Exception ex) { mod.Logger.Log("시작 이어 하기 오류: " + ex); } finally { startBypass = false; } }
            }
        }
        private static GUIStyle loadStyle;
        private static void DrawLoading()
        {
            float k = Mathf.Max(1f, Screen.height / 1080f);
            if (loadStyle == null) loadStyle = new GUIStyle(GUI.skin.box) { alignment = TextAnchor.MiddleCenter, fontStyle = FontStyle.Bold };
            loadStyle.fontSize = Mathf.RoundToInt(26 * k);
            float w = 420 * k, h = 90 * k;
            var old = GUI.color; GUI.color = new Color(1f, 1f, 1f, 0.95f);
            GUI.Box(new Rect((Screen.width - w) / 2, (Screen.height - h) / 2, w, h), "타법 짜는 중…", loadStyle);
            GUI.color = old;
        }
        private static string preWant; private static float preWantAt;
        /// <summary>시작 전에 알 수 있는 시작 타일: 에디터에서 편집 중이면 고른 타일, 아니면 지금 서 있는 타일(체크포인트).</summary>
        private static int PreStart(scrController c)
        {
            try { var ed = scnEditor.instance; if (ed != null && !ed.playMode && ed.selectedFloors != null && ed.selectedFloors.Count > 0) return ed.selectedFloors[0].seqID; } catch { }
            return StartTile(c, scrLevelMaker.instance);
        }
        private static string preKey;   // 미리 짜 둔 상태(레벨·타일 수·시작 타일·피치)
        private static string cachedKey;

        private static void OnSkyKey(SkyHookEvent ev)
        {
            long t = ev.GetTimeInTicks();
            const long Q = 15L * 60 * 10000000;
            long d = t - Clock.Now;
            domainShift = (long)Math.Round((double)d / Q) * Q;
#if !VIEWONLY
            Native.MacDomainShift = domainShift;
#endif
            if (InputRec.Active) { try { InputRec.Sky(ev, t - domainShift); } catch { } }
        }

        // ---------- 매 프레임 ----------
        private static void OnUpdate(UnityModManager.ModEntry e, float dt)
        {
            if (Native.IsMac) JipperFix.TryApply(e);
            HoldTick();   // 모드를 끈 사이에도 붙잡아 둔 시작은 반드시 이어 준다
            if (!enabled) return;
            try
            {
                if (Input.GetKeyDown(KeyCode.F9)) { settings.auto = !settings.auto; if (!settings.auto) Engine.Stop(); }

                var c = scrController.instance;
                bool inLevel = c != null && c.gameworld && !c.paused;
                States st = inLevel ? c.state : States.None;
                bool playing = inLevel && (st == States.PlayerControl || st == States.Countdown) && !Input.GetKey(KeyCode.Escape);   // ESC 를 누르고 있는 동안은 치지 않는다(일시정지 메뉴로 키가 새지 않게)

                // 미리 짜 두기: 레벨이 열려 있고 아직 치기 전(시작 대기·죽은 뒤·체크포인트 대기)이면 타법을 미리 짜서 캐시에 넣어 둔다.
                // 전에는 카운트다운이 시작된 프레임에 짰는데, 큰 맵은 짜는 데 1초 안팎이 걸려 그동안 곡이 먼저 나가 첫 타격을 놓치고 죽었다(사용자 2026-12-07).
                // 시작 타일이나 피치가 그 뒤에 바뀌면 캐시가 안 맞아 예전처럼 시작할 때 짠다. 흔들림을 켠 경우는 캐시를 쓰지 않으므로 미리 짜지 않는다.
                bool preOk = st == States.Start || st == States.Checkpoint;   // 죽은 화면·클리어 화면에서는 짜지 않는다(서 있는 타일이 시작 타일이 아니고, 방금 친 기록 파일을 덮어쓴다)
                if (!preOk) { try { var ed0 = scnEditor.instance; preOk = ed0 != null && !ed0.playMode; } catch { } }
                if (settings.auto && inLevel && !playing && !holding && preOk && settings.jitterMs == 0)
                {
                    var lm0 = scrLevelMaker.instance; var cd0 = scrConductor.instance;
                    if (lm0 != null && cd0 != null && cd0.song != null && lm0.listFloors != null && lm0.listFloors.Count > 1)
                    {
                        double p0 = cd0.song.pitch; if (p0 <= 0) p0 = 1;
                        int st0 = PreStart(c);
                        string pk = System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(lm0) + "|" + lm0.listFloors.Count + "|" + st0 + "|" + p0.ToString("R", CultureInfo.InvariantCulture);
                        // 시작 타일이 바뀐 직후에는 0.3초 기다렸다 짠다(에디터에서 타일을 연달아 고르는 동안 매번 멈추지 않게)
                        if (pk != preWant) { preWant = pk; preWantAt = Time.unscaledTime; }
                        if (pk != preKey && Time.unscaledTime - preWantAt >= 0.3f)
                        {
                            preKey = pk;
                            BuildSchedule(c, lm0, p0, st0);
                            Engine.Stop(); sumSch = null;   // 아직 치지 않는다: 캐시에만 남긴다
                            status = "준비됨: " + status;
                        }
                    }
                }

                if (playing && !holding && musicReady && (settings.auto || settings.recordInput))
                {
                    var cd = scrConductor.instance;
                    var lm = scrLevelMaker.instance;
                    double pitch = cd.song.pitch;
                    if (pitch <= 0) pitch = 1;
                    UpdateSync(cd, pitch);
                    if (settings.auto)
                    {
                        var sch = Engine.schedule;
                        if (sch == null || sch.level != (object)lm || sch.floorCount != lm.listFloors.Count || Math.Abs(sch.pitch - pitch) > 1e-6)
                            BuildSchedule(c, lm, pitch);
                    }
                    else if (Engine.schedule != null) Engine.Stop();
                    if (settings.recordInput)
                    {
                        try   // 입력 기록이 잘못돼도 타법 표·자동 연주는 그대로 돈다
                        {
                            double nowMs = InputRec.NowMs();
                            if (InputRec.JumpedBack(nowMs)) WriteInput();   // 처음부터 다시 시작: 앞 시도를 먼저 저장
                            InputRec.Frame(lm, pitch, nowMs);
                        }
                        catch (Exception ex) { LogOnce("입력 기록 오류: " + ex); }
                    }
                }
                else if (Engine.schedule != null) Engine.Stop();
                if (InputRec.Active && !(playing && settings.recordInput)) WriteInput();   // 죽음·클리어·일시정지·레벨 나감

                if (sumSch != null && (Engine.schedule != sumSch || sumSch.idx >= sumSch.ev.Length))
                {
                    mod.Logger.Log($"타법 끝: 보낸 누름 {Engine.sent}개, 늦어서 버린 누름 {Engine.dropped}개, 진행 {sumSch.idx}/{sumSch.ev.Length}");
                    sumSch = null;
                }

            }
            catch (Exception ex)
            {
                if (Time.unscaledTime - lastErrLog > 5f)
                {
                    lastErrLog = Time.unscaledTime;
                    mod.Logger.Log("오류: " + ex);
                }
                Engine.Stop();
            }
        }

        private static void UpdateSync(scrConductor cd, double pitch)
        {
            long off;
            if (AsyncInputManager.isActive && AsyncInputManager.offsetTickUpdated)
            {
                off = AsyncInputManager.offsetTick - domainShift;
                ownInit = false;
            }
            else
            {
                long s = Clock.Now - (long)(cd.dspTime * 1e7);
                if (!ownInit || Math.Abs(s - ownOffset) > 500000) { ownOffset = s; ownInit = true; }
                else ownOffset += (s - ownOffset) / 50;
                off = ownOffset;
            }
            double zeroSec = cd.dspTimeSong + cd.addoffset / pitch + scrConductor.calibration_i;
            long zeroBase = (long)(zeroSec * 1e7) + off;
            long zero = zeroBase + (long)(settings.offsetMs * 10000);
            Interlocked.Exchange(ref Engine.zeroTick, zero);
            Interlocked.Exchange(ref InputRec.zeroBase, zeroBase);   // 실제 입력 기록은 전체 오프셋 설정을 빼고 잰다
        }

        private static float lastRecLog = -100f;
        private static void LogOnce(string msg)
        {
            if (Time.unscaledTime - lastRecLog < 5f) return;
            lastRecLog = Time.unscaledTime;
            mod.Logger.Log(msg);
        }

        /// <summary>last_keys.csv·last_input.csv 머리에 적을 곡 정보와 키 배치.</summary>
        private static KeyLog.Meta LogMeta(int floors, int start, double pitch)
        {
            var top = new string[8]; var bot = new string[8];
            ReadLayout(top, bot);
            return new KeyLog.Meta { floors = floors, start = start, pitch = pitch, rightMain = settings.rightMain, viewOnly = ViewOnly, song = SongName(), top = top, bot = bot };
        }

        private static string SongName()
        {
            try
            {
                var ld = scnGame.instance != null ? scnGame.instance.levelData : null;
                if (ld != null)
                {
                    string a = ld.artist ?? "", s = ld.song ?? "";
                    string r = System.Text.RegularExpressions.Regex.Replace(a.Length > 0 && s.Length > 0 ? a + " - " + s : a + s, "<[^>]*>", "");
                    // 제목이 <...> 꼴이면 태그로 보고 통째로 지워져 작곡가만 남는다: 지우기 전 원문과 레벨 파일 이름도 같이 적는다.
                    string raw = a.Length > 0 && s.Length > 0 ? a + " - " + s : a + s;
                    if (raw != r) r += " | 원문: " + raw;
                    try { if (!string.IsNullOrEmpty(ld.author)) r += " | 제작: " + System.Text.RegularExpressions.Regex.Replace(ld.author, "<[^>]*>", ""); } catch { }
                    try
                    {
                        // 게임 판에 따라 이름이 달라 리플렉션으로 읽는다(없으면 건너뜀).
                        var g = scnGame.instance; var tp = g.GetType(); object lp = null;
                        var bf = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic;
                        var fi = tp.GetField("levelPath", bf); if (fi != null) lp = fi.GetValue(g);
                        if (lp == null) { var pi = tp.GetProperty("levelPath", bf); if (pi != null) lp = pi.GetValue(g, null); }
                        string ps = lp as string;
                        if (!string.IsNullOrEmpty(ps))
                        {
                            string dir = Path.GetFileName(Path.GetDirectoryName(ps) ?? "");
                            r += " | 파일: " + (dir.Length > 0 ? dir + "/" : "") + Path.GetFileName(ps);
                            string tuf = TufInfo(ps, dir); if (tuf.Length > 0) r += " | " + tuf;
                        }
                    }
                    catch { }
                    if (r.Trim().Length > 0) return r;
                }
            }
            catch { }
            try { if (!string.IsNullOrEmpty(GCS.internalLevelName)) return GCS.internalLevelName; } catch { }
            return "";
        }

        private static string tufKey = "", tufVal = "";
        /// <summary>난도·제작자: TUFHelper 모드가 받아 둔 레벨 목록(Mods/TUFHelper*/Levels.json)에서 읽는다(사용자 2026-12-08).
        /// TUFHelper 로 받은 맵(…/TUFHelper/Levels/이름 번호/)일 때만, 폴더 이름 끝 숫자를 TUF 번호로 본다. 없거나 못 읽으면 빈칸.
        /// 읽기만 하고 네트워크는 쓰지 않는다.</summary>
        private static string TufInfo(string levelPath, string dir)
        {
            try
            {
                if (levelPath.Replace((char)92, (char)47).IndexOf("/TUFHelper/", StringComparison.OrdinalIgnoreCase) < 0) return "";
                var mId = System.Text.RegularExpressions.Regex.Match(dir, " ([0-9]{1,7})$");
                if (!mId.Success) return "";
                string id = mId.Groups[1].Value;
                string mods = Path.GetDirectoryName(mod.Path.TrimEnd((char)92, (char)47)) ?? "";
                string file = null;
                foreach (var d in Directory.GetDirectories(mods, "TUFHelper*"))
                {
                    string f = Path.Combine(d, "Levels.json");
                    if (File.Exists(f)) { file = f; break; }
                }
                if (file == null) return "";
                string key = id + "|" + File.GetLastWriteTimeUtc(file).Ticks;
                if (key == tufKey) return tufVal;
                string txt = File.ReadAllText(file);
                string res = "";
                // 목록은 들여쓰기된 JSON: 레벨 항목의 "id" 는 6칸 들여쓰기(태그·난도 안의 id 는 더 깊다).
                var m = System.Text.RegularExpressions.Regex.Match(txt, "(?m)^ {6}\"id\": " + id + ",");
                if (m.Success)
                {
                    var nx = System.Text.RegularExpressions.Regex.Match(txt.Substring(m.Index + m.Length), "(?m)^ {6}\"id\": ");
                    string seg = nx.Success ? txt.Substring(m.Index, m.Length + nx.Index) : txt.Substring(m.Index);
                    var mc = System.Text.RegularExpressions.Regex.Match(seg, "(?m)^ {6}\"creator\": \"((?:[^\"\\\\]|\\\\.)*)\"");
                    var md = System.Text.RegularExpressions.Regex.Match(seg, "(?ms)^ {6}\"difficulty\": [{].*?\"name\": \"((?:[^\"\\\\]|\\\\.)*)\"");
                    if (md.Success) res = "난도: " + System.Text.RegularExpressions.Regex.Unescape(md.Groups[1].Value) + " (TUF " + id + ")";
                    if (mc.Success && mc.Groups[1].Value.Length > 0) res += (res.Length > 0 ? " | " : "") + "TUF 제작: " + System.Text.RegularExpressions.Regex.Unescape(mc.Groups[1].Value);
                }
                tufKey = key; tufVal = res;
                return res;
            }
            catch { return ""; }
        }

        /// <summary>실제 입력 기록을 끝내고 Mods/FingerMacro/last_input.csv 에 쓴다(메인 스레드는 목록 복사만, 글자 조립·쓰기는 백그라운드).</summary>
        private static void WriteInput()
        {
            try
            {
                var job = InputRec.Finish(LogMeta(0, 0, 1));
                if (job != null) KeyLog.WriteLater(Path.Combine(mod.Path, "last_input.csv"), job);
            }
            catch (Exception ex) { LogOnce("입력 기록 저장 오류: " + ex.Message); }
        }

        private static bool AngNear(double a, double b)
        {
            double d = Math.Abs(a - b) % 360; if (d > 180) d = 360 - d;
            return d < 2;
        }

        /// <summary>시작 타일 뒤의 첫 타격부터 치도록 스케줄에서 건너뛸 자리를 찾는다(시작 타일에 들어선 시각보다 뒤의 첫 키 이벤트).</summary>
        private static int SeekIdx(Schedule sch, List<scrFloor> floors, int start, double realPitch)
        {
            if (sch == null || sch.ev == null || start <= 0 || start >= floors.Count) return 0;
            double t0 = floors[start].entryTime / realPitch + 1e-4;
            int lo = 0, hi = sch.ev.Length;
            while (lo < hi) { int mid = (lo + hi) / 2; if (sch.ev[mid].t <= t0) lo = mid + 1; else hi = mid; }
            return lo;
        }

        private static void BuildSchedule(scrController c, scrLevelMaker lm, double pitch, int startOverride = -1)
        {
            Engine.Stop();
            Clock.Calibrate();
            double realPitch = pitch;
            if (settings.pitchKeep) pitch = 1;      // 100% 기준으로 짜고, 다 짠 뒤에 시간만 실제 피치로 바꾼다(아래)
            var floors = lm.listFloors;
            int start = startOverride >= 0 ? startOverride : (c.currFloor != null ? c.currFloor.seqID : 0);
            // 중간에서 시작하면 그 자리부터 새로 치듯이 짠다(사용자 2026-12-07: 맵 전체로 짜고 건너뛰는 방식은 쓰지 않는다).
            int planStart = start;
            curFloors = floors.Count;
            string pinTxt; settings.handPins = pinMap.TryGetValue(curFloors, out pinTxt) ? pinTxt : "";
            string triTxt; Planner.TriRanges = triMap.TryGetValue(curFloors, out triTxt) ? triTxt : "";
            string cacheKey = PlanKey(floors, planStart, realPitch, pinTxt, triTxt);
            if (settings.jitterMs == 0 && cachedSch != null && cachedSch.level == (object)lm && cachedKey == cacheKey)
            {
                cachedSch.idx = SeekIdx(cachedSch, floors, start, realPitch);
                Engine.sent = 0; Engine.dropped = 0;
                if (Native.IsMac && !AsyncInputManager.isActive) mod.Logger.Log("경고: 비동기 입력이 꺼져 있어 맥에서는 매크로 키가 게임에 들어가지 않습니다");
                mod.Logger.Log($"타법 시작(캐시): 타격 {cachedSch.notes}개");
                sumSch = cachedSch;
                Engine.schedule = cachedSch;
                status = cachedSch.summary;
                return;
            }
            double baseBpm = scrConductor.instance.bpm;
            var notes = new List<Note>();
            Note last = null;
            // 타일 방향(앞 타일 → 이 타일). 채보의 각도 값(floatDirection)이 앞 타일에 적혀 있는지 이 타일에 적혀 있는지는 실제 타일 위치와 맞춰 보고 정한다.
            int dirMode = 0;   // 0 = 위치로 계산, 1 = 앞 타일의 값, 2 = 이 타일의 값
            try
            {
                int mPrev = 0, mCur = 0, tot = 0;
                for (int i = 1; i < floors.Count; i++)
                {
                    Vector3 dp = floors[i].transform.position - floors[i - 1].transform.position;
                    if (dp.sqrMagnitude < 1e-4f) continue;
                    double a = Math.Atan2(dp.y, dp.x) * 180 / Math.PI; tot++;
                    if (AngNear(a, floors[i - 1].floatDirection)) mPrev++;
                    if (AngNear(a, floors[i].floatDirection)) mCur++;
                }
                if (tot > 0 && Math.Max(mPrev, mCur) >= 0.7 * tot) dirMode = mPrev >= mCur ? 1 : 2;
            }
            catch { dirMode = 0; }
            for (int i = Math.Max(1, planStart + 1); i < floors.Count; i++)
            {
                var f = floors[i]; var prev = floors[i - 1];
                if (prev.midSpin)                      // 미드스핀 다음 타일은 자동으로 넘어감
                {
                    // 그 자동 타일에 홀드가 걸려 있으면, 방금 누른 타격(같은 순간)을 그대로 누르고 있어야 한다: 그 타격을 홀드로 바꾼다.
                    if (f.holdLength > -1 && last != null && !last.hold && Math.Abs(f.entryTime / pitch - last.t) < 0.005) last.hold = true;
                    continue;
                }
                if (f.auto) continue;                  // 자동 타일
                double t = f.entryTime / pitch;
                bool isHold = f.holdLength > -1;
                // 미드스핀 뒤에 바로 홀드가 붙은 타일(홀드→미드스핀→홀드 연속 포함): 게임의 scrPlayer 처럼 미드스핀을 따라가 홀드 여부를 확인한다.
                if (!isHold && f.midSpin)
                {
                    int mf = i;
                    while (mf < floors.Count - 1 && floors[mf].midSpin)
                    {
                        mf++;
                        if (floors[mf].holdLength > -1 && Math.Abs(floors[mf].entryTime / pitch - t) < 0.005) { isHold = true; break; }
                    }
                }
                if (prev.holdLength > -1 && last != null && last.hold && double.IsNaN(last.release))
                {
                    if (!isHold) { last.release = t; continue; }   // 홀드는 떼는 순간이 다음 타격
                    last.release = t + 0.02;                       // 홀드→홀드: 새로 누른 뒤에 뗌
                }
                last = new Note { t = t, hold = isHold, tile = i, beat = 60.0 / (baseBpm * prev.speed) / pitch };
                try
                {
                    double fd = dirMode == 1 ? prev.floatDirection : dirMode == 2 ? f.floatDirection : 999;
                    if (dirMode == 0) { Vector3 dp = f.transform.position - prev.transform.position; if (dp.sqrMagnitude >= 1e-4f) fd = Math.Atan2(dp.y, dp.x) * 180 / Math.PI; }
                    if (Math.Abs(fd - 999) > 0.5) { fd %= 360; if (fd < 0) fd += 360; last.dir = fd; }
                }
                catch { }
                try { if (f.holdLength <= -1 && f.extraBeats > 0) last.pause = f.extraBeats; } catch { }   // 쉬는 타일(홀드가 늘린 박은 뺀다)
                notes.Add(last);
            }
            foreach (var n in notes) if (n.hold && double.IsNaN(n.release)) n.hold = false;

            var plan = new StringBuilder();
            Planner.OptTriBeat = settings.triMode != 2; Planner.OptTriBeatKeep = settings.triMode == 0; Planner.OptTriAccent = settings.triMode == 0;
            Planner.OptBeatAutoApply = settings.beatAuto;
            Planner.RepGuard = Math.Max(0, settings.repGuardMs) / 1000.0;
#if !VIEWONLY
            Engine.repMinTicks = (long)((Math.Max(0, settings.minRepeatMs) + Math.Max(2, settings.repGuardMs)) * 10000);
#endif
            Planner.RestUnit = settings.restMode >= 1; Planner.OptDirBeat = settings.restMode >= 1; Planner.OptBeatEng = settings.restMode == 2;
            var sch = Planner.Build(notes, settings, pitch, plan);
            // 100% 기준 노트 스냅샷(피치 스케일링 전에 복사해 백그라운드에서 점검·CSV 생성)
            var evalNotes = new List<Note>(notes.Count);
            foreach (var n in notes) evalNotes.Add(new Note { t = n.t, hold = n.hold, release = n.release, tile = n.tile, beat = n.beat, dir = n.dir, pause = n.pause, slot = n.slot, mainHand = n.mainHand });
            // 피치 따라가기: 100% 기준으로 짠 타법의 시간을 실제 피치로 바꾼다(50% 면 전부 2배로 늘어남). 키 배정은 100% 때와 똑같다.
            // 전체 오프셋은 곡 위치 0 쪽에 따로 더하므로 여기서 늘어나지 않는다. last_notes.csv 는 위에서 확보한 100% 기준 스냅샷으로 적는다.
            if (Math.Abs(realPitch - pitch) > 1e-9)
            {
                double k = pitch / realPitch;
                foreach (var n in notes) { n.t *= k; n.beat *= k; if (!double.IsNaN(n.release)) n.release *= k; n.down *= k; n.up *= k; }
                if (sch.ev != null) for (int q = 0; q < sch.ev.Length; q++) sch.ev[q].t *= k;
                if (sch.rowT != null) for (int q = 0; q < sch.rowT.Length; q++) sch.rowT[q] *= k;
                pitch = realPitch; sch.pitch = realPitch;
            }
            sch.level = lm;
            sch.floorCount = floors.Count;
            Engine.sent = 0; Engine.dropped = 0;
            if (Native.IsMac && !AsyncInputManager.isActive) mod.Logger.Log("경고: 비동기 입력이 꺼져 있어 맥에서는 매크로 키가 게임에 들어가지 않습니다");
            mod.Logger.Log($"타법 시작: 타격 {sch.notes}개");
            sumSch = sch;
            // 흔들림이 든 스케줄은 캐시에 넣지 않는다(흔들림을 0으로 되돌린 뒤에도 흔들린 타법이 다시 쓰이지 않게).
            if (settings.jitterMs == 0) { cachedSch = sch; cachedKey = cacheKey; } else { cachedSch = null; cachedKey = null; }
            sch.idx = SeekIdx(sch, floors, start, realPitch);
            Engine.schedule = sch;
            status = sch.summary;
            // 파일 쓰기·점검은 모두 백그라운드에서 수행해 레벨 시작 직후 메인 스레드 멈춤을 막는다.
            try
            {
                string planPath = Path.Combine(mod.Path, "last_plan.txt");
                string planStr = plan.ToString();
                KeyLog.WriteLater(planPath, () => planStr);

                string checkPath = Path.Combine(mod.Path, "last_check.txt");
                double sOneLim = settings.oneKeyBpm > 0 ? 60.0 / settings.oneKeyBpm : double.MaxValue;
                bool rMain = settings.rightMain;
                string autoTxt = BeatAutoText();
                KeyLog.WriteLater(checkPath, () => PlanEval.Check(evalNotes, sOneLim, rMain) + autoTxt);

                string notesPath = Path.Combine(mod.Path, "last_notes.csv");
                KeyLog.WriteLater(notesPath, () =>
                {
                    var nb = new StringBuilder(64 + evalNotes.Count * 48);
                    nb.AppendLine("tile,time_ms,beat_ms,hold,release_ms,dir,pause");
                    foreach (var n in evalNotes)
                        nb.Append(n.tile).Append(',').Append((n.t * 1000).ToString("R", CultureInfo.InvariantCulture))
                          .Append(',').Append((n.beat * 1000).ToString("R", CultureInfo.InvariantCulture))
                          .Append(',').Append(n.hold ? '1' : '0')
                          .Append(',').Append(n.hold && !double.IsNaN(n.release) ? (n.release * 1000).ToString("R", CultureInfo.InvariantCulture) : "")
                          .Append(',').Append(double.IsNaN(n.dir) ? "" : n.dir.ToString("0.##", CultureInfo.InvariantCulture))
                          .Append(',').AppendLine(n.pause > 0 ? n.pause.ToString("0.####", CultureInfo.InvariantCulture) : "");
                    return nb.ToString();
                });

                var meta = LogMeta(floors.Count, start, pitch);
                var rows = KeyLog.Snapshot(notes, meta.rightMain);
                KeyLog.WriteLater(Path.Combine(mod.Path, "last_keys.csv"), () => KeyLog.PlanCsv(rows, meta));
            }
            catch { }
        }


        // ---------- 화면 ----------
        // 왼쪽 위의 타법 표: 박마다 왼손·오른손이 치는 키 수를 두 칸에 적은 줄이 위에서 내려와 흰 줄(지금 치는 자리)에 닿는다.
        // 줄 간격은 시간이 아니라 박 순서다(빠른 구간에서도 겹치지 않게). 다음 박까지 0.6초 넘게 남으면 멈춰 있다가 마지막 0.6초에 한 줄 내려온다.
        private static GUIStyle ovNum, ovHead, ovHeadC, ovHeadR;
        private static float ovScale;
        private static Schedule ovSch;
        private static int ovCur;
        private const int OvUp = 6, OvPast = 2;      // 흰 줄 위에 보이는 다가오는 줄 수 / 지나간 줄 수
        private static int ovDrag;                   // 마우스로 잡은 상태: 0 = 없음, 1 = 옮기는 중, 2 = 크기 바꾸는 중(오른쪽 아래 모서리)
        private static Vector2 ovGrab; private static float ovGrabSize, ovGrabH;

        // 칸에 적는 숫자 글자는 미리 만들어 둔다(매 프레임 새로 만들면 쓰레기 메모리가 쌓여 정리할 때 키 보내는 스레드까지 멈춘다).
        private static readonly string[] OvTxt = MakeOvTxt();
        private static string[] MakeOvTxt() { var a = new string[256]; a[0] = "·"; for (int q = 1; q < 256; q++) a[q] = q.ToString(); return a; }

        private static void OvBox(Rect r, Color c) { GUI.color = c; GUI.DrawTexture(r, Texture2D.whiteTexture); }

        private static void OnFixedGUI(UnityModManager.ModEntry e)
        {
            if (enabled && holding) DrawLoading();
            if (!enabled || !settings.overlay) return;
            if (!settings.auto) return;
            var ev = Event.current;
            float k0 = Mathf.Max(1f, Screen.height / 1080f);
            float size = Mathf.Clamp(settings.ovSize <= 0 ? 100f : settings.ovSize, 40f, 300f);   // 설정 값은 건드리지 않는다(입력창에 적는 중인 숫자가 바뀌지 않게)
            float k = k0 * size / 100f;
            float cw = 68 * k, rh = 30 * k, gap = 6 * k, pad = 8 * k, head = 20 * k, sub = 17 * k;
            float w = pad * 2 + cw * 2 + gap, rowsH = (OvUp + 1 + OvPast) * rh, top = pad * 0.5f + head;
            float ph = top + rowsH + pad * 0.5f;
            float px = Mathf.Clamp(settings.ovX < 0 ? 10 * k0 : settings.ovX, 0, Mathf.Max(0, Screen.width - w));
            float py = Mathf.Clamp(settings.ovY < 0 ? 10 * k0 : settings.ovY, 0, Mathf.Max(0, Screen.height - ph));
            var panel = new Rect(px, py, w, ph);
            float gs = 16 * k;
            // 마우스: 표를 잡고 끌면 옮기고, 오른쪽 아래 모서리를 끌면 크기가 바뀐다. 놓으면 저장.
            if (ev.type == UnityEngine.EventType.MouseDown && ev.button == 0 && panel.Contains(ev.mousePosition))
            {
                bool grip = ev.mousePosition.x >= panel.xMax - gs && ev.mousePosition.y >= panel.yMax - gs;
                ovDrag = grip ? 2 : 1; ovGrab = ev.mousePosition - new Vector2(px, py); ovGrabSize = size; ovGrabH = ph;
                ev.Use(); return;
            }
            if (ovDrag != 0 && ev.type == UnityEngine.EventType.MouseDrag)
            {
                if (ovDrag == 1) { settings.ovX = Mathf.Clamp(ev.mousePosition.x - ovGrab.x, 0, Mathf.Max(0, Screen.width - w)); settings.ovY = Mathf.Clamp(ev.mousePosition.y - ovGrab.y, 0, Mathf.Max(0, Screen.height - ph)); }
                else { settings.ovX = px; settings.ovY = py; settings.ovSize = Mathf.Clamp(ovGrabSize * (ev.mousePosition.y - py + (ovGrabH - ovGrab.y)) / Mathf.Max(1f, ovGrabH), 40f, 300f); }
                ev.Use(); return;
            }
            if (ovDrag != 0 && ev.rawType == UnityEngine.EventType.MouseUp) { ovDrag = 0; try { settings.Save(mod); } catch { } }
            if (ev.type != UnityEngine.EventType.Repaint) return;
            if (ovNum == null || ovScale != k)
            {
                ovScale = k;
                ovNum = new GUIStyle(GUI.skin.label) { fontSize = Mathf.Max(8, (int)(21 * k)), fontStyle = FontStyle.Bold, alignment = TextAnchor.MiddleCenter };
                ovHead = new GUIStyle(GUI.skin.label) { fontSize = Mathf.Max(7, (int)(13 * k)), fontStyle = FontStyle.Bold, alignment = TextAnchor.MiddleLeft, wordWrap = false };
                ovHeadC = new GUIStyle(ovHead) { alignment = TextAnchor.MiddleCenter };
                ovHeadR = new GUIStyle(ovHead) { alignment = TextAnchor.MiddleRight };
                ovNum.normal.textColor = ovHead.normal.textColor = ovHeadC.normal.textColor = ovHeadR.normal.textColor = Color.white;
            }
            var old = GUI.color;
            OvBox(panel, new Color(0f, 0f, 0f, 0.55f));
            GUI.BeginGroup(panel);
            float hy = pad * 0.5f;   // 머리글은 왼손·오른손 한 줄만(표는 자동 연주가 켜져 있을 때만 보인다)
            GUI.color = new Color(0.7f, 0.82f, 1f); GUI.Label(new Rect(pad, hy, cw, head), "왼손", ovHeadC);
            GUI.color = new Color(1f, 0.82f, 0.65f); GUI.Label(new Rect(pad + cw + gap, hy, cw, head), "오른손", ovHeadC);
            var sch = Engine.schedule;
            if (sch != null && sch.rowT != null && sch.rowT.Length > 0)
            {
                var T = sch.rowT; int n = T.Length;
                double now = (Clock.Now - Interlocked.Read(ref Engine.zeroTick)) / 1e7;
                if (sch != ovSch) { ovSch = sch; ovCur = 0; }
                int c = Math.Min(ovCur, n - 1);
                while (c > 0 && T[c] > now) c--;
                while (c + 1 < n && T[c + 1] <= now) c++;
                ovCur = c;
                // pos = 흰 줄에 놓인 줄 번호(소수 = 다음 줄로 넘어가는 중)
                double pos;
                if (now < T[0]) pos = Math.Max(-(double)OvUp, (now - T[0]) / 0.35);
                else if (c + 1 < n) { double g = T[c + 1] - T[c], lead = Math.Min(g, 0.6); pos = c + Math.Max(0, Math.Min(1, 1 - (T[c + 1] - now) / Math.Max(1e-3, lead))); }
                else pos = c + Math.Min(OvPast + 1.0, (now - T[c]) / 0.35);
                GUI.BeginGroup(new Rect(0, top, w, rowsH));
                float hitY = OvUp * rh;
                int j0 = Math.Max(0, (int)Math.Floor(pos) - OvPast - 1), j1 = Math.Min(n - 1, (int)Math.Floor(pos) + OvUp + 1);
                for (int j = j0; j <= j1; j++)
                {
                    float y = hitY - (float)(j - pos) * rh;
                    float al = j < pos ? Mathf.Clamp01(1f - (float)(pos - j) / (OvPast + 0.5f)) * 0.55f : Mathf.Clamp01(1.15f - (float)(j - pos) / (OvUp + 1f) * 0.6f);
                    if (al <= 0.01f) continue;
                    for (int side = 0; side < 2; side++)
                    {
                        int cnt = side == 0 ? sch.rowL[j] : sch.rowR[j];
                        var cell = new Rect(pad + side * (cw + gap), y + 1.5f * k, cw, rh - 3 * k);
                        var col = side == 0 ? new Color(0.22f, 0.45f, 0.95f) : new Color(0.95f, 0.48f, 0.2f);
                        col.a = (cnt > 0 ? 0.85f : 0.13f) * al;
                        OvBox(cell, col);
                        GUI.color = new Color(1f, 1f, 1f, (cnt > 0 ? 1f : 0.35f) * al);
                        GUI.Label(cell, OvTxt[cnt], ovNum);
                    }
                }
                // 지금 치는 자리
                OvBox(new Rect(pad - 3 * k, hitY, w - pad * 2 + 6 * k, 2 * k), new Color(1f, 1f, 1f, 0.9f));
                OvBox(new Rect(pad - 3 * k, hitY + rh - 2 * k, w - pad * 2 + 6 * k, 2 * k), new Color(1f, 1f, 1f, 0.9f));
                GUI.EndGroup();
            }
            // 크기 조절 손잡이(오른쪽 아래 모서리)
            for (int q = 0; q < 3; q++) OvBox(new Rect(w - (4 + q * 4) * k, ph - (4 + (2 - q) * 4) * k - k, (q + 1) * 4 * k - k, Mathf.Max(1f, 1.5f * k)), new Color(1f, 1f, 1f, ovDrag == 2 ? 0.9f : 0.4f));
            GUI.EndGroup();
            GUI.color = old;
        }

        private static string KeyRow(string label, string v)
        {
            GUILayout.BeginHorizontal();
            GUILayout.Label(label, GUILayout.Width(260));
            v = GUILayout.TextField(v, GUILayout.Width(420));
            GUILayout.FlexibleSpace();
            GUILayout.EndHorizontal();
            return v;
        }

        // ---------- 키 설정(버튼식) ----------
        // 화면에는 키뷰어처럼 윗줄 8개·아랫줄 8개를 왼쪽부터 놓인 순서대로 보여 준다. 버튼을 누르고 키를 누르면 그 자리가 바뀐다.
        // 누르는 순서 목록 8개(1~4키, 12키 추가, 14키, 16키 × 양손)는 이 16자리에서 만들어 낸다.
        private static int capIdx = -1;          // 키 입력을 기다리는 자리 (0~7 윗줄, 8~15 아랫줄), -1 = 없음
        private static bool showKeyText;
        private static readonly string[] DefTop = { "Tab", "1", "2", "E", "PgDn", "=", "Num/", "Num9" };
        private static readonly string[] DefBot = { "Caps", "LCtrl", "C", "Space", "Down", "Up", "Num.", "Num6" };
        private static readonly KeyCode[] PollKeys = { KeyCode.LeftControl, KeyCode.RightControl, KeyCode.LeftShift, KeyCode.RightShift, KeyCode.LeftAlt, KeyCode.RightAlt, KeyCode.CapsLock, KeyCode.Tab };

        private static string[] Tok(string text)
        {
            var r = new List<string>();
            foreach (var raw in (text ?? "").Split(',')) { var s = raw.Trim(); if (s.Length > 0) r.Add(s); }
            return r.ToArray();
        }

        /// <summary>저장된 16키 순서에서 화면 자리(윗줄·아랫줄, 왼쪽부터)를 읽는다. 8개가 아니면 그 손은 기본값.</summary>
        private static void ReadLayout(string[] top, string[] bot)
        {
            Array.Copy(DefTop, top, 8); Array.Copy(DefBot, bot, 8);
            var l = Tok(settings.left16); var r = Tok(settings.rightSeq8);
            if (l.Length == 8) for (int k = 0; k < 4; k++) { top[k] = l[2 * k]; bot[k] = l[2 * k + 1]; }
            if (r.Length == 8) for (int k = 0; k < 4; k++) { top[7 - k] = r[2 * k]; bot[7 - k] = r[2 * k + 1]; }
        }

        private static void WriteLayout(string[] t, string[] b)
        {
            settings.leftFingers = string.Join(",", t[0], t[1], t[2], t[3]);
            settings.leftThumbs = string.Join(",", b[2], b[3]);
            settings.left14 = string.Join(",", t[0], b[0], t[1], b[1], t[2], t[3], b[3]);
            settings.left16 = string.Join(",", t[0], b[0], t[1], b[1], t[2], b[2], t[3], b[3]);
            settings.rightFingers = string.Join(",", t[7], t[6], t[5], t[4]);
            settings.rightAdd = string.Join(",", b[5], b[4]);
            settings.rightSeq7 = string.Join(",", t[7], b[7], t[6], b[6], t[5], t[4], b[4]);
            settings.rightSeq8 = string.Join(",", t[7], b[7], t[6], b[6], t[5], b[5], t[4], b[4]);
        }

        /// <summary>유니티 키 코드를 설정에 적는 키 이름으로 바꾼다. 모르는 키는 null.</summary>
        internal static string KeyToken(KeyCode k)
        {
            if (k >= KeyCode.A && k <= KeyCode.Z) return ((char)('A' + (k - KeyCode.A))).ToString();
            if (k >= KeyCode.Alpha0 && k <= KeyCode.Alpha9) return ((char)('0' + (k - KeyCode.Alpha0))).ToString();
            if (k >= KeyCode.Keypad0 && k <= KeyCode.Keypad9) return "Num" + (k - KeyCode.Keypad0);
            if (k >= KeyCode.F1 && k <= KeyCode.F15) return "F" + (1 + (k - KeyCode.F1));
            switch (k)
            {
                case KeyCode.KeypadDivide: return "Num/"; case KeyCode.KeypadMultiply: return "Num*"; case KeyCode.KeypadPlus: return "Num+";
                case KeyCode.KeypadMinus: return "Num-"; case KeyCode.KeypadPeriod: return "Num.";
                case KeyCode.Tab: return "Tab"; case KeyCode.Return: return "Enter"; case KeyCode.CapsLock: return "Caps"; case KeyCode.Space: return "Space"; case KeyCode.Backspace: return "Back";
                case KeyCode.PageUp: return "PgUp"; case KeyCode.PageDown: return "PgDn"; case KeyCode.End: return "End"; case KeyCode.Home: return "Home";
                case KeyCode.LeftArrow: return "Left"; case KeyCode.UpArrow: return "Up"; case KeyCode.RightArrow: return "Right"; case KeyCode.DownArrow: return "Down";
                case KeyCode.Insert: return "Ins"; case KeyCode.Delete: return "Del";
                case KeyCode.LeftShift: return "LShift"; case KeyCode.RightShift: return "RShift"; case KeyCode.LeftControl: return "LCtrl"; case KeyCode.RightControl: return "RCtrl";
                case KeyCode.LeftAlt: return "LAlt"; case KeyCode.RightAlt: return "RAlt";
                case KeyCode.Semicolon: return ";"; case KeyCode.Equals: return "="; case KeyCode.Minus: return "-"; case KeyCode.Period: return "."; case KeyCode.Slash: return "/";
                case KeyCode.BackQuote: return "`"; case KeyCode.LeftBracket: return "["; case KeyCode.Backslash: return "\\"; case KeyCode.RightBracket: return "]"; case KeyCode.Quote: return "'";
                case KeyCode.Comma: return "Comma";
            }
            return null;
        }

        private static void KeyButtons()
        {
            var top = new string[8]; var bot = new string[8];
            ReadLayout(top, bot);

            // 키 입력 받기: Esc 는 취소. Ctrl·Shift·Alt·Caps 처럼 화면 이벤트로 안 오는 키는 직접 읽는다.
            if (capIdx >= 0)
            {
                KeyCode got = KeyCode.None;
                var ev = Event.current;
                if (ev.type == UnityEngine.EventType.KeyDown && ev.keyCode != KeyCode.None) { got = ev.keyCode; ev.Use(); }
                else foreach (var pk in PollKeys) if (Input.GetKey(pk)) { got = pk; break; }
                if (got == KeyCode.Escape) capIdx = -1;
                else if (got != KeyCode.None)
                {
                    string tk = KeyToken(got);
                    if (tk != null)
                    {
                        var cur = capIdx < 8 ? top : bot; int ci = capIdx % 8; string old = cur[ci];
                        // 이미 다른 자리에 있는 키면 두 자리를 맞바꾼다(같은 키가 두 번 들어가지 않게).
                        for (int k = 0; k < 8; k++)
                        {
                            if (string.Equals(top[k], tk, StringComparison.OrdinalIgnoreCase)) top[k] = old;
                            if (string.Equals(bot[k], tk, StringComparison.OrdinalIgnoreCase)) bot[k] = old;
                        }
                        cur[ci] = tk;
                        WriteLayout(top, bot);
                        capIdx = -1;
                    }
                }
            }

            GUILayout.Label("키 변경 — 버튼을 누른 뒤 바꿀 키를 누릅니다. Esc = 취소");
            for (int row = 0; row < 2; row++)
            {
                GUILayout.BeginHorizontal();
                for (int k = 0; k < 8; k++)
                {
                    int idx = row * 8 + k;
                    if (k == 4) GUILayout.Space(14);
                    string name = row == 0 ? top[k] : bot[k];
                    if (GUILayout.Button(capIdx == idx ? "<color=#ffd060>키 입력…</color>" : name, GUILayout.Width(78), GUILayout.Height(26)))
                        capIdx = capIdx == idx ? -1 : idx;
                }
                GUILayout.FlexibleSpace();
                GUILayout.EndHorizontal();
            }
            GUILayout.BeginHorizontal();
            if (GUILayout.Button("기본 배치로", GUILayout.Width(110))) { WriteLayout(DefTop, DefBot); capIdx = -1; }
            GUILayout.Label("윗줄 = 손가락(바깥→안, 1~8키), 아랫줄 = 12·14·16키에서 더 쓰는 키");
            GUILayout.FlexibleSpace();
            GUILayout.EndHorizontal();
        }

        private static float Num(string label, float v, string hint)
        {
            GUILayout.BeginHorizontal();
            GUILayout.Label(label, GUILayout.Width(230));
            // 적는 중인 글자를 그대로 둔다. 매번 숫자로 바꿔 다시 쓰면 칸을 비울 수 없어 0 을 넣지 못하고, "-" 나 "0." 도 지워진다.
            string buf; float bv;
            if (!numBuf.TryGetValue(label, out buf) || (float.TryParse(buf, NumberStyles.Float, CultureInfo.InvariantCulture, out bv) && bv != v))
                buf = v.ToString("0.##", CultureInfo.InvariantCulture);          // 처음이거나 값이 밖에서 바뀜
            var s = GUILayout.TextField(buf, GUILayout.Width(70));
            numBuf[label] = s;
            GUILayout.Label(hint);
            GUILayout.FlexibleSpace();
            GUILayout.EndHorizontal();
            if (s.Trim().Length == 0) return 0;                                   // 비우면 0
            return float.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var r) ? r : v;
        }
        private static readonly Dictionary<string, string> numBuf = new Dictionary<string, string>();

        private static readonly string[] TriModeNames = { "자동", "셋잇단 3키", "셋잇단 4키" };
        private static readonly string[] RestModeNames = { "자동", "박 유지", "주손부터" };   // 화면 순서(왼쪽부터). 저장 값은 2·1·0 그대로다

        private static void OnGUI(UnityModManager.ModEntry e)
        {
#if VIEWONLY
            bool a = GUILayout.Toggle(settings.auto, " 타법 보기 (F9)");
            if (a != settings.auto) { settings.auto = a; if (!a) Engine.Stop(); }
            GUILayout.Label("보기 전용 빌드: 키를 보내지 않습니다. 켜 두면 레벨을 시작할 때 타법을 짜서 화면 타법 표와 last_keys.csv 만 만듭니다.");
#else
            bool a = GUILayout.Toggle(settings.auto, " 매크로 (F9)");
            if (a != settings.auto) { settings.auto = a; if (!a) Engine.Stop(); }
#endif
            settings.overlay = GUILayout.Toggle(settings.overlay, " 화면에 타법 표 (끌어서 이동, 오른쪽 아래 모서리로 크기 조절)");
            GUILayout.BeginHorizontal();
            settings.ovSize = Num("타법 표 크기(%)", settings.ovSize, "40 ~ 300");
            if (GUILayout.Button("위치·크기 처음으로", GUILayout.Width(170))) { settings.ovX = settings.ovY = -1f; settings.ovSize = 100f; }
            GUILayout.EndHorizontal();

            GUILayout.Space(8);
            settings.rightMain = GUILayout.Toggle(settings.rightMain, " 주손(정박) = 오른손");
            KeyButtons();
            showKeyText = GUILayout.Toggle(showKeyText, " 누르는 순서 직접 적기 (고급)");
            if (showKeyText)
            {
                GUILayout.Label("누르는 순서대로 적습니다. 위 버튼으로 키를 바꾸면 이 칸들은 다시 채워집니다.");
                settings.leftFingers = KeyRow("왼손 손가락 (새끼→검지)", settings.leftFingers);
                settings.leftThumbs = KeyRow("왼손 12키 추가 (검지 다음, 5키는 맨 뒤 키만)", settings.leftThumbs);
                settings.left14 = KeyRow("왼손 14키 순서 (7개)", settings.left14);
                settings.left16 = KeyRow("왼손 16키 순서 (8개, 위아래 번갈아)", settings.left16);
                settings.rightFingers = KeyRow("오른손 손가락 (새끼→검지)", settings.rightFingers);
                settings.rightAdd = KeyRow("오른손 12키 추가 (검지 다음, 5키는 맨 뒤 키만)", settings.rightAdd);
                settings.rightSeq7 = KeyRow("오른손 14키 순서 (7개)", settings.rightSeq7);
                settings.rightSeq8 = KeyRow("오른손 16키 순서 (8개, 위아래 번갈아)", settings.rightSeq8);
            }
            var bad = new List<string>();
            int cnt = 0;
            foreach (var txt in new[] { settings.leftFingers, settings.leftThumbs, settings.left14, settings.left16, settings.rightFingers, settings.rightAdd, settings.rightSeq7, settings.rightSeq8 })
                cnt += Native.ParseKeys(txt, bad).Count;
            GUILayout.Label(bad.Count > 0 ? "<color=#ff6060>알 수 없는 키: " + string.Join(" ", bad) + "</color>" : $"키 {cnt}개 인식됨");

            GUILayout.Space(8);
            settings.baseMaxBpm = Num("2키 기준 (체감 BPM)", settings.baseMaxBpm, "이 이하는 양손 교대. 넘으면 4키 → 8키 → 16키");
            settings.oneKeyBpm = Num("1키 기준 (체감 BPM)", settings.oneKeyBpm, "이 이하는 주손 1키로만. 0 = 끔");
            settings.burstBpm = Num("한계 손속도 (체감 BPM)", settings.burstBpm, "잠깐은 2키 기준보다 빠르게 쳐도 되는 상한 (예: 2키 1000이면 1200). 0 = 끔");
            settings.maxChord = (int)Num("한 손 동타 최대 개수", settings.maxChord, "넘으면 양손으로 나눔");
            settings.maxSubRun = (int)Num("부손 연속 허용 횟수", settings.maxSubRun, "넘으면 주손으로 넘김. -1 = 끔");
            GUILayout.Space(8);
            GUILayout.BeginHorizontal();
            GUILayout.Label("셋잇단 연타", GUILayout.Width(230));
            settings.triMode = GUILayout.Toolbar(Mathf.Clamp(settings.triMode, 0, 2), TriModeNames, GUILayout.Width(330));
            GUILayout.Label(settings.triMode == 0 ? "치던 손속 유지, 동타가 짝수 칸마다 놓이면 4키" : settings.triMode == 1 ? "박에 맞으면 항상 셋잇단으로" : "항상 2타·4타씩");
            GUILayout.FlexibleSpace();
            GUILayout.EndHorizontal();
            GUILayout.BeginHorizontal();
            GUILayout.Label("쉰 뒤 손", GUILayout.Width(230));
            settings.restMode = 2 - GUILayout.Toolbar(2 - Mathf.Clamp(settings.restMode, 0, 2), RestModeNames, GUILayout.Width(330));
            GUILayout.Label(settings.restMode == 0 ? "쉬고 나면 주손부터" : settings.restMode == 1 ? "한 칸 쉰 엇박은 부손이 이어 침, 수평 타일이 정박인 구간은 정박 = 주손" : "자동(박 유지 + 박 판별 엔진): 동타·긴 쉼·가속 타일·쉬는 타일을 근거로 정박을 찾아 주손에 맞춤");
            GUILayout.FlexibleSpace();
            GUILayout.EndHorizontal();
            settings.pitchKeep = GUILayout.Toggle(settings.pitchKeep, " 피치를 바꿔도 100% 때의 타법 그대로 (50% 면 같은 키 배정을 2배 느리게. 끄면 느려진 속도에 맞춰 새로 짬)");
            settings.beatAuto = GUILayout.Toggle(settings.beatAuto, " 개박 구간 자동 적용 (박 안의 굴림이 박마다 다른 구간을 찾아 한 박 = 한 손으로 끊음. 끄면 후보만 보여 줌)");
            if (curFloors > 0)
            {
                string cur; if (!pinMap.TryGetValue(curFloors, out cur)) cur = "";
                string edited = KeyRow("손 지정 (지금 맵, 타일 " + curFloors + "개)", cur);
                if (edited != cur) pinMap[curFloors] = edited;
                var badPins = new List<string>();
                int nPins = Planner.ParsePins(edited, settings.rightMain, badPins).Count;
                GUILayout.Label(badPins.Count > 0 ? "<color=#ff6060>읽지 못한 항목: " + string.Join(" ", badPins) + "</color>  (예: 8591R 8695L)"
                    : "타일 번호 + R/L, 띄어서 적기. 예: 8591R 8695L — 지정 " + nPins + "개");
            }
            else GUILayout.Label("손 지정·구간 지정은 맵을 한 번 시작한 뒤에 적을 수 있습니다 (맵마다 따로 저장).");
            if (curFloors > 0)
            {
                string curT; if (!triMap.TryGetValue(curFloors, out curT)) curT = "";
                string editedT = KeyRow("구간 지정 (지금 맵)", curT);
                if (editedT != curT) triMap[curFloors] = editedT;
                var badT = new List<string>();
                int nT = Planner.ParseTriRanges(editedT, badT).Count;
                GUILayout.Label(badT.Count > 0 ? "<color=#ff6060>읽지 못한 항목: " + string.Join(" ", badT) + "</color>  (예: 1570-1627:4 68-116:3 1551-2201:박)"
                    : (Planner.BeatAutoFound != null && Planner.BeatAutoFound.Count > 0 ? "<color=#80c0ff>개박 구간 후보: " + string.Join(" ", Planner.BeatAutoFound.ToArray()) + "</color>  (위의 개박 구간 자동 적용이 켜져 있으면 적용됨. 이 맵만 따로: 자동 / 끔)\n" : "") + "타일 범위 + :3(셋잇단) · :4(4키) · :박(한 박 = 한 손, 박마다 손 바꿈), 띄어서 적기. 예: 1570-1627:4 1551-2201:박 — 지정 " + nT + "개. 위의 자동/3키/4키보다 우선");
            }
            GUILayout.Label("타법 표 저장: Mods/FingerMacro/last_plan.txt · 키 타이밍: last_keys.csv");
            settings.minRepeatMs = Num("같은 키 재입력 최소 간격(ms)", settings.minRepeatMs, "채터 차단 간격 이상");
            settings.offsetMs = Num("전체 오프셋(ms)", settings.offsetMs, "+ 늦게 / - 빠르게");
            settings.jitterMs = Num("흔들림(ms)", settings.jitterMs, "타격마다 누르는 시각이 이 범위 안에서 흔들림. 0 = 정확한 시각");
            settings.repGuardMs = Num("보호 지연(ms)", settings.repGuardMs, "재입력 간격이 딱 붙은 타격을 이만큼 늦춰 누름. 0 = 끔");
            settings.holdMs = Num("키 누르고 있는 시간(ms)", settings.holdMs, "빠른 구간에선 자동으로 짧아짐");
            GUILayout.Label("설정은 레벨을 다시 시작해야 적용됩니다.");
        }
    }
}
