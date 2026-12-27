using System;
using System.Collections.Generic;
using System.Threading;

namespace FingerLab
{
    internal struct Ev
    {
        public double t;   // 곡 위치 0 기준 실제 시간(초, 피치 반영)
        public ushort vk;
        public bool up;
    }

    internal class Schedule
    {
        public Ev[] ev;
        public int idx;
        public double pitch;
        public object level;
        public int floorCount;
        public int notes;
        public int maxKeys;
        public string summary = "";
        // 화면 표시용: 박(주손 칸 + 부손 칸)마다 첫 타격 시각과 왼손·오른손이 치는 키 수
        public double[] rowT; public byte[] rowL, rowR;
    }

    internal class Note
    {
        public double t;
        public bool hold;
        public double release = double.NaN;
        public int tile;      // 타일 번호
        public double beat;   // 이 타격 시점의 직선 타일 한 박 길이(초)
        public double dir = double.NaN;   // 앞 타일에서 이 타일로 가는 방향(도, 0 = 오른쪽, 90 = 위). 모르면 NaN
        public double pause;              // 이 타일에 걸린 쉼(박 수). 없으면 0
        public int slot;      // 박자 칸 번호(짝수 = 주손)
        public bool mainHand;
        public ushort vk;
        public double down, up;
    }

    /// <summary>정해진 시각에 키를 누르고 떼는 전용 스레드.
    /// 보기 전용(viewOnly)이면 키를 보내지 않는다: schedule 은 화면 타법 표용으로만 쓴다.
    /// 보기 전용 빌드(VIEWONLY)에는 스레드와 키 보내는 코드가 아예 없다.</summary>
    internal static class Engine
    {
        public static volatile Schedule schedule;
        public static long zeroTick;          // 곡 위치 0에 해당하는 시계 값 (매 프레임 갱신)
        public static volatile int sent;
        public static volatile int dropped;   // 80ms 넘게 늦어서 버린 누름 수
#if VIEWONLY
        public const bool viewOnly = true;

        public static void Start() { }
        public static void Shutdown() { schedule = null; }
        public static void Stop() { schedule = null; }
#else
        public static volatile bool viewOnly; // 보기 전용: 키를 보내지 않음

        private static Thread thread;
        private static volatile bool alive;
        private static readonly object gate = new object();
        private static readonly HashSet<ushort> pressed = new HashSet<ushort>();
        // 같은 키 재입력 간격 보장(윈도우): 계획에서는 재입력 한계 + 보호 지연(82ms 등)만큼 벌려 두지만, 앞 누름이 1~2ms 늦게 나가면 실제 간격이 그만큼 줄어
        // 채터 차단 모드(KeyboardChatterBlocker, 80ms)가 뒤 누름을 버린다(FINAL BLENDERMAN 4112 E: 계획 82ms → 실제 80ms 로 막혀 96%에서 사망. 사용자 2026-12-08).
        // 앞 누름을 실제로 보낸 시각을 기억해, 계획 간격(한계 이하로 붙은 자리만)보다 짧아지지 않게 뒤 누름을 그만큼(최대 5ms) 늦춘다.
        public static long repMinTicks;   // 재입력 한계 + 보호 지연(100ns 단위). 0 = 끔
        private static readonly long[] lastAct = new long[256], lastTgt = new long[256];

        public static void Start()
        {
            if (thread != null) return;
            alive = true;
            thread = new Thread(Loop) { IsBackground = true, Priority = ThreadPriority.AboveNormal, Name = "FingerMacro" };
            thread.Start();
        }

        public static void Shutdown()
        {
            alive = false;
            Stop();
            thread = null;
        }

        public static void Stop()
        {
            schedule = null;
            lock (gate)
            {
                foreach (var k in pressed) Native.Send(k, true);
                pressed.Clear();
                Array.Clear(lastAct, 0, lastAct.Length);
                Array.Clear(lastTgt, 0, lastTgt.Length);
            }
        }

        private static void Loop()
        {
            Native.timeBeginPeriod(1);
            try
            {
                while (alive)
                {
                    var sch = schedule;
                    if (sch == null || viewOnly || sch.idx >= sch.ev.Length) { Thread.Sleep(2); continue; }
                    var ev = sch.ev[sch.idx];
                    long target = Interlocked.Read(ref zeroTick) + (long)(ev.t * 1e7);
                    long rem = target - Clock.Now;
                    if (Native.IsMac)
                    {
                        if (rem > 10000) { Thread.Sleep(rem > 50000 ? 2 : 1); continue; }
                        if (rem > 0) { Thread.Sleep(1); continue; }   // 바쁜 대기 대신 슬립 (SkyHookEvent 에 예정 시각 target 을 넣어 판정 오차를 없앤다)
                    }
                    else
                    {
                        if (rem > 30000) { Thread.Sleep(1); continue; }   // 3ms 넘게 남으면 쉼
                        if (rem > 0) { Thread.SpinWait(20); continue; }    // 마지막 구간은 가벼운 스핀 대기
                    }
                    // ESC 를 누른 순간부터는 보내지 않는다: 게임이 일시정지를 처리하는 프레임까지 기다리면 그 사이 누름이 메뉴에 들어간다(사용자 2026-12-08: esc 로 끊을 때 p 등이 입력됨).
                    if (!ev.up && Native.EscDown()) { Stop(); continue; }
                    if (!ev.up && !Native.IsMac && repMinTicks > 0 && ev.vk < 256 && lastAct[ev.vk] != 0)
                    {
                        long gap = Math.Min(target - lastTgt[ev.vk], repMinTicks);
                        long wait = lastAct[ev.vk] + gap - Clock.Now;
                        if (gap > 0 && wait > 0 && wait < 50000) { Thread.SpinWait(20); continue; }
                    }
                    long dropLimit = Native.IsMac ? -2500000 : -800000;
                    lock (gate)
                    {
                        if (schedule != sch) continue;
                        if (ev.up)
                        {
                            if (pressed.Remove(ev.vk)) Native.Send(ev.vk, true, target);
                        }
                        else if (rem > dropLimit)
                        {
                            if (pressed.Add(ev.vk)) { Native.Send(ev.vk, false, target); sent++; if (ev.vk < 256) { lastAct[ev.vk] = Clock.Now; lastTgt[ev.vk] = target; } }
                        }
                        else dropped++;
                        sch.idx++;
                    }
                }
            }
            finally { Native.timeEndPeriod(1); }
        }
#endif
    }
}
