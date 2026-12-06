using System;
using System.Collections.Generic;
using System.Threading;
using SkyHook;
using UnityEngine;

namespace FingerLab
{
    /// <summary>
    /// 실제 입력 기록(last_input.csv). 설정 "실제 입력 기록"을 켰을 때, 레벨을 치는 동안 누른 키의 누름·뗌 시각을 모은다.
    /// 비동기 입력(SkyHook)이 오면 그 이벤트 시각을 쓰고, 안 오면 매 프레임 유니티 입력을 읽은 시각을 쓴다(프레임 단위로 거칠다).
    /// 키를 보내지는 않는다. 매크로가 키를 보내는 중이면 그 키도 입력으로 들어와 함께 기록된다.
    /// 시각은 곡 위치 0 기준 ms(피치·보정값 반영, 전체 오프셋 설정은 빼고) — last_keys.csv 와 같은 시간축.
    /// 환산: 곡 위치(ms) = (이벤트 시각 − zeroBase) / 1e4. zeroBase 는 엔진이 키를 보낼 때 쓰는 기준(Engine.zeroTick)에서 전체 오프셋만 뺀 값으로,
    /// Main.UpdateSync 가 매 프레임 오디오 시계(dspTime)와 비동기 입력 오프셋으로 다시 잡는다.
    ///   SkyHook: 이벤트 시각 = 훅 스레드가 찍은 키 이벤트 시각(우리 시계로 옮김). 게임 메인 스레드가 렉 걸려도 이 값은 밀리지 않는다.
    ///   프레임: 이벤트 시각 = 그 키를 본 프레임의 우리 시계 값. 렉 걸린 동안 누른 키는 렉이 풀린 다음 프레임 시각으로 찍혀 그만큼 늦게 적힌다.
    /// </summary>
    internal static class InputRec
    {
        private static readonly object gate = new object();
        private static volatile bool active;
        public static bool Active => active;

        private static object level; private static int floorCount; private static double pitch;
        private static double[] floorMs;
        private static double lastMs = double.NegativeInfinity;
        private static readonly List<KeyLog.Press> sky = new List<KeyLog.Press>(), poll = new List<KeyLog.Press>();
        private static readonly Dictionary<string, double> skyDown = new Dictionary<string, double>(), pollDown = new Dictionary<string, double>();
        private static KeyCode[] pollKeys; private static string[] pollNames;

        /// <summary>곡 위치 0 에 해당하는 시계 값(전체 오프셋 설정을 뺀 것). Main.UpdateSync 가 매 프레임 갱신한다.</summary>
        public static long zeroBase;

        public static double NowMs() => (Clock.Now - Interlocked.Read(ref zeroBase)) / 1e4;

        /// <summary>곡 위치가 뒤로 크게 돌아갔는가(재시작). 그러면 지금까지 모은 것을 먼저 써야 한다.</summary>
        public static bool JumpedBack(double nowMs) => active && nowMs < lastMs - 500;

        /// <summary>레벨을 치는 동안 매 프레임. 처음 부르면 기록을 시작한다.</summary>
        public static void Frame(scrLevelMaker lm, double p, double nowMs)
        {
            if (!active) Begin(lm, p, nowMs);
            if (pollKeys == null) MakePollKeys();
            lock (gate)
            {
                for (int i = 0; i < pollKeys.Length; i++)
                {
                    var k = pollKeys[i]; var name = pollNames[i];
                    if (Input.GetKeyDown(k) && !pollDown.ContainsKey(name)) pollDown[name] = nowMs;
                    if (Input.GetKeyUp(k) && pollDown.TryGetValue(name, out var d)) { poll.Add(new KeyLog.Press { key = name, down = d, up = Math.Max(nowMs, d + 1) }); pollDown.Remove(name); }
                }
            }
            lastMs = nowMs;
        }

        private static void Begin(scrLevelMaker lm, double p, double nowMs)
        {
            var floors = lm.listFloors;
            // 같은 레벨을 멈췄다가 이어서 치는 것이면(곡 위치가 앞으로만 갔으면) 이어 붙인다. 아니면 새로.
            bool cont = level == (object)lm && floorCount == floors.Count && Math.Abs(pitch - p) < 1e-6 && nowMs >= lastMs - 300;
            lock (gate)
            {
                if (!cont) { sky.Clear(); poll.Clear(); }
                skyDown.Clear(); pollDown.Clear();
                level = lm; floorCount = floors.Count; pitch = p;
                floorMs = new double[floors.Count];
                for (int i = 0; i < floors.Count; i++) floorMs[i] = floors[i].entryTime / p * 1000;
            }
            lastMs = nowMs;
            active = true;
        }

        /// <summary>SkyHook 키 이벤트(다른 스레드에서 올 수 있다). clockTicks = 우리 시계(Clock)로 옮긴 이벤트 시각.</summary>
        public static void Sky(SkyHookEvent ev, long clockTicks)
        {
            if (!active) return;
            string name = SkyName(ev.Label);
            if (name == null) return;
            double ms = (clockTicks - Interlocked.Read(ref zeroBase)) / 1e4;
            lock (gate)
            {
                if (ev.Type == SkyHook.EventType.KeyPressed) { if (!skyDown.ContainsKey(name)) skyDown[name] = ms; }   // 꾹 누를 때 반복되는 누름은 무시
                else if (skyDown.TryGetValue(name, out var d)) { sky.Add(new KeyLog.Press { key = name, down = d, up = Math.Max(ms, d + 1) }); skyDown.Remove(name); }
            }
        }

        /// <summary>기록을 끝내고 last_input.csv 내용을 만드는 일을 돌려준다(기록 중이 아니었으면 null). 아직 눌린 키는 마지막 시각에 뗀 것으로 친다.
        /// 메인 스레드에서는 목록만 복사하고, 돌려준 함수(글자 조립)는 KeyLog.WriteLater 가 백그라운드에서 부른다.</summary>
        public static Func<string> Finish(KeyLog.Meta meta)
        {
            if (!active) return null;
            active = false;
            lock (gate)
            {
                foreach (var kv in skyDown) sky.Add(new KeyLog.Press { key = kv.Key, down = kv.Value, up = Math.Max(lastMs, kv.Value + 1) });
                foreach (var kv in pollDown) poll.Add(new KeyLog.Press { key = kv.Key, down = kv.Value, up = Math.Max(lastMs, kv.Value + 1) });
                skyDown.Clear(); pollDown.Clear();
                bool useSky = sky.Count > 0;
                meta.kind = "input"; meta.source = useSky ? "skyhook" : "frame"; meta.pitch = pitch;
                if (meta.floors == 0) meta.floors = floorCount;
                var copy = new List<KeyLog.Press>(useSky ? sky : poll); var fm = floorMs;   // floorMs 는 새 기록 때 새 배열로 바뀌므로 그대로 넘겨도 된다
                return () => KeyLog.InputCsv(copy, fm, meta);
            }
        }

        private static void MakePollKeys()
        {
            var ks = new List<KeyCode>(); var ns = new List<string>();
            foreach (KeyCode k in Enum.GetValues(typeof(KeyCode)))
            {
                if ((int)k >= (int)KeyCode.Mouse0 || (k >= KeyCode.F1 && k <= KeyCode.F15) || k == KeyCode.Escape) continue;   // 마우스·조이스틱·기능 키·Esc 는 뺀다
                string n = Main.KeyToken(k);
                if (n == null || ns.Contains(n)) continue;
                ks.Add(k); ns.Add(n);
            }
            pollKeys = ks.ToArray(); pollNames = ns.ToArray();
        }

        /// <summary>SkyHook 키 이름 → 설정에 적는 키 이름. 기능 키·Esc·마우스는 null(기록 안 함).</summary>
        private static string SkyName(KeyLabel l)
        {
            string s = l.ToString();
            if (s.Length == 6 && s.StartsWith("Alpha") && char.IsDigit(s[5])) return s.Substring(5);                 // Alpha1 → 1
            if (s.Length == 7 && s.StartsWith("Keypad") && char.IsDigit(s[6])) return "Num" + s[6];                 // Keypad9 → Num9
            switch (l)
            {
                case KeyLabel.Grave: return "`"; case KeyLabel.Minus: return "-"; case KeyLabel.Equal: return "="; case KeyLabel.Backspace: return "Back";
                case KeyLabel.Tab: return "Tab"; case KeyLabel.LeftBrace: return "["; case KeyLabel.RightBrace: return "]"; case KeyLabel.BackSlash: return "\\";
                case KeyLabel.CapsLock: return "Caps"; case KeyLabel.Semicolon: return ";"; case KeyLabel.Apostrophe: return "'"; case KeyLabel.Enter: return "Enter";
                case KeyLabel.LShift: return "LShift"; case KeyLabel.RShift: return "RShift"; case KeyLabel.Comma: return "Comma"; case KeyLabel.Dot: return "."; case KeyLabel.Slash: return "/";
                case KeyLabel.LControl: return "LCtrl"; case KeyLabel.RControl: return "RCtrl"; case KeyLabel.LAlt: return "LAlt"; case KeyLabel.RAlt: return "RAlt"; case KeyLabel.Space: return "Space";
                case KeyLabel.Insert: return "Ins"; case KeyLabel.Home: return "Home"; case KeyLabel.PageUp: return "PgUp"; case KeyLabel.Delete: return "Del"; case KeyLabel.End: return "End"; case KeyLabel.PageDown: return "PgDn";
                case KeyLabel.ArrowUp: return "Up"; case KeyLabel.ArrowLeft: return "Left"; case KeyLabel.ArrowDown: return "Down"; case KeyLabel.ArrowRight: return "Right";
                case KeyLabel.KeypadSlash: return "Num/"; case KeyLabel.KeypadAsterisk: return "Num*"; case KeyLabel.KeypadMinus: return "Num-"; case KeyLabel.KeypadPlus: return "Num+";
                case KeyLabel.KeypadDot: return "Num."; case KeyLabel.KeypadEnter: return "NumEnter";
            }
            return s.Length == 1 && s[0] >= 'A' && s[0] <= 'Z' ? s : null;   // 글자 키
        }
    }
}
