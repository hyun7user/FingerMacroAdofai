using System;
using System.Collections.Generic;
using System.Text;

namespace FingerLab
{
    /// <summary>한 손의 키 순서. 한 칸에 k개가 들어오면 Seq(k) 순서로 누른다.</summary>
    internal class Hand
    {
        public readonly List<ushort> fingers, thumbs, seven, full, all = new List<ushort>();
        /// <summary>원래 칠 키를 못 쓸 때(같은 키를 너무 빨리 다시 눌러야 할 때) 대신 쓸 키 순서: 추가 키(뒤에서부터) → 손가락. 바깥쪽 아랫줄(손날) 키는 7·8키 순서 안에서만 쓰고 여기엔 넣지 않는다.</summary>
        public readonly List<ushort> subs = new List<ushort>(), subsChord = new List<ushort>();

        public Hand(string f, string t, string f14, string f16)
        {
            fingers = Native.ParseKeys(f, null); thumbs = Native.ParseKeys(t, null); seven = Native.ParseKeys(f14, null); full = Native.ParseKeys(f16, null);
            foreach (var l in new[] { fingers, thumbs, seven, full }) foreach (var k in l) if (!all.Contains(k)) all.Add(k);
            for (int i = fingers.Count - 1; i >= 0; i--) subs.Add(fingers[i]);   // 검지 → 새끼 (손가락이 먼저)
            for (int i = thumbs.Count - 1; i >= 0; i--) subs.Add(thumbs[i]);     // 손가락이 다 막혔을 때만 엄지
            for (int i = thumbs.Count - 1; i >= 0; i--) subsChord.Add(thumbs[i]);   // 동타 안에서는 예전처럼 엄지가 먼저
            foreach (var k in fingers) subsChord.Add(k);
        }

        public List<ushort> Seq(int k)
        {
            int F = fingers.Count, T = thumbs.Count;
            if (k <= F) return fingers.GetRange(F - k, k);                       // 1~4키: 바깥→검지, 검지로 끝남
            if (k <= F + T || (full.Count == 0 && seven.Count == 0))
            {
                var r = new List<ushort>(fingers);                               // 5·6키: 새끼→검지 다음에 추가 키
                for (int i = Math.Max(0, T - (k - F)); i < T; i++) r.Add(thumbs[i]);       // 5키면 맨 뒤 키 하나만, 6키면 둘 다
                return r;
            }
            if (k <= seven.Count) return seven.GetRange(seven.Count - k, k);       // 7키: 14키 순서
            if (full.Count == 0) return seven;
            return k <= full.Count ? full.GetRange(full.Count - k, k) : full;    // 8키: 16키 순서
        }

        public ushort Key(int k, int m)
        {
            var q = Seq(k);
            return q.Count == 0 ? (ushort)0 : q[m % q.Count];
        }
    }

    /// <summary>
    /// 사람 타법 방식의 운지 배정.
    ///  - 곡을 일정한 "박자 칸"으로 나누고 주손/부손이 칸을 번갈아 맡는다 (정박 = 주손, 엇박 = 부손).
    ///  - 칸이 비면 그 손은 쉰다. 손이 뒤바뀌지 않는다.
    ///  - 한 칸에 타격이 k개 들어오면 그 손의 손가락 k개로 밖→안(마지막이 검지)으로 굴린다.
    ///  커뮤니티 표기 "2011 2111" 의 숫자가 곧 칸마다 들어간 타격 수다.
    /// </summary>
    internal static class Planner
    {
        private static double Gauss(Random r)
        {
            double u1 = 1.0 - r.NextDouble(), u2 = r.NextDouble();
            return Math.Sqrt(-2.0 * Math.Log(u1)) * Math.Cos(2.0 * Math.PI * u2);
        }

        private static double Clamp(double v, double lo, double hi) => v < lo ? lo : (v > hi ? hi : v);

        private const double InSlot = 0.92, Tol = 0.08;
        private static double sOne = double.MaxValue;   // 이 간격 이상이면 주손 1키로만 친다
        private static bool oneKeyHit;
        private static double lastMode;   // Target 이 마지막으로 고른 대표 간격
        private static double lastCommon; // 잘게 쪼개기 전, 개수로만 고른 가장 흔한 간격(스윙이면 한 주기)
        private static double lastFine;   // 잘게 쪼갠 뒤의 대표 간격(스윙이면 한 주기)
        private static double curS;       // 지금 치고 있는 칸 길이(Target 이 참고)
        private static double curPrevS;   // 바로 앞 덩어리에서 칸을 막 바꿨다면 그 전에 치던 칸 길이(아직 새 칸으로는 친 것이 없다)
        private static double lastSwA, lastSwB;   // 스윙으로 판정했을 때의 두 간격(아니면 0)
        public static List<string> DebugKeep;
        // 진단용: 대체 키를 쓴 횟수 / 대체 키도 없어 같은 키를 너무 빨리 다시 누른 횟수 / 칸 길이를 바꾼 횟수
        public static int StatSub, StatBlocked, StatSwitch;
        public static List<string> StatLog;
        internal static double[] LastSegS;   // 진단용: 타격마다 쓰인 칸 길이
        public static double TolSwitch = 0.06, TolTrip = 0.06, TightChord = 0.0065;
        static double[] gBeat;
        static double[] gSpan;
        // 묶음 k 와 k+1 사이가 그 간격(mode)인지. 앞 묶음이 여러 타가 살짝 퍼진 동타(3699·3700·3701 처럼 8ms 에 걸친 3타)면 첫 타격부터 재면 간격이 길어 보인다:
        // 그 간격이 동타의 첫 타격~마지막 타격 사이 어느 타격에서 재도 맞으면 같은 줄로 본다(Bismuth 3699~3708: 동타 4개 + 착지가 "동타 3개 + 착지"로 잘려 한 손 6타가 됐다).
        public static bool OptRunSpread = true, OptTriPerUniform = true, OptTri12Single = true, OptTriTail = true, OptSwTail = true; public static int SwTailMax = 3; public static bool OptTupLand = true, OptTriPickup = true; public static bool OptSwBrief = true; public static double SwBriefTol = 0.2;
        private static bool RunGap(List<double> g, int k, double mode)
        {
            double gap = g[k + 1] - g[k];
            if (Math.Abs(Math.Log(gap / mode)) < 0.05) return true;
            return SpreadFit(g, k, gap, mode);
        }
        // 마지막 타격끼리 잰 간격(뒤 묶음도 동타면 그 마지막 타격까지)이 그 간격과 같아야 한다. 2타짜리 꾸밈음(플램)은 흔해서 3타 이상 퍼진 동타만 본다(RunSpreadMin).
        public static int RunSpreadMin = 3;
        static int[] gCnt;
        private static bool SpreadFit(List<double> g, int k, double gap, double mode)
        {
            if (!OptRunSpread || gSpan == null || gCnt == null || k + 1 >= gSpan.Length || gSpan[k] <= 0 || gCnt[k] < RunSpreadMin) return false;
            // 바로 다음 간격도 그 간격이어야 한다(그 동타 바로 뒤부터 줄이 이어짐). 멀리 뒤에서 흔해지는 간격과 우연히 맞는 것은 아니다(1KXYZ∅ 7980).
            if (k + 2 >= g.Count || Math.Abs(Math.Log((g[k + 2] - g[k + 1]) / mode)) >= 0.05) return false;
            return Math.Abs(Math.Log((gap - gSpan[k] + gSpan[k + 1]) / mode)) < 0.05;
        }
        static int[] gSz, gTile;          // 덩어리마다: 타격 수(동타 크기), 첫 타격의 타일 번호 (Target 이 참고)
        static List<int[]> triForce;      // 구간별 셋잇단 지정: {시작 타일, 끝 타일, 3 또는 4}
        // 새 손 배정(벌점 최소화). DpMode: -1 = 설정(handMode)을 따름, 0 = 끔, 1 = 켬
        public static int DpMode = -1, DpDiff, DpUnits; public static string DpMetrics, DpFacts; public static bool DpTimeD = false, DpAccRun = true; public static double DpTimeTol = 0.15; public static int DpFactBad, DpDbgA = -1, DpDbgB = -1;
        public static double DpSub = 0, DpSubN = 0.011, DpAcc = 0.563, DpFast = 1.5, DpLong = 6, DpRest = 6.75, DpSubRun = 0.422, DpDbl = 7.5, DpDbl3 = 7.5, DpSkip = 1.5, DpKeep = 0.038, DpAcc2 = 0.06, DpDblEasy = 7.5, DpSlowBand = 0, DpAccOn = 0, DpRestSteady = 0.5, DpFlipSteady = 3, DpRepay = -2, DpDblAcc = 2, DpAccFix = 4, DpLeadMain = 3;   // 기존 방식의 결과에 맞춰 조정한 값
        /// <summary>"8591R 8695L" 꼴의 손 지정 목록을 타일 → 손(0 = 주손, 1 = 부손)으로 읽는다. R·오 = 오른손, L·왼 = 왼손.</summary>
        // 구간별 지정(맵마다): "1570-1627:4 3707-3840:4 68-116:3 1551-2201:박". 3 = 셋잇단으로 끊기, 4 = 2타·4타씩, 박(5·b) = 채보의 박을 그대로 칸으로(한 박 = 한 손). 끝을 비우면("3707-:4") 맵 끝까지.
        public static string TriRanges = "";
        internal static List<int[]> ParseTriRanges(string txt, List<string> bad)
        {
            var list = new List<int[]>();
            if (string.IsNullOrEmpty(txt)) return list;
            foreach (var w in txt.Split(new[] { ' ', ',', ';', (char)9, (char)10, (char)13 }, StringSplitOptions.RemoveEmptyEntries))
            {
                if (w == "자동" || w == "박자동" || w == "auto") { list.Add(new[] { 0, -1, 7 }); continue; }      // 개박 구간 자동 판별을 이 맵에 적용
                if (w == "끔" || w == "박끔" || w == "off") { list.Add(new[] { 0, -1, 6 }); continue; }      // 이 맵에는 자동 적용하지 않음
                int p = w.LastIndexOfAny(new[] { ':', '=' });
                string rng = p > 0 ? w.Substring(0, p) : "", md = p > 0 ? w.Substring(p + 1).Trim() : "";
                int mode = md.StartsWith("3") ? 3 : md.StartsWith("4") ? 4 : (md.StartsWith("5") || md.StartsWith("박") || md.StartsWith("b") || md.StartsWith("B")) ? 5 : 0;
                int q = rng.IndexOfAny(new[] { '-', '~' });
                string sa = q >= 0 ? rng.Substring(0, q) : rng, sb2 = q >= 0 ? rng.Substring(q + 1) : rng;
                int ta, tb = int.MaxValue;
                if (mode == 0 || !int.TryParse(sa, out ta) || (sb2.Length > 0 && !int.TryParse(sb2, out tb)) || tb < ta) { if (bad != null) bad.Add(w); continue; }
                list.Add(new[] { ta, tb, mode });
            }
            return list;
        }
        /// <summary>gi 번째 덩어리에 걸린 구간별 지정(3·4). 없으면 0. 뒤에 적은 것이 우선.</summary>
        private static int TriForceAt(int gi)
        {
            if (triForce == null || triForce.Count == 0 || gTile == null || gi < 0 || gi >= gTile.Length) return 0;
            int t = gTile[gi], m = 0;
            foreach (var f in triForce) if (t >= f[0] && t <= f[1]) m = f[2];
            return m;
        }
        /// <summary>고른 간격으로 이어지는 덩어리 a..b 에서 동타(2타 이상)가 놓인 자리가 짝수 주기(2칸·4칸마다)로 되풀이되는가.
        /// 그런 연타는 박이 셋잇단이어도 2묶음씩 끊어야 동타가 늘 같은 손·같은 자리에 온다(사용자 2026-12-04: "동타가 짝수로 배치돼 있으면 4키").
        /// 전부 동타이거나 전부 낱개면(강세가 없으면) 근거가 없다.</summary>
        private static bool AccentEven(int a, int b)
        {
            if (gSz == null || a < 0 || b >= gSz.Length) return false;
            int n = b - a + 1; if (n < 5) return false;
            int ch = 0; for (int k = a; k <= b; k++) if (gSz[k] >= 2) ch++;
            if (ch == 0 || ch == n) return false;
            double m2 = Lag(a, b, 2), m3 = Lag(a, b, 3), m4 = n >= 6 ? Lag(a, b, 4) : 0;
            return Math.Max(m2, m4) > m3 + AccentMargin;
        }
        // u 묶음부터 같은 간격(unit)으로 이어지는 연타에서 "동타·낱개·동타·낱개…"(짝수 자리만 동타)가 몇 묶음 이어지는지 센다.
        private static int EvenChordRun(List<double> g, int u, double unit)
        {
            int k = 0;
            while (u + k < gSz.Length && (gSz[u + k] >= 2) == ((k & 1) == 0))
            {
                k++;
                if (u + k >= g.Count || Math.Abs((g[u + k] - g[u + k - 1]) / unit - 1) > 0.05) break;
            }
            return k;
        }
        private static double Lag(int a, int b, int lag)
        {
            int hit = 0, tot = 0;
            for (int k = a; k + lag <= b; k++) { tot++; if ((gSz[k] >= 2) == (gSz[k + lag] >= 2)) hit++; }
            return tot > 0 ? (double)hit / tot : 0;
        }

        internal static Dictionary<int, int> ParsePins(string txt, bool rightMain, List<string> bad)
        {
            var d = new Dictionary<int, int>();
            if (string.IsNullOrEmpty(txt)) return d;
            foreach (var w in txt.Split(new[] { ' ', ',', ';', '\t', '\n', '\r' }, StringSplitOptions.RemoveEmptyEntries))
            {
                int n = 0; while (n < w.Length && char.IsDigit(w[n])) n++;
                string side = w.Substring(n).Trim(':', '=', '-').ToUpperInvariant();
                bool r = side == "R" || side.StartsWith("오"), l = side == "L" || side.StartsWith("왼");
                int tile;
                if (n == 0 || (!r && !l) || !int.TryParse(w.Substring(0, n), out tile)) { if (bad != null) bad.Add(w); continue; }
                d[tile] = r == rightMain ? 0 : 1;
            }
            return d;
        }
        public static bool OptUnsplit = true, OptSwing = true, OptChordBin = true, OptBigAlt = true, OptChordMin = true, OptDefer = true, OptWindow = true, OptBumpSoon = true, OptGrace = true, OptSwingFast = true, OptSwingBack = true, OptFit = true, OptRestMain = true, RestAny = true, OptSwing3 = true, OptSubAlt = false, OptTuplet = true, OptCapSplit = true, OptDrift = true, OptSwNew = true, OptTupS = true, OptSlowBack = true, OptOffPair = true, OptSextS = true, OptRunAnchor = true, OptGrid = true, OptOneOut = true, OptKeepBeat = true, OptLead = true, OptRunTail = true, OptTailKeep = true, OptRunFit = true, OptBackBeat = true, OptChordRun = true, OptWeakMode = true, OptFastMain = true, OptRollHold = true, OptBumpUndo = true; public static int BackMax = 200; public static bool OptCluster = true, OptClusterS = true, OptUnitS = true, OptHoldFree = true, OptMergeNeed = true, OptExcur = true, OptClusterDefer = false; public static double ClusterGap = 0.016, RepEps = 0.0005, HoldRelBlock = 0.03;
        public static bool OptSingleCut = true; public static double SingleCutPrev = 0.95, SingleCutRoom = 0.92; public static int SingleCutMin = 4, SingleCutPc = 4; public static bool OptSnapFit = true; public static double SnapFitMax = 0.10, SnapFitMin = 0.12; public static int SnapFitK = 4; public static bool OptGraceSplit = true; public static double GraceGap = 0.02, GraceTol = 0.04; public static bool OptStrictGrid = true; public static bool OptSubKeep = true, OptBumpRep = true, BumpRepOne = false, OptGridBack = true, OptClusterEdge = true, OptBlade24 = true, OptTri3 = true, OptOneThumb5 = true, OptThumb2First = true; public static double ThumbHoldRatio = 0.70; public static bool OptStayFit = true, OptBumpAlt = false, OptCapDebt = true, OptRestGrid = true; public static int RestGridN = 6; public static bool RestGridSingle = false, OptAccFix = false, OptRestLead = true, OptGridLock = true; public static double GridLockTol = 0.25, GridLockBreak = 4.5, GridLockFrac = 0.6; public static int GridLockMin = 60, GridLockCount, GridLockMode = 1; public static double GridLockW = 0.45; public static int StayFitN = 6; public static double StayFitTol = 0.06; public static int Tri3Min = 3, Tri3Max = 15; public static int GridBackMax = 64, GridBackMin = 6; public static double ClusterDenseX = 0.85, ClusterDenseRatio = 2.2; public static bool OptBusyMerge = true; public static int BusyPrev = 2; public static double BusyStop = 0.18; public static bool OptThumbCluster = true, OptBlade6 = true; public static double ThumbClusterGap = 0.025, ThumbClusterRatio = 1.9, ThumbClusterAfter = 1.4, Blade6Slow = 1.5; public static double SingleCutNear = 0.67; public static int ClusterMin = 3; public static int FitMode = 7; public static double KeepTol = 0.05, SwingMax = 6; public static bool OptRunFitNext = true, OptTwoSlotFit = true, OptTailToEmpty = true, OptOffGridKeep = true, OptSingleCutGap = true, OptSwNearDt = true, OptSlowRun3 = true;
        private static bool[] tupSkipG;   // 묶음 번호 → 1+2 로 칠 3타 셋잇단에 속함
        private static double lastTupS;   // Target 이 본 5잇단·7잇단 뭉치의 길이(뭉치 하나 = 한 칸으로 볼 때의 칸 길이). 없으면 0

        /// <summary>간격 d 가 칸 S 의 1/4 눈금의 정수배인가(1/4, 1/2, 3/4, 1, …).</summary>
        private static bool OnQuarter(double d, double S)
        {
            if (S <= 0 || d <= 0) return false;
            double q = d / (S / 4);
            return Math.Round(q) >= 1 && Math.Abs(q - Math.Round(q)) < 0.12;
        }

        /// <summary>q 가 2의 거듭제곱(…, 1/2, 1, 2, 4, …)에 가까운가.</summary>
        private static bool Pow2x(double q, double tol) { if (!(q > 0) || double.IsInfinity(q)) return false; double l = Math.Log(q, 2); return Math.Abs(l - Math.Round(l)) < tol; }
        private static bool Pow2(double q)
        {
            if (!(q > 0) || double.IsInfinity(q)) return false;
            double l = Math.Log(q, 2);
            return Math.Abs(l - Math.Round(l)) < 0.06;
        }

        // 순간 손속 천장(설정 burstBpm): 잠깐은 2키 한계보다 빠르게 쳐도 되는 상한.
        //  일반 배정에는 쓰지 않는다. "조금만 느렸으면 다르게 쳤을 자리"가 다른 규칙(한 손 키 수, 재입력 간격)에 걸려 어색해질 때만 쓴다.
        //  OptBurstFit   한 박의 타격이 한 손 키에 다 안 들어가 박과 어긋난 묶음으로 끊기는 고른 낱개 연타를 박에 맞는 묶음으로 친다 (한 박 12타: 8·8·8 → 6·6·6·6)
        //  OptBurstKeep  방금 친 키를 다시 눌러야 해서 바깥 손가락으로 밀리는 굴림·낱개를, 재입력 간격이 천장 안이면 제자리(검지)로 친다
        //  OptBurstSplit (기본 끔) 한 손 키를 다 쓰는 칸을 반 칸 자리에서 갈라 두 손이 나눠 친다(8·8 → 4·4·4·4).
        //                한 손 8키에 딱 맞게 들어가는 칸은 키 여유가 있는 것이므로 16키 그대로 친다는 사용자 결정(2026-12-04)으로 끔.
        //  BurstMaxRun   "잠깐"의 길이: 이보다 길게 이어지는 연타는 2키 한계를 따르는 지금 묶음 그대로 둔다
        public static bool OptBurstFit = true, OptBurstSplit = false, OptBurstKeep = true, OptKeep16 = true, OptBurstRoll = true, OptBigChordSplit = true, OptBeatBridge = true, OptCapChordBeat = true, OptCapPreSplit = true, OptRestTailKeep = true; public static double BurstTol = 0.08, BurstLateMax = 0.020; public static int BurstKeepMax = 4, BurstMaxRun = 4;

        /// <summary>순간 손속 천장: gi 번째 덩어리가 속한 "고른 낱개 연타"가 칸 c 에서 한 손 키를 다 쓰는 묶음(handCap 타 이상)으로 끊기면,
        /// 천장(sBurst) 안에서 쓸 수 있는 더 작은 묶음의 칸 길이를 돌려준다. 해당 없으면 c 그대로.
        ///  절반 묶음(8 → 4)은 천장보다 빠르고 3/4 묶음(8 → 6)이 천장 안이면 3c/4: 연타 길이가 그 묶음으로 나누어떨어지고 채보의 박과 맞을 때만(한 박 12타 = 6·6).</summary>
        private static double BurstFit(List<double> g, int[] gSize, int gi, double c, double d, double sBurst, int handCap, out int end)
        {
            end = -1;
            if (c <= 0 || d <= 0 || gi + 1 >= g.Count || gSize[gi] != 1) return c;
            double kq = c / d; int k = (int)Math.Round(kq);
            if (k < handCap || k % 2 != 0 || Math.Abs(kq - k) > 0.05 * k) return c;
            if (Math.Abs(Math.Log((g[gi + 1] - g[gi]) / d)) >= 0.05) return c;
            int a = gi, b = gi + 1;
            while (a > 0 && gSize[a - 1] == 1 && Math.Abs(Math.Log((g[a] - g[a - 1]) / d)) < 0.05) a--;
            while (b + 1 < g.Count && gSize[b] == 1 && Math.Abs(Math.Log((g[b + 1] - g[b]) / d)) < 0.05) b++;
            if (gSize[b] != 1) b--;
            int n = b - a + 1;                                  // 연타의 타격 수
            if (n < handCap || n > BurstMaxRun * handCap) return c;
            // 3/4 묶음(8 → 6)만 본다. 절반 묶음(8 → 4)은 쓰지 않는다: 8타가 한 손에 딱 맞게 들어가는 연타는 키 여유가 있으므로 16키 그대로 친다.
            end = b;
            int m = k * 3 / 4;
            if (k % 4 == 0 && m <= handCap && m * d >= sBurst * 0.999 && n % m == 0 && gBeat != null && gi < gBeat.Length && gBeat[gi] > 0 && Pow2(m * d / gBeat[gi])) return c * 3 / 4;
            end = -1;
            return c;
        }

        // 가속 모듈: 박 길이(BPM)가 타일마다 한 방향으로 조금씩 변하는 구간(점점 빨라짐·느려짐)은 시간 격자로 칸을 나눌 수 없다
        // (칸 길이가 빠르기를 뒤늦게 따라가서 한 칸에 두 타가 들어가거나 같은 손이 연달아 친다). 이 구간만 "박 수"로 칸을 나눈다.
        //  한 박 길이가 1키 한계 이상이면 주손 1키, 2키 한계 이상이면 한 박씩 양손 교대, 그보다 빠르면 2박·4박·8박을 한 손이 굴린다(4키·8키·16키).
        //  묶음 크기는 구간 첫 타격부터 센 박 번호에 맞춰 정렬하고(K박 묶음은 K의 배수 박에서 시작, 짝수 번째 묶음 = 주손),
        //  크기가 바뀌는 자리는 큰 쪽 묶음 둘이 딱 들어가는 경계로 당겨서 손 교대가 끊기지 않게 한다. 박 사이에 낀 꾸밈음은 그 박의 묶음에 붙는다.
        //  RampStep  한 타일에서 박 길이가 변해도 되는 비율(0.75 = 25%까지)   RampFlat 변하지 않는 타일이 이어져도 되는 수
        //  RampMin   구간의 최소 타격 수   RampTotal 구간 전체의 변화 비율(0.75 = 25% 이상 변해야 함)   RampChg 박 길이가 실제로 변한 타일의 비율
        public static bool OptRamp = true; public static double RampStep = 0.75, RampTotal = 0.75, RampChg = 0.6; public static int RampFlat = 3, RampMin = 12; public static bool OptRampGap = true; public static double RampGapTotal = 0.5, RampGapChg = 0.25, RampGapBack = 0.85; public static int RampGapFlat = 5;

        private static int RampDir(List<Note> notes, int j, bool gap = false)
        {
            // gap: 박 길이 대신 실제 타격 간격으로 본다(BPM은 그대로인데 타일 각도가 좁아지며 빨라지는 구간).
            double b1 = gap ? notes[j].t - notes[j - 1].t : notes[j].beat, b0 = gap ? (j >= 2 ? notes[j - 1].t - notes[j - 2].t : 0) : notes[j - 1].beat;
            if (!(b1 > 0) || !(b0 > 0)) return 9;
            double r = b1 / b0;
            if (Math.Abs(r - 1) < (gap ? 0.02 : 1e-7)) return 0;
            if (r < 1) return r >= RampStep ? -1 : 9;
            return r <= 1 / RampStep ? 1 : 9;
        }

        /// <summary>가속·감속 구간을 찾는다. to[a] = 구간의 마지막 타격(a = 첫 타격), 없으면 0. unit[a] = 타격 하나가 차지하는 박 수(가장 흔한 값).</summary>
        private static int[] RampFind(List<Note> notes, int[] gOf, double sMin, int handCap, double[] unit)
        {
            int N = notes.Count; int[] to = null;
            int[] num = null; double[] len = null;
            var used = new bool[N];
            // 1차: 박 길이(BPM)가 변하는 구간. 2차: BPM은 그대로인데 타격 간격(타일 각도)이 변하는 구간 — 계단식으로 변하므로 같은 간격이 더 길게 이어져도 되고,
            // 잠깐 반대로 튀는 것(15% 이내)도 봐준다. 대신 전체 변화가 더 커야 하고(절반 이하·두 배 이상) 동타가 섞이지 않아야 한다.
            for (int mode = 0; mode < (OptRampGap ? 2 : 1); mode++)
            for (int i = 1; i < N;)
            {
                bool gap = mode == 1;
                int dir = used[i] || used[i - 1] ? 9 : RampDir(notes, i, gap);
                if (dir != -1 && dir != 1) { i++; continue; }
                int a = i - 1, b = i, flat = 0, chg = 1;
                for (int j = i + 1; j < N && !used[j]; j++)
                {
                    int st = RampDir(notes, j, gap);
                    if (gap && gOf[j] == gOf[j - 1]) break;
                    if (gap && st == -dir) { double r = (notes[j].t - notes[j - 1].t) / (notes[j - 1].t - notes[j - 2].t); if (dir < 0 ? r <= 1 / RampGapBack : r >= RampGapBack) st = 0; }
                    if (st == dir) { flat = 0; b = j; chg++; }
                    else if (st == 0) { if (++flat > (gap ? RampGapFlat : RampFlat)) break; }
                    else break;
                }
                i = b + 1;
                int n = b - a + 1; double tot = gap ? (notes[b].t - notes[b - 1].t) / (notes[a + 1].t - notes[a].t) : notes[b].beat / notes[a].beat;
                double needTot = gap ? RampGapTotal : RampTotal;
                if (n < RampMin || chg < (gap ? RampGapChg : RampChg) * (n - 1) || (dir < 0 ? tot > needTot : tot < 1 / needTot)) continue;
                if (gap)
                {
                    if (num == null) { num = new int[N]; len = new double[N]; }
                    if (!RampFill(notes, gOf, a, b, -1, 0, sMin, handCap, num, len, out _, out _, out _, out _)) continue;
                    if (to == null) to = new int[N];
                    to[a] = b; unit[a] = -1; for (int q = a; q <= b; q++) used[q] = true;
                    continue;
                }
                // 한 타격이 몇 박인지(가장 흔한 값 = 단위). 대부분의 타격이 그 단위로 놓여 있어야 한다.
                var cu = new Dictionary<int, int>(); int uKey = 0, uCnt = 0;
                for (int j = a + 1; j <= b; j++)
                {
                    int key = (int)Math.Round((notes[j].t - notes[j - 1].t) / notes[j].beat * 24); int c;
                    cu.TryGetValue(key, out c); cu[key] = ++c;
                    if (c > uCnt) { uCnt = c; uKey = key; }
                }
                if (uKey <= 0 || uCnt < 0.7 * (n - 1)) continue;
                if (num == null) { num = new int[N]; len = new double[N]; }
                if (!RampFill(notes, gOf, a, b, uKey / 24.0, 0, sMin, handCap, num, len, out _, out _, out _, out _)) continue;   // 한 손 키 수를 넘는 칸이 생기면 맡지 않는다
                if (to == null) to = new int[N];
                to[a] = b; unit[a] = uKey / 24.0; for (int q = a; q <= b; q++) used[q] = true;
            }
            return to;
        }

        /// <summary>가속·감속 구간 a~b 의 칸 나누기. pOff = 첫 타격의 박 번호(구간 앞의 박자 격자에 이어 붙일 때 0이 아님).
        /// num = 칸 번호(첫 타격의 칸이 0 또는 1, 짝수 = 주손), len = 그 칸의 길이, endS·endS0·endOne = 구간이 끝난 뒤 이어 갈 칸 길이·마지막 칸의 시작 시각·1키로 끝났는지,
        /// firstK = 첫 타격이 든 묶음의 박 수. 한 손 키 수를 넘는 칸이 생기면 false.</summary>
        private static bool RampFill(List<Note> notes, int[] gOf, int a, int b, double u, double pOff, double sMin, int handCap, int[] num, double[] len, out double endS, out double endS0, out bool endOne, out int firstK)
        {
            int N = notes.Count, n = b - a + 1;
            int kMax = 1; while (kMax * 2 <= handCap) kMax *= 2;
            endS = endS0 = 0; endOne = false; firstK = 1;
            // 박 번호와 박마다의 길이
            var p = new double[n]; p[0] = pOff;
            for (int j = a + 1; j <= b; j++) p[j - a] = p[j - a - 1] + (u > 0 ? (notes[j].t - notes[j - 1].t) / (u * notes[j].beat) : 1);   // u <= 0: 타격 하나 = 한 박(간격 기준)
            int M = (int)Math.Floor(p[n - 1] + 0.02) + 1;
            var dur = new double[M];
            int mf = 0;
            for (int j = a + 1; j <= b; j++) { int me = Math.Min(M, (int)Math.Floor(p[j - a] + 0.02)); while (mf < me) dur[mf++] = u > 0 ? u * notes[j].beat : notes[j].t - notes[j - 1].t; }
            double tail = u > 0 ? u * (b + 1 < N && notes[b + 1].beat > 0 ? notes[b + 1].beat : notes[b].beat) : b + 1 < N ? Math.Min(notes[b + 1].t - notes[b].t, 2 * (notes[b].t - notes[b - 1].t)) : notes[b].t - notes[b - 1].t;
            while (mf < M) dur[mf++] = tail;
            var need = new int[M]; var one = new bool[M];
            for (int m = 0; m < M; m++)
            {
                int k = 1; while (k < kMax && k * dur[m] < sMin * 0.999) k *= 2;
                need[m] = k; one[m] = dur[m] >= sOne * 0.999;
            }
            // 박마다 묶음 크기: 그 박이 든 "2K박 블록" 안에 K/2 보다 큰 묶음이 필요한 박이 하나라도 있는 가장 큰 K.
            // (크기가 바뀌는 자리가 항상 큰 쪽 묶음 둘이 들어가는 경계에 놓여, 짝수 번째 묶음 = 주손으로 세어도 손 교대가 끊기지 않는다.)
            var ks = new int[M];
            for (int m = 0; m < M; m++)
            {
                int K = kMax;
                for (; K >= 2; K /= 2)
                {
                    int s = m / (2 * K) * (2 * K), mx = 0;
                    for (int q = s; q < s + 2 * K; q++) mx = Math.Max(mx, need[Math.Min(q, M - 1)]);
                    if (mx > K / 2) break;
                }
                ks[m] = Math.Max(1, K);
            }
            // 타격 → 칸. 동타 덩어리는 갈라지지 않게 첫 타격의 칸을 따른다.
            var sk = new int[n]; var sm = new int[n]; var hd = new int[n];
            int cntIn = 0;
            for (int q = 0; q < n; q++)
            {
                int m = Math.Min(M - 1, (int)Math.Floor(p[q] + 0.02));
                if (q > 0 && gOf[a + q] == gOf[a + q - 1]) { sk[q] = sk[q - 1]; sm[q] = sm[q - 1]; hd[q] = hd[q - 1]; }
                else
                {
                    int K = ks[m]; sk[q] = K; sm[q] = m / K * K;
                    // 손: 첫 칸은 박 번호의 홀짝, 그 뒤로는 칸마다 번갈아. 1키 한계보다 느린 간격 뒤의 낱개 박은 주손이 이어 친다(1키 구간).
                    bool newSlot = q == 0 || sk[q] != sk[q - 1] || sm[q] != sm[q - 1];
                    hd[q] = q == 0 ? (m / K) & 1 : newSlot ? 1 - hd[q - 1] : hd[q - 1];
                    if (K == 1 && m >= 1 && one[m - 1] && newSlot) hd[q] = 0;
                }
                bool same = q > 0 && sk[q] == sk[q - 1] && sm[q] == sm[q - 1];
                cntIn = same ? cntIn + 1 : 1;
                if (cntIn > handCap) return false;
                num[a + q] = q == 0 ? hd[0] : same ? num[a + q - 1] : num[a + q - 1] + (hd[q] == hd[q - 1] ? 2 : 1);
                double L = 0; for (int w = sm[q]; w < sm[q] + sk[q]; w++) L += dur[Math.Min(w, M - 1)];
                len[a + q] = L;
            }
            int f = n - 1; while (f > 0 && sk[f - 1] == sk[f] && sm[f - 1] == sm[f]) f--;
            int mL = Math.Min(M - 1, (int)Math.Floor(p[n - 1] + 0.02));
            endOne = sk[n - 1] == 1 && one[mL] && hd[n - 1] == 0 && (mL == 0 || one[mL - 1]);
            endS = endOne ? dur[M - 1] / 2 : sk[n - 1] * dur[M - 1];
            endS0 = notes[a + f].t - (p[f] - sm[f]) * dur[Math.Min(M - 1, sm[f])];
            firstK = sk[0];
            return true;
        }

        /// <summary>i 번째 타격 뒤로 이어지는 타격 8개의 박 길이(BPM) 중 가장 흔한 값. 한 타일짜리 장식용 변속에 흔들리지 않게 여러 개를 본다.</summary>
        private static bool RunBeat(List<Note> notes, int i, out double beat)
        {
            beat = 0; int best = 0;
            for (int a = i + 1; a < notes.Count && a <= i + 8; a++)
            {
                if (!(notes[a].beat > 0)) continue;
                int n = 0;
                for (int b = i + 1; b < notes.Count && b <= i + 8; b++) if (notes[b].beat > 0 && Math.Abs(Math.Log(notes[b].beat / notes[a].beat)) < 0.01) n++;
                if (n > best) { best = n; beat = notes[a].beat; }
            }
            return best > 0;
        }

        /// <summary>간격 d 로 오는 타격이 칸 S 에 고르게 들어가는가: 칸 하나에 정수 개(1·2·3·4…) 또는 1.5개(2121).</summary>
        /// <summary>i 번째 타격에서 시작하는 떨어진 뭉치(간격 ClusterGap 미만, ClusterMin~cap 타, 앞뒤는 안쪽 가장 큰 간격의 1.9배 이상 빔)의 끝 위치. 뭉치가 아니면 -1.</summary>
        private static int ClusterEnd(List<Note> notes, int i, int cap)
        {
            int N = notes.Count, q = i; double mi = 0;
            while (q + 1 < N && q - i + 1 < cap && notes[q + 1].t - notes[q].t < ClusterGap) { mi = Math.Max(mi, notes[q + 1].t - notes[q].t); q++; }
            if (q - i + 1 < ClusterMin) return -1;
            if (i > 0 && notes[i].t - notes[i - 1].t < 1.9 * mi) return -1;
            if (q + 1 < N && notes[q + 1].t - notes[q].t < 1.9 * mi) return -1;
            return q;
        }

        /// <summary>i 번째 타격이 떨어진 뭉치의 첫 타격이 아닌 안쪽 타격인가.</summary>
        private static bool InCluster(List<Note> notes, int i, int cap)
        {
            int cs = i;
            while (cs > 0 && i - cs + 1 < cap && notes[cs].t - notes[cs - 1].t < ClusterGap) cs--;
            return cs < i && ClusterEnd(notes, cs, cap) >= i;
        }

        /// <summary>i 에서 시작해 한 손이 한 번에 칠 수밖에 없는 떨어진 뭉치(길이가 maxSpan 미만)가 같은 주기로 네 번 이상 이어지면 그 주기(초), 아니면 0.</summary>
        private static double ClusterPeriod(List<Note> notes, int i, int cap, double maxSpan)
        {
            int e1 = ClusterEnd(notes, i, cap); if (e1 < 0 || e1 + 1 >= notes.Count) return 0;
            int e2 = ClusterEnd(notes, e1 + 1, cap); if (e2 < 0 || e2 + 1 >= notes.Count) return 0;
            int e3 = ClusterEnd(notes, e2 + 1, cap); if (e3 < 0 || e3 + 1 >= notes.Count) return 0;
            int e4 = ClusterEnd(notes, e3 + 1, cap); if (e4 < 0) return 0;
            if (notes[e1].t - notes[i].t >= maxSpan || notes[e2].t - notes[e1 + 1].t >= maxSpan || notes[e3].t - notes[e2 + 1].t >= maxSpan || notes[e4].t - notes[e3 + 1].t >= maxSpan) return 0;
            double p1 = notes[e1 + 1].t - notes[i].t, p2 = notes[e2 + 1].t - notes[e1 + 1].t, p3 = notes[e3 + 1].t - notes[e2 + 1].t;
            return Math.Abs(Math.Log(p2 / p1)) < 0.05 && Math.Abs(Math.Log(p3 / p1)) < 0.05 ? p1 : 0;
        }

        /// <summary>g0 번째 묶음부터 "동타 + 낱개"가 같은 주기로 네 번 이상 되풀이되면 그 주기(초), 아니면 0.</summary>
        private static double UnitPeriod(List<double> grp, int[] gSize, int g0)
        {
            if (g0 + 8 >= grp.Count) return 0;
            int a = gSize[g0]; if (a < 2) return 0;
            for (int k = 0; k < 4; k++) if (gSize[g0 + 2 * k] != a || gSize[g0 + 2 * k + 1] != 1) return 0;
            double U = grp[g0 + 2] - grp[g0];
            for (int k = 1; k < 4; k++) if (Math.Abs(Math.Log((grp[g0 + 2 * k + 2] - grp[g0 + 2 * k]) / U)) > 0.05) return 0;
            return U;
        }

        /// <summary>g 가 "동타 + 낱개" 단위의 머리일 때, 같은 주기로 이어지는 단위의 범위(첫 단위의 묶음 번호, 단위 수, 주기)를 앞뒤로 잰다. 아니면 0.</summary>
        private static int UnitRun(List<double> grp, int[] gSize, int g, out int first, out double U)
        {
            first = g; U = 0;
            if (g + 2 >= grp.Count || gSize[g] < 2 || gSize[g + 1] != 1) return 0;
            int a = gSize[g]; U = grp[g + 2] - grp[g]; if (U <= 0) return 0;
            int lo = g, hi = g;   // 단위 머리의 묶음 번호
            while (hi + 3 < grp.Count && gSize[hi + 2] == a && gSize[hi + 3] == 1 && Math.Abs(Math.Log((grp[hi + 2] - grp[hi]) / U)) < 0.05) hi += 2;
            while (lo - 2 >= 0 && gSize[lo - 2] == a && gSize[lo - 1] == 1 && Math.Abs(Math.Log((grp[lo] - grp[lo - 2]) / U)) < 0.05) lo -= 2;
            first = lo; return (hi - lo) / 2 + 1;
        }

        /// <summary>타격 i 가 속한 덩어리부터, 꾸밈음 쌍(2타 덩어리, 사이 12ms 이상·0.4칸 이하)은 둘째 타격 시각으로 보고 잰 간격이 S 로 고르게 이어지는 횟수. 쌍이 하나도 없으면 0.</summary>
        private static int PickupRun(List<Note> notes, int[] gOf, int[] gSize, int i, double S, out int endIdx)
        {
            endIdx = i;
            int N = notes.Count, q0 = i; while (q0 > 0 && gOf[q0 - 1] == gOf[i]) q0--;
            int best = 0;
            for (int first = 0; first < 2; first++)   // 첫 덩어리가 쌍이면 기준을 첫째·둘째 타격 양쪽으로 다 재 본다
            {
                int q = q0, n = 0, pairs = 0; double prev = double.NaN;
                while (q < N && n < 8)
                {
                    int sz = gSize[gOf[q]]; double a;
                    bool loose = sz == 2 && q + 1 < N && notes[q + 1].t - notes[q].t >= 0.012 && notes[q + 1].t - notes[q].t <= 0.4 * S;
                    if (sz > 2 || (sz == 2 && !loose && (q + 1 >= N || notes[q + 1].t - notes[q].t > 0.012))) break;
                    if (double.IsNaN(prev)) { a = loose && first == 1 ? notes[q + 1].t : notes[q].t; if (loose && first == 1) pairs++; }
                    else if (Math.Abs((notes[q].t - prev) / S - 1) <= 0.04) a = notes[q].t;                       // 첫 타격이 박 위(뒤에 붙은 타격은 플램)
                    else if (loose && Math.Abs((notes[q + 1].t - prev) / S - 1) <= 0.04) { a = notes[q + 1].t; pairs++; }   // 둘째 타격이 박 위(첫 타격은 박 앞의 꾸밈음)
                    else break;
                    if (!double.IsNaN(prev)) n++;
                    prev = a; q += sz;
                }
                if (pairs >= 2 && n > best) { best = n; endIdx = q - 1; }   // 꾸밈음 쌍이 두 번 이상 나와야 그런 악구다
                if (gSize[gOf[q0]] != 2) break;
            }
            return best;
        }

        private static bool Fits(double S, double d)
        {
            if (S <= 0 || d <= 0) return false;
            double q = S / d;
            if (q < 0.9) return false;
            return Math.Abs(q - Math.Round(q)) < 0.07 || Math.Abs(q - 1.5) < 0.07;
        }

        /// <summary>from 번째 덩어리부터 앞으로 8개 간격 중 가장 흔한 값으로 칸 길이를 정한다.
        /// 한계보다 빠르면 2배씩 늘린다(4키·8키·16키 기반). strict 이면 바로 다음 간격이 그 값일 때만 인정한다(경계에서만 전환).</summary>
        private static double Target(List<double> g, int from, double sMin, bool strict, out bool slow, out bool tri)
        {
            slow = false; tri = false; oneKeyHit = false; lastSwA = lastSwB = 0; lastTupS = 0; lastTriBeat = false; lastAccentEven = false;
            int end = Math.Min(g.Count - 1, from + 8);
            if (end <= from) return 0;
            var vals = new List<double>(); var cnts = new List<int>(); var sums = new List<double>();
            for (int k = from; k < end; k++)
            {
                double d = g[k + 1] - g[k];
                if (d > 1.0) continue;
                if (tupSkipG != null && k < tupSkipG.Length && tupSkipG[k]) continue;   // 1+2 로 칠 3타 셋잇단의 간격은 칸 근거가 아니다
                int hit = -1;
                for (int q = 0; q < vals.Count; q++) if (Math.Abs(Math.Log(d / vals[q])) < 0.05) { hit = q; break; }
                if (hit < 0) { vals.Add(d); cnts.Add(1); sums.Add(d); } else { cnts[hit]++; sums[hit] += d; }
            }
            if (vals.Count == 0) return 0;
            // 스윙(길고 짧은 간격이 번갈아 나옴): 두 간격의 합이 한 박이다. 가장 흔한 간격으로 잡으면 칸이 박자와 어긋난다.
            // 스윙 구간의 끝자락(앞으로 남은 간격이 4개가 안 됨)이나 긴 박이 한 번 섞인 자리에서도 같은 칸을 쓰도록,
            // 지금 타격을 걸친 앞쪽 창(최대 3칸 앞에서 시작)도 살핀다.
            for (int k = from; OptSwing && k >= 0 && k >= from - (OptSwingBack ? 3 : 0); k--)
            {
                if (k + 4 >= g.Count) continue;
                double a1 = g[k + 1] - g[k], b1 = g[k + 2] - g[k + 1], a2 = g[k + 3] - g[k + 2], b2 = g[k + 4] - g[k + 3];
                double lo = Math.Min(a1, b1), hi = Math.Max(a1, b1);
                // 동타로 묶이지 않은 25ms 미만 간격(30도+60도 쌍, 45도+75도 등)도 스윙이다: 낱개 연타로 보면 박자 칸이 엉뚱해진다.
                if (hi < 1.0 && lo >= (OptSwingFast ? 0.004 : 0.025) && lo < sMin * 0.999 && hi / lo > 1.15 && hi / lo < SwingMax
                    && Math.Abs(Math.Log(a1 / a2)) < 0.05 && Math.Abs(Math.Log(b1 / b2)) < 0.05)
                {
                    double per = a1 + b1; lastCommon = per; lastFine = per; lastSwA = a1; lastSwB = b1;
                    while (per < sMin * 0.999) per *= 2;
                    return per;
                }
            }
            // 세 간격이 한 묶음으로 되풀이되는 박자(예: 20·34·54ms = 한 박에 3타)도 같다: 세 간격의 합이 한 박이다.
            for (int k = from; OptSwing && OptSwing3 && k >= 0 && k >= from - 8; k--)
            {
                if (k + 9 >= g.Count) continue;
                double a1 = g[k + 1] - g[k], b1 = g[k + 2] - g[k + 1], c1 = g[k + 3] - g[k + 2];
                double a2 = g[k + 4] - g[k + 3], b2 = g[k + 5] - g[k + 4], c2 = g[k + 6] - g[k + 5];
                double a3 = g[k + 7] - g[k + 6], b3 = g[k + 8] - g[k + 7], c3 = g[k + 9] - g[k + 8];   // 세 번은 되풀이돼야 한다
                double lo = Math.Min(a1, Math.Min(b1, c1)), hi = Math.Max(a1, Math.Max(b1, c1));
                double mid = a1 + b1 + c1 - lo - hi;
                // 세 간격이 서로 다 달라야 한다(둘이 같으면 그냥 8분+16분 섞인 직선 박자다).
                // 그리고 한 묶음이 손속 한 칸 범위(2키 한계의 2배 미만)여야 한다: 더 길면 박자 칸을 그대로 두는 편이 손속이 유지된다.
                if (a1 + b1 + c1 < 2 * sMin * 0.999 && lo >= 0.004 && mid / lo > 1.15 && hi / mid > 1.15 && hi / lo < 6
                    && Math.Abs(Math.Log(a1 / a2)) < 0.05 && Math.Abs(Math.Log(b1 / b2)) < 0.05 && Math.Abs(Math.Log(c1 / c2)) < 0.05
                    && Math.Abs(Math.Log(a1 / a3)) < 0.05 && Math.Abs(Math.Log(b1 / b3)) < 0.05 && Math.Abs(Math.Log(c1 / c3)) < 0.05)
                {
                    double per = a1 + b1 + c1;
                    double p2 = per; while (p2 < sMin * 0.999) p2 *= 2;
                    // 지금 치고 있는 칸과 같을 때만 쓴다(그 칸을 지키는 용도). 칸을 새로 바꾸는 근거로는 쓰지 않는다.
                    if (curS <= 0 || Math.Abs(Math.Log(p2 / curS)) > TolSwitch) continue;
                    lastCommon = per; lastFine = per;
                    while (per < sMin * 0.999) per *= 2;
                    return per;
                }
            }
            int bi = 0;
            for (int q = 1; q < vals.Count; q++)
                if (cnts[q] > cnts[bi] || (cnts[q] == cnts[bi] && vals[q] < vals[bi])) bi = q;
            // 가장 흔한 간격이 동타 범위(25ms 미만)인데 절반도 안 되면 연타가 아니라 꾸밈이 섞인 것이다: 그 밖의 간격에서 고른다.
            double graceLim = gBeat != null && from < gBeat.Length && gBeat[from] > 0 ? gBeat[from] / 6 * 1.1 : 0.0125;   // 30도 이하
            bool grace = false; foreach (var v in vals) if (v < graceLim) grace = true;
            if (OptGrace && grace && vals[bi] < 0.025)
            {
                int tot = 0, b2 = -1;
                for (int q = 0; q < vals.Count; q++) { tot += cnts[q]; if (vals[q] >= 0.025 && (b2 < 0 || cnts[q] > cnts[b2] || (cnts[q] == cnts[b2] && vals[q] < vals[b2]))) b2 = q; }
                if (b2 >= 0 && cnts[bi] * 2 < tot) bi = b2;
            }
            lastCommon = vals[bi];
            // 더 잘게 쪼개지는 간격(1/2·1/3·1/4)이 두 번 이상 섞여 있으면 그쪽이 박자 칸이다 (4분+8분이 섞인 리듬).
            for (int q = 0; q < vals.Count; q++)
            {
                if (cnts[q] < 2 || vals[q] >= vals[bi]) continue;
                double mq = vals[bi] / vals[q], rq = Math.Round(mq);
                // 단, 동타 범위(25ms 미만)로 붙은 1/3 간격은 박자 칸이 아니라 꾸밈(30+60+90도처럼 한 박 안에서 굴리는 3타)이다.
                if (OptGrace && grace && rq == 3 && vals[q] < (OptGraceBeat ? Math.Max(0.025, Math.Min(graceLim, GraceBeatMax)) : 0.025)) continue;   // 느린 곡에서는 30도 꾸밈 간격이 25ms 를 조금 넘는다(박의 1/6 까지, 단 GraceBeatMax(30ms) 미만일 때만 꾸밈으로 본다)
                if (rq >= 2 && rq <= 4 && Math.Abs(mq - rq) < 0.05 * rq) bi = q;
            }
            double mode = sums[bi] / cnts[bi];
            lastMode = mode; lastFine = mode;
            if (strict)
            {
                // 느린 교대 연타(2키 한계 이상, 1키 한계 미만)가 같은 간격으로 3번 이상 바로 시작되는데, 지금 칸(curS)으로는 1.55~1.92칸(어중간한 엇박 연타 구간)이라
                // 뒤쪽 8타 창에 섞인 짧은 간격 때문에 칸을 안 바꾸면 같은 손이 3~4번 연달아 치게 된다 → 이 연타 간격으로 칸을 바로 바꾼다.
                if (OptSlowRun3 && curS > 0 && from + 3 < g.Count && (from == 0 || g[from] - g[from - 1] >= sMin * 0.999))
                {
                    double r1 = g[from + 1] - g[from], r2 = g[from + 2] - g[from + 1], r3 = g[from + 3] - g[from + 2];
                    if (r1 >= sMin * 0.999 && r1 < sOne * 0.999
                        && Math.Abs(Math.Log(r2 / r1)) < 0.05 && Math.Abs(Math.Log(r3 / r1)) < 0.05
                        && r1 / curS > 1.55 && r1 / curS < 1.92)
                    {
                        double avgR = (r1 + r2 + r3) / 3.0;
                        lastCommon = avgR; lastMode = avgR; lastFine = avgR;
                        slow = true;
                        return avgR;
                    }
                }
                // 간격이 제각각인 구간(빠르기가 미끄러지듯 변하는 악구)에서 어쩌다 두 번 나온 간격은 새 손속의 근거가 못 된다:
                // 앞으로 8개 간격이 다섯 가지 넘게 흩어져 있고 가장 흔한 것도 두 번뿐이며 간격이 한쪽으로만 변해 가는데, 채보의 박으로 보면 지금 칸이 박의 2배수이고 새 칸은 아니면 바꾸지 않는다.
                int totc = 0; foreach (int cq in cnts) totc += cq;
                if (OptWeakMode && totc >= 7 && vals.Count >= 5 && cnts[bi] <= 2 && curS > 0 && mode < sMin * 0.999 && gBeat != null && from < gBeat.Length && gBeat[from] > 0)
                {
                    double sc = mode; while (sc < sMin * 0.999) sc *= 2;
                    // 미끄러지듯 변하는 악구인지: 앞으로 6개 간격이 계속 늘어나기만(점점 느려짐) 하거나 줄어들기만(점점 빨라짐) 한다.
                    bool up = true, down = true;
                    for (int k = from; k + 2 < g.Count && k < from + 5; k++)
                    {
                        double d0 = g[k + 1] - g[k], d1x = g[k + 2] - g[k + 1];
                        if (d1x < d0 * 0.95) up = false;
                        if (d1x > d0 * 1.05) down = false;
                    }
                    if ((up || down) && from + 6 < g.Count && Pow2(curS / gBeat[from]) && !Pow2(sc / gBeat[from])) return 0;
                }
                double d1 = g[from + 1] - g[from];
                // 살짝 퍼진 동타에서 시작하는 줄: 첫 타격부터 잰 간격은 길어 보여도 동타 안의 다른 타격에서 재면 그 간격이면 여기가 줄의 시작이다(RunGap 과 같은 기준).
                if (SpreadFit(g, from, d1, mode)) d1 = mode;
                // 바로 다음 간격이 그 값이거나 그 값의 2~4배(같은 박자 칸 위에 놓임)일 때만 인정한다.
                double mul = d1 / mode, rm = Math.Round(mul);
                if (rm < 1 || rm > 4 || Math.Abs(mul - rm) > 0.05 * rm) return 0;
                // 그 간격을 한계까지 2배씩 늘린 실제 칸으로 봐도 다음 간격이 칸 눈금(칸의 정수배 또는 1/2·1/4) 위에 있어야 한다:
                // 40ms 간격(→ 80ms 칸)이 근거인데 바로 다음 간격이 120ms(= 1.5칸)면 칸을 건너뛰어 같은 손이 연달아 친다. 그 자리에서는 바꾸지 않는다.
                if (OptStrictGrid)
                {
                    double sg = mode; while (sg < sMin * 0.999) sg *= 2;
                    double m2 = d1 >= sg ? d1 / sg : sg / d1, r2 = Math.Round(m2);
                    // 단, 그 다음 간격부터 그 빠른 간격의 연타가 바로 시작되면(긴 간격 하나 뒤의 연타) 평소대로 바꾼다.
                    double d2 = from + 2 < g.Count ? g[from + 2] - g[from + 1] : 10.0;
                    // 그리고 지금 치는 칸이 이미 그 다음 간격과 같을 때만(박에 맞게 치고 있는 중) 막는다.
                    if (sg > mode * 1.01 && Math.Abs(m2 - r2) > 0.05 * r2 && Math.Abs(Math.Log(d2 / mode)) > 0.05 && curS > 0 && d1 >= sMin * 0.999 && Math.Abs(Math.Log(curS / d1)) < 0.05) return 0;
                }
            }
            // 연주를 시작하는 자리(첫 타격)에서도 같다: 첫 간격이 그 칸의 1.5배처럼 눈금 밖이고 바로 연타가 시작되지도 않으면 첫 간격을 칸으로 쓴다.
            // (첫 간격이 느린 1키 간격이어도 그 뒤 두 간격까지 같은 식으로 본다: 240ms 뒤에 120ms 간격이 이어지면 120ms가 칸이다.)
            if (OptStrictGrid && !strict && from == 0)
            {
                double sg = mode; while (sg < sMin * 0.999) sg *= 2;
                for (int k = 0; k < 3 && k + 1 < g.Count && sg > mode * 1.01; k++)
                {
                    double d1 = g[k + 1] - g[k], d2 = k + 2 < g.Count ? g[k + 2] - g[k + 1] : 10.0;
                    if (d1 > 1.0) break;
                    double m2 = d1 >= sg ? d1 / sg : sg / d1, r2 = Math.Round(m2), mul = d1 / mode, rm = Math.Round(mul);
                    if (rm < 1 || Math.Abs(mul - rm) > 0.05 * rm) break;                       // 그 간격의 배수가 아닌 간격이 나오면 그만 본다
                    if (Math.Abs(m2 - r2) <= 0.05 * r2) continue;                              // 눈금 위: 다음 간격을 본다
                    if (rm <= 4 && Math.Abs(Math.Log(d2 / mode)) > 0.05 && d1 >= sMin * 0.999) { mode = d1; lastMode = mode; lastFine = mode; }
                    break;
                }
            }
            slow = mode >= sMin * 0.999;
            double S = mode;
            while (S < sMin * 0.999) S *= 2;
            // 아주 느린 구간: 칸을 간격의 절반으로 잡아 모든 타격이 같은 손(주손) 칸에 떨어지게 한다 = 1키.
            if (mode >= sOne * 0.999) { oneKeyHit = true; return mode / 2; }
            if (slow) return S;
            // 이 타격이 속한 연타 뭉치의 길이(간격 수)를 잰다. 뭉치가 2배수 칸에는 안 맞고 3배수 칸(6타 한 박 등)에 딱 맞으면
            // 그쪽을 쓴다. 예) 60도 6개 + 360도 1개 = 7타 → 한 손 7키가 아니라 6 + 반대손 1.
            int a = from, b = from;
            while (a > 0 && from - a < 24 && RunGap(g, a - 1, mode)) a--;
            while (b + 1 < g.Count && b - from < 24 && RunGap(g, b, mode)) b++;
            int r = b - a;
            bool atEnd = false;
            bool bounded = b + 1 < g.Count && b - from < 24 && from - a < 24 && g[b + 1] - g[b] > 1.5 * mode;
            // 박에 맞는 쪽: 2타씩 끊은 칸(S)은 채보의 박(1·2·4박…)과 어긋나고 셋잇단 칸은 박에 딱 맞으면, 그 연타는 셋잇단이다(사용자 2026-12-04).
            //  - 셋잇단 칸은 1.5타 칸부터 본다(= 한 박에 셋잇단 3타가 두 칸): 양손이 박마다 번갈아 치는 빠르기가 되면 그쪽이 손속이다(2 4 2 4).
            //  - 자동(OptTriBeatKeep): 그 칸이 지금 치고 있는 칸(또는 막 바꾸기 전의 칸)과 같을 때만. 동타가 짝수 주기로 놓인 연타는 2묶음씩(4키).
            //  - 구간별 지정(force): 3 = 조건 없이 셋잇단 칸, 4 = 셋잇단으로 끊지 않음.
            //  아래의 "뭉치가 3배수 칸에 딱 맞으면 그 칸"(예: 동타 3묶음을 한 손에) 규칙보다 먼저다: 치던 칸 그대로 1·2·1 로 나눠 칠 수 있으면 손속을 바꾸지 않는다.
            int force = TriForceAt(from);
            double S3b = mode * (OptTriBeatHalf ? 1.5 : 3); while (S3b < sMin * 0.999) S3b *= 2;
            bool triAuto = false;
            // 동타가 짝수 주기로 놓였거나 구간 지정이 4키면, 칸을 고르는 쪽(Build)에서도 "1.5묶음씩 들어가니 손속 유지"로 넘기지 않고 2묶음 칸으로 바꾼다.
            bool accEven = OptTriBeat && OptTriAccent && r >= TriBeatMinRun && AccentEven(a, b);
            lastAccentEven = accEven || force == 4;
            if (OptTriBeat && force != 4 && gBeat != null && from < gBeat.Length && gBeat[from] > 0 && r >= TriBeatMinRun && !accEven)
            {
                double q3b = r * mode / S3b;
                bool fits = !bounded || (Math.Abs(q3b - Math.Round(q3b)) < 0.05 && q3b > 0.5);
                bool keepS = !OptTriBeatKeep || (curS > 0 && Math.Abs(Math.Log(S3b / curS)) < TolSwitch) || (curPrevS > 0 && Math.Abs(Math.Log(S3b / curPrevS)) < TolSwitch);
                triAuto = keepS && fits && S3b / mode <= TriBeatMax + 0.01 && !Pow2(S / gBeat[from]) && Pow2x(S3b / gBeat[from], TriBeatTol);
            }
            if (bounded && r >= 3)
            {
                double S3 = mode * 3;
                while (S3 < sMin * 0.999) S3 *= 2;
                double q2 = r * mode / S, q3 = r * mode / S3;
                bool fit2 = Math.Abs(q2 - Math.Round(q2)) < 0.05 && q2 > 0.5;
                bool fit3 = Math.Abs(q3 - Math.Round(q3)) < 0.05 && q3 > 0.5;
                double per = atEnd ? 1 : (g[b + 1] - g[a]) / S3;                       // 다음 뭉치까지의 거리도 그 칸에 맞아야 한다
                bool fitP = Math.Abs(per - Math.Round(per)) < 0.06;
                if (fit3 && !fit2 && fitP && force != 4 && !(OptTriFirst && (triAuto || force == 3))) { tri = true; return S3; }
                // 6잇단 연타(한 박에 6타)가 박 단위로 맞아떨어지면 6타가 한 칸인 길이도 후보로 남긴다(지금 치는 박자와 같을 때만 쓰인다).
                if (OptSextS && r >= 6 && (fit3 || fitP) && Math.Abs(S3 / mode - 6) < 0.01 && S3 < 2 * sMin * 0.999) lastTupS = S3;
                // 5잇단·7잇단(한 박에 5타·7타): 뭉치 하나의 길이가 그대로 손속 한 칸 범위이고, 뭉치 다음 타격도 그 칸의 1/4(또는 1/3) 눈금 위에 있으면
                // 뭉치 하나가 한 칸이다(4타씩 끊으면 4+1로 갈린다).
                double S5 = r * mode;
                if (OptTupS && (r == 5 || r == 7) && !fit2 && S5 >= sMin * 0.999 && S5 < 2 * sMin * 0.999 && (OnQuarter(g[b + 1] - g[b], S5) || OnQuarter(g[b + 1] - g[b], S5 * 4 / 3)))
                lastTupS = S5;
            }
            // 박에 맞는 쪽: 2타씩 끊은 칸(S)은 채보의 박(1·2·4박…)과 어긋나고 3타씩 끊은 칸은 박에 딱 맞으면, 그 연타는 셋잇단이다 → 3타(동타면 3묶음)씩 끊는다.
            // (사용자 2026-12-04: "동타 셋잇단 / 6연타를 왜 4키 기반으로 침?") 짧은 뭉치는 그 길이가 3타 칸으로도 나누어떨어질 때만.
            if (force == 3 && r >= 2 && S3b / mode <= TriBeatMax + 0.01) { tri = true; lastTriBeat = true; return S3b; }
            if (triAuto) { tri = true; lastTriBeat = true; return S3b; }
            return S;
        }

        // ---------- 박자 격자 ----------
        // 간격만 보고 박자 기준을 잡으면 엇박 타격에 기준이 잡혀 뒤가 통째로 밀릴 수 있다. 그래서 주변 타격을 훑어
        // "쉬었다 들어오는 타격·동타의 첫 타격이 가장 많이 놓이는 위상"을 정박으로 본다(다수결).
        // 박 위치는 시간으로 재되, 칸 길이는 채보의 박 길이(BPM)에 맞춰 정확한 값으로 고쳐 쓴다(멀리 떨어진 타격끼리도 어긋나지 않게).
        public static int GridWindow = 32, GridNeed = 3; public static double GridMin = 5, GridRatio = 2, GridBack = 0.5, GridGap = 0.3; public static bool GridAnchor = true, GridCluster = true;
        private static double[] gSx; private static bool[] gExact;   // 1차에서 타격마다 쓰인 칸 길이를 채보 박 길이에 맞춰 고친 값 / 그 값이 박 길이의 분수배로 확인됐는가
        public static List<string> GridDbg; public static int GridDbgA, GridDbgB;   // 진단용
        private static readonly int[] RatA = { 1, 2, 3, 4, 5, 6, 7, 8, 12, 16, 24, 32 }, RatB = { 1, 2, 3, 4, 8, 16 };
        private static readonly int[] DenB = { 1, 2, 3, 4, 6, 8, 12, 16, 24, 32 }, DenU = { 1, 2, 3, 4, 6, 8 };
        private static readonly double[] gBins = new double[96];

        /// <summary>r 에 가장 가까운 분수 a/b (a 는 aset 또는 1~maxA, b 는 bs). err = 로그 오차.</summary>
        private static double NearRatio(double r, int[] aset, int maxA, int[] bs, out double err)
        {
            double best = 1e9, q = 1;
            foreach (int b in bs)
            {
                if (aset != null) { foreach (int a in aset) { double c = (double)a / b, d = Math.Abs(Math.Log(r / c)); if (d < best) { best = d; q = c; } } }
                else
                {
                    int a0 = (int)Math.Round(r * b);
                    for (int a = Math.Max(1, a0 - 1); a <= Math.Min(maxA, a0 + 1); a++) { double c = (double)a / b, d = Math.Abs(Math.Log(r / c)); if (d < best) { best = d; q = c; } }
                }
            }
            err = best; return q;
        }

        /// <summary>잰 칸 길이 S 를 채보의 박 길이에 맞는 정확한 값으로 고친다(박의 간단한 분수배). 맞는 분수가 없으면 직전 값(거의 같을 때)이나 S 그대로.</summary>
        internal static double ExactS(double S, double beat, double prev, bool prevExact, out bool exact)
        {
            if (beat > 0)
            {
                double q = NearRatio(S / beat, RatA, 0, RatB, out double e);
                if (e < 0.035) { exact = true; return beat * q; }
                q = NearRatio(S / beat, null, 96, DenB, out e);
                if (e < 0.004) { exact = true; return beat * q; }
            }
            exact = false;
            if (prev > 0 && Math.Abs(Math.Log(S / prev)) < 0.015) { exact = prevExact; return prev; }
            return S;
        }

        private static void GridPrepare(List<Note> notes, double[] segX)
        {
            int N = notes.Count;
            gSx = new double[N]; gExact = new bool[N];
            for (int i = 0; i < N; i++) { gSx[i] = ExactS(segX[i], notes[i].beat, i > 0 ? gSx[i - 1] : 0, i > 0 && gExact[i - 1], out bool ex); gExact[i] = ex; }
        }

        /// <summary>타격 i 가 칸 길이 S 의 박자 격자에서 정박에 놓였는가. 앞뒤 GridWindow 칸 안에서, 곡의 빠르기가 같은 데까지만
        /// (칸 길이가 간단한 분수배로만 달라지는 동안) "앞이 0.75칸 이상 빈 타격·동타의 첫 타격"이 놓인 위상을 세어,
        /// 이 타격의 위상이 뚜렷한 다수일 때만 참이다.</summary>
        private static bool GridOn(List<Note> notes, int i, double S, int[] gOf, int[] gSize)
        {
            if (gSx == null || i <= 0) return false;
            double sx = ExactS(S, notes[i].beat, gSx[i], gExact[i], out bool exact);
            if (!exact) return false;      // 칸 길이를 채보 박 길이로 확인하지 못하면 멀리 있는 타격과 위상을 비교할 수 없다
            int N = notes.Count; double lim = GridWindow * sx, ti = notes[i].t;
            Array.Clear(gBins, 0, 96);
            double okS = sx;      // 방금 "같은 빠르기"로 확인한 칸 길이(같은 값이 길게 이어지므로 다시 따지지 않는다)
            for (int j = i; j >= 0 && ti - notes[j].t <= lim; j--)
            {
                if (gSx[j] != okS) { NearRatio(gSx[j] / sx, null, 96, DenU, out double e); if (e >= 0.002) break; okS = gSx[j]; }   // 빠르기가 달라진 자리에서 멈춘다
                GridVote(notes, j, ti, sx, j == i ? 1 : GridBack, gOf, gSize);
            }
            okS = sx;
            for (int j = i + 1; j < N && notes[j].t - ti <= lim; j++)
            {
                if (gSx[j] != okS) { NearRatio(gSx[j] / sx, null, 96, DenU, out double e); if (e >= 0.002) break; okS = gSx[j]; }
                GridVote(notes, j, ti, sx, 1, gOf, gSize);
            }
            double here = 0, other = 0;
            for (int m = -6; m <= 6; m++) here += gBins[(m + 96) % 96];
            for (int k = 15; k <= 81; k++) { double sc = 0; for (int m = -6; m <= 6; m++) sc += gBins[(k + m + 96) % 96]; if (sc > other) other = sc; }
            if (GridDbg != null && notes[i].tile >= GridDbgA && notes[i].tile <= GridDbgB) GridDbg.Add("G " + notes[i].tile + " S=" + (S * 1000).ToString("0.0") + " sx=" + (sx * 1000).ToString("0.00") + " here=" + here.ToString("0.#") + " other=" + other.ToString("0.#"));
            return here >= GridMin && here >= GridRatio * other;
        }

        private static void GridVote(List<Note> notes, int j, double ti, double sx, double w, int[] gOf, int[] gSize)
        {
            if (j > 0 && gOf[j] == gOf[j - 1]) return;                                              // 덩어리의 첫 타격만
            if (j > 0 && gSize[gOf[j]] < 2 && notes[j].t - notes[j - 1].t < 0.75 * sx)
            {
                // 촘촘한 연타 안에서는 "긴 틈 뒤에 짧은 간격으로 3타 이상 이어지는 뭉치"의 첫 타격도 센다(예: 29·29·59ms 반복에서 59ms 뒤의 타격).
                if (!GridCluster || j + 2 >= notes.Count) return;
                double gb = notes[j].t - notes[j - 1].t, ga = notes[j + 1].t - notes[j].t, gn = notes[j + 2].t - notes[j + 1].t;
                if (!(gb >= 1.5 * ga && gn <= 1.2 * ga)) return;
            }
            double f = (notes[j].t - ti) / sx; f -= Math.Floor(f);
            gBins[(int)Math.Round(f * 96) % 96] += w;
        }

        // 무규칙 개박(박 기준 없이 간격이 계속 바뀌는 빽빽한 구간) 자동 처리: 후보를 찾아 박 고정으로 한 번 더 짜 보고, 결과가 나아진 구간만 남긴다.
        public static bool OptLockEdge = true; public static bool OptLockEven = true; public static bool OptRollEven = true; public static bool OptLockGrace = true; public static bool OptTriFlamRun = true; public static bool OptSwStay = true, OptSwStayNear = true; public static double SwStayNearGap = 0.022; public static double SwStayMax = 0.25; public static bool OptPairAnchor = true, OptBeatBack = true, OptBeatRollChain = true; public static bool OptBeatAuto2 = true; public static bool OptBeatAuto2Beat = true; public static double BeatAuto2BeatIrr = 0.70; public static double BeatAuto2Irr = 0.6; public static int BeatAuto2Win = 48, BeatAuto2Min = 32;
        private static readonly List<int[]> rollSplit = new List<int[]>();   // 표시하지 못한 마지막 굴림: {굴림 첫 타격, 착지 묶음 첫 타격}
        private static readonly List<double[]> rollNext = new List<double[]>();   // 이어지는 굴림마다: {다음 착지 시각(표시하지 못한 뒤쪽 굴림의 착지 박), 그 굴림이 시작하는 타격}. 곡에 굴림 이음이 여러 번 나와도 각각 따로 본다
        private static int rollLand = -1;           // 방금 표시한 한 박 굴림의 착지 타격(이어지는 굴림은 여기서 시작한다)
        private static readonly double[] StdAng = { 0.0, 30, 45, 60, 90, 120, 135, 150, 180 };
        public static bool OptLockChordHead = true, OptLockTupCut = true, OptIrrGuard = true, OptBeatAutoBsCap = true, OptAuto2TupRetry = true;
        private static List<int[]> beatForce;        // 이번 판에 박 고정으로 짜 볼 구간(타일 범위). null = 후보만 찾는다
        private static List<int[]> beatCandOut;      // 이번 판에 찾은 후보
        /// <summary>타격 a..b 의 불규칙도: 간격이 1~maxLag 개 앞의 간격과 같은 비율이 가장 높은 주기로도 예측되지 않는 간격의 비율.</summary>
        private static double Irregularity(List<Note> notes, int a, int b, int maxLag)
        {
            double irr = 1;
            for (int pp = 1; pp <= maxLag; pp++)
            {
                int mt = 0, tot = 0;
                for (int q = a + 1 + pp; q <= b; q++)
                {
                    double d1 = notes[q].t - notes[q - 1].t, d0 = notes[q - pp].t - notes[q - pp - 1].t; tot++;
                    if (Math.Abs(d1 - d0) <= Math.Max(0.001, 0.06 * d0)) mt++;
                }
                // 주기가 구간 길이에 가까우면 견줄 쌍이 한두 개뿐이라 우연히 맞아도 불규칙도가 0 이 된다: 쌍이 충분할 때만 쓴다.
                if (tot > 0 && (!OptIrrGuard || tot >= Math.Max(4, (b - a) / 3))) irr = Math.Min(irr, 1 - (double)mt / tot);
            }
            return irr;
        }
        /// <summary>타일 범위 안(끝에서 16타 뒤까지)의 "치기 나쁜 자리" 수: 같은 손이 90ms 안에 다음 칸을 또 치는 곳 + 12ms 안에 붙은 타격이 두 손으로 갈린 곳.</summary>
        private static int RoughCount(List<Note> notes, int tileA, int tileB)
        {
            int a = 0; while (a < notes.Count && notes[a].tile < tileA) a++;
            int b = a; while (b + 1 < notes.Count && notes[b + 1].tile <= tileB) b++;
            b = Math.Min(notes.Count - 1, b + 16); int bad = 0;
            for (int q = Math.Max(1, a); q <= b; q++)
            {
                double g = notes[q].t - notes[q - 1].t;
                bool newRow = notes[q].slot != notes[q - 1].slot || notes[q].mainHand != notes[q - 1].mainHand;
                if (newRow && notes[q].mainHand == notes[q - 1].mainHand && g < 0.090) bad++;
                if (notes[q].mainHand != notes[q - 1].mainHand && g < 0.012) bad++;
            }
            return bad;
        }
        private static HashSet<int> tupSkipIdx;      // 다시 짤 때 1+2 표시를 빼는 셋잇단 머리(타격 번호)
        private static List<int> tupBlockedOut;      // 이번에 머리를 주손으로 못 맞춘 셋잇단 머리
        private static HashSet<int> tupShiftIdx;     // 다시 짤 때 머리를 한 타 뒤로 잡는 셋잇단 줄(줄의 첫 타격 번호): 첫 타격이 끼움음이라 앞 타격의 칸에 붙어 버린 줄
        private static List<int> tupShiftOut;        // 이번에 그렇게 붙어 버린 줄
        public static bool OptTupRetry = true, OptBeatAuto = true, OptBeatAutoApply = false; public static List<string> BeatAutoFound = new List<string>(); public static double BeatAutoGap = 12, BeatAutoHit = 0.5, BeatAutoDense = 2.5, BeatAutoOdd = 0.55, BeatAutoIrr = 0.35, BeatAutoAng = 0.4; public static int BeatAutoLag = 16; public static int BeatAutoFlips = 6; public static int TupRetryCount;
        // ── 새 규칙 검증 ──
        // 박자 유지 확장(OptRunFitNext, OptTwoSlotFit)과 꼬리 옮기기(OptTailToEmpty)는 걸린 자리만 고치려는 규칙인데, 걸음 단계의 칸이 달라지면
        // 뒤 단계(박 고정 자동 판정, 박 엔진)가 그 구간을 다르게 본다: 박 고정이 풀리거나(Cursed Metamorph 1551~2188, One One 1524~1617, 1KXYZ∅ 3821~3994),
        // 뒤쪽 손이 길게 뒤집힌다. 그래서 이 규칙들이 한 번이라도 걸렸으면 "규칙 없이 짠 기준 판"과 견줘 보고, 아래에 해당하는 자리만 규칙을 빼고 다시 짠다.
        //   ① 그 자리가 든 박 고정 구간이 기준 판과 다르고(생기거나 없어지거나 범위가 바뀜), 박자 유지가 걸렸거나 그 구간의 나쁜 자리가 기준 판보다 많다
        //   ② 그 자리부터 손이 달라진 구간에서 "치기 나쁜 자리"(같은 손 90ms 재타, 12ms 안 갈림)가 기준 판보다 많다
        //   ③ 꼬리 옮기기인데 뒤쪽 손이 GuardFlip 타(두 마디쯤) 넘게 달라진다(꼬리 정리가 아니라 박을 뒤집은 것)
        // 규칙이 걸리지 않는 맵은 한 번만 짠다. 검사 2026-12-07.
        private static double swRestUntil = -1, bkUntil = -1; private static int edgeKeepAt = -1; private static double edgeKeepMode = 1, edgeKeepS = 1; public static bool OptSameSplit = true; public static bool OptTriHalf = true, OptSwRestKeep = true, OptUnit12 = true; public static double BeatAutoOddFit = 0.2; public static double EdgeWhole = 0.02; public static bool OptClusterFix = true, EdgeNoBeat = true; public static bool OptPairJoin = true, OptGraceKeep = true; public static int GraceLook = 5; public static double LockMargin = 0.05; public static bool OptLockProbe = true; public static int LockProbeMin = 24; private static bool guardProbe; public static bool OptEdgeKeep = true, EdgeSlow = false, EdgeBeatOnly = false; public static double EdgeTol = 1.05; public static bool OptNewGuard = true; public static int GuardFlip = 32, GuardRounds = 3; public static int GuardVetoCount;
        private static HashSet<int> guardSkip;      // 새 규칙을 쓰지 않을 타격 번호
        private static bool guardAllOff;            // 기준 판: 새 규칙을 전부 뺌
        private static List<int[]> guardOut;        // 이번 판에서 새 규칙이 걸린 자리 {타격 번호, 종류(0 = 박자 유지, 1 = 꼬리 옮기기)}
        private static int RoughAt(int[] slot, bool[] main, List<Note> notes, int a, int b)
        {
            int bad = 0;
            for (int q = Math.Max(1, a); q <= b && q < notes.Count; q++)
            {
                double g = notes[q].t - notes[q - 1].t;
                bool newRow = slot[q] != slot[q - 1] || main[q] != main[q - 1];
                if (newRow && main[q] == main[q - 1] && g < 0.090) bad++;
                if (main[q] != main[q - 1] && g < 0.012) bad++;
            }
            return bad;
        }
        public static Schedule Build(List<Note> notes, Settings s, double pitch, StringBuilder plan)
        {
            guardSkip = null; guardAllOff = false; GuardVetoCount = 0;
            try
            {
                int planLen = plan != null ? plan.Length : 0, statLen = StatLog != null ? StatLog.Count : 0, repLen = BeatReport != null ? BeatReport.Count : 0;
                var sch = BuildFull(notes, s, pitch, plan);
                var sites = guardOut;
                if (!OptNewGuard || sites == null || sites.Count == 0) return sch;
                int N = notes.Count;
                // 지금 판(새 규칙 포함)을 통째로 보관한다: 되돌릴 자리가 없으면 이것을 그대로 쓴다.
                var keepNotes = new Note[N];
                for (int q = 0; q < N; q++) { var n = notes[q]; keepNotes[q] = new Note { t = n.t, hold = n.hold, release = n.release, tile = n.tile, beat = n.beat, dir = n.dir, pause = n.pause, slot = n.slot, mainHand = n.mainHand, vk = n.vk, down = n.down, up = n.up }; }
                string keepPlan = plan != null ? plan.ToString(planLen, plan.Length - planLen) : null;
                var keepStat = StatLog != null ? StatLog.GetRange(statLen, StatLog.Count - statLen) : null;
                var keepRep = BeatReport != null ? BeatReport.GetRange(repLen, BeatReport.Count - repLen) : null;
                var keepFound = new List<string>(BeatAutoFound); int keepTup = TupRetryCount; var keepSch = sch;
                Action trim = () =>
                {
                    if (plan != null) plan.Length = planLen;
                    if (StatLog != null && StatLog.Count > statLen) StatLog.RemoveRange(statLen, StatLog.Count - statLen);
                    if (BeatReport != null && BeatReport.Count > repLen) BeatReport.RemoveRange(repLen, BeatReport.Count - repLen);
                };
                // 기준 판: 새 규칙 없이
                trim(); guardAllOff = true; BuildFull(notes, s, pitch, plan); guardAllOff = false;
                var slotR = new int[N]; var mainR = new bool[N];
                for (int q = 0; q < N; q++) { slotR[q] = notes[q].slot; mainR[q] = notes[q].mainHand; }
                var foundR = new HashSet<string>(BeatAutoFound);
                var slotA = new int[N]; var mainA = new bool[N];
                for (int q = 0; q < N; q++) { slotA[q] = keepNotes[q].slot; mainA[q] = keepNotes[q].mainHand; }
                var foundA = keepFound; bool current = false;   // current: notes 에 든 것이 견주는 판(A)인가
                var veto = new HashSet<int>();
                for (int round = 0; round < GuardRounds; round++)
                {
                    var add = new List<int>();
                    // ① 박 고정 구간이 기준 판과 다른 곳: 그 구간의 나쁜 자리가 기준 판보다 많을 때만 구간 안의 자리를 되돌린다.
                    //    꼬리 옮기기만 걸린 구간은 같거나 적으면 새 규칙 쪽을 그대로 두고(SNS my beloved 3352~3639: 꼬리 옮기기로 3478·3586 이 풀리는 대신 박 고정이 빠짐, 나쁜 자리 수는 같음),
                    //    그 구간 안의 차이는 ②·③에서 다시 따지지 않는다.
                    var diff = new List<int[]>();
                    var setA = new HashSet<string>(foundA);
                    foreach (string f in foundA) if (!foundR.Contains(f)) { var d = ParseLockRange(f); if (d != null) diff.Add(d); }
                    foreach (string f in foundR) if (!setA.Contains(f)) { var d = ParseLockRange(f); if (d != null) diff.Add(d); }
                    diff.Sort((x, y) => x[0].CompareTo(y[0]));
                    var spans = new List<int[]>();   // {첫 타격, 끝 타격, 기준 판보다 나쁜가}
                    for (int k = 0; k < diff.Count; k++)
                    {
                        int ta = diff[k][0], tb2 = diff[k][1];
                        while (k + 1 < diff.Count && diff[k + 1][0] <= tb2) { k++; if (diff[k][1] > tb2) tb2 = diff[k][1]; }
                        int ia = 0; while (ia < N && notes[ia].tile < ta) ia++;
                        int ib = ia; while (ib + 1 < N && notes[ib + 1].tile <= tb2) ib++;
                        if (ia >= N) continue;
                        int a0 = Math.Max(1, ia - 8), b0 = Math.Min(N - 1, ib + 16);
                        bool worse = RoughAt(slotA, mainA, notes, a0, b0) > RoughAt(slotR, mainR, notes, a0, b0);
                        // 박자 유지가 걸린 구간은 나쁜 자리 수와 상관없이 되돌린다: 박 고정 자동 판정은 걸음 단계의 칸이 박과 어긋났다 맞았다 하는 횟수를 보는데,
                        // 박자 유지가 그 흔적을 지워 판정 자체를 못 하게 만든 것이다(Cursed Metamorph 1835~2009: 나쁜 자리 수는 같아도 박 고정이 풀림).
                        foreach (var st in sites) if (st[1] == 0 && st[0] >= a0 - 8 && st[0] <= b0) worse = true;
                        spans.Add(new[] { a0, b0, worse ? 1 : 0 });
                        if (!worse) continue;
                        bool any = false; int prevSite = -1;
                        foreach (var st in sites)
                        {
                            if (veto.Contains(st[0])) continue;
                            if (st[0] >= a0 - 8 && st[0] <= b0) { add.Add(st[0]); any = true; }
                            else if (st[0] < a0 && st[0] > prevSite) prevSite = st[0];
                        }
                        if (!any && prevSite >= 0) add.Add(prevSite);   // 구간 안에 걸린 자리가 없으면 바로 앞의 자리
                    }
                    // ③ 꼬리 옮기기: 그 자리부터 손이 달라진 타격 수(8타 넘게 같아지면 끝)가 GuardFlip 을 넘으면 되돌린다.
                    foreach (var st in sites)
                    {
                        if (st[1] != 1 || veto.Contains(st[0]) || add.Contains(st[0])) continue;
                        bool inSpan = false; foreach (var sp in spans) if (st[0] >= sp[0] && st[0] <= sp[1]) inSpan = true;
                        if (inSpan) continue;
                        int same = 0, nd = 0;
                        for (int q = st[0]; q < N && q < st[0] + 1024; q++) { if (mainA[q] != mainR[q]) { same = 0; nd++; } else if (++same > 8) break; }
                        if (nd >= GuardFlip) add.Add(st[0]);
                    }
                    // ② 손이 달라진 구간마다(8타 넘게 같아지면 끝) 나쁜 자리 수를 견준다. 기준 판보다 많으면 그 구간 앞에서 가장 가까운 자리를 되돌린다
                    //    (박 엔진을 거쳐 멀리 떨어진 구간이 뒤집히는 경우도 있어서, 자리 근처만 보지 않고 달라진 구간을 전부 본다).
                    for (int q = 0; q < N; )
                    {
                        if (mainA[q] == mainR[q]) { q++; continue; }
                        int ra = q, re = q, same = 0;
                        for (q = ra + 1; q < N; q++) { if (mainA[q] != mainR[q]) { re = q; same = 0; } else if (++same > 8) break; }
                        bool inSpan = false; foreach (var sp in spans) if (ra <= sp[1] && re >= sp[0]) inSpan = true;
                        if (inSpan) continue;
                        int a0 = Math.Max(1, ra - 8), b0 = Math.Min(N - 1, re + 8);
                        if (RoughAt(slotA, mainA, notes, a0, b0) <= RoughAt(slotR, mainR, notes, a0, b0)) continue;
                        int best = -1, next = -1;
                        foreach (var st in sites)
                        {
                            if (veto.Contains(st[0]) || add.Contains(st[0])) continue;
                            if (st[0] <= re) { if (st[0] > best) best = st[0]; } else if (next < 0 || st[0] < next) next = st[0];
                        }
                        if (best < 0) best = next;
                        if (best >= 0) add.Add(best);
                    }
                    if (add.Count == 0) break;
                    foreach (int x in add) veto.Add(x);
                    trim(); guardSkip = veto; sch = BuildFull(notes, s, pitch, plan); current = true;
                    if (StatLog != null) foreach (int x in add) StatLog.Add(notes[x].tile + " guardveto");
                    sites = guardOut ?? new List<int[]>();
                    for (int q = 0; q < N; q++) { slotA[q] = notes[q].slot; mainA[q] = notes[q].mainHand; }
                    foundA = new List<string>(BeatAutoFound);
                }
                GuardVetoCount = veto.Count;
                if (!current)
                {
                    // 되돌릴 자리가 없다: 보관해 둔 판을 되살린다.
                    trim();
                    for (int q = 0; q < N; q++) { var n = notes[q]; var k = keepNotes[q]; n.t = k.t; n.hold = k.hold; n.release = k.release; n.slot = k.slot; n.mainHand = k.mainHand; n.vk = k.vk; n.down = k.down; n.up = k.up; }
                    if (plan != null) plan.Append(keepPlan);
                    if (StatLog != null) StatLog.AddRange(keepStat);
                    if (BeatReport != null) BeatReport.AddRange(keepRep);
                    BeatAutoFound = keepFound; TupRetryCount = keepTup; sch = keepSch;
                }
                return sch;
            }
            finally { guardSkip = null; guardAllOff = false; guardOut = null; }
        }
        private static int[] ParseLockRange(string f)
        {
            // "a-b:박"
            int c = f.IndexOf(':'); string r = c >= 0 ? f.Substring(0, c) : f; int d = r.IndexOf('-', 1);
            int a, b; if (d < 0 || !int.TryParse(r.Substring(0, d), out a) || !int.TryParse(r.Substring(d + 1), out b)) return null;
            return new[] { a, b };
        }

        /// <summary>
        /// 타법을 짠다. 1+2 로 칠 셋잇단 가운데 "머리 = 주손"을 만들 수 없는 것(바로 앞 칸이 주손이고 90ms 안에 붙어 있음)이 나오면
        /// 그 셋잇단만 표시를 빼고 처음부터 다시 짠다(최대 2번): 그 자리는 예전처럼 한 묶음씩 번갈아 치고, 뒤쪽 손도 예전 그대로다.
        /// 손은 다 짠 뒤에야 알 수 있어서 이렇게 두 번 돈다. 검사 2026-12-07.
        /// </summary>
        private static Schedule BuildFull(List<Note> notes, Settings s, double pitch, StringBuilder plan)
        {
            // 앞 판이 중간에 예외로 끝났더라도 그 판의 박 고정 시도 구간·후보(다른 맵의 타일 번호)가 이번 판에 섞이지 않게 먼저 비운다.
            beatForce = null; beatCandOut = null;
            tupSkipIdx = null; tupShiftIdx = null; TupRetryCount = 0; Schedule sch = null;
            try
            {
            int planLen = plan != null ? plan.Length : 0, statLen = StatLog != null ? StatLog.Count : 0, repLen = BeatReport != null ? BeatReport.Count : 0;
            // 개박 구간은 손속에 10% 여유를 두고 찾는다(사용자 2026-12-07): 2키 기준을 10% 낮춘 판을 먼저 한 번 짜서 거기서 박 고정된 구간을 적어 둔다.
            // 박이 한계와 겹치는 곡(One One (low detail): 120ms 박, 기준 1000 의 한계 60ms)은 제 기준에서는 칸이 한계에 걸쳐 개박이 안 잡힌다.
            List<int[]> probeLocks = null;
            if (OptLockProbe && LockMargin > 0 && OptBeatAuto && OptBeatAutoApply && !guardProbe)
            {
                float keepBase = s.baseMaxBpm; var keepStat = StatLog; var keepRep = BeatReport;
                try
                {
                    guardProbe = true; StatLog = null; BeatReport = null; s.baseMaxBpm = (float)(keepBase / (1 + LockMargin));
                    tupBlockedOut = new List<int>(); tupShiftOut = new List<int>();
                    BuildCore(notes, s, pitch, null);
                    probeLocks = new List<int[]>(); foreach (string f in BeatAutoFound) { var d = ParseLockRange(f); if (d != null) probeLocks.Add(d); }
                }
                finally { s.baseMaxBpm = keepBase; StatLog = keepStat; BeatReport = keepRep; guardProbe = false; beatForce = null; beatCandOut = null; tupSkipIdx = null; tupShiftIdx = null; TupRetryCount = 0; }
            }
            for (int pass = 0; ; pass++)
            {
                tupBlockedOut = new List<int>(); tupShiftOut = new List<int>();
                sch = BuildCore(notes, s, pitch, plan);
                if (!OptTupRetry || pass >= 2 || !TupRetryMore()) break;
                if (plan != null) plan.Length = planLen;
                if (StatLog != null && StatLog.Count > statLen) StatLog.RemoveRange(statLen, StatLog.Count - statLen);
                if (BeatReport != null && BeatReport.Count > repLen) BeatReport.RemoveRange(repLen, BeatReport.Count - repLen);
                TupRetryCount++;
            }
            // 무규칙 개박 후보: 박 고정으로 다시 짜 보고 나아진 구간만 남긴다.
            var cands = beatCandOut; beatCandOut = null;
            List<int[]> lastForce = null;   // 지금 sch 를 만든 판의 박 고정 강제 목록(여유 판 시도를 되돌릴 때 똑같이 다시 짜려고 적어 둔다)
            if (OptBeatAuto2 && cands != null && cands.Count > 0)
            {
                var baseBad = new int[cands.Count]; for (int k = 0; k < cands.Count; k++) baseBad[k] = RoughCount(notes, cands[k][0], cands[k][1]);
                if (Environment.GetEnvironmentVariable("BAUTO") != null) for (int k = 0; k < cands.Count; k++) Console.Error.WriteLine("BCAND " + cands[k][0] + "~" + cands[k][1] + " bad=" + baseBad[k]);
                var skipBase = tupSkipIdx == null ? null : new HashSet<int>(tupSkipIdx);
                var shiftBase = tupShiftIdx == null ? null : new HashSet<int>(tupShiftIdx);
                Action redo = () =>
                {
                    if (plan != null) plan.Length = planLen;
                    if (StatLog != null && StatLog.Count > statLen) StatLog.RemoveRange(statLen, StatLog.Count - statLen);
                    if (BeatReport != null && BeatReport.Count > repLen) BeatReport.RemoveRange(repLen, BeatReport.Count - repLen);
                    // 박 고정으로 손이 바뀌면 머리를 주손으로 못 맞추는 셋잇단이 새로 생길 수 있다: 기준 판과 똑같이 그 셋잇단만 빼고 다시 짠다.
                    // 시도 판에서 뺀 셋잇단이 되돌린 판에 남지 않게, 판마다 기준 판의 목록에서 시작한다.
                    tupSkipIdx = skipBase == null ? null : new HashSet<int>(skipBase);
                    tupShiftIdx = shiftBase == null ? null : new HashSet<int>(shiftBase);
                    for (int pass = 0; ; pass++)
                    {
                        tupBlockedOut = new List<int>(); tupShiftOut = new List<int>(); sch = BuildCore(notes, s, pitch, plan);
                        if (!OptAuto2TupRetry || !OptTupRetry || pass >= 2 || !TupRetryMore()) break;
                        if (plan != null) plan.Length = planLen;
                        if (StatLog != null && StatLog.Count > statLen) StatLog.RemoveRange(statLen, StatLog.Count - statLen);
                        if (BeatReport != null && BeatReport.Count > repLen) BeatReport.RemoveRange(repLen, BeatReport.Count - repLen);
                    }
                };
                // 나쁜 자리가 2곳 이상인 후보만 짜 보고, 절반 이하로 줄어든 구간만 남긴다. 맵 전체의 나쁜 자리가 늘면 전부 되돌린다.
                int allBase = RoughCount(notes, int.MinValue, int.MaxValue);
                var tryL = new List<int[]>(); var tryBase = new List<int>();
                for (int k = 0; k < cands.Count; k++) if (baseBad[k] >= 2) { tryL.Add(cands[k]); tryBase.Add(baseBad[k]); }
                if (tryL.Count > 0)
                {
                    beatForce = tryL; redo(); lastForce = tryL;
                    var keep = new List<int[]>();
                    for (int k = 0; k < tryL.Count; k++)
                    {
                        int nb = RoughCount(notes, tryL[k][0], tryL[k][1]);
                        if (Environment.GetEnvironmentVariable("BAUTO") != null) Console.Error.WriteLine("BAUTO2 " + tryL[k][0] + "~" + tryL[k][1] + " 나쁜 자리 " + tryBase[k] + " -> " + nb);
                        if (2 * nb <= tryBase[k]) keep.Add(tryL[k]);
                    }
                    if (keep.Count != tryL.Count) { beatForce = keep; redo(); lastForce = keep; }
                    if (keep.Count > 0 && RoughCount(notes, int.MinValue, int.MaxValue) > allBase)
                    {
                        if (Environment.GetEnvironmentVariable("BAUTO") != null) Console.Error.WriteLine("BAUTO2 전체가 나빠져 되돌림");
                        beatForce = new List<int[]>(); redo(); lastForce = beatForce;
                    }
                }
                beatForce = null; beatCandOut = null;
            }
            // 여유 판에서만 박 고정된 구간: 제 기준 판에 없으면 박 고정으로 짜 보고, 그 구간과 맵 전체의 나쁜 자리가 늘지 않을 때만 남긴다.
            if (probeLocks != null && probeLocks.Count > 0)
            {
                var have = new List<int[]>(); foreach (string f in BeatAutoFound) { var d = ParseLockRange(f); if (d != null) have.Add(d); }
                var extra = new List<int[]>();
                foreach (var pl in probeLocks)
                {
                    int cov = 0; foreach (var h in have) cov += Math.Max(0, Math.Min(pl[1], h[1]) - Math.Max(pl[0], h[0]) + 1);
                    if (pl[1] - pl[0] + 1 - cov >= LockProbeMin) extra.Add(pl);   // 제 기준 판이 못 덮은 부분이 24타일 이상(통째로 없거나 중간에서 끊김)
                }
                if (extra.Count > 0)
                {
                    int allBase2 = RoughCount(notes, int.MinValue, int.MaxValue); var exBase = new int[extra.Count];
                    for (int k = 0; k < extra.Count; k++) exBase[k] = RoughCount(notes, extra[k][0] - 8, extra[k][1] + 8);   // 구간 들어가고 나오는 자리(앞뒤 8타일)까지 본다
                    Func<List<int[]>, Schedule> run = fl =>
                    {
                        if (plan != null) plan.Length = planLen;
                        if (StatLog != null && StatLog.Count > statLen) StatLog.RemoveRange(statLen, StatLog.Count - statLen);
                        if (BeatReport != null && BeatReport.Count > repLen) BeatReport.RemoveRange(repLen, BeatReport.Count - repLen);
                        var fl2 = new List<int[]>(have); fl2.RemoveAll(h => fl.Exists(x => x[0] <= h[0] && x[1] >= h[1])); fl2.AddRange(fl); beatForce = fl2;   // 남기는 여유 판 구간에 통째로 들어가는 것만 그 구간으로 대신한다(버린 구간 때문에 원래 박 고정이 사라지지 않게)
                        tupBlockedOut = new List<int>(); tupShiftOut = new List<int>(); return BuildCore(notes, s, pitch, plan);
                    };
                    sch = run(extra);
                    var keep2 = new List<int[]>();
                    for (int k = 0; k < extra.Count; k++)
                    {
                        int nb = RoughCount(notes, extra[k][0] - 8, extra[k][1] + 8);
                        if (Environment.GetEnvironmentVariable("BAUTO") != null) Console.Error.WriteLine("BPROBE " + extra[k][0] + "~" + extra[k][1] + " 나쁜 자리 " + exBase[k] + " -> " + nb);
                        if (nb <= exBase[k]) keep2.Add(extra[k]);
                    }
                    // 되돌릴 때는 시도 전 판을 똑같이 다시 짠다(강제 목록·셋잇단 목록 그대로): 버린 시도의 흔적이 남지 않는다.
                    Func<Schedule> undo = () =>
                    {
                        if (plan != null) plan.Length = planLen;
                        if (StatLog != null && StatLog.Count > statLen) StatLog.RemoveRange(statLen, StatLog.Count - statLen);
                        if (BeatReport != null && BeatReport.Count > repLen) BeatReport.RemoveRange(repLen, BeatReport.Count - repLen);
                        beatForce = lastForce; tupBlockedOut = new List<int>(); tupShiftOut = new List<int>(); return BuildCore(notes, s, pitch, plan);
                    };
                    bool undone = false;
                    if (keep2.Count == 0) { sch = undo(); undone = true; }
                    else if (keep2.Count != extra.Count) sch = run(keep2);
                    if (!undone && RoughCount(notes, int.MinValue, int.MaxValue) > allBase2) { if (Environment.GetEnvironmentVariable("BAUTO") != null) Console.Error.WriteLine("BPROBE 전체가 나빠져 되돌림"); sch = undo(); }
                    beatForce = null; beatCandOut = null;
                }
            }
            return sch;
            }
            finally { beatForce = null; beatCandOut = null; tupSkipIdx = null; tupBlockedOut = null; tupShiftIdx = null; tupShiftOut = null; }
        }

        // 이번 판에서 새로 알게 된 "다시 짜야 하는 셋잇단"을 목록에 더한다. 새로 더한 것이 있으면 true(한 번 더 짠다).
        private static bool TupRetryMore()
        {
            bool more = false;
            if (OptTupHeadAlt && tupBlockedOut != null && tupBlockedOut.Count > 0)
            { if (tupSkipIdx == null) tupSkipIdx = new HashSet<int>(); foreach (int h in tupBlockedOut) if (tupSkipIdx.Add(h)) more = true; }
            if (OptTriPickup && tupShiftOut != null && tupShiftOut.Count > 0)
            { if (tupShiftIdx == null) tupShiftIdx = new HashSet<int>(); foreach (int h in tupShiftOut) if (tupShiftIdx.Add(h)) more = true; }
            return more;
        }

        private static Schedule BuildCore(List<Note> notes, Settings s, double pitch, StringBuilder plan)
        {
            guardOut = new List<int[]>();
            var rightH = new Hand(s.rightFingers, s.rightAdd, s.rightSeq7, s.rightSeq8);
            var leftH = new Hand(s.leftFingers, s.leftThumbs, s.left14, s.left16);
            if (leftH.all.Count == 0) leftH = rightH;
            if (rightH.all.Count == 0) rightH = leftH;
            var mainH = s.rightMain ? rightH : leftH; var subH = s.rightMain ? leftH : rightH;
            var mainKeys = mainH.all;
            var subKeys = subH.all;
            var sch = new Schedule { pitch = pitch, notes = notes.Count };
            StatSub = StatBlocked = StatSwitch = 0;
            int N = notes.Count;
            if (mainKeys.Count == 0 || N == 0) { sch.ev = new Ev[0]; return sch; }
            var all = new List<ushort>(mainKeys);
            foreach (var k in subKeys) if (!all.Contains(k)) all.Add(k);

            double sMin = 60.0 / Math.Max(120.0, s.baseMaxBpm); edgeKeepAt = -1; swRestUntil = -1;
            sOne = s.oneKeyBpm > 0 ? Math.Max(60.0 / s.oneKeyBpm, Math.Max(sMin, s.minRepeatMs / 1000.0 + 0.01)) : double.MaxValue;
            double minRepeat = s.minRepeatMs / 1000.0 - RepEps;   // 정확히 재입력 한계와 같은 간격(부동소수 오차)은 허용
            // 순간 손속 천장: 잠깐은 2키 한계보다 빠르게 손을 바꿔도 되는 칸 길이 하한. 꺼져 있으면(0 또는 2키 한계 이하) 2키 한계와 같다.
            double sBurst = s.burstBpm > Math.Max(120.0, s.baseMaxBpm) * 1.001 ? 60.0 / s.burstBpm : sMin;
            bool burstOn = sBurst < sMin * 0.999;
            double burstRep = s.minRepeatMs / 1000.0 * (sBurst / sMin) - RepEps;   // 같은 키를 잠깐 다시 누를 때의 최소 간격(천장과 같은 비율로 줄인 값)

            // 1) 동타 묶기: 25ms 안에 붙은 타격이 "짧게 몰려 있고 그 뒤가 비어 있을 때"만 한 덩어리로 본다.
            //    같은 간격으로 계속 이어지는 빠른 연타(8키·16키)는 동타가 아니라 낱개 타격이다.
            var grp = new List<double>();
            var gOf = new int[N];
            var pkRun = new bool[N];   // 박 앞의 꾸밈음 악구(정박 간격이 고르고 꾸밈음 쌍이 두 번 이상) 안의 타격
            for (int i = 0; i < N;)
            {
                int e = i; double maxIn = 0;
                // 동타 = 30도 이하로 붙은 타일. 박 길이를 알면 각도로도 거른다(60도 연타가 빠르다고 동타가 되지 않게).
                // 채보로 정확히 30도 이하인 타일은 25ms 를 조금 넘어도(Chord30Max 까지) 동타로 본다: 394BPM 의 30도 = 25.4ms 플램이 0.4ms 차이로 낱개가 되면
                // 간격이 25·127·152ms 로 섞여 보여 칸 길이가 타격마다 바뀐다.
                while (e + 1 < N && e - i < 7
                       && (notes[e + 1].t - notes[e].t < 0.025 || (OptChord30 && notes[e + 1].beat > 0 && notes[e + 1].t - notes[e].t < Chord30Max && notes[e + 1].t - notes[e].t <= notes[e + 1].beat / 6 * 1.02))
                       && (notes[e + 1].beat <= 0 || notes[e + 1].t - notes[e].t <= notes[e + 1].beat / 3 * 1.1))
                { maxIn = Math.Max(maxIn, notes[e + 1].t - notes[e].t); e++; }
                double after = e + 1 < N ? notes[e + 1].t - notes[e].t : 10.0;
                double before = i > 0 ? notes[i].t - notes[i - 1].t : 10.0;
                // 앞뒤가 모두 비어 있어야 동타다. 연타의 끝자락(앞은 같은 간격, 뒤만 빔)은 동타가 아니다.
                // 4개 넘는 뭉치는 30도 이하일 때만 동타로 본다(빠른 60도 연타와 구분).
                bool wide = e - i >= 3 && notes[e].beat > 0 && maxIn > notes[e].beat / 6 * 1.1;
                // 뭉치가 길게 이어지면(4타 이상이고 처음부터 끝까지가 2키 기준 칸의 RollSpan 배 이상) 한꺼번에 누르는 동타가 아니라 굴리는 연타(드르륵)다:
                // 박 표기가 느려(반 박자 표기) 각도로는 30도 이하로 보여도, 그만큼 길면 양손이 나눠 친다(사용자 2026-12-04: "8동타로 오해함, 3 3 2 로").
                if (OptRollSpan && e - i >= 3 && maxIn >= RollGap && notes[e].t - notes[i].t >= RollSpan * sMin * 0.999) wide = true;   // 간격이 RollGap(20ms) 미만으로 더 촘촘하면 그대로 동타
                bool chord = e > i && !wide && after >= 1.9 * maxIn && after >= 0.012 && before >= 1.9 * maxIn;
                if (OptChordMin && !chord && e > i)
                {
                    // 아주 바짝 붙은 쌍(약 6ms 이하)이 그 2배쯤 되는 간격으로 계속 이어지면(예: 4.7ms 쌍이 9.4ms 간격으로 8번)
                    // 전체가 25ms 안에 붙어 있어 위에서는 낱개 연타로 보인다. 이때는 앞뒤가 비는 가장 작은 묶음을 동타로 끊는다.
                    int e1 = i; double m1 = 0;
                    while (e1 < e)
                    {
                        m1 = Math.Max(m1, notes[e1 + 1].t - notes[e1].t); e1++;
                        if (m1 > TightChord) break;
                        double af = e1 + 1 < N ? notes[e1 + 1].t - notes[e1].t : 10.0;
                        // 쌍이 한 번만 나온 것은 건드리지 않는다: 바로 뒤나 바로 앞에도 바짝 붙은 쌍이 있어야 한다.
                        bool nextTight = e1 + 2 < N && notes[e1 + 2].t - notes[e1 + 1].t <= TightChord;
                        bool prevTight = i >= 2 && before < 0.025 && notes[i - 1].t - notes[i - 2].t <= TightChord;
                        if (af >= 1.9 * m1 && af >= 0.008 && before >= 1.9 * m1 && (nextTight || prevTight)) { chord = true; e = e1; break; }
                    }
                }
                if (chord) { grp.Add(notes[i].t); for (int k = i; k <= e; k++) gOf[k] = grp.Count - 1; i = e + 1; }
                else { grp.Add(notes[i].t); gOf[i] = grp.Count - 1; i++; }
            }

            // 2) 타격을 칸에 넣기. 칸 길이(손속)는 가장 흔한 간격을 2배씩 늘려 한계 안으로 맞춘 값이다.
            //    → 간격이 반으로 줄 때마다 2키 → 4키 → 8키 → 16키. 셋잇단 때문에 손속을 바꾸지는 않는다.
            gBeat = new double[grp.Count];
            for (int i = N - 1; i >= 0; i--) gBeat[gOf[i]] = notes[i].beat;
            gSpan = new double[grp.Count];   // 동타 묶음의 퍼짐(첫 타격 ~ 마지막 타격)
            gCnt = new int[grp.Count];
            for (int i = 0; i < N; i++) { gSpan[gOf[i]] = notes[i].t - grp[gOf[i]]; gCnt[gOf[i]]++; }
            var segS = new double[N];
            var relBreak = new bool[N];    // 앞 칸의 끝으로 옮겨 붙인 낱개: 뗄 때는 앞 굴림과 따로 친 타격으로 다룬다
            var backFrom = new int[N]; var backN = new int[N]; for (int q = 0; q < N; q++) backFrom[q] = -1; int lastSwAt = -1; double lastSwFrom = 0; bool lastSwOn = false; int tri3Until = -1, stayUntil = -1; var capDebt = new bool[N];
            var mainStart = new bool[N];   // 느린 구간 뒤 빠른 구간의 첫 타격이라 주손으로 옮겨 둔 자리
            var segX = new double[N];   // 그 자리에서 앞의 타격으로 다시 잰 칸 길이(유지 중인 칸 길이는 실제 박과 6%까지 다를 수 있다). 박자 격자용
            var gSize = new int[grp.Count];
            gSz = gSize; gTile = new int[grp.Count];
            for (int i = N - 1; i >= 0; i--) gTile[gOf[i]] = notes[i].tile;
            triForce = ParseTriRanges(TriRanges, null);
            for (int i = 0; i < N; i++) gSize[gOf[i]]++;
            int handCap = Math.Max(1, Math.Max(mainH.Seq(99).Count, subH.Seq(99).Count));   // 한 손이 한 칸에 칠 수 있는 키 수
            // 홀수 잇단(오각형·칠각형처럼 한 박에 5타·7타가 고르게 들어가는 묶음): 칸 하나에 2.5개·3.5개씩이라 그냥 두면
            // 2·2·1처럼 갈린다. 묶음 하나를 두 칸으로 보고 2+3, 3+4로 나눈다. tup[i] = 묶음의 첫 타격이면 그 타격 수(5·7).
            var tup = new int[N]; var tupPick = new bool[N];   // tupPick: 첫 타격이 끼움음일 수 있는 셋잇단 줄의 첫 타격
            var tupHd = new int[N]; var tupHf = new double[N]; rollLand = -1; rollNext.Clear(); rollSplit.Clear(); tupSkipG = new bool[grp.Count]; var tupSetS = new bool[N];   // 셋잇단 1+2 묶음: 앞 칸에 들어가는 타격 수(머리), 칸 길이(0 = 타격 수의 절반·간격에서 계산)
            // 느린 셋잇단이 동타(플램)로만 이어지는 경우: 동타 하나를 타격 하나처럼 보고 같은 규칙을 쓴다(머리 동타 = 앞 칸, 뒤 동타 둘 = 다음 칸).
            // 사용자 지정(2026-12-06: "셋잇단에서 동타만 있는 거도 3키 기반으로").
            if (OptTriSlow && OptTriBeat && OptTuplet)
            {
                int G = grp.Count; var gFirst = new int[G]; for (int q = N - 1; q >= 0; q--) gFirst[gOf[q]] = q;
                for (int u = 1; u + 6 < G; u++)
                {
                    // 동타 크기는 섞여 있어도 된다(셋잇단 머리만 동타인 것 등: 사용자 2026-12-06 "동타가 3단위인데 왜 2키"). 3타 동타가 이어지면 뒷손이 6키(오3 왼6, 사용자 결정).
                    double D = grp[u + 1] - grp[u];
                    if (!(D >= sMin * 0.999 && D < sOne * 0.999 && D < TriSlowMax * sMin)) continue;
                    if (Math.Abs(Math.Log((grp[u] - grp[u - 1]) / D)) < 0.04) continue;          // 같은 간격이 시작되는 자리만
                    int k = 1; while (u + k + 1 < G && Math.Abs(Math.Log((grp[u + k + 1] - grp[u + k]) / D)) < 0.04) k++;
                    double bt = notes[gFirst[u + 1]].beat;
                    // 동타 9개(셋잇단 셋 = 홀수 묶음)도 같다: 사용자 지정(2026-12-07, Cursed Metamorph 462~: "2동타 9개인데 3키처리").
                    bool ok = (k == 6 * TriSlowRuns || (OptTri9Chord && k == 9)) && bt > 0 && !Pow2x(D / bt, TriBeatTol) && Pow2x(3 * D / bt, TriBeatTol) && TriForceAt(u) != 4;
                    bool anyChord = false;
                    for (int q = 0; ok && q < k; q++) if (gSize[u + q] > 1) anyChord = true;       // 낱개뿐인 줄은 아래(타격 단위)에서 본다
                    for (int q = 0; ok && q + 2 < k; q += 3) if (gSize[u + q] > handCap || gSize[u + q + 1] + gSize[u + q + 2] > handCap) ok = false;
                    if (!anyChord) ok = false;
                    // 크기가 섞였으면: 동타는 셋잇단 머리 자리(3단위)에만 있고, 줄의 첫 머리가 동타이며, 머리 자리 동타가 둘 이상(줄 바로 다음 머리 포함)일 때만.
                    // 모두 같은 크기의 동타로 된 줄은 그대로 인정한다.
                    if (ok)
                    {
                        bool uniform = true; for (int q = 1; q < k; q++) if (gSize[u + q] != gSize[u]) uniform = false;
                        // 셋잇단마다 크기가 같으면(낱개 셋 다음에 2타 동타 셋처럼 셋잇단 단위로만 바뀜) 섞인 줄이 아니다: 셋잇단마다 머리 = 앞손, 뒤 둘 = 뒷손
                        // (One One 757~766: 낱개 셋 + 꾸밈음 셋 → 오1 왼2 오2 왼4. 사용자 지정 2026-12-07 "760 오2왼4").
                        bool perTri = OptTriPerUniform && !uniform && k % 3 == 0;
                        for (int q = 0; perTri && q + 2 < k; q += 3) if (gSize[u + q + 1] != gSize[u + q] || gSize[u + q + 2] != gSize[u + q]) perTri = false;
                        if (perTri && StatLog != null) StatLog.Add(notes[gFirst[u]].tile + " tup pertri");
                        if (!uniform && !perTri)
                        {
                            int heads = 0;
                            for (int q = 0; q <= k && u + q < G; q++) { if (q % 3 != 0) { if (q < k && gSize[u + q] != 1) ok = false; } else if (gSize[u + q] > 1) heads++; }
                            if (gSize[u] < 2 || heads < 2) ok = false;
                        }
                    }
                    for (int q = 1; ok && q <= k; q++) { double b2 = notes[gFirst[u + q]].beat; if (!(b2 > 0) || !Pow2x(b2 / bt, 0.01)) ok = false; }
                    if (ok)
                    {
                        for (int f3 = 0; f3 < k / 3; f3++) { int hg = u + 3 * f3, hi = gFirst[hg]; tup[hi] = gSize[hg] + gSize[hg + 1] + gSize[hg + 2]; tupHd[hi] = gSize[hg]; tupHf[hi] = 1.5 * D; }
                        if (StatLog != null) StatLog.Add(notes[gFirst[u]].tile + " tup6 chord");
                    }
                    // 낱개 셋잇단 줄의 머리 자리에 꾸밈음(동타)이 낀 긴 줄(12개·18개…): 꾸밈음에서 타격 단위의 줄이 끊겨 앞 6개만 1+2 로 치고
                    // 나머지는 한 타씩 번갈아 치게 된다(3키 → 2키). 동타가 머리 자리(3단위)에만 있으면 줄 전체를 1+2 로 친다(One One 630~643, 637 꾸밈음).
                    if (!ok && OptTriFlamRun && k >= 9 && k % 3 == 0 && k <= 36 && bt > 0 && !Pow2x(D / bt, TriBeatTol) && Pow2x(3 * D / bt, TriBeatTol) && TriForceAt(u) != 4)
                    {
                        bool okF = true; int headsF = 0;
                        for (int q = 0; okF && q < k; q++) { if (q % 3 != 0) { if (gSize[u + q] != 1) okF = false; } else { if (gSize[u + q] > 1) headsF++; if (gSize[u + q] > handCap) okF = false; } }
                        for (int q = 1; okF && q <= k; q++) { double b2 = notes[gFirst[u + q]].beat; if (!(b2 > 0) || !Pow2x(b2 / bt, 0.01)) okF = false; }
                        if (okF && headsF >= 1)
                        {
                            for (int f3 = 0; f3 < k / 3; f3++) { int hg = u + 3 * f3, hi = gFirst[hg]; tup[hi] = gSize[hg] + 2; tupHd[hi] = gSize[hg]; tupHf[hi] = 1.5 * D; }
                            if (StatLog != null) StatLog.Add(notes[gFirst[u]].tile + " tupflam run");
                        }
                    }
                    // 같은 크기 동타 3개뿐인 느린 셋잇단(동타 3개 = 박 1·2·4개, 그다음 타격이 바로 다음 박): 낱개 3타와 같다(앞손 동타 1개 + 뒷손 동타 2개).
                    // 주변 간격은 그 셋잇단의 칸(1.5D)이거나 셋잇단 전체 길이(3D, 한 박에 한 번씩 치던 자리)여야 한다. 사용자 지정(2026-12-07: "1707 2동타 3개").
                    if (!ok && OptTri3One && OptTri3Chord && k == 3 && bt > 0 && u >= 2 && u + 5 < G && !Pow2x(D / bt, TriBeatTol) && Pow2x(3 * D / bt, TriBeatTol) && TriForceAt(u) != 4
                        && gSize[u] >= 2 && ((gSize[u + 1] == gSize[u] && gSize[u + 2] == gSize[u] && 2 * gSize[u] <= handCap)
                            // 머리만 동타인 3타(동타 + 낱개 둘)도 같다: 머리 동타 = 앞손, 낱개 둘 = 뒷손(검사 2026-12-07: 6·9개짜리는 되는데 3개짜리만 빠져 있었다).
                            || (OptTri3Head && gSize[u + 1] == 1 && gSize[u + 2] == 1 && gSize[u] <= handCap)))
                    {
                        bool ok3 = true, pre = false, post = false;
                        for (int q = 0; q <= 3; q++) { double b2 = notes[gFirst[u + q]].beat; if (!(b2 > 0) || Math.Abs(b2 - bt) > 1e-6) { if (q > 0) ok3 = false; } }
                        for (int q = 1; q <= 3 && u - q >= 0; q++) { double pv = grp[u] - grp[u - q]; /* 꾸밈(32ms 등)이 끼어 있어도 앞 박까지의 거리로 본다 */ if (Math.Abs(Math.Log(pv / (1.5 * D))) < 0.04 || Math.Abs(Math.Log(pv / (3 * D))) < 0.04) pre = true; }
                        for (int q = 4; q <= (OptTri3Cum ? 6 : 5) && u + q < G; q++) { double nx = grp[u + q] - grp[u + 3]; if (Math.Abs(Math.Log(nx / (1.5 * D))) < 0.04 || Math.Abs(Math.Log(nx / (3 * D))) < 0.04) post = true; }
                        if (ok3 && pre && post)
                        {
                            int hi = gFirst[u]; tup[hi] = gSize[u] + gSize[u + 1] + gSize[u + 2]; tupHd[hi] = gSize[u]; tupHf[hi] = 1.5 * D;
                            for (int q = 0; q < 3; q++) tupSkipG[u + q] = true;
                            if (StatLog != null) StatLog.Add(notes[hi].tile + " tup3 chord");
                        }
                    }
                    if (k > 1) u += k - 1;
                }
            }
            for (int i = 1; OptTuplet && i + 5 < N; i++)
            {
                double d = notes[i + 1].t - notes[i].t;
                // 느린 셋잇단(낱개로 번갈아 칠 수 있는 빠르기, 1키 기준보다는 빠름): 같은 간격이 6개·12개… 이어지고 3타가 박(1·2·4박…)에 딱 맞으면
                // 낱개 교대가 아니라 셋잇단마다 주손 1개 + 부손 2개로 친다(tup = 3: 첫 타격 = 앞 칸, 나머지 둘 = 뒤 칸. 3키 기반).
                // 사용자 지정(2026-12-06: "셋잇단 6개짜리도 3키 기반으로", "느려서 오1 왼2").
                if (OptTriSlow && OptTriBeat && d >= sMin * 0.999 && d < sOne * 0.999 && d < TriSlowMax * sMin && handCap >= 3 && Math.Abs(Math.Log((notes[i].t - notes[i - 1].t) / d)) >= 0.04)
                {
                    int k6 = 1; while (i + k6 + 1 < N && Math.Abs(Math.Log((notes[i + k6 + 1].t - notes[i + k6].t) / d)) < 0.04) k6++;
                    double bt6 = notes[i + 1].beat;
                    // 셋잇단 몇 개 뒤에 다음 셋잇단의 둘째 타까지만 치고 쉬는 줄(간격 10개 = 셋잇단 셋 + 2타): 줄이 박 머리에서 시작하고(앞 간격이 셋잇단 길이의 배수)
                    // 쉰 뒤의 타격도 박 머리 자리면, 앞의 셋잇단들은 1+2 로 치고 남은 2타는 평소대로 친다(One One (low detail) 614~624).
                    int kT = k6;
                    if (OptTriTail && (k6 == 7 || k6 == 10 || k6 == 13) && i + k6 + 1 < N)
                    {
                        double pre6 = (notes[i].t - notes[i - 1].t) / (3 * d), post6 = (notes[i + k6 + 1].t - notes[i].t) / (3 * d);
                        if (pre6 > 0.9 && Math.Abs(pre6 - Math.Round(pre6)) < 0.04 && Math.Abs(post6 - Math.Round(post6)) < 0.04 && notes[i + k6 + 1].t - notes[i + k6].t >= 2 * d) kT = k6 - 1;
                    }
                    // 낱개 9개(셋잇단 셋)도 동타 9개와 같게 1+2 로 친다(검사 2026-12-07: 동타 9개는 1+2 인데 낱개 9개만 한 타씩 교대였다).
                    // 낱개 12개(셋잇단 넷)도 같다(사용자 지정 2026-12-07: One One (low detail) 584~ "셋잇단 3키되게"). 24개처럼 긴 줄은 그대로 한 타씩 교대(2026-12-06 결정).
                    if (kT != k6) k6 = kT;
                    bool ok6 = (k6 == 6 * TriSlowRuns || (OptTri9Single && k6 == 9) || (OptTri12Single && k6 == 12)) && bt6 > 0 && !Pow2x(d / bt6, TriBeatTol) && Pow2x(3 * d / bt6, TriBeatTol) && TriForceAt(gOf[i]) != 4;
                    for (int q = 0; ok6 && q < k6; q++) if (gSize[gOf[i + q]] != 1) ok6 = false;
                    for (int q = 1; ok6 && q <= k6; q++) if (!(notes[i + q].beat > 0) || !Pow2x(notes[i + q].beat / bt6, 0.01)) ok6 = false;   // 묶음 안의 BPM 은 2배·절반까지만(같은 박 눈금)
                    // 줄의 첫 타격이 끼움음인 경우: 앞 타격 바로 뒤(그 간격의 3/4 안)에 끼어든 타격에서 같은 간격이 시작되는데, 앞 타격에서 둘째 타격까지가 딱 박의 정수배면
                    // 박 머리는 둘째 타격이다. 셋잇단 머리를 한 타 뒤로 잡는다(1KARUGA 2449~2455: 끼움음 2449 를 머리로 봐서 왼1 오2 왼1 오2 로 뒤집혀 있었다).
                    // 다만 그 첫 타격이 혼자 주손 칸을 잡는 자리(One One 792~798: 오1 왼2 오1 왼2)는 그대로 둔다: 한 번 짜 보고, 첫 타격이 앞 타격의 칸에 붙어
                    // 뒤집힌 줄만 다시 짤 때 옮긴다(tupShiftIdx).
                    int sh6 = 0;
                    if (OptTriPickup && ok6 && i + k6 < N && gSize[gOf[i + k6]] == 1)
                    {
                        double pg = notes[i].t - notes[i - 1].t, b1 = (notes[i + 1].t - notes[i - 1].t) / bt6, b0 = pg / bt6;
                        if (pg >= 0.025 && pg < 0.75 * d && Math.Round(b1) >= 1 && Math.Abs(b1 - Math.Round(b1)) < 0.04 && Math.Abs(b0 - Math.Round(b0)) >= 0.1)
                        { if (tupShiftIdx != null && tupShiftIdx.Contains(i)) sh6 = 1; else tupPick[i] = true; }
                    }
                    if (ok6) { for (int f6 = 0; f6 < k6 / 3; f6++) { tup[i + sh6 + f6 * 3] = 3; tupHd[i + sh6 + f6 * 3] = 1; tupHf[i + sh6 + f6 * 3] = 1.5 * d; } if (StatLog != null) StatLog.Add(notes[i].tile + (sh6 == 1 ? " tup6 run pickup" : " tup6 run")); }
                    // 3타뿐인 느린 셋잇단(같은 간격 3개 = 박 1·2·4개, 앞뒤 박은 그대로): 짧고 홀수라 낱개 교대로 바꾸면 그 3타 때문에 손속이 잠깐 바뀐다.
                    // 칸은 그대로 두고 6개짜리와 똑같이 앞손 1개 + 뒷손 2개로 친다(3키 기반). 사용자 지정(2026-12-07: "속도변화없음+3타(짧음+홀수)는 3키 배정", "당연히 오1 왼2").
                    bool ok3 = OptTri3One && !ok6 && k6 == 3 && bt6 > 0 && !Pow2x(d / bt6, TriBeatTol) && Pow2x(3 * d / bt6, TriBeatTol) && TriForceAt(gOf[i]) != 4;
                    for (int q = 0; ok3 && q < 3; q++) if (gSize[gOf[i + q]] != 1) ok3 = false;
                    for (int q = 0; ok3 && q <= 3; q++) if (!(notes[i + q].beat > 0) || Math.Abs(notes[i + q].beat - bt6) > 1e-6) ok3 = false;   // 속도 변화 없음
                    // "속도 변화 없음": 앞쪽 두 간격과 착지 뒤 두 간격(동타 묶음 기준) 가운데 각각 하나는 그 셋잇단의 칸 길이(1.5d = 박)와 같아야 한다.
                    // 주변이 그보다 느린 낱개 구간(1박 간격 교대 등)이면 3타 때문에 칸이 반으로 줄어 오히려 손속이 바뀐다.
                    if (ok3)
                    {
                        int ga = gOf[i], gl = gOf[i + 3]; bool pre = false, post = false;
                        for (int q = 1; q <= 2 && ga - q >= 0; q++) if (Math.Abs(Math.Log((grp[ga - q + 1] - grp[ga - q]) / (1.5 * d))) < 0.04) pre = true;
                        for (int q = 0; q < 2 && gl + q + 1 < grp.Count; q++) if (Math.Abs(Math.Log((grp[gl + q + 1] - grp[gl + q]) / (1.5 * d))) < 0.04) post = true;
                        // 칸의 절반 간격(0.75d) 둘이나 더 잘게 쪼갠 타격들 뒤에 오는 셋잇단도 한 칸(1.5d) 앞에 박이 있으면 같은 손속이다: 누적 거리로도 본다
                        // (검사 2026-12-07: 1KARUGA 1720 만 같은 곡의 다른 20곳과 달리 교대였다).
                        for (int q = 1; OptTri3Cum && q <= 3 && ga - q >= 0; q++) if (Math.Abs(Math.Log((grp[ga] - grp[ga - q]) / (1.5 * d))) < 0.04) pre = true;
                        for (int q = 1; OptTri3Cum && q <= 3 && gl + q < grp.Count; q++) if (Math.Abs(Math.Log((grp[gl + q] - grp[gl]) / (1.5 * d))) < 0.04) post = true;
                        if (!pre || !post) ok3 = false;
                    }
                    if (ok3) { tup[i] = 3; tupHd[i] = 1; tupHf[i] = 1.5 * d; for (int q = 0; q < 3; q++) tupSkipG[gOf[i + q]] = true; if (StatLog != null) StatLog.Add(notes[i].tile + " tup3 one"); }
                    if (k6 > 1) i += k6 - 1;
                    continue;
                }
                if (d >= sMin * 0.999 || d < 0.012) continue;                    // 낱개로 번갈아 칠 수 있는 느린 것·동타 범위는 제외
                if (Math.Abs(Math.Log((notes[i].t - notes[i - 1].t) / d)) < 0.04) continue;   // 같은 간격이 시작되는 자리만 본다
                int k = 1;                                                        // 같은 간격이 몇 번 이어지는가
                while (i + k + 1 < N && Math.Abs(Math.Log((notes[i + k + 1].t - notes[i + k].t) / d)) < 0.04) k++;
                // 정확히 5개·7개(또는 그 배수)이고 타일 각도가 정오각형(108도 = 0.6박)·정칠각형(5/7박)일 때만.
                // 다른 각도로 5개·7개가 이어지는 연타(72도·144도, 60도 6개 + 360도 등)는 건드리지 않는다.
                int n = 0; double bt = notes[i + 1].beat;                         // 간격에 해당하는 박 길이는 뒤 타일 쪽에 적혀 있다
                foreach (int cand in new[] { 5, 7 })
                {
                    if (n != 0 || k % cand != 0 || bt <= 0) continue;
                    double r = cand * d / bt; int m = (int)Math.Round(r);
                    if (m == cand - 2 && Math.Abs(r - m) < 0.03) n = cand;      // 정n각형의 타일 하나 = (n-2)/n 박
                    // 5타가 박 2개(또는 1·4개)에 딱 맞는 5잇단(72도 타일 5개 등)이 한 번만 나올 때도 같다: 2·2·1 로 끊지 않고 앞 손 2개 + 뒷손 3개(사용자 지정 2026-12-07: "36, 110 2 3으로").
                    else if (OptTup5Bin && cand == 5 && k == 5 && m >= 1 && m <= 4 && Pow2(m) && Math.Abs(r - m) < 0.03) n = cand;
                }
                // 5타 묶음 둘(10타)이 박에 딱 맞게 이어지는 연타(5타 = 박 길이의 정수배, 그다음 타격이 둘째 묶음 바로 뒤 박에 놓임): 2타씩 번갈아 칠 수 없는 빠르기이면
                // 4·4·2 로 끊지 않고 한 손이 5개씩 친다(n = 10: 앞 5개 = 앞 손, 뒤 5개 = 뒷손). 사용자 지정(2026-12-04, Fractal Vertex 2748~2757).
                // Tup55Max = 이어지는 10타 묶음 수의 상한(4 = 40타까지). 사용자 결정(2026-12-04): "비슷한거 다 바꿔" → 20타짜리(FV 5101·5219·5716·5834)도 5·5·5·5.
                // 타격 하나가 박 하나(또는 그 배수)인 평범한 연타(5타 = 5박)는 5잇단이 아니므로 제외한다.
                bool five = false;
                if (n == 0 && OptTup55 && k % 10 == 0 && k / 10 <= Tup55Max && bt > 0 && handCap >= 5)
                {
                    double r = 5 * d / bt; int m = (int)Math.Round(r);
                    if (m >= 1 && m % 5 != 0 && Math.Abs(r - m) < 0.03 && 5 * d >= sMin * 0.999 && 2 * d < sMin * 0.999) { n = 10; five = true; }
                }
                // 7타 묶음 둘(14타): 연타의 빠르기가 앞 박의 28배·14배처럼 7의 배수라서 7타가 앞 박의 1/2·1/4…에 딱 맞으면(4타씩 끊으면 박과 어긋난다)
                // 4·4·4·2 로 끊지 않고 한 손이 7개씩 친다(n = 14). 사용자 지정(2026-12-06: "28배(4x7)이라서 7·7·1").
                if (n == 0 && OptTup77 && k % 14 == 0 && k / 14 <= Tup55Max && handCap >= 7 && notes[i].beat > 0
                    && 7 * d >= sMin * 0.999 && 2 * d < sMin * 0.999)
                {
                    double r7 = notes[i].beat / (7 * d);                           // 앞 박 하나에 7타 묶음이 몇 번 들어가는가
                    if (r7 >= 0.999 && Math.Abs(r7 - Math.Round(r7)) < 0.03 && Pow2(Math.Round(r7))) { n = 14; five = true; }
                }
                // 한 박짜리 굴림(박에서 시작해 다음 박에 착지하는 촘촘한 연타, 앞뒤는 쉼): 타수가 9·10·11처럼 2의 거듭제곱이 아니면 간격을 2배씩 늘린 칸(4타씩·3타씩)이
                // 박과 어긋나 뭉치마다 4·4·3, 3·3·3·1, 6·4·1 로 제각각 잘린다. 박 절반을 경계로 앞 절반 = 앞손(주손), 뒤 절반 = 뒷손, 착지 = 다음 칸으로 친다.
                // 사용자 지정(2026-12-07, Ethereal Momentum EX+ 1313~1664: "박자별로 키배정").
                if (n == 0 && OptBeatRoll && k >= 5 && k <= 15 && i + k + 2 < N && notes[i].beat > 0 && 2 * d < sMin * 0.999)
                {
                    // 착지 타격까지 같은 간격인 굴림(9타 + 착지가 한 박을 10등분)은 같은 간격 줄의 마지막 타격이 착지다.
                    int kk = k; if (notes[i + kk + 1].t - notes[i + kk].t > 2.5 * d) kk--;
                    double land = notes[i + kk + 1].t - notes[i + kk].t, span = notes[i + kk + 1].t - notes[i].t, hbR = span / 2;
                    double rb = span / notes[i].beat, after = notes[i + kk + 2].t - notes[i + kk + 1].t, before = notes[i].t - notes[i - 1].t;
                    // 착지에 타격 하나가 바짝 붙은 쌍(이 구간 앞뒤에 나오는 32ms 쌍과 같은 꼴)이면 그 쌍 뒤의 쉼을 본다: 쌍은 착지 칸에서 한 손이 친다.
                    if (after < 0.45 * span && after < 0.5 * hbR && i + kk + 3 < N) after = notes[i + kk + 3].t - notes[i + kk + 1].t;
                    // 손마다 타수를 반반으로 나눈다(홀수면 앞손이 하나 더). 박 절반 시각으로 자르면 앞쪽이 촘촘한 굴림이 6·4 가 돼 한 손이 엄지 키 둘을 다 써야 한다.
                    // 사용자 위임(2026-12-07: "너가 더 편한걸로") → 구간 전체가 같은 손 모양(5·5)이 되는 쪽으로 정함.
                    int hc = (kk + 2) / 2;
                    // 굴림이 쉼 없이 다음 굴림으로 이어지는 경우(Bismuth 3628~3657: 2박짜리 굴림 셋이 붙어 있음): 굴림 길이가 채보 박의 2배수에 정확히 맞으면
                    // 뒤의 쉼이 없어도 같은 식으로 친다. 이어지는 굴림은 앞 굴림의 착지에서 시작하므로 앞의 쉼도 묻지 않고, 착지 간격이 짧아도(길이를 맞추느라 줄인 끝 간격) 받는다.
                    // 그대로 두면 연타 전체의 간격 8개를 한 칸으로 삼아 한 손 8타(16키)가 된다. 박이 2키 기준 안이면 박마다 한 손(5타씩)으로 충분하다(사용자 2026-12-07).
                    bool chainIn = OptBeatRollChain && rollLand == i && i > 0 && gOf[i] != gOf[i - 1], chainOut = OptBeatRollChain && Pow2x(rb, 0.01) && rb >= 0.99;
                    // 이어지는 굴림으로 보는 조건: 타수가 2의 거듭제곱이 아니고(4타·8타씩 끊으면 박과 어긋나는 굴림), 착지가 끝 간격을 줄인 자리(1.2배 이하)이며,
                    // 착지 뒤로 비슷한 간격(0.6~1.5배)의 타격이 넷 넘게 바로 이어진다. 평범한 16분 연타나 뒤가 다른 꼴인 굴림은 예전 조건 그대로 본다.
                    if (chainOut)
                    {
                        int cntN = kk + 1; bool p2 = (cntN & (cntN - 1)) == 0; int cont = 0;
                        for (int q = i + kk + 2; q < N && q <= i + kk + 5; q++) { double dq = notes[q].t - notes[q - 1].t; if (dq >= 0.6 * d && dq <= 1.5 * d) cont++; else break; }
                        if (p2 || land > 1.2 * d || cont < 4) chainOut = false;
                    }
                    if (land >= (chainOut ? 0.25 : 0.95) * d && land <= 2.5 * d && rb >= 0.45 && (rb <= 2.2 || chainOut) && Math.Abs(rb - Math.Round(rb * 2) / 2) < 0.03 && Pow2x(rb, 0.03)
                        && (before >= 2.5 * d || chainIn) && (i == 0 || gOf[i] != gOf[i - 1]) && (after >= 0.45 * span || chainOut) && hbR >= sMin * 0.999 && hbR < 2 * sMin * 0.999
                        && kk + 1 >= BeatRollMin && hc >= 2 && kk + 1 - hc >= 2 && hc <= handCap && kk + 1 - hc <= handCap)
                    {
                        tup[i] = kk + 1; tupHd[i] = hc; tupHf[i] = hbR; tupSetS[i] = true;
                        for (int q = 0; q <= kk; q++) tupSkipG[gOf[i + q]] = true;
                        if (StatLog != null) StatLog.Add(notes[i].tile + " beatroll " + hc + "+" + (kk + 1 - hc));
                        if (Environment.GetEnvironmentVariable("BAUTO") != null) Console.Error.WriteLine("ROLL " + notes[i].tile + " " + hc + "+" + (kk + 1 - hc) + " rb=" + rb.ToString("0.00") + " land=" + (land / d).ToString("0.00") + " chain=" + chainIn);
                        rollLand = i + kk + 1;
                        if (chainIn || chainOut) { if (chainIn && rollNext.Count > 0) rollNext.RemoveAt(rollNext.Count - 1); rollNext.Add(new[] { notes[i].t + 2 * span, (double)rollLand }); }      // 이어지는 굴림이 하나 더 있다면 착지할 자리(박)
                        i += kk - 1; continue;
                    }
                }
                double half = n * d / 2;                                          // 묶음의 절반 = 한 손이 맡는 칸 길이
                bool ok = five || (n > 0 && k / n <= 4 && half >= sMin * 0.999 && half < 2 * sMin * 0.999);
                for (int q = 0; ok && q < k; q++) if (gSize[gOf[i + q]] != 1) ok = false;
                for (int q = 1; ok && q <= k; q++) if (Math.Abs(notes[i + q].beat - bt) > 1e-6) ok = false;   // 묶음 안에서 BPM이 바뀌면 제외
                if (ok) { for (int f = 0; f < k / n; f++) tup[i + f * n] = n; if (StatLog != null) StatLog.Add(notes[i].tile + " tup" + n + " run"); }
                i += k - 1;
            }
            if (tupSkipIdx != null)
                foreach (int h0 in tupSkipIdx)
                {
                    int j = h0;
                    while (j >= 0 && j < N && tup[j] > 0 && tupHd[j] > 0 && !tupSetS[j])     // 같은 줄에 이어지는 셋잇단도 함께
                    {
                        int nj = tup[j];
                        for (int q = j; q < j + nj && q < N; q++) tupSkipG[gOf[q]] = false;
                        tup[j] = 0; tupHd[j] = 0; tupHf[j] = 0;
                        j += nj;
                    }
                }
            int[] rampTo = null; var rampNum = new int[N]; var rampLen = new double[N]; var rampU = new double[N];
            if (OptRamp) rampTo = RampFind(notes, gOf, sMin, handCap, rampU);
            // 칸 나누기는 두 번 한다. 1차에서 구한 칸 길이로 곡의 빠르기를 읽어 박자 격자(정박 위치)를 찾고,
            // 2차에서는 격자의 정박에 놓인 타격이 칸 한가운데로 들어가지 않게 한다(박자 기준이 엇박 타격에 잡혀 뒤가 밀리는 것을 막는다).
            int logMark = StatLog != null ? StatLog.Count : 0;
            for (int pass = OptGrid ? 0 : 1; pass < 2; pass++)
            {
            bool useGrid = OptGrid && pass == 1;
            if (useGrid)
            {
                GridPrepare(notes, segX);
                StatSwitch = 0;
                if (StatLog != null) StatLog.RemoveRange(logMark, StatLog.Count - logMark);
            }
            for (int q = 0; q < N; q++) backFrom[q] = -1; lastSwAt = -1; lastSwOn = false; tri3Until = -1; stayUntil = -1; Array.Clear(capDebt, 0, N); edgeKeepAt = -1; swRestUntil = -1; bkUntil = -1; Array.Clear(pkRun, 0, N);   // 2차에서 다시 센다
            double prevS = 1e9; bool sSlow = false, prevSlow = false; bool acc34On = false, acc34Back = false, a34PrevSlow = false, a34ExBaseSlow = false, a34ExPrevSlow = false; double a34From = 0, a34PrevS = 0, a34ExS = 0, a34ExBase = 0, a34ExPrevS = 0; int a34ExKind = 0, a34ExHist = 0; List<double> a34Hist = null; List<int> a34HistAt = null;
            int burstEnd = -1; double burstS = 0;   // 순간 손속 천장으로 작은 묶음을 쓰고 있는 고른 연타의 마지막 덩어리와 그 칸 길이
            var hist = new List<double>(); var histAt = new List<int>();   // 조금 전에 쓰던 칸 길이와 그것을 버린 위치
            int exKind = 0;   // 잠깐 바꾼 칸의 종류: 1 = 뭉치 주기, 2 = 동타+낱개 단위
            double exS = 0, exBase = 0, exPrevS = 0; bool exBaseSlow = false, exPrevSlow = false, pendUnit = false; int exHist = 0;   // 뭉치·단위 반복 때문에 잠깐 바꾼 칸
            double pendC = 0; bool pendSlow = false, pendTri = false;      // 뭉치 한가운데라 미뤄 둔 전환
            double S = Target(grp, 0, sMin, false, out _, out bool sTri);   // sTri: 지금 칸 길이가 셋잇단(6타 박)용으로 잡힌 것인지
            if (burstOn && OptBurstFit && S > 0 && !sTri && !oneKeyHit) S = BurstFit(grp, gSize, 0, S, lastMode, sBurst, handCap, out _);
            // 시작부터 한계보다 빠른 연타면 4타씩 끊는 칸으로 잡히는데, 채보의 박 길이로 보면 5타(7타)가 딱 한 박(1·2·4박)인 5잇단이면 그 박을 칸으로 쓴다.
            if (OptKeepBeat && S > 0 && !sTri && !oneKeyHit && lastMode > 0 && lastMode < sMin * 0.999 && RunBeat(notes, 0, out double kb0) && !Pow2(S / kb0))
                foreach (int kn0 in new[] { 5, 7 })
                {
                    double sn = kn0 * lastMode;
                    if (kn0 <= handCap && sn >= sMin * 0.999 && sn < 2 * sMin * 0.999 && Pow2(sn / kb0)) { S = sn; break; }
                }
            double sBeat = notes[0].beat, sRef = 0;   // 칸 길이가 채보와 맞는다고 마지막으로 확인한 자리의 박 길이(BPM)와 그때 잰 칸 길이. 둘이 같은 비율로 변했으면 빠르기만 달라진 것이다
            if (S <= 0) S = sMin * 1.5;
            double s0 = notes[0].t; int earlySlot = -9; bool swDebt = false; int bigChordEnd = -1;   // earlySlot: 칸 경계보다 조금 일찍 온 타격에서 시작한 마지막 칸. swDebt: 못갖춘마디로 붙이느라 줄인 칸 하나를 아직 되돌리지 않았음. bigChordEnd: 양손으로 반 나눈 초대형 동타(9~16키)의 끝 타격
             int slot = 0, off = 0, offAt = -9, restAt = -9;   // offAt: 박자에서 벗어난 채 칸을 시작한 마지막 덩어리
            int keptAt = -1000;   // 박자 유지 규칙이 마지막으로 칸을 지킨 타격
            int gMiss = 0; double gMissT = -1e9;   // 정박 타격이 칸 한가운데로 들어간 횟수(연달아)와 마지막으로 그런 시각
            double sFresh = S;
            bool sOneKey = false;   // 지금 칸 길이가 느린 1키 구간용(간격의 절반)으로 잡힌 것인가
            notes[0].slot = 0; segS[0] = S; segX[0] = S;
            int cnt = 1;
            // 가속 모듈이 맡은 구간: 미리 정해 둔 칸을 그대로 넣고, 구간이 끝난 자리의 칸 길이·박자 기준을 넘겨받아 이어 간다.
            int RampApply(int ra)
            {
                int rb = rampTo[ra], baseSlot = 0; double ru = rampU[ra];
                double eS = 0, eS0 = 0; bool eOne = false, joined = false;
                if (ra > 0)
                {
                    // 구간 앞의 박자 격자에 이어 붙인다: 지금 칸이 K박짜리이고 구간의 첫 타격이 그 격자의 박 자리에 놓여 있으면
                    // 지금 칸의 시작을 K의 배수 박(주손 칸이면 짝수 번째)으로 두고 센다. 그러면 구간 첫머리에서 칸이 반쪽으로 끊기지 않는다.
                    double du = ru > 0 ? ru * notes[ra].beat : notes[ra].t - notes[ra - 1].t, xr = (notes[ra].t - s0) / S;
                    double kq = du > 0 ? S / du : 0, pos = du > 0 ? (notes[ra].t - s0) / du : 0;
                    int k0 = (int)Math.Round(kq), ip = (int)Math.Round(pos);
                    if (!sOneKey && k0 >= 1 && (k0 & (k0 - 1)) == 0 && Math.Abs(kq - k0) < 0.06 * k0 && Math.Abs(pos - ip) < 0.1 && ip >= 1 && ip < 2 * k0)
                    {
                        int pOff = ip + ((slot & 1) == 1 ? k0 : 0);
                        if (RampFill(notes, gOf, ra, rb, ru, pOff, sMin, handCap, rampNum, rampLen, out eS, out eS0, out eOne, out int fk) && fk == k0)
                        { joined = true; baseSlot = slot + (pOff / k0 - (slot & 1)) - rampNum[ra]; }
                    }
                    if (!joined)
                    {
                        RampFill(notes, gOf, ra, rb, ru, 0, sMin, handCap, rampNum, rampLen, out eS, out eS0, out eOne, out _);
                        baseSlot = slot + Math.Max(1, (int)Math.Round(Math.Min(xr, 1e6)));
                        if (xr > 1.6 && (baseSlot & 1) == 1) baseSlot++;                    // 쉼 뒤에는 주손부터
                    }
                }
                else RampFill(notes, gOf, ra, rb, ru, 0, sMin, handCap, rampNum, rampLen, out eS, out eS0, out eOne, out _);
                for (int q = ra; q <= rb; q++) { notes[q].slot = baseSlot + rampNum[q]; segS[q] = rampLen[q]; segX[q] = rampLen[q]; }
                hist.Add(S); histAt.Add(ra); prevS = S; prevSlow = sSlow;
                S = eS; sFresh = S; sBeat = notes[rb].beat; sRef = S; sSlow = false; sTri = false; sOneKey = eOne;
                s0 = eS0; off = 0; slot = notes[rb].slot;
                cnt = 1; for (int q = rb; q > 0 && notes[q - 1].slot == slot; q--) cnt++;
                if (StatLog != null) StatLog.Add(notes[ra].tile + " ramp to=" + notes[rb].tile + (joined ? " joined" : ""));
                return rb;
            }
            // 이 덩어리에서 "박에 맞는 3타 칸"으로 바꿔야 하는가(큰 동타 바로 뒤에서 셋잇단 연타가 시작되는 자리: 손만 바꾸고 넘어가면 칸이 한 타 밀린다).
            double JustSwitched(int gi) { int h = hist.Count - 1; return h >= 0 && gi - gOf[histAt[h]] <= 1 ? hist[h] : 0; }
            bool TriBeatAt(int gi)
            {
                if (!OptTriBeat) return false;
                curS = S; curPrevS = JustSwitched(gi); double c = Target(grp, gi, sMin, true, out _, out _); curS = 0; curPrevS = 0;
                return c > 0 && lastTriBeat && Math.Abs(Math.Log(c / S)) > TolSwitch;
            }
            int iFrom = 1;
            if (rampTo != null && rampTo[0] > 0) iFrom = RampApply(0) + 1;
            for (int i = iFrom; i < N; i++)
            {
                if (rampTo != null && rampTo[i] > 0) { i = RampApply(i); continue; }
                double t = notes[i].t;
                bool newGroup = gOf[i] != gOf[i - 1];
                // 못갖춘마디로 붙이느라 칸 하나를 줄였으면(swStay) 다음 쉼(1.5칸 이상 빔)에서 한 칸을 되돌려 준다: 쉼 뒤의 칸 번호가 예전과 같아야
                // 뒤 단계(쉰 뒤 손, 1키 구간 시작 손)의 판단이 그 구간 밖에서는 달라지지 않는다.
                if (swDebt && newGroup && t - notes[i - 1].t >= 1.5 * segS[i - 1]) { slot++; swDebt = false; }
                bool switched = false, oneKeyStart = false, swTup = false, keptRun = false, twoSlotKeep = false;
                // 큰 동타(3키 이상)는 한 손이 번갈아 칠 수 있을 만큼(2키 한계 이상) 떨어진 타격과 한 칸에 몰지 않고 손을 바꿔 친다.
                if (OptBigAlt && newGroup && notes[i - 1].slot == slot && (gSize[gOf[i]] >= 3 || gSize[gOf[i - 1]] >= 3)
                    && t - grp[gOf[i - 1]] >= sMin * 0.999 && (t - s0) / S < InSlot && !TriBeatAt(gOf[i]))
                {
                    // 뒤쪽 손 순서(주손·부손)가 뒤집히지 않게, 될 수 있으면 앞 덩어리를 비어 있는 앞 칸(반대손)으로 당긴다.
                    int ia = i - cnt;                         // 지금 칸의 첫 타격
                    bool backOk = slot > 0 && cnt == gSize[gOf[i - 1]] && (ia == 0 || notes[ia - 1].slot < slot - 1);
                    for (int q = ia - 1; backOk && q >= 0 && notes[ia].t - notes[q].t < minRepeat; q--)
                        if (((notes[q].slot ^ (slot - 1)) & 1) == 0) backOk = false;      // 그 손이 방금 쳤으면 못 당긴다
                    if (backOk)
                    {
                        for (int q = ia; q < i; q++) notes[q].slot = slot - 1;
                        s0 = t; off = 0; cnt = 1;
                        notes[i].slot = slot; segS[i] = S; segX[i] = sFresh;
                        continue;
                    }
                    slot++; s0 = t; off = 0; cnt = 1;
                    notes[i].slot = slot; segS[i] = S; segX[i] = sFresh;
                    continue;
                }
                // 한 손 키를 다 썼는데 같은 칸에 더 들어오면 칸을 쪼개 반대손으로 넘긴다(양손 교대를 더 잘게).
                if (newGroup && notes[i - 1].slot == slot && cnt + gSize[gOf[i]] > handCap && (t - s0) / S < InSlot)
                {
                    // 초대형 동타(9~16키가 15ms 안에 동시 입력, 앞뒤는 20ms 이상 빔): 한 손에 8키를 몰고 나머지를 넘기지 않고
                    // 양손으로 정확히 반 나눠 친다(12키 → 6+6, 16키 → 8+8). 다음 동타가 이어져도 뒷손 칸에 합쳐지지 않게 칸을 닫는다.
                    if (OptBigChordSplit)
                    {
                        int ia0 = i - cnt, ce0 = ia0;
                        while (ce0 + 1 < N && ce0 + 1 - ia0 < 2 * handCap && notes[ce0 + 1].t - notes[ce0].t < 0.005) ce0++;
                        int nc = ce0 - ia0 + 1;
                        bool sepPrev = ia0 == 0 || notes[ia0].t - notes[ia0 - 1].t >= 0.020;
                        bool sepNext = ce0 + 1 >= N || notes[ce0 + 1].t - notes[ce0].t >= 0.020;
                        if (nc > handCap && nc <= 2 * handCap && notes[ce0].t - notes[ia0].t < 0.015 && sepPrev && sepNext)
                        {
                            int half = (nc + 1) / 2;
                            for (int q = ia0; q <= ce0; q++)
                            {
                                notes[q].slot = q < ia0 + half ? slot : slot + 1;
                                segS[q] = S; segX[q] = sFresh;
                            }
                            if (StatLog != null) StatLog.Add(notes[ia0].tile + " bigchord " + half + "+" + (nc - half));
                            slot++; cnt = nc - half; s0 = notes[ia0].t; off = 0; bigChordEnd = ce0;
                            i = ce0;
                            continue;
                        }
                    }
                    // 박 하나에 한 손 키 수보다 많은 타격이 든 경우다. 여기서 박자 기준을 다시 잡으면 뒤의 칸이 전부 한두 타씩 밀리므로
                    // (오른손 새끼가 왼손 묶음의 끝 타격을 치게 됨), 박자는 그대로 두고 이 박만 두 손이 나눠 친다.
                    int ia = i - cnt, e = i;
                    while (e + 1 < N && (notes[e + 1].t - s0) / S < InSlot && e + 1 - ia < 2 * handCap) e++;
                    bool dense = e + 1 < N && (notes[e + 1].t - s0) / S < InSlot;     // 두 손 키를 다 써도 남는다
                    double gmin = 1e9, gmax = 0;
                    for (int q = ia + 1; q <= e + 1 && q < N; q++) { double gq = notes[q].t - notes[q - 1].t; gmin = Math.Min(gmin, gq); gmax = Math.Max(gmax, gq); }
                    bool uniform = gmax < 1.5 * gmin;                                 // 고른 연타가 칸 경계를 넘어 이어짐(8888 등): 예전처럼 여기서 다시 잡는다
                    int best = -1, n = e - ia + 1;
                    if (OptCapSplit && !dense && !uniform)
                    {
                        // 가장 크게 벌어진 자리에서 끊는다. 비슷하게 벌어진 자리가 여럿이면(고른 굴림) 가운데에서 끊는다(앞쪽이 하나 더 많게).
                        double bg = 0;
                        for (int q = ia + 1; q <= e; q++)
                            if (gOf[q] != gOf[q - 1] && q - ia <= handCap && e - q + 1 <= handCap) bg = Math.Max(bg, notes[q].t - notes[q - 1].t);
                        for (int q = ia + 1; q <= e; q++)
                        {
                            if (gOf[q] == gOf[q - 1] || q - ia > handCap || e - q + 1 > handCap || notes[q].t - notes[q - 1].t < bg / 1.2) continue;
                            if (best < 0 || Math.Abs(2 * (q - ia) - (n + 1)) < Math.Abs(2 * (best - ia) - (n + 1))) best = q;
                        }
                        // 두 경우에만 쓴다: 끝에 한두 타만 넘칠 때, 그리고 박 안의 타격이 전부 고른 간격의 굴림 하나일 때(반씩 나눔).
                        // 추가로 동타 여러 개가 한 박에 넘쳐 들어오되 반 박(sBurst 이상) 자리에서 깔끔히 갈리고 다음 타격이 정확히 다음 박 위면(예: 3동타×3 = 6+3) 박 격자를 지킨다.
                        double imin = 1e9, imax = 0; bool singles = gSize[gOf[ia]] == 1;
                        for (int q = ia + 1; q <= e; q++) { double gq = notes[q].t - notes[q - 1].t; imin = Math.Min(imin, gq); imax = Math.Max(imax, gq); if (gSize[gOf[q]] != 1) singles = false; }
                        bool fresh = ia == 0 || notes[ia].t - notes[ia - 1].t >= 1.5 * imax;       // 굴림이 이 칸에서 시작했는가(이어지던 연타의 끝자락이 아닌가)
                        bool chordBeat = OptCapChordBeat && burstOn && best >= 0 && !singles
                            && gSize[gOf[ia]] >= 2 && gSize[gOf[best]] >= 2
                            && notes[best].t - s0 >= Math.Max(0.45 * S, sBurst * 0.999)
                            && e + 1 < N && Math.Abs((notes[e + 1].t - s0) / S - 1.0) <= Tol
                            && notes[e + 1].t - notes[best].t >= Math.Max(0.45 * S, sBurst * 0.999);
                        if (best >= 0 && e - best + 1 > 2 && !(singles && fresh && imax < 1.2 * imin) && !chordBeat) best = -1;
                        // 고른 낱개 굴림이 한 손 한도를 넘어 2칸으로 갈릴 때(예: 9타 → 5+4), 바로 앞 칸이 고른 4타 낱개이고
                        // 반 칸 교대(2+2)가 순간 손속 천장·재입력 한계 안에 들면 앞 칸도 2+2로 나눠 전체 칸 수의 홀짝을 미리 맞춘다(뒤쪽 박 뒤집힘·samesplit 방지).
                        if (OptCapPreSplit && burstOn && best >= 0 && best <= i && singles && fresh && imax < 1.2 * imin && !chordBeat && ia >= 4)
                        {
                            int pa = ia - 1; while (pa > 0 && notes[pa - 1].slot == notes[ia - 1].slot) pa--;
                            if (ia - pa == 4 && notes[pa].slot == slot - 1 && tup[pa] == 0)
                            {
                                bool pUnif = true; double p0 = notes[pa + 1].t - notes[pa].t;
                                for (int q = pa; q < ia && pUnif; q++)
                                    if (gSize[gOf[q]] != 1 || (q > pa && Math.Abs(Math.Log((notes[q].t - notes[q - 1].t) / p0)) > 0.08)) pUnif = false;
                                if (pUnif && notes[pa + 2].t - notes[pa].t >= sBurst * 0.999
                                    && notes[ia].t - notes[pa + 2].t >= sBurst * 0.999
                                    && notes[ia].t - notes[pa].t >= minRepeat
                                    && notes[best].t - notes[pa + 2].t >= minRepeat)
                                {
                                    for (int q = pa + 2; q < ia; q++) notes[q].slot = slot;
                                    for (int q = ia; q < best; q++) notes[q].slot = slot + 1;
                                    for (int q = best; q < i; q++) notes[q].slot = slot + 2;
                                    slot += 2; cnt = i - best + 1; off = 0;
                                    notes[i].slot = slot; segS[i] = S; segX[i] = sFresh;
                                    if (StatLog != null) StatLog.Add(notes[pa].tile + " cappresplit 2+2|" + (best - ia) + "+" + (e - best + 1));
                                    continue;
                                }
                            }
                        }
                        if (best >= 0 && best <= i && chordBeat)
                        {
                            for (int q = best; q < i; q++) notes[q].slot = slot + 1;
                            slot++; cnt = i - best + 1; off = 0;
                            notes[i].slot = slot; segS[i] = S; segX[i] = sFresh;
                            if (StatLog != null) StatLog.Add(notes[i].tile + " capchordbeat " + (best - ia) + "+" + (e - best + 1));
                            continue;
                        }
                    }
                    if (StatLog != null) StatLog.Add(notes[i].tile + " cap x=" + ((t - s0) / S).ToString("0.00") + " n=" + n + " split=" + (best < 0 ? "old" : (best - ia) + "+" + (e - best + 1)));
                    if (best >= 0 && best <= i)
                    {
                        // 뒤쪽이 다음 박 바로 앞에 붙은 한두 타(못갖춘마디)이고 다음 박과 합쳐도 한 손에 들어가면 다음 칸(반대손)에 붙인다.
                        // 아니면 그 뒤쪽만 따로 반대손 칸으로 두고, 다음 박은 다시 그다음 칸에서 시작한다.
                        int tail = e - best + 1, nx = 0;
                        for (int q = e + 1; q < N && (notes[q].t - s0) / S < 1 + InSlot; q++) nx++;
                        bool pickup = tail <= 2 && (notes[best].t - s0) / S >= 0.5 && tail + nx <= handCap;
                        for (int q = best; q < i; q++) notes[q].slot = slot + 1;
                        slot++; cnt = i - best + 1; off = 0;
                        if (pickup) s0 += S; else capDebt[best] = true;   // 한 박을 두 손으로 나누느라 칸을 하나 더 썼다(뒤에서 갚는다)
                        notes[i].slot = slot; segS[i] = S; segX[i] = sFresh;
                        continue;
                    }
                    slot++; s0 = t; off = 0; cnt = 1;
                    notes[i].slot = slot; segS[i] = S; segX[i] = sFresh;
                    continue;
                }
                if (newGroup && tup[i] == 0)      // 홀수 잇단의 첫 타격에서는 칸 길이를 따로 정한다(아래)
                {
                    curS = S; curPrevS = JustSwitched(gOf[i]);
                    double c = Target(grp, gOf[i], sMin, true, out bool slowSection, out bool triFit);
                    // 잠깐 2배 빨라졌다 돌아오는 손속: 새 칸이 지금 칸의 절반쯤인데, 그 간격이 고르게 3~6번만 이어지고(지금 칸 하나 남짓) 쉼 없이 더 빠른 타격으로 넘어가며
                    // 거기서 칸 후보가 다시 지금 칸과 비슷해지면 손속을 바꾸지 않는다(그 간격의 2배 칸으로 친다). 바꾸면 그 몇 타만 양손이 2배로 번갈아 치고
                    // 뒤의 굴림들이 한쪽 손에 몰린다(One One 1774~1803, 2키 기준 1000: 오5 왼2 오2 왼3 오8 왼5 오5 → 오5 왼4 오3 왼8 오5 왼5 = 960 이하와 같은 배정).
                    if (OptSwBrief && c > 0 && !slowSection && !triFit && !oneKeyHit && S > 0 && lastMode > 0 && Math.Abs(Math.Log(2 * c / S)) < SwBriefTol)
                    {
                        int gBeg9 = gOf[i], gEnd9 = gBeg9; double md = lastMode;
                        while (gEnd9 + 1 < grp.Count && Math.Abs(Math.Log((grp[gEnd9 + 1] - grp[gEnd9]) / md)) < 0.05) gEnd9++;
                        int nrun = gEnd9 - gBeg9;
                        if (nrun >= 3 && nrun <= 6 && grp[gEnd9] - grp[gBeg9] < 1.25 * S && gEnd9 + 1 < grp.Count && grp[gEnd9 + 1] - grp[gEnd9] < md)
                        {
                            double v1 = lastMode, v2 = lastCommon, v3 = lastFine, v4 = lastSwA, v5 = lastSwB, v6 = lastTupS; bool w1 = lastAccentEven, w2 = lastTriBeat, w3 = oneKeyHit;
                            double c2 = 0;
                            for (int gj = gEnd9; gj < grp.Count && grp[gj] - grp[gBeg9] < 2 * S; gj++)
                            {
                                curS = c; curPrevS = 0; double cx = Target(grp, gj, sMin, true, out bool sl2, out _);
                                if (cx > 0 && Math.Abs(Math.Log(cx / c)) > TolSwitch) { c2 = sl2 ? 0 : cx; break; }
                            }
                            lastMode = v1; lastCommon = v2; lastFine = v3; lastSwA = v4; lastSwB = v5; lastTupS = v6; lastAccentEven = w1; lastTriBeat = w2; oneKeyHit = w3;
                            curS = S; curPrevS = JustSwitched(gOf[i]);
                            if (c2 > 0 && Math.Abs(Math.Log(c2 / S)) < SwBriefTol) { c = 2 * c; if (StatLog != null) StatLog.Add(notes[i].tile + " swbrief"); }
                        }
                    }
                    // 한계에 딱 걸친 손속(2키 한계의 1.05배 안쪽)은 손속이 튀는 원인이다: 2키 기준이 조금만 낮아도(960) 고를 수 없는 칸이라 같은 악구가 기준에 따라 전혀 다르게 갈린다.
                    //  ① 유지: 더 빠른 칸으로 바꾸려는데 새 칸이 한계에 걸쳐 있고, 지금 칸에 그 연타가 한 손 2~5타로 들어가면 바꾸지 않는다
                    //     (Grabinschrift 7236~: 75ms 칸에 15ms 5타 → 4·4·4 가 아니라 5·5, One One (low detail) 1153~·5145~: 120ms 칸에 30ms 4타. 사용자 2026-12-07).
                    //  ② 느린 구간: 간격 자체가 한계보다 느린데 칸이 그 절반(한계)으로 잡혀 타격이 전부 같은 손 칸에 떨어지면 간격을 칸으로 쓴다(One One (low detail) 306~325 오른손 6연타).
                    //  ③ 흔들림: 치고 있는 칸이 한계에 걸쳐 있는데 간격이 아주 조금 줄어(15.2 → 15.0ms) 한계를 3% 안쪽으로 밑돌 뿐이면 2배 칸(한 손 8타)으로 넘어가지 않는다
                    //     (Grabinschrift 6339~6346, 6383~6390 한 손 8타).
                    // 붙은 두 타(꾸밈 쌍)가 칸을 정하지 않게 한다: 느린 악구에 30~40ms 쌍이 드문드문 섞이면 그 간격의 2배가 칸이 되어(213ms 박에 71ms 칸)
                    // 박마다 손이 뒤집히고 동타가 부손으로 간다(One One (low detail) 3029·3032·3035… 사용자 2026-12-07 "동타를 왼손으로 침").
                    // 쌍을 한 덩어리로 보고 머리 사이 간격을 재서, 지금 칸에는 딱 맞고(정수배) 새 칸에는 안 맞으면 지금 칸을 지킨다.
                    if (OptGraceKeep && c > 0 && S > 0 && c < S * 0.95 && !triFit)
                    {
                        int gh = gOf[i]; double att = 0.75 * sMin;
                        if (gh > 0 && grp[gh] - grp[gh - 1] < att) gh--;
                        double hT = grp[gh]; int hN = 0, pairN = 0; bool fitS = true, fitC = true, run = false; int gk = gh + 1; bool prevAtt = false;
                        while (gk < grp.Count && hN < GraceLook)
                        {
                            double dk = grp[gk] - grp[gk - 1];
                            if (dk < att) { if (prevAtt) { run = true; break; } prevAtt = true; pairN++; gk++; continue; }
                            prevAtt = false; double dh = grp[gk] - hT; hT = grp[gk]; hN++; gk++;
                            if (dh > 6 * S) break;
                            double rs = dh / S, rc = dh / c;
                            if (Math.Round(rs) < 1 || Math.Abs(rs - Math.Round(rs)) > 0.08) fitS = false;
                            if (Math.Round(rc) < 1 || Math.Abs(rc - Math.Round(rc)) > 0.08) fitC = false;
                        }
                        if (!run && hN >= GraceLook && pairN >= 1 && fitS && !fitC) { c = S; if (StatLog != null) StatLog.Add(notes[i].tile + " gracekeep"); }
                    }
                    if (OptEdgeKeep && c > 0 && !triFit && !oneKeyHit && S > 0 && lastMode > 0)
                    {
                        double nS = S / lastMode;
                        if (slowSection)
                        {
                            // ② 앞으로 세 간격이 모두 새 칸의 2배쯤(= 전부 같은 손 칸)이고 1키 기준보다 빠를 때만
                            int gq = gOf[i], same2 = 0;
                            while (gq + 1 < grp.Count && same2 < 3) { double dq = grp[gq + 1] - grp[gq]; if (dq < 1.6 * c || dq > 2.4 * c || dq >= sOne * 0.999) break; same2++; gq++; }
                            if (EdgeSlow && same2 >= 3 && c < sMin * EdgeTol && c < S * 0.95) { c = 2 * c; if (StatLog != null) StatLog.Add(notes[i].tile + " edgeslow"); }
                        }
                        else if (c < S * 0.95 && c < sMin * EdgeTol && nS >= 1.9 && nS <= s.maxChord + 0.3)
                        {
                            // ① 박에 맞는 쪽을 지킨다: 지금 칸은 박의 2배수이고 새 칸은 아니거나, 새 칸이 지금 칸의 딱 절반(한 손 4타 → 2타)일 때만
                            bool half = Math.Abs(Math.Log(2 * c / S)) < 0.05 && Math.Abs(nS - 4) < 0.25;
                            // 박 길이는 뒤따르는 타격 것(RunBeat)과, 연타가 시작되기 전 것 둘 다 본다: 연타가 박 길이 값을 바꾸는 맵(Grabinschrift 7236 → 7237: 37.5 → 15.25)에서는 앞의 박이 치고 있던 박이다.
                            bool whole = Math.Abs(nS - Math.Round(nS)) < EdgeWhole * Math.Round(nS);   // 지금 칸에 한 손 타수가 거의 정수로 들어갈 때만(4.92 = 5타는 되고 4.81 은 안 된다: Grabinschrift 6781~ 15.6ms 연타는 62.5ms 칸 4타가 맞다. 사용자 2026-12-07 "손속유지가 안됨")
                            bool onBeat = whole && RunBeat(notes, i, out double kbE) && Pow2(S / kbE) && !Pow2(c / kbE);
                            // 간격이 들쭉날쭉한 연타(개박)는 한 손 타수가 정수로 안 떨어진다: 지금 칸이 그 타격들의 박 길이의 2배수이고 새 칸은 아니면 그것만으로 지킨다(One One (low detail) 5145~).
                            if (!onBeat && EdgeBeatOnly)
                            {
                                double kbS = notes[i].beat, dLo = 1e9, dHi = 0; int gu = gOf[i], un = 0;
                                while (gu + 1 < grp.Count && un < 6) { double du = grp[gu + 1] - grp[gu]; if (du > 2.5 * lastMode) break; dLo = Math.Min(dLo, du); dHi = Math.Max(dHi, du); un++; gu++; }
                                if (un >= 6 && dHi >= 1.3 * dLo && dHi <= 2.0 * dLo && kbS > 0 && Pow2(S / kbS) && !Pow2(c / kbS)) onBeat = true;
                            }
                            if (!onBeat && whole)
                            {
                                int bk = i; double kbN = notes[i].beat;
                                while (bk > 0 && bk > i - 400 && Math.Abs(notes[bk].beat - kbN) < 0.01 * kbN) bk--;   // 같은 박 길이가 이어지는 연타의 앞까지
                                double kbP = notes[bk].beat;
                                if (kbN > 0 && Pow2(S / kbN) && !Pow2(c / kbN)) onBeat = true;
                                else if (kbP > 0 && Pow2(S / kbP) && !Pow2(c / kbP)) onBeat = true;
                            }
                            // 한 손 타수가 2% 안쪽으로 정수면 박 조건 없이도 지킨다: 연타 바로 앞 박 값이 굴림 속도 맞추려고 잠깐 바뀐 자리(Grabinschrift 10342: 35.7)에서는 박으로 판단할 수 없다(10345~ 도 7236~ 처럼 5·5. 사용자 2026-12-07).
                            // 타수 조건으로 지킬 때는 그 간격이 앞으로 두 줄어치(2×타수) 이상 고르게 이어져야 한다: 곧 간격이 바뀌는 짧은 연타(Grabinschrift 5857~5861 15.0ms 5타 뒤 16.2ms)는 지키면 뒤가 흐트러진다.
                            int evK = 0, evG = gOf[i]; while (evG + 1 < grp.Count && evK < 2 * (int)Math.Round(nS) && Math.Abs((grp[evG + 1] - grp[evG]) / lastMode - 1) < 0.04) { evK++; evG++; }
                            bool longRun = evK >= 2 * (int)Math.Round(nS);
                            // 한번 지키기 시작한 연타는 끝까지 지킨다(끝자락에서 남은 타격이 모자라 마지막 두 줄만 빨라지지 않게)
                            if (!longRun && edgeKeepAt >= 0 && i > edgeKeepAt && i - edgeKeepAt <= 12 && Math.Abs(lastMode / edgeKeepMode - 1) < 0.04 && Math.Abs(S / edgeKeepS - 1) < 1e-6) longRun = true;
                            if (half || ((onBeat || (EdgeNoBeat && Math.Round(nS) >= 3)) && whole && longRun)) { c = S; if (!half) { edgeKeepAt = i; edgeKeepMode = lastMode; edgeKeepS = S; } if (StatLog != null) StatLog.Add(notes[i].tile + " edgekeep"); }
                        }
                        else if (S < sMin * EdgeTol && Math.Abs(Math.Log(c / (2 * S))) < 0.05 && c / 2 >= sMin * 0.97)
                        {
                            // 고른 연타일 때만(뒤의 여섯 간격이 모두 같은 간격): 40·20·20 처럼 섞인 악구는 2배 칸이 맞다
                            int gq = gOf[i], evenN = 0;
                            while (gq + 1 < grp.Count && evenN < 6 && Math.Abs((grp[gq + 1] - grp[gq]) / lastMode - 1) < 0.08) { evenN++; gq++; }
                            int fwdN = evenN; gq = gOf[i];
                            while (gq > 0 && evenN < 6 && Math.Abs((grp[gq] - grp[gq - 1]) / lastMode - 1) < 0.08) { evenN++; gq--; }   // 연타 끝자락에서는 앞쪽도 센다
                            if (evenN >= 6 && fwdN >= 2) { c = S; if (StatLog != null) StatLog.Add(notes[i].tile + " edgehold"); }
                        }
                    }
                    // 셋잇단(한 박에 3타)인데 박 머리마다 붙은 타격이 하나 더 있으면(13ms 쌍) 한 박 = 한 손으로는 4타를 굴려야 한다: 반 박 칸(간격의 1.5배)이 2키 한계 안이면 그 칸으로 쳐서
                    // 뒤 단계(2-0h)가 2타·2타로 나눌 수 있게 한다(One One (low detail) 2277~2292: 53ms 셋잇단 + 머리 쌍, 160ms 칸 4타 → 80ms 칸. 사용자 2026-12-08 "2 2로 쳐야 하는 구간").
                    if (OptTriHalf && c > 0 && !triFit && !oneKeyHit && !slowSection && S > 0 && lastMode > 0)
                        for (int thK = 0; thK < 2; thK++)
                        {
                            // 간격 후보: 가장 잘게 쪼갠 값(lastMode)과 가장 흔한 값(lastCommon). 셋잇단 한 간격이 둘로 쪼개진 자리(27+27 = 53)에서는 잘게 쪼갠 값이 27이라 흔한 값 쪽을 봐야 한다.
                            double thM = thK == 0 ? lastMode : lastCommon;
                            if (thM <= 0 || (thK == 1 && Math.Abs(Math.Log(lastCommon / lastMode)) < 0.05)) continue;
                            if (!(thM < sMin * 0.999 && 1.5 * thM >= sMin * 0.999 && (Math.Abs(S / thM - 3) < 0.15 || Math.Abs(S / thM - 1.5) < 0.08))) continue;
                            // 간격 thM 이 고르게 이어지는 범위를 앞뒤로 잰다. 한 간격이 둘로 쪼개진 자리도 한 간격으로 센다(One One (low detail) 2330~2332).
                            int thG = gOf[i]; var thU = new List<int> { thG }; int thFwd = 0;
                            for (int q = thG; q + 1 < grp.Count; )
                            {
                                if (Math.Abs((grp[q + 1] - grp[q]) / thM - 1) < 0.05) { q++; thU.Add(q); thFwd++; }
                                else if (q + 2 < grp.Count && gSize[q + 1] == 1 && Math.Abs((grp[q + 2] - grp[q]) / thM - 1) < 0.05) { q += 2; thU.Add(q); thFwd++; }
                                else break;
                            }
                            for (int q = thG; q > 0; )
                            {
                                if (Math.Abs((grp[q] - grp[q - 1]) / thM - 1) < 0.05) { q--; thU.Insert(0, q); }
                                else if (q > 1 && gSize[q - 1] == 1 && Math.Abs((grp[q] - grp[q - 2]) / thM - 1) < 0.05) { q -= 2; thU.Insert(0, q); }
                                else break;
                            }
                            if (thU.Count - 1 < 6 || thFwd < 2) continue;
                            int thFirst = -1, thN2 = 0; bool thOk = true;
                            for (int q = 0; q < thU.Count && thOk; q++)
                        {
                            int sz = gSize[thU[q]]; if (sz > 2) thOk = false;
                            else if (sz == 2)
                            {
                                if (thFirst < 0) thFirst = q; else if ((q - thFirst) % 3 != 0) thOk = false; thN2++;
                                // 붙은 타격이어야 한다(간격의 15% 이상 떨어진 쌍). 동시에 치는 동타(0~수 ms)는 한 번에 누르는 것이라 4타 굴림이 아니다(INVERSION 689·1KXYZ∅ 4112).
                                int thJ = i; while (thJ > 0 && gOf[thJ - 1] >= thU[q]) thJ--; while (thJ < N - 1 && gOf[thJ] < thU[q]) thJ++;
                                if (thJ + 1 >= N || gOf[thJ + 1] != thU[q] || notes[thJ + 1].t - notes[thJ].t < 0.15 * thM) thOk = false;
                            }
                        }
                            if (thOk && thN2 >= 2 && Math.Abs(Math.Log(c / (1.5 * thM))) > 1e-6) { c = 1.5 * thM; if (StatLog != null) StatLog.Add(notes[i].tile + " trihalf"); break; }
                        }
                    // 붙은 뭉치 + 긴 쉼이 되풀이되는 박(40ms·120ms = 160ms)은 스윙 판정으로 칸이 두 배(한 박 = 한 손 번갈아)가 되는데, 뭉치가 지금 칸의 앞 절반에 다 들어가고 나머지는 쉼이면
                    // 지금 칸을 지킨다: 뭉치가 늘 같은 손 칸에 떨어져 정박 뭉치를 한 손이 이어 친다(One One (low detail) 2270~2275: 오·왼 → 오·오. 사용자 2026-12-08 "오른손 고정 아님?"). 같은 손이 다시 치는 주기가 1키 기준 안일 때만.
                                        if (OptSwRestKeep && c > 0 && S > 0 && !triFit && !slowSection && Math.Abs(Math.Log(c / (2 * S))) < 0.05 && S >= sMin * 0.999 && 2 * S >= sOne * 0.999)
                    {
                        // 뭉치(지금 칸의 앞 절반 안에 3타 이상) → 쉼 → 다음 박 머리가 두 박 이어지는지 직접 센다. 한번 확인하면 그 두 박이 끝날 때까지 지킨다.
                        bool srOk = t < swRestUntil;
                        if (!srOk && (i == 0 || t - notes[i - 1].t >= 0.9 * S))
                        {
                            int srJ = i; srOk = true;
                            for (int srP = 0; srP < 2 && srOk; srP++)
                            {
                                double srH = notes[srJ].t; int srCn = 0;
                                while (srJ < N && notes[srJ].t - srH <= 0.55 * S) { srCn++; srJ++; }
                                if (srCn < 3 || srJ >= N || Math.Abs((notes[srJ].t - srH) / (2 * S) - 1) > 0.05) srOk = false;
                            }
                            if (srOk) swRestUntil = t + 4 * S * 0.97;
                        }
                        if (srOk) { c = S; if (StatLog != null) StatLog.Add(notes[i].tile + " swrestkeep"); }
                    }
                    // 박 앞의 꾸밈음(정박 타격 바로 앞에 붙은 타격: 45도 타일 등)은 간격을 재는 기준이 아니다: 꾸밈음 쌍은 둘째 타격(정박)의 시각으로 보고, 그렇게 본 타격들이 지금 칸 간격으로 고르게 이어지면 칸을 지킨다.
                    // 쌍의 첫 타격으로 재면 71·119ms 가 번갈아 나와 칸이 계속 바뀌고 같은 손이 연달아 친다(MAXIMUM BLASTER 1921~1932. 사용자 2026-12-08 "45도짜리 왼손으로"). 꾸밈음을 정박과 같은 칸에 넣는 것은 뒤 단계(2-0h)가 한다.
                    if (OptPickupKeep && S > 0 && S >= sMin * 0.999 && PickupRun(notes, gOf, gSize, i, S, out int pkEnd) >= 4)
                    {
                        if (c > 0 && Math.Abs(Math.Log(c / S)) > 1e-6 && StatLog != null) StatLog.Add(notes[i].tile + " pickupkeep");
                        c = S; slowSection = false; triFit = false;
                        for (int q = i; q <= pkEnd && q < N; q++) pkRun[q] = true;   // 2-0h 는 이 구간 안의 쌍만 옮긴다
                    }
                    // 붙은 2타(플램, 32ms)가 긴 쉼(159ms)을 두고 되풀이되면 스윙으로 보고 두 간격의 합을 칸으로 잡는데, 그 칸이 "긴 간격의 앞 타격"에서 시작하면 줄이 [낱개 · 159ms 뒤 타격] / [32ms 뒤 타격 · …]으로 잘려
                    // 붙은 2타가 두 손으로 갈리고, 159ms 떨어진 두 타격이 한 손 2키(검지 + 중지)가 된다. 긴 간격이 붙은 간격의 3배 이상이면 붙은 2타가 한 묶음이다: 긴 간격 앞의 타격에서는 칸을 바꾸지 않고
                    // 다음 타격(붙은 2타의 머리)에서 바꾼다(MAXIMUM BLASTER 2032~2036·2199~2203: 오2(=·PgDn) 왼2 → 오1 오2 오2. 사용자 2026-12-08 "중지 안 써도 되는데 중지 쓰고 꼬임").
                    if (OptSwPhase && c > 0 && S > 0 && Math.Abs(Math.Log(c / S)) > TolSwitch && lastSwA > 0 && lastSwB > 0 && gOf[i] + 1 < grp.Count)
                    {
                        double spLo = Math.Min(lastSwA, lastSwB), spHi = Math.Max(lastSwA, lastSwB);
                        if (spHi >= 3 * spLo && spLo < 0.75 * sMin && Math.Abs(Math.Log((grp[gOf[i] + 1] - grp[gOf[i]]) / spHi)) < 0.05) { c = 0; if (StatLog != null) StatLog.Add(notes[i].tile + " swphase"); }
                    }
                    // 박에 맞는 칸 지키기: 지금 칸이 채보 박의 2배수(1/4박 등)인데 새 칸은 아니고(1/3박), 그 근거가 2키 한계보다 빠른 연타(칸에 여러 타가 들어가는 묶음 선택)일 뿐이면
                    // 3타씩 묶는 칸(= 박의 2배수)을 쓴다. 1/3박 칸은 한 박에 3칸이라 박마다 손이 뒤집혀, 그 뒤 악구의 정박이 부손에 떨어진다
                    // (Phantigma 93~99 → 100 왼손 시작, 2930~2989 → 3104 왼손 시작. 사용자 2026-12-08 "오른손이 자연스러운데").
                    if (OptBeatKeep3 && c > 0 && S > 0 && S >= sMin * 0.999 && Math.Abs(Math.Log(c / S)) > TolSwitch && !oneKeyHit && lastMode > 0 && lastMode < sMin * 0.999 && notes[i].beat > 0
                        && Pow2x(S / notes[i].beat, 0.03) && !Pow2x(c / notes[i].beat, 0.03))
                    {
                        int bkG0 = gOf[i]; string bkWhy = t < bkUntil ? "h" : null;
                        // (가) 강세 뭉치: 앞으로 2박(8칸) 안에 3타 이상 붙은 뭉치가 3번 이상 있고 모두 지금 칸 눈금 위(이 타격 기준)에 있으며, 새 칸 눈금에는 안 맞는 것이 있다.
                        {
                            int hN = 0; bool onS = true, onC = true; double hLast = 0;
                            for (int q = bkG0; q < grp.Count && grp[q] - grp[bkG0] < 8 * S * 1.01; q++)
                            {
                                if (gSize[q] < 3) continue;
                                double oS = (grp[q] - grp[bkG0]) / S, oC = (grp[q] - grp[bkG0]) / c;
                                hN++; hLast = grp[q]; if (Math.Abs(oS - Math.Round(oS)) > 0.08) onS = false; if (Math.Abs(oC - Math.Round(oC)) > 0.08) onC = false;
                            }
                            if (bkWhy == null && hN >= BeatKeepHeads && onS && !onC && gSize[bkG0] >= 3 && Math.Abs(S / lastMode - 3) < 0.1 && Math.Abs(c / lastMode - 4) < 0.15) {
                                // 그 사이가 지금 칸의 1/3 간격으로 촘촘히 채워져 있어야 한다(간격의 70% 이상). 2/3칸 간격으로 듬성듬성한 악구(INVERSION 7961~)는 3분할 칸이 맞다.
                                int dN = 0, dM = 0;
                                for (int q = bkG0; q + 1 < grp.Count && grp[q + 1] <= hLast + 0.001; q++) { dN++; if (Math.Abs((grp[q + 1] - grp[q]) / lastMode - 1) < 0.08) dM++; }
                                if (dN >= 6 && dM * 10 >= dN * 7) { bkWhy = "a"; bkUntil = hLast - 0.5 * S; }
                            }
                        }
                        // (나) 칸에 딱 맞는 굴림: 고른 간격(지금 칸의 1/3)으로 6번 이상 이어지는 굴림이, 시작부터 굴림 뒤 첫 타격까지 지금 칸으로는 딱 떨어지고(3칸 등) 새 칸으로는 안 떨어진다.
                        if (bkWhy == null && Math.Abs(S / lastMode - 3) < 0.1)
                        {
                            int r0 = bkG0, r1 = bkG0;
                            while (r0 > 0 && Math.Abs((grp[r0] - grp[r0 - 1]) / lastMode - 1) < 0.06) r0--;
                            while (r1 + 1 < grp.Count && Math.Abs((grp[r1 + 1] - grp[r1]) / lastMode - 1) < 0.06) r1++;
                            if (r1 - r0 >= 6 && r1 + 1 < grp.Count && (r0 == 0 || grp[r0] - grp[r0 - 1] > 1.5 * lastMode))
                            {
                                double spS = (grp[r1 + 1] - grp[r0]) / S, spC = (grp[r1 + 1] - grp[r0]) / c, phS = (grp[bkG0] - grp[r0]) / lastMode;
                                if (spS < 8.5 && Math.Abs(spS - Math.Round(spS)) < 0.06 && Math.Abs(phS - Math.Round(phS)) < 0.2 && spC > 0 && grp[r1 + 1] - grp[r1] > 1.5 * lastMode) bkWhy = "b";
                            }
                        }
                        // (다) 한 박짜리 6연음: 붙은 쌍(머리)에서 시작해 지금 칸의 2/3 간격이 정확히 6번(= 4칸) 이어지고 다시 붙은 쌍(다음 머리)에서 끝난다. 새 칸(1/3박)으로는 3칸이라 다음 머리의 손이 뒤집힌다.
                        if (bkWhy == null && gSize[bkG0] >= 2)
                        {
                            double m6 = S / 1.5; int q6 = bkG0, n6 = 0;
                            while (q6 + 1 < grp.Count && n6 < 7 && Math.Abs((grp[q6 + 1] - grp[q6]) / m6 - 1) < 0.06) { n6++; q6++; }
                            if (n6 == 6 && gSize[q6] >= 2) { bool mid = true; for (int q = bkG0 + 1; q < q6; q++) if (gSize[q] != 1) mid = false; if (mid) bkWhy = "c"; }
                        }
                        if (bkWhy != null) { c = 0; if (StatLog != null) StatLog.Add(notes[i].tile + " beatkeep3" + bkWhy); }
                    }
                    // 지금 칸에 그 연타가 1.5묶음씩 들어가는 자리(= 그대로 두면 셋잇단처럼 1·2로 갈라 치게 됨)에서만, 2묶음 칸으로 바꾸는 것을 허락한다.
                    bool ev34 = OptAccentTake && OptAccent34 && lastAccentEven && c > 0 && lastMode > 0 && !sTri && Math.Abs(S / lastMode - 3) < 0.16 && Math.Abs(c / lastMode - 4) < 0.2 && EvenChordRun(grp, gOf[i], lastMode) >= Accent34Min;
                    bool evenWant = ev34 || (OptAccentTake && lastAccentEven && c > 0 && lastMode > 0 && Math.Abs(S / lastMode - 1.5) < 0.08 && Math.Abs(c / lastMode - 2) < 0.1);   // 3묶음 칸 → 4묶음 칸도 같다(사용자 2026-12-06: "짝수 동타는 4키")
                    curS = 0;
                    // 순간 손속 천장: 고른 낱개 연타가 한 손 키를 다 쓰는 묶음(8타)으로 끊기면 천장 안의 더 작은 묶음(4타·6타)을 쓴다.
                    if (burstOn && OptBurstFit && c > 0)
                    {
                        int be = -1;
                        double cb = triFit || oneKeyHit ? c : BurstFit(grp, gSize, gOf[i], c, lastMode, sBurst, handCap, out be);
                        if (cb != c)
                        {
                            if (StatLog != null && Math.Abs(Math.Log(cb / S)) > TolSwitch) StatLog.Add(notes[i].tile + " burstfit " + Math.Round(c / lastMode) + ">" + Math.Round(cb / lastMode));
                            c = cb; burstEnd = be; burstS = cb;
                        }
                        // 그 연타의 마지막 타격(뒤 간격이 길다)이 아직 칸 안에 있으면 여기서 칸 길이를 바꾸지 않는다: 바꾸면 끝 타격 하나만 따로 떨어진다(4·4·4·3 + 1).
                        else if (gOf[i] == burstEnd && burstS > 0 && Math.Abs(Math.Log(S / burstS)) < TolSwitch && notes[i - 1].slot == slot && (t - s0) / S < InSlot) c = 0;
                    }
                    // 5잇단·7잇단 뭉치의 길이가 지금 치는 칸, 또는 조금 전(48타 이내)에 치던 더 긴 칸과 같으면 그 뭉치는 한 박짜리다:
                    // 4타씩 끊는 칸으로 바꾸지 않고 그 박자 칸을 쓴다. 낯선 길이의 뭉치는 예전처럼 둔다.
                    bool tupFit = false, unitForced = false, wantForce = false; int wantKind = 0; double want = 0;   // want: 뭉치·단위 반복이 요구하는 칸 길이
                    if (c > 0 && lastTupS > 0)
                    {
                        bool known = Math.Abs(Math.Log(lastTupS / S)) < TolSwitch;
                        for (int h = hist.Count - 1; !known && lastTupS > S && h >= 0 && h >= hist.Count - 4 && i - histAt[h] <= 48; h--)
                            if (Math.Abs(Math.Log(lastTupS / hist[h])) < TolSwitch) known = true;
                        if (known) { c = lastTupS; tupFit = true; triFit = false; slowSection = false; }
                    }
                    double common = lastCommon, fine = lastFine > 0 ? lastFine : lastCommon;
                    // 스윙의 두 간격이 지금 칸의 1/4 눈금 위에 있으면(예: 54ms·109ms를 109ms 칸에서) 그 칸에 잘 맞는 박자다.
                    bool swingOnGrid = lastSwA > 0 && OnQuarter(lastSwA, S) && OnQuarter(lastSwB, S);
                    bool forced = false;
                    if (pendC > 0 && t - notes[i - 1].t >= 0.012)
                    {
                        if (c <= 0) { c = pendC; slowSection = pendSlow; triFit = pendTri; forced = true; unitForced = pendUnit; }
                        pendC = 0;
                    }
                    // 떨어진 뭉치가 같은 주기로 이어지면(뭉치 → 쉼 → 뭉치 …) 그 주기가 한 손이 한 번에 치는 길이다:
                    // 손속 유지(1.33배·1.5배 차이)를 따지지 않고 그 주기를 칸으로 쓴다(100ms 칸에 75ms 주기 뭉치를 넣으면 5+3 / 2+5로 갈린다).
                    if (OptClusterS && !forced && !tupFit)
                    {
                        double clP = ClusterPeriod(notes, i, handCap, sMin);
                        // 주기가 지금 칸의 정수배·정수분의 일이면 뭉치가 늘 칸의 같은 자리에 오므로 그대로 둔다.
                        double clR = clP > S ? clP / S : S / Math.Max(clP, 1e-9);
                        if (clP >= sMin * 0.999 && Math.Abs(clR - Math.Round(clR)) > 0.1)
                        { want = clP; wantKind = 1; if (StatLog != null) StatLog.Add(notes[i].tile + " clusterS"); }
                    }
                    // "동타 + 낱개"가 한 손의 한계보다 빠른 주기로 되풀이되면 두 단위(동타·낱개·동타·낱개)가 한 손의 한 번이다:
                    // 한 칸에 1.5단위씩 들어가면 칸마다 동타·낱개·동타 / 낱개·동타·낱개로 갈려, 낱개(새끼손가락)로 시작하는 칸이 생긴다.
                    if (OptUnitS && want <= 0 && !forced && !tupFit && (i == 0 || gOf[i - 1] != gOf[i]) && gSize[gOf[i]] >= 2 && 2 * (gSize[gOf[i]] + 1) <= handCap)
                    {
                        double uP = UnitPeriod(grp, gSize, gOf[i]);
                        if (uP > 0 && uP < sMin * 0.999 && 2 * uP >= sMin * 0.999 && Math.Abs(Math.Log(2 * uP / S)) > TolSwitch)
                        { want = 2 * uP; wantKind = 2; if (StatLog != null) StatLog.Add(notes[i].tile + " unitS"); }
                    }
                    // 평소 판단도 같은 칸을 가리키면 평소대로 맡기고(그래도 안 바꾸면 그때 바꾼다), 다른 칸을 가리키면 요구하는 칸으로 바꾼다.
                    if (want > 0)
                    {
                        if (c <= 0 || Math.Abs(Math.Log(c / want)) > TolSwitch) { c = want; forced = true; unitForced = true; slowSection = false; triFit = false; }
                        else wantForce = true;
                    }
                    if (c > 0 && Math.Abs(Math.Log(c / S)) <= TolSwitch) { sBeat = notes[i].beat; sRef = c; sFresh = c; }   // 지금 칸이 채보와 맞는 자리: 이때의 BPM을 기억해 둔다
                    if (c > 0 && Math.Abs(Math.Log(c / S)) > TolSwitch)
                    {
                        double r = Math.Abs(Math.Log(c / S));
                        bool triplet = Math.Abs(r - Math.Log(1.5)) < TolTrip || Math.Abs(r - Math.Log(4.0 / 3)) < TolTrip;
                        bool tripRaw = triplet;
                        // "1.5배 빨라지면 손속 유지(2키→3키)"는 낱개 연타 이야기다. 동타가 이어지는 구간이면 한 칸에 동타 1.5개씩 들어가
                        // 손마다 개수가 들쭉날쭉해지므로, 그때는 2배수 칸으로 다시 잡는다.
                        // 동타 하나하나를 양손이 번갈아 칠 수 없을 만큼 빠를 때(다음 동타까지가 2키 한계보다 짧을 때)만 해당한다.
                        if (triplet && OptChordBin && lastMode > 0 && S / lastMode > 1.3 && S / lastMode < 1.7
                            && gOf[i] + 1 < grp.Count && grp[gOf[i] + 1] - grp[gOf[i]] < sMin * 0.999)
                        {
                            int ch = 0, tot = 0;
                            for (int q = gOf[i]; q < grp.Count && q < gOf[i] + 8; q++) { tot++; if (gSize[q] > 1) ch++; }
                            // 그 박자가 한동안 이어질 때만(조금 뒤에서 다시 재도 같은 칸 길이) 바꾼다. 서너 타짜리 짧은 악구는 그대로 둔다.
                            bool stable = false;
                            if (gOf[i] + 6 < grp.Count)
                            {
                                double keepMode = lastMode;
                                double c2 = Target(grp, gOf[i] + 6, sMin, false, out _, out _);
                                stable = c2 > 0 && Math.Abs(Math.Log(c2 / c)) < 0.06;
                                lastMode = keepMode; oneKeyHit = false;
                            }
                            if (ch * 2 > tot && stable) triplet = false;
                        }
                        bool slowBack = false, slowUsed = false;   // slowUsed: 점음표 칸에서 예전 손속으로 돌아가는 규칙이 실제로 전환을 만들었는가
                        bool back = Math.Abs(Math.Log(c / prevS)) < 0.06;   // 셋잇단 전에 치던 손속으로 돌아가는 것이면 바로 되돌린다
                        // "손속 유지"는 앞으로 올 타격이 지금 칸에 고르게 들어갈 때만 뜻이 있다(칸 하나에 2·3·4…개, 또는 1.5개 = 2121).
                        //  - 고르게 들어가면: 유지한다. 예전 손속으로 "되돌리기"도 하지 않는다(셋잇단 연타는 한 손 3키씩 교대).
                        //  - 안 들어가면(각도로 느려지는 변속 등): 타격이 칸과 어긋나 손 순서가 들쭉날쭉해지므로 새 칸으로 바꾼다.
                        if (OptFit && triplet && common > 0)
                        {
                            // 예전 손속으로 되돌리지 않는 경우: 새 타격이 지금 칸에 정수 개로 딱 들어갈 때(셋잇단 연타 = 한 손 3키씩).
                            // 1.5개씩 들쭉날쭉 들어가면 되돌리는 편이 고르므로 되돌린다.
                            // 또 동타가 일정한 간격으로 찍히는 악구(동타+낱개 반복)면 그 간격이 맞는 칸을 따른다.
                            // 단, 지금 칸이 느린 교대 구간(점음표 리듬처럼 한 칸에 한 타)에서 잡힌 것이면 손가락 수의 기준이 못 된다:
                            // 빠른 연타가 다시 시작되면 그 전에 치던 손속으로 돌아간다. 채보의 박 길이로 확인한다: 돌아갈 칸은 박의 2배수(1·2·4박)이고
                            // 지금 칸은 아닐 때만(예: 3/4박짜리 점음표 칸). 느린 구간의 칸이 박과 맞으면 거기에 셋잇단이 온 것이므로 그대로 둔다.
                            slowBack = OptSlowBack && sSlow && back && gOf[i] + 1 < grp.Count && grp[gOf[i] + 1] - grp[gOf[i]] < sMin * 0.999 && Pow2(c / notes[i].beat) && !Pow2(S / notes[i].beat);
                            if ((FitMode & 1) != 0 && back)
                            {
                                double q = S / common;
                                double qf = S / fine;
                                bool whole = q > 0.9 && Math.Abs(q - Math.Round(q)) < 0.07 && qf > 0.9 && Math.Abs(qf - Math.Round(qf)) < 0.07 * Math.Max(1, qf / 3);
                                int c1 = -1, c2 = -1, c3 = -1, singles = 0;
                                for (int g2 = gOf[i]; g2 < grp.Count && g2 < gOf[i] + 12; g2++)
                                {
                                    if (gSize[g2] < 2) { singles++; continue; }
                                    if (c1 < 0) c1 = g2; else if (c2 < 0) c2 = g2; else if (c3 < 0) c3 = g2;
                                }
                                bool accent = false;      // 동타 간격이 지금 칸에는 안 맞고 돌아갈 칸에는 맞는가
                                if (c3 >= 0 && singles >= 2 && Math.Abs(Math.Log((grp[c3] - grp[c2]) / (grp[c2] - grp[c1]))) < 0.06)   // 동타가 같은 간격으로 세 번 이상
                                {
                                    double D = grp[c2] - grp[c1], qs = D / S, qc = D / c;
                                    accent = Math.Abs(qs - Math.Round(qs)) > 0.1 && qc > 0.9 && Math.Abs(qc - Math.Round(qc)) < 0.07;
                                }
                                if (whole && !accent) { if (slowBack) slowUsed = true; else back = false; }
                            }
                            if ((FitMode & 2) != 0 && !back && ((S / common < 0.9 && !swingOnGrid) || Math.Abs(S / common - 4.0 / 3) < 0.04)) { back = true; if (StatLog != null) StatLog.Add(notes[i].tile + " f2 run"); }
                        }
                        // 지금 칸이 느린 1키 구간에서 잡힌 것(간격의 절반)이면 손속의 기준이 못 된다: 빠른 연타가 시작되면 "1.5배 차이는 손속 유지"를 따지지 않고 새 칸으로 바꾼다
                        // (187ms 간격 1키 뒤의 31ms 연타를 94ms 칸에 3타씩 넣어 셋잇단처럼 치지 않게).
                        bool fromOne = OptOneOut && sOneKey && !oneKeyHit && triplet && lastMode > 0 && lastMode < sMin * 0.999;
                        if (fromOne && StatLog != null) StatLog.Add(notes[i].tile + " oneout");
                        // 쉼 뒤에 새로 시작하는 연타는 지켜 줄 손속이 없다: 두 칸 넘게 쉬고 시작하는데 그 연타가 지금 칸에 정수 개로 안 들어가면(5.33타 등) "1.33배·1.5배 차이는 손속 유지"를 따지지 않고 새 칸으로 바꾼다
                        // (MAXIMUM BLASTER 215~: 127ms 칸을 지켜 5·5·2 → 95ms 칸 4·4·2·2. 사용자 2026-12-08). 정수 개로 들어가는 셋잇단 연타(한 손 3키씩)는 그대로 둔다.
                        // 더 짧은 칸으로 바꿀 때만(한 손 타수가 줄어드는 쪽): 더 긴 칸으로 바꾸는 쪽은 INVERSION 6153~(75ms 칸 6·6·6, 통과)이 8·8 로 바뀐다.
                        double rtQ = fine > 0 ? S / fine : 0;
                        bool restTake = OptRestTake && triplet && c < S * 0.95 && i > 0 && t - notes[i - 1].t >= 2 * S * 0.97 && rtQ > 0.9 && Math.Abs(rtQ - Math.Round(rtQ)) >= 0.07 * Math.Max(1, rtQ / 3) && Math.Abs(rtQ - 1.5) >= 0.07;
                        if (restTake && StatLog != null) StatLog.Add(notes[i].tile + " resttake");
                        bool take = forced || slowSection || !triplet || triFit || sTri || back || tupFit || fromOne || evenWant || restTake;
                        if (!take && wantForce) { take = true; forced = true; unitForced = true; }
                        if (take && OptDeferFine && c < DeferFineRatio * S && S >= sMin * 0.999 && sOne < 1e6 && S < sOne * 0.999 && i > 0 && i + 1 < N
                            && (OptDeferFineGrp && gOf[i] > 0 && gOf[i] + 1 < grp.Count
                                ? Math.Abs(Math.Log((grp[gOf[i] + 1] - grp[gOf[i]]) / S)) < 0.06 && Math.Abs(Math.Log((grp[gOf[i]] - grp[gOf[i] - 1]) / S)) < 0.06      // 동타(플램)가 끼어도 묶음 시작끼리 잰다
                                : Math.Abs(Math.Log((notes[i + 1].t - t) / S)) < 0.06 && Math.Abs(Math.Log((t - notes[i - 1].t) / S)) < 0.06))
                        { take = false; if (StatLog != null) StatLog.Add(notes[i].tile + " deferfine"); }
                        // 뭉치의 꼬리(앞 타격에 20ms 안으로 붙고 뒤는 0.4칸 이상 빈 타격)가 이미 시작된 칸의 앞쪽에 있는데 거기서 칸을 바꾸려는 경우: 바로 뒤의 뭉치 두 개가
                        // 지금 칸에는 맞고(첫째는 칸의 시작 자리, 둘째는 반 칸 자리까지) 새 칸에는 안 맞으면 바꾸지 않는다. 꼬리에서 다음 타격까지의 간격 하나만 보고
                        // 잡힌 칸이다(동타 바로 뒤 18ms 의 낱개에서 71→95ms 로 바꿨다가 다음 타격에서 되돌아온 예). 꼬리 타격 하나가 새 칸이 되면
                        // 한 박 안에 칸이 하나 더 생겨 그 뒤로 주손이 뒤집힌다.
                        if (take && !forced && OptTailStay && !oneKeyHit && i > 0 && i + 1 < N && notes[i - 1].slot == slot && t - notes[i - 1].t < 0.020 && notes[i + 1].t - t >= 0.4 * S && (t - s0) / S < InSlot)
                        {
                            bool oldOk = true, newOk = true; int ns = 0;
                            for (int q = i + 1; q < N && ns < 2 && notes[q].t - t <= 4.1 * S; q++)
                            {
                                if (notes[q].t - notes[q - 1].t < 0.4 * S) continue;
                                ns++;
                                double xo = (notes[q].t - s0) / S, xn = (notes[q].t - t) / c;
                                if (ns == 1 ? (Math.Round(xo) < 1 || Math.Abs(xo - Math.Round(xo)) > StayFitTol) : Math.Abs(2 * xo - Math.Round(2 * xo)) > 2 * StayFitTol) oldOk = false;
                                if (Math.Abs(xn - Math.Round(xn)) > 0.2) newOk = false;
                            }
                            if (ns >= 2 && oldOk && !newOk) { take = false; if (StatLog != null) StatLog.Add(notes[i].tile + " tailstay"); }
                        }
                        // 긴 쉼(2칸 이상) 바로 앞의 짧은 꼬리(1.5칸 이내)에서는 이미 시작한 칸을 반 칸도 안 돼서 잘라 가며
                        // 박에 맞는 지금 칸을 박에 안 맞는 새 칸으로 바꾸지 않는다(쉼 직전 한두 박이 극단적으로 잘려 손 교대·키 배정이 꼬임).
                        if (take && !forced && OptRestTailKeep && !oneKeyHit && !slowSection && !triFit && !sTri
                            && i > 0 && notes[i - 1].slot == slot && (t - s0) < 0.5 * S
                            && notes[i].beat > 0 && Pow2(S / notes[i].beat) && !Pow2(c / notes[i].beat))
                        {
                            int rq = i;
                            while (rq + 1 < N && notes[rq + 1].t - notes[rq].t < 2 * S * 0.97 && notes[rq + 1].t - t <= 1.5 * S + 0.005) rq++;
                            if (rq + 1 < N && notes[rq + 1].t - notes[rq].t >= 2 * S * 0.97 && notes[rq].t - t <= 1.5 * S + 0.005)
                            { take = false; if (StatLog != null) StatLog.Add(notes[i].tile + " resttailkeep"); }
                        }
                        // 바로 뒤의 동타·뭉치들이 지금 칸에는 딱딱 맞고 새 칸에는 안 맞으면 칸을 바꾸지 않는다
                        // (긴 뭉치 하나 때문에 한두 칸만 다른 박자로 갔다 오면 칸 수가 하나 어긋나 그 뒤로 주손이 뒤집힌다).
                        // 뭉치의 첫 타격 = 앞 간격이 0.4칸 이상인 타격. 그런 타격이 8칸 안에 StayFitN개 있을 때만 본다(틈 없는 연타는 해당 없음).
                        if (take && !forced && OptStayFit && i < stayUntil && !(slowSection || !triplet || triFit || sTri || tupFit || fromOne)) take = false;
                        else if (take && !forced && OptStayFit && c > S && !(slowSection || !triplet || triFit || sTri || tupFit || fromOne))   // "되돌리기"만으로 바꾸려는 경우
                        {
                            bool oldOk = true, newOk = true; int ns = 0;
                            for (int q = i + 1; q < N && ns < StayFitN && notes[q].t - t <= 8.1 * S; q++)
                            {
                                if (notes[q].t - notes[q - 1].t < 0.4 * S) continue;
                                ns++;
                                double xo = (notes[q].t - s0) / S, xn = (notes[q].t - t) / c;
                                if (Math.Abs(2 * xo - Math.Round(2 * xo)) > 2 * StayFitTol) oldOk = false;   // 반 칸 자리까지는 맞는 것으로 본다
                                if (Math.Abs(xn - Math.Round(xn)) > 0.2) newOk = false;
                            }
                            if (ns >= StayFitN && oldOk && !newOk) { take = false; stayUntil = i + 1; while (stayUntil < N && notes[stayUntil].t - notes[stayUntil - 1].t < 0.4 * S) stayUntil++; if (StatLog != null) StatLog.Add(notes[i].tile + " stayfit"); }
                        }
                        // 뭉치 주기·단위 반복 때문에 바꿔 둔 칸은 그 되풀이가 이어지는 동안 유지한다(되풀이의 안쪽 타격에서 예전 칸으로 돌아가지 않게).
                        // 되풀이의 첫 타격(뭉치의 첫 타격 / 동타)에 와서 다음 것이 같은 주기로 오지 않을 때만 평소 판단으로 돌아간다.
                        if (OptExcur && exS > 0 && !unitForced && take && Math.Abs(Math.Log(S / exS)) < 1e-6)
                        {
                            bool hold = true;
                            if (exKind == 1)
                            {
                                int ce1 = (i == 0 || t - notes[i - 1].t >= ClusterGap) ? ClusterEnd(notes, i, handCap) : -1;
                                if (ce1 >= 0) hold = ce1 + 1 < N && Math.Abs(Math.Log((notes[ce1 + 1].t - t) / exS)) < 0.05 && ClusterEnd(notes, ce1 + 1, handCap) >= 0;
                                else hold = InCluster(notes, i, handCap);
                            }
                            else
                            {
                                int g0 = gOf[i];
                                bool gStart = i == 0 || gOf[i - 1] != g0;
                                if (gStart && gSize[g0] >= 2) hold = g0 + 2 < grp.Count && gSize[g0 + 1] == 1 && gSize[g0 + 2] == gSize[g0] && Math.Abs(Math.Log((grp[g0 + 2] - grp[g0]) / (exS / 2))) < 0.05;
                                else hold = gStart && gSize[g0] == 1 && g0 >= 1 && gSize[g0 - 1] >= 2;      // 단위 안의 낱개
                            }
                            if (hold) { take = false; if (StatLog != null) StatLog.Add(notes[i].tile + " exhold"); }
                        }
                        // 손속을 유지하려는데 지금 칸에는 새 타격이 고르게 안 들어가고, 조금 전(48타 이내)에 쓰던 칸에는
                        // 고르게 들어가면(칸 하나에 2개 이상, 새 값과 1.5배·1.33배 관계) 그 칸으로 돌아간다(같은 악구는 앞에서 친 손속 그대로).
                        if (!take && OptFit && (FitMode & 4) != 0 && !slowSection && !triFit && common > 0 && !Fits(S, common))
                        {
                            for (int h = hist.Count - 1; h >= 0 && h >= hist.Count - 4 && i - histAt[h] <= 48; h--)
                            {
                                double hs = hist[h], rp = Math.Abs(Math.Log(c / hs));
                                if (hs <= c || hs / common < 1.9 || !Fits(hs, common)) continue;   // 더 긴 칸(키 수가 느는 쪽)으로만 돌아간다
                                if (Math.Abs(rp - Math.Log(1.5)) < TolTrip || Math.Abs(rp - Math.Log(4.0 / 3)) < TolTrip)
                                {
                                    c = hs; take = Math.Abs(Math.Log(c / S)) > TolSwitch;
                                    break;
                                }
                            }
                        }
                        // 손속을 유지하려는데 지금 칸이 앞으로 올 간격의 정수배가 아니고(예: 25ms 간격에 68.7ms 칸 = 2.75개), 10% 안쪽으로만 고치면
                        // 정수배가 되고(75ms = 3개, 한 칸 4개 이하) 채보의 박으로 봐도 고친 칸만 박의 2배수이면 칸 길이를 그 값으로 맞춘다. 지금 칸이 변속 자리의 어중간한 간격 하나로 잡힌 경우다:
                        // 그대로 두면 칸이 조금씩 밀리다 한 칸을 건너뛰어 같은 손이 연달아 친다(막 누른 키를 못 써서 엄지만 따로 침).
                        bool snapFit = false;
                        if (!take && OptSnapFit && triplet && !forced && !slowSection && !triFit && exS <= 0 && common > 0 && !Fits(S, common))
                        {
                            double sk = Math.Round(S / common), sn = sk * common;
                            if (sk >= 2 && sk <= SnapFitK && sn >= sMin * 0.999 && Math.Abs(Math.Log(sn / S)) < SnapFitMax && Math.Abs(S / common - sk) > SnapFitMin && notes[i].beat > 0 && !Pow2(S / notes[i].beat) && Pow2(sn / notes[i].beat))
                            { c = sn; take = true; snapFit = true; if (StatLog != null) StatLog.Add(notes[i].tile + " snapfit " + (S * 1000).ToString("0.0") + "->" + (sn * 1000).ToString("0.0")); }
                        }
                        // 박자 유지(홀수 잇단): 한계보다 빠른 연타가 시작돼 4타씩 끊는 칸으로 바꾸려는데, 그 연타가 지금 칸에 정확히 5개(또는 7개)씩 들어가고
                        // 채보의 박 길이로 봐도 지금 칸이 여전히 박의 2배수(1·2·4박)인 경우(72도 5잇단처럼 BPM은 그대로 두고 각도로만 잘게 쪼갠 것)다.
                        // 박자는 그대로이고 한 칸에 들어가는 타격 수만 늘어난 것이므로 칸을 바꾸지 않는다: 한 손이 5키를 굴린다
                        // (바꾸면 5타가 4+1로 갈려 남은 1타가 다음 손으로 넘어가고 뒤가 통째로 밀린다).
                        double kq = lastMode > 0 ? sFresh / lastMode : 0; int kn = (int)Math.Round(kq);
                        // 정수로 안 나뉘는 간격이라도(예: 75ms 칸에 22.5ms 연타), 같은 간격으로 이어지는 토막 전체의 길이가 딱 반 칸의 배수이고 4칸 이하면
                        // 박자 안에서 각도로만 빠르기를 바꾼 짧은 토막이다(끝나면 다시 박에 맞아떨어짐): 이때도 칸을 유지한다.
                        bool runFit = false, runFitOld = false;
                        // 검증(Build)에서 되돌린 자리이거나 기준 판을 짜는 중이면 새 박자 유지 규칙(RunFitNext, TwoSlotFit)을 쓰지 않는다.
                        bool guardOff = guardAllOff || (guardSkip != null && guardSkip.Contains(i));
                        if (OptRunFit && lastMode > 0 && kq > 2.9 && kq <= handCap + 0.5)
                        {
                            int ra = i, rb = i;
                            while (ra > 0 && i - ra < 32 && Math.Abs(Math.Log((notes[ra].t - notes[ra - 1].t) / lastMode)) < 0.05) ra--;
                            while (rb + 1 < N && rb - i < 32 && Math.Abs(Math.Log((notes[rb + 1].t - notes[rb].t) / lastMode)) < 0.05) rb++;
                            double span = notes[rb].t - notes[ra].t, hq = span / (sFresh / 2);
                            runFit = rb - ra >= 3 && hq <= 8.1 && Math.Round(hq) >= 1 && Math.Abs(hq - Math.Round(hq)) < 0.03 * Math.Round(hq);
                            runFitOld = runFit;
                            // 원호 끝 타격 다음의 착지 타격(rb + 1)까지 포함한 길이가 반 칸 배수인 짧은 토막(예: 165도 7타 + 285도 착지 1타 = 2칸)도 같다.
                            if (!runFit && OptRunFitNext && !guardOff && rb - ra >= 3 && rb + 1 < N && notes[rb + 1].t - notes[rb].t < sFresh)
                            {
                                double span2 = notes[rb + 1].t - notes[ra].t, hq2 = span2 / (sFresh / 2);
                                runFit = hq2 <= 8.1 && Math.Round(hq2) >= 1 && Math.Abs(hq2 - Math.Round(hq2)) < 0.03 * Math.Round(hq2);
                            }
                        }
                        // 비정수 각도 연타(예: 165도 회전) 때문에 손속을 늦추면(c > sFresh) 박자와 어긋나 7~8키가 될 때,
                        // 두 칸 주기가 정수 타격으로 맞아떨어지고(5·4 / 4·3 교대) 큰 손도 6키 이하(handCap - 2)이면 기존 손속을 유지한다.
                        int m2 = (int)Math.Round(2 * kq);
                        bool twoSlotFit = OptTwoSlotFit && !guardOff && c > sFresh && lastMode > 0 && kq > 2.9
                            && (m2 + 1) / 2 <= Math.Max(4, handCap - 2) && Math.Abs(m2 / kq - 2.0) <= Tol;
                        bool keepBeat = OptKeepBeat && take && !tripRaw && !forced && !slowSection && !tupFit && !fromOne && !oneKeyHit && !sOneKey
                            && lastMode > 0 && lastMode < sMin * 0.999 && (((kn == 5 || kn == 7) && kn <= handCap && Math.Abs(kq - kn) < KeepTol * kn) || runFit || twoSlotFit)
                            && RunBeat(notes, i, out double kb) && Pow2(sFresh / kb) && !Pow2(c / kb);
                        // (오래전(BackMax타 넘게 전)에 쓰던 더 긴 칸으로 되돌아가려는 경우도 같다: 그 칸은 셋잇단 전에 치던 손속이 아니라 한참 전 악구의 것이다.)
                        // 조금 전(96타 이내)에 박자 유지로 지킨 칸이면, 예전 손속(1.33배·1.5배 차이)으로 "되돌아가는" 전환도, 채보의 박으로 보면 지금 칸이 박의 2배수이고 돌아갈 칸은 아니며
                        // 앞으로 올 간격이 지금 칸에 고르게 들어가면 하지 않는다(같은 악구가 되풀이될 때마다 칸이 75↔100으로 오가며 다르게 갈린다).
                        if (OptBackBeat && !keepBeat && take && tripRaw && back && !(OptEvenFirst && evenWant) && !forced && !slowSection && !triFit && !sTri && !tupFit && !fromOne && !oneKeyHit && !sOneKey
                            && (i - keptAt <= 96 || (BackMax > 0 && c > S && histAt.Count > 0 && i - histAt[histAt.Count - 1] > BackMax)) && common > 0 && Fits(sFresh, common) && RunBeat(notes, i, out double kb2) && Pow2(sFresh / kb2) && !Pow2(c / kb2))
                        { take = false; if (StatLog != null) StatLog.Add(notes[i].tile + " backbeat"); }
                        if (keepBeat)
                        {
                            take = false; keptAt = i; if (StatLog != null) StatLog.Add(notes[i].tile + " keepbeat");
                            // 예전 조건(5·7타 칸, 반 칸 배수 토막)으로는 유지되지 않았을 자리: 새 규칙이 건 자리로 적어 둔다(Build 가 결과를 견줘 본다).
                            if (guardOut != null && !runFitOld && !((kn == 5 || kn == 7) && kn <= handCap && Math.Abs(kq - kn) < KeepTol * kn)) guardOut.Add(new[] { i, 0 });
                            // 그 연타가 여기서 시작하는가: 바로 앞 간격이 연타 간격보다 길다(더 짧으면 꾸밈음이 붙은 것이지 시작이 아니다).
                            keptRun = t - notes[i - 1].t > 1.05 * lastMode;
                            // 비정수 2칸 주기 회전 중에는 s0 스냅으로 박자가 표류하지 않게 정확한 칸 길이로만 전진한다.
                            twoSlotKeep = twoSlotFit && !runFit && !((kn == 5 || kn == 7) && kn <= handCap && Math.Abs(kq - kn) < KeepTol * kn);
                        }
                        // 12ms 안에 바짝 붙은 뭉치의 한가운데에서는 칸을 바꾸지 않는다(뭉치가 두 손으로 갈라진다).
                        // 미룬 전환은 뭉치가 끝난 다음 타격에서 한다.
                        // 단, 이어지는 빠른 연타 한가운데서 간격 하나만 조금 좁아진 자리(앞 간격이 12ms 이상, 이번 간격이 그 절반보다 넓고, 뒤로도 비슷한 간격으로 이어짐)는
                        // 뭉치가 아니다: 미루지 않는다
                        // (16ms 연타 끝에 9ms 간격으로 붙어 들어오는 정박 타격에서 박자를 다시 잡아야 뒤가 반 박 밀리지 않는다).
                        double pg = i >= 2 ? notes[i - 1].t - notes[i - 2].t : 0;
                        bool runTail = OptRunTail && pg >= 0.012 && t - notes[i - 1].t > 0.5 * pg && i + 1 < N && notes[i + 1].t - t <= 1.5 * pg;
                        if (take && OptFit && t - notes[i - 1].t < 0.012 && !runTail) { take = false; pendC = c; pendSlow = slowSection; pendTri = triFit; pendUnit = unitForced; }
                        // 떨어진 뭉치의 안쪽 타격에서도 칸을 바꾸지 않는다(뭉치의 끝 타격만 다음 칸으로 넘어간다). 뭉치가 끝난 뒤에 바꾼다.
                        else if (take && OptClusterDefer && InCluster(notes, i, handCap)) { take = false; pendC = c; pendSlow = slowSection; pendTri = triFit; pendUnit = unitForced; if (StatLog != null) StatLog.Add(notes[i].tile + " clusterdefer"); }
                        // 낱개로 이어지는 셋잇단(두 칸 = 한 박에 3타)은 타격 수를 센다. 홀수 개(3박·5박… 분량: 9타, 15타)면 한 타씩 번갈아 칠 때 박의 홀짝이 뒤집혀
                        // 그 뒤로 부손이 정박을 치게 된다 → 칸 길이를 바꾸지 않고 박 격자 그대로 친다: 박마다 주손 2타(굴림) + 부손 1타, 곧 3키로 치고 정박은 계속 주손.
                        // 짝수 개(6타, 12타)면 번갈아 쳐도 홀짝이 그대로이므로 지금처럼 칸을 셋잇단 간격에 맞춘다(느리면 2키 교대, 한계보다 빠르면 한 손 2타씩 4키).
                        // 한 박 분량(3타)뿐인 짧은 셋잇단은 예전처럼 둔다.
                        if (OptTri3 && i < tri3Until) take = false;
                        else if (take && OptTri3 && !oneKeyHit && Math.Abs(Math.Log(c / (S * 2 / 3))) < 0.03)
                        {
                            double x3 = (t - s0) / S; int n3 = 0;
                            for (int q = i; q + 1 < N && gSize[gOf[q]] == 1 && Math.Abs(Math.Log((notes[q + 1].t - notes[q].t) / c)) < 0.05; q++) n3++;
                            // 셋잇단이 끝난 뒤 다시 예전 박자로 이어질 때만(끝난 자리에서 정수 칸 뒤에 타격이 있음). 빠르기 자체가 바뀐 구간(곡 끝까지 이어지거나 너무 긴 것)은 그대로 둔다.
                            bool landed = false; int ld = i + n3;
                            for (int q = ld + 1; q < N && notes[q].t - notes[ld].t <= 4.1 * S && !landed; q++)
                            { double xk = (notes[q].t - notes[ld].t) / S; if (Math.Round(xk) >= 1 && Math.Abs(xk - Math.Round(xk)) <= Tol) landed = true; }
                            if (Math.Abs(x3 - Math.Round(x3)) <= Tol && n3 >= Tri3Min && n3 <= Tri3Max && n3 % 3 == 0 && (n3 & 1) == 1 && landed)
                            { tri3Until = i + n3; take = false; if (StatLog != null) StatLog.Add(notes[i].tile + " tri3 n=" + n3); }
                        }
                        // 박자는 그대로인데 빠르기만 조금 달라진 것(BPM이 서서히 변함)이고 지금 타격이 칸 한가운데면,
                        // 칸을 여기서 끊지 않고 길이만 고친다(끊으면 묶음이 반으로 갈려 뒤가 계속 밀린다).
                        bool tempoDrift = OptDrift && take && !forced && Math.Abs(Math.Log(c / S)) < 0.10 && notes[i].beat > 0 && sBeat > 0 && sRef > 0 && Math.Abs(Math.Log((c / notes[i].beat) / (sRef / sBeat))) < 0.03 && !oneKeyHit && notes[i - 1].slot == slot && (t - s0) / S < InSlot;
                        // 점음표 구간 뒤에 예전 손속으로 돌아가는 전환도, 지금 타격이 예전 칸으로도 새 칸으로도 이미 시작된 칸 안이면 끊지 않는다
                        // (꾸밈음으로 시작한 박의 둘째 타격에서 전환이 걸리면 박자가 그 타격에 다시 맞춰져 뒤가 한 타씩 밀린다).
                        bool keepSlot = slowUsed && take && !oneKeyHit && notes[i - 1].slot == slot && (t - s0) / S < InSlot && (t - s0) / c < InSlot;
                        // 길고 짧은 간격이 번갈아 나오는 박자(쌍이 되풀이됨)를 "긴 간격부터" 읽은 자리, 곧 뭉치의 꼬리(앞 타격에 20ms 안으로 붙어 있고 뒤는 빔)에서
                        // 전환이 걸린 경우도 같다: 그 뭉치가 이 칸을 시작했으면 칸을 끊지 않고, 새 박자는 뭉치의 첫 타격에서 시작한 것으로 본다
                        // (끊으면 뭉치가 3+1로 갈리고 뒤의 쌍이 한 타씩 어긋나 묶인다).
                        // (길고 짧은 간격이 번갈아 나오는 박자가 아니어도, 3타 이상 붙은 뭉치의 꼬리에서 바로 연타가 이어지고 뭉치의 길이가 그 연타의 한 간격과 같으면 같다(OptTailKeepAny):
                        //  연타가 뭉치의 첫 타격에서 시작한 것이고 뭉치는 그 첫 간격을 잘게 채운 꾸밈이다. 5.7·11.4·17ms 로 벌어지는 4타 뭉치의 넷째 타격에서
                        //  136→68ms 전환이 걸려 3+1 로 갈리고, 넷째 타격이 반대손으로 넘어간 예.)
                        if (OptTailKeep && !keepSlot && take && !oneKeyHit && !forced && ((lastSwA > lastSwB && lastSwB > 0) || (OptTailKeepAny && cnt >= 2 && common > 0 && i + 1 < N && Math.Abs((t - notes[i - cnt].t) / common - 1) <= 0.08 && Math.Abs(Math.Log((notes[i + 1].t - t) / common)) < 0.08)) && notes[i - 1].slot == slot && t - notes[i - 1].t < 0.020
                            && i + 1 < N && notes[i + 1].t - t >= 1.9 * (t - notes[i - 1].t) && (t - notes[i - cnt].t) / c < InSlot)
                        {
                            // 이 칸의 첫 타격부터 여기까지가 한 뭉치인가: 안쪽 간격은 모두 20ms 미만이고, 뭉치 앞뒤는 안쪽 가장 큰 간격의 1.9배 이상 비어 있다
                            // (같은 간격으로 이어지는 연타의 한 토막은 뭉치가 아니다).
                            bool tight = true; double mi = 0; int cs = i - cnt;
                            for (int q = cs + 1; q <= i; q++) { double gq = notes[q].t - notes[q - 1].t; if (gq >= 0.020) tight = false; mi = Math.Max(mi, gq); }
                            if (cs < 1 || notes[cs].t - notes[cs - 1].t < 1.9 * mi || notes[i + 1].t - t < 1.9 * mi) tight = false;
                            if (tight) { keepSlot = true; if (StatLog != null) StatLog.Add(notes[i].tile + " tailkeep"); }
                        }
                        if (keepSlot) s0 = notes[i - cnt].t;      // 새 칸은 이 칸의 첫 타격에서 시작한 것으로 본다
                        // 칸 길이 맞추기(snapfit)도 지금 타격이 이미 시작된 칸 안이면 칸을 끊지 않고 길이만 고친다.
                        if (snapFit && take && !oneKeyHit && notes[i - 1].slot == slot && (t - s0) / S < InSlot) tempoDrift = true;
                        if (tempoDrift || keepSlot) { off = 0; if (StatLog != null) StatLog.Add(notes[i].tile + (tempoDrift ? " drift" : " keepslot")); }
                        double exS0 = S, exP0 = prevS; bool exPS0 = prevSlow;
                        // 잇단(셋잇단 등) 구간을 잠깐 지나 예전 칸 길이로 돌아오는 전환: 떠난 자리에서 여기까지가 예전 칸으로 몇 칸인지 적어 둔다.
                        // 잇단 구간에서는 타격마다 칸을 하나씩 세므로(3박에 9칸) 홀짝이 뒤집힐 수 있다 → 2-1 단계에서 예전 격자의 홀짝으로 되돌린다.
                        if (take && OptGridBack)
                        {
                            double xo = (t - s0) / S;
                            if (lastSwAt >= 0 && lastSwOn && i - lastSwAt <= GridBackMax && Math.Abs(Math.Log(c / lastSwFrom)) < 0.03)
                            {
                                double nb = (t - notes[lastSwAt].t) / c;
                                // 잇단 구간이 "한 타씩 같은 간격으로 양손 교대"(낱개 연타)일 때만: 타격 하나가 칸 하나라 칸 수를 믿을 수 있다. 묶음·동타가 섞인 구간은 건드리지 않는다.
                                bool plain = S < lastSwFrom && i - lastSwAt >= GridBackMin;
                                for (int q = lastSwAt; plain && q < i; q++)
                                    if (gSize[gOf[q]] != 1 || Math.Abs(Math.Log((notes[q + 1].t - notes[q].t) / S)) > 0.05) plain = false;
                                if (plain && Math.Round(nb) >= 2 && Math.Abs(nb - Math.Round(nb)) <= 0.08) { backFrom[i] = lastSwAt; backN[i] = (int)Math.Round(nb); }
                            }
                            lastSwAt = i; lastSwFrom = S; lastSwOn = Math.Abs(xo - Math.Round(xo)) <= 0.08 && Math.Abs(Math.Log(c / S)) > 0.10 && !Pow2(c / S);   // 2배·절반 전환은 잇단이 아니다(같은 격자를 나눠 칠 뿐)
                        }
                        if (take) { hist.Add(S); histAt.Add(i); prevS = S; prevSlow = sSlow; S = c; sFresh = c; sOneKey = oneKeyHit; sBeat = notes[i].beat; sRef = c; sSlow = slowSection; swTup = tupFit; switched = !(tempoDrift || keepSlot); oneKeyStart = oneKeyHit; sTri = triFit; StatSwitch++;
                            // 짝수 동타 때문에 잠깐 4묶음 칸으로 갔다 온 것은 "전에 치던 손속"으로 기억하지 않는다(뒤 구간이 그 칸으로 되돌아가려 들지 않게).
                            if (acc34On) { acc34On = false; acc34Back = Math.Abs(Math.Log(S / a34From)) < 1e-6; }
                            else if (ev34) { acc34On = true; a34From = exS0; a34Hist = hist.GetRange(0, hist.Count - 1); a34HistAt = histAt.GetRange(0, histAt.Count - 1); a34PrevS = exP0; a34PrevSlow = exPS0; a34ExS = exS; a34ExKind = exKind; a34ExBase = exBase; a34ExBaseSlow = exBaseSlow; a34ExPrevS = exPrevS; a34ExPrevSlow = exPrevSlow; a34ExHist = exHist; } }
                        // 칸을 끊지 않고 길이만 바꾼 경우(뭉치의 꼬리에서 걸린 전환): 이 칸에 먼저 들어간 타격들도 새 칸 길이로 적어 둔다.
                        // 예전 길이로 남으면 뒤 단계가 이 칸만 빠른 칸으로 본다(6타 4+2 칸을 손날 대신 엄지로 친 예: 88ms 로 적혀 있어 "느린 칸" 기준 90ms 에 못 미침).
                        if (take && keepSlot && OptKeepSlotS) for (int q = i - cnt; q < i; q++) if (q >= 0 && notes[q].slot == slot) segS[q] = c;
                        // 뭉치·단위 반복 때문에 잠깐 바꾼 칸(clusterS·unitS)은 "예전 손속" 기록에 남기지 않는다: 그 구간을 벗어나면 기록을 구간 전으로 되돌린다
                        // (남겨 두면 한참 뒤에 그 길이로 "되돌아가는" 전환이 생겨 다른 악구의 칸까지 바뀐다).
                        if (take && OptExcur)
                        {
                            if (exS > 0 && Math.Abs(Math.Log(exS0 / exS)) < 1e-6)        // 방금 떠난 칸이 잠깐 바꾼 칸이었다
                            {
                                hist.RemoveRange(exHist, hist.Count - exHist); histAt.RemoveRange(exHist, histAt.Count - exHist);
                                prevS = exPrevS; prevSlow = exPrevSlow;
                                bool same = Math.Abs(Math.Log(S / exBase)) <= TolSwitch;
                                if (!same) { hist.Add(exBase); histAt.Add(i); prevS = exBase; prevSlow = exBaseSlow; }
                                exS = unitForced && !same ? S : 0; if (exS > 0) exKind = wantKind;
                            }
                            else
                            {
                                exS = 0;
                                if (unitForced) { exS = S; exKind = wantKind; exBase = exS0; exBaseSlow = prevSlow; exPrevS = exP0; exPrevSlow = exPS0; exHist = hist.Count - 1; }
                            }
                        }
                        else if (DebugKeep != null) DebugKeep.Add(notes[i].tile + " S=" + (S * 1000).ToString("0") + " c=" + (c * 1000).ToString("0"));   // 셋잇단용 칸은 셋잇단이 끝나면 바로 되돌린다   // 1.5배·1.33배 차이는 손속 유지(키 수로 처리)
                    }
                }
                if (acc34Back)   // 짝수 동타 구간을 4묶음 칸으로 치고 원래 칸으로 돌아왔다: 손속 기록을 그 구간 전 상태로 되돌린다
                {
                    acc34Back = false;
                    hist.Clear(); hist.AddRange(a34Hist); histAt.Clear(); histAt.AddRange(a34HistAt); prevS = a34PrevS; prevSlow = a34PrevSlow;
                    exS = a34ExS; exKind = a34ExKind; exBase = a34ExBase; exBaseSlow = a34ExBaseSlow; exPrevS = a34ExPrevS; exPrevSlow = a34ExPrevSlow; exHist = a34ExHist;
                }
                double x = (t - s0) / S;
                // 박자 격자: 이 타격이 격자의 정박에 놓였는가(확실할 때만 참). 계산이 무거우므로 결과가 쓰이는 자리에서만 구한다:
                //  - 칸 한가운데로 들어가려는 타격(단, 촘촘한 굴림 한가운데는 끊지 않으므로 앞이 GridGap 칸 이상 빈 타격만)
                //  - 칸 경계에서 벗어난 채 새 칸을 시작하려는 타격
                //  - 어긋남을 세고 있는 동안의 모든 타격(정박에서 제대로 칸이 시작되면 세던 것을 지운다)
                bool gridable = useGrid && newGroup && tup[i] == 0 && !switched;
                bool midCand = gridable && notes[i - 1].slot == slot && x > 0.15 && x < 0.85 && t - notes[i - 1].t >= GridGap * S;
                bool offCand = gridable && x >= InSlot && x <= 1.6 && Math.Abs(x - Math.Round(x)) > Tol;
                bool gridOn = (midCand || offCand || (gridable && gMiss > 0)) && GridOn(notes, i, sFresh, gOf, gSize);
                // 정박 타격이 칸 한가운데로 들어간 횟수(gMiss): 잠깐 어긋났다가 곧 스스로 맞는 자리는 건드리지 않고, 어긋남이 이어질 때만 고친다.
                bool gridMid = gridOn && midCand;
                if (gridOn && !gridMid) gMiss = 0;
                if (gridMid) { if (t - gMissT > 6 * S) gMiss = 0; gMiss++; gMissT = t; }
                int ge = i; while (newGroup && ge + 1 < N && gOf[ge + 1] == gOf[i]) ge++;
                double lgMax = 0; for (int q = i; q < ge; q++) lgMax = Math.Max(lgMax, notes[q + 1].t - notes[q].t);   // 동타 안에서 가장 넓은 간격
                bool lead = OptLead && ge > i && notes[i - 1].slot == slot && x < InSlot && lgMax < 0.012 && Math.Abs((notes[ge].t - s0) / S - 1) <= Tol;
                // 이어지는 한 박 굴림의 마지막 착지(박)에 놓인 붙은 묶음: 굴림으로 표시하지 못한 뒤쪽 굴림(플램에서 시작하는 굴림)도 착지는 박 위다.
                // 그 묶음에서 새 칸을 시작한다(앞 칸에 붙으면 박 위의 묶음을 굴림 치던 손이 이어 치고, 그 뒤의 손이 전부 한 칸씩 밀린다. Bismuth 3655·3656·3657).
                int leadAt = ge;
                if (OptBeatRollChain && !lead && rollNext.Count > 0 && newGroup && ge > i && notes[i - 1].slot == slot && lgMax < 0.012)
                    foreach (var rn in rollNext) for (int q = i; q <= ge && !lead; q++) if (Math.Abs(notes[q].t - rn[0]) < 0.0015) { lead = true; leadAt = q; rollSplit.Add(new[] { (int)rn[1], i }); if (StatLog != null) StatLog.Add(notes[i].tile + " rollland"); break; }
                // 동타로 묶이지 않은 바짝 붙은 굴림(간격 12ms 미만, 앞뒤는 그 1.9배 이상 빔)도 같다: 마지막 타격이 다음 칸의 경계에 놓이면 굴림 전체가 다음 칸이다
                // (경계에서 끊으면 4연타가 3+1로 갈려 끝 타격만 반대 손으로 넘어간다).
                int ce = i;
                if (OptLead && !lead && newGroup && ge == i && notes[i - 1].slot == slot && x < InSlot && i + 1 < N && notes[i + 1].t - t < 0.012)
                {
                    double mi = 0;
                    while (ce + 1 < N && ce - i + 1 < handCap && notes[ce + 1].t - notes[ce].t < 0.012) { mi = Math.Max(mi, notes[ce + 1].t - notes[ce].t); ce++; }
                    bool isolated = t - notes[i - 1].t >= 1.9 * mi && (ce + 1 >= N || notes[ce + 1].t - notes[ce].t >= 1.9 * mi);
                    if (isolated && Math.Abs((notes[ce].t - s0) / S - 1) <= Tol) { lead = true; ge = ce; }
                }
                // 동타가 한계보다 촘촘한 간격으로 세 번 이상 이어지는 묶음(플램 연속)은 첫 동타에서 칸을 시작한다: 칸 한가운데에서 시작하면
                // 첫 동타가 앞의 낱개 타격에 붙고 나머지가 2개·1개로 갈린다.
                bool chordRun = false;
                if (OptChordRun && newGroup && !lead && gSize[gOf[i]] >= 2 && gOf[i] >= 1 && gSize[gOf[i] - 1] == 1 && notes[i - 1].slot == slot && x > 0.25 && x < 0.75 && gOf[i] + 2 < grp.Count)
                {
                    int g0 = gOf[i]; double pp = grp[g0 + 1] - grp[g0];
                    int rn = 1;   // 같은 간격으로 이어지는 동타 수
                    while (g0 + rn < grp.Count && rn < 16 && gSize[g0 + rn] >= 2 && Math.Abs(Math.Log((grp[g0 + rn] - grp[g0 + rn - 1]) / pp)) < 0.05) rn++;
                    // 짝수 개일 때만(둘씩 딱 나뉨). 홀수면 어디서 시작해도 하나가 남으므로 그대로 둔다.
                    chordRun = pp < sMin * 0.999 && rn >= 4 && rn % 2 == 0 && Math.Abs(Math.Log((grp[g0] - grp[g0 - 1]) / pp)) > 0.05;
                }
                // 떨어진 뭉치(동타로 묶이지 않은 촘촘한 굴림: 앞뒤가 안쪽 가장 큰 간격의 1.9배 이상 비고, 한 손에 들어가는 타격 수)가 칸 한가운데에서 시작해
                // 칸 경계를 넘어가면, 뭉치의 첫 타격에서 새 칸을 시작한다(경계에서 끊으면 5타 뭉치가 3+2로 갈려 양손에 나뉜다).
                bool clusterCut = false;
                if (OptCluster && !lead && !chordRun && !switched && newGroup && notes[i - 1].slot == slot && x < InSlot && x > Tol && i + 1 < N)
                {
                    int cq = i; double cmi = 0;
                    while (cq + 1 < N && cq - i + 1 < handCap && notes[cq + 1].t - notes[cq].t < ClusterGap) { cmi = Math.Max(cmi, notes[cq + 1].t - notes[cq].t); cq++; }
                    if (cq - i + 1 >= ClusterMin)
                    {
                        bool isolated = t - notes[i - 1].t >= 1.9 * cmi && (cq + 1 >= N || notes[cq + 1].t - notes[cq].t >= 1.9 * cmi);
                        int gs = cq; while (gs > i && gOf[gs - 1] == gOf[cq]) gs--;      // 뭉치 안에서 마지막으로 새 칸을 시작할 수 있는 타격
                        clusterCut = isolated && gs > i && (notes[gs].t - s0) / S >= InSlot && notes[cq].t - t < S * InSlot;
                        // 촘촘한 연타를 두 배로 쪼갠 뭉치는 끊지 않는다: 앞뒤 모두 반 칸 안에 다른 타격이 이어지고, 그 간격이 뭉치 안쪽 간격의 딱 두 배쯤(2.2배 미만)이면
                        // 따로 떨어진 뭉치가 아니라 같은 연타의 32분음표다. 박에서 양손으로 나뉘는 것이 자연스럽고, 여기서 끊어 박자를 뭉치의 첫 타격에 맞추면
                        // 그 뒤의 칸이 전부 박에서 밀린다(반 칸씩 어긋난 채 수백 타가 이어진다). 앞뒤가 더 넓게 빈 뭉치(플램·동타 굴림)는 예전처럼 한 손에 모은다.
                        // 뭉치가 칸 경계 바로 앞(0.85칸 이후)에서 시작하는 경우도 밀림이 작으므로 예전처럼 끊는다.
                        if (clusterCut && OptClusterEdge && x <= ClusterDenseX && t - notes[i - 1].t < 0.5 * S * 0.999
                            && cq + 1 < N && notes[cq + 1].t - notes[cq].t < 0.5 * S * 0.999
                            && Math.Min(t - notes[i - 1].t, notes[cq + 1].t - notes[cq].t) < ClusterDenseRatio * cmi)
                        {
                            int nb = 0; for (int q = i; q <= cq; q++) if ((notes[q].t - s0) / S < InSlot) nb++;
                            if (cnt + nb <= handCap) { clusterCut = false; if (StatLog != null) StatLog.Add(notes[i].tile + " clusterdense"); }
                        }
                    }
                }
                if (bigChordEnd >= 0 && i == bigChordEnd + 1) { bigChordEnd = -1; slot++; s0 = t; off = 0; }
                else if (newGroup && x > 12) { slot = ((slot + 2) / 2) * 2; s0 = t; off = 0; }          // 긴 쉼 뒤에는 주손부터
                else if (switched)
                {
                    // 지나온 시간을 칸 수로 센다. 예전 칸 길이로는 반 칸에 걸치는데(1.5칸 등) 새 칸 길이로는 딱 떨어지면 새 길이로 센다
                    // (1.5칸을 2칸으로 올려 세면 같은 손이 연달아 치게 된다).
                    double eo = (t - s0) / segS[i - 1], en = (t - s0) / S;
                    int j = Math.Max(1, (int)Math.Round(eo));
                    if (OptSwNew && swTup && Math.Abs(eo - Math.Round(eo)) > 0.2 && Math.Round(en) >= 1 && Math.Abs(en - Math.Round(en)) <= Tol)
                    { if (StatLog != null && j != (int)Math.Round(en)) StatLog.Add(notes[i].tile + " swnew"); j = (int)Math.Round(en); }
                    // 빠르기가 바뀌는 박 머리 바로 앞에서 막 시작한 칸: 박 끝자락의 타격이 칸 경계에 걸려 혼자 새 칸이 됐는데(칸 시작 뒤 1/3칸도 안 지남)
                    // 곧바로 박 머리에서 빠르기가 바뀌면, 여기서 또 칸을 넘기지 않고 그 타격을 못갖춘마디처럼 이 칸에 붙여 둔다.
                    // 넘기면 그 타격 하나만 한 손이 혼자 치고 박 머리부터 손이 한 칸씩 밀린다(One One 1202 혼자, 1203부터 반대 손).
                    int swPc = 0; for (int q = i - 1; q >= 0 && notes[q].slot == slot; q--) swPc++;
                    // 칸 경계에 딱 맞게 시작한 칸이라도, 빠르기가 바뀌는 타격이 그 20ms 남짓 뒤에 바로 붙어 오면 같다(One One 1899 혼자 왼손, 1900부터 다시 오른손).
                    // 그 칸에 타격이 딱 하나일 때만: 꾸밈음 쌍(2타)으로 시작한 칸까지 붙이면 쉼 없는 긴 연타가 통째로 반대 손이 된다(Grabinschrift 5801~, INVERSION 6505~).
                    bool swNear = OptSwStayNear && swPc == 1 && t - notes[i - 1].t < SwStayNearGap && t - notes[i - 1].t >= 0.012;
                    bool staySpan = eo < SwStayMax || (OptSwNearDt && swNear && (t - notes[i - 1].t) / segS[i - 1] <= SwStayMax + 0.01);
                    bool swStay = OptSwStay && !oneKeyStart && (earlySlot == slot || swNear) && staySpan && swPc >= 1 && swPc <= 2 && i - swPc - 1 >= 0 && notes[i - swPc - 1].slot == slot - 1 && notes[i - swPc].t - notes[i - swPc - 1].t < 0.5 * segS[i - 1];
                    // 끝머리: 빠르기가 바뀐 뒤의 타격이 몇 개뿐이고 곧 쉼이면(연타 끝의 3타 꼬리) 그 꼬리가 따로 한 칸이다. 혼자 남은 한 타는 꼬리가 아니라 앞 칸에 붙이고,
                    // 그래서 앞 칸이 그 앞 칸보다 2타 넘게 많아지면 앞 칸의 첫 타격을 그 앞 칸으로 넘겨 고르게 한다(Grabinschrift 6873~6886: 4·5·4 → 5·5·3. 사용자 지정 2026-12-07).
                    if (swStay && swNear && OptSwTail)
                    {
                        int qe = i; while (qe + 1 < N && notes[qe + 1].t - notes[qe].t < 0.5 * segS[i - 1]) qe++;
                        if (qe > i && qe - i + 1 <= SwTailMax && qe + 1 < N && notes[qe + 1].t - notes[qe].t >= 1.5 * Math.Max(segS[i - 1], S))
                        {
                            notes[i - 1].slot = slot - 1;
                            int pa = i - 1; while (pa - 1 >= 0 && notes[pa - 1].slot == slot - 1) pa--;
                            int qa = pa; while (qa - 1 >= 0 && notes[qa - 1].slot == slot - 2) qa--;
                            int nP = i - pa, nQ = pa - qa;
                            if (nQ >= 1 && nP - nQ >= 2 && nQ + 1 <= handCap && notes[pa].t - notes[pa - 1].t < 0.5 * segS[i - 1]) notes[pa].slot = slot - 2;
                            if (StatLog != null) StatLog.Add(notes[i].tile + " swtail");
                        }
                    }
                    if (swStay) { j = 0; swDebt = true; if (StatLog != null) StatLog.Add(notes[i].tile + " swstay"); }
                    slot += j; s0 = t; off = 0; if (oneKeyStart && (slot & 1) == 1) slot++;
                }
                // 박자를 유지한 홀수 잇단이 칸 한가운데에서 시작하면(엇박에서 들어오는 5연타) 그 첫 타격에서 새 칸을 시작한다: 5타는 한 손이 한 번에 굴린다.
                else if (keptRun && notes[i - 1].slot == slot && x < InSlot && x > Tol)
                {
                    if (StatLog != null) StatLog.Add(notes[i].tile + " keepanchor");
                    slot++; s0 = t; off = 0;
                }
                // 꾸밈음으로 시작하는 박: 바짝 붙은 동타(12ms 이내)의 첫 타격은 아직 이 칸의 끝자락인데 마지막 타격이 다음 칸의 경계에 정확히 놓이면,
                // 그 동타는 다음 칸의 첫 박이다(앞 칸에 붙이면 그 뒤 타격이 혼자 남아 4+1처럼 갈린다).
                else if (chordRun)
                {
                    if (StatLog != null) StatLog.Add(notes[i].tile + " chordrun");
                    slot++; s0 = t; off = 0;
                }
                else if (lead)
                {
                    if (StatLog != null) StatLog.Add(notes[i].tile + " lead");
                    slot++; s0 = notes[leadAt].t; off = 0;
                }
                else if (clusterCut)
                {
                    if (StatLog != null) { int cz = i; while (cz + 1 < N && cz - i + 1 < handCap && notes[cz + 1].t - notes[cz].t < ClusterGap) cz++; StatLog.Add(notes[i].tile + " cluster n=" + (cz - i + 1) + " gb=" + ((t - notes[i - 1].t) / S).ToString("0.00") + " ga=" + (cz + 1 < N ? (notes[cz + 1].t - notes[cz].t) / S : 9).ToString("0.00") + " x=" + x.ToString("0.00") + " xe=" + ((notes[cz].t - s0) / S).ToString("0.00")); }
                    slot++; s0 = t; off = 0;
                }
                else if (newGroup && x >= InSlot)
                {
                    int j = (int)Math.Round(x);
                    if (twoSlotKeep && x <= 1.6) { j = Math.Max(1, (int)Math.Floor(x + Tol)); s0 += j * S; off = 0; }
                    else if (Math.Abs(x - j) <= Tol) { if (x < j - 0.01) earlySlot = slot + j; s0 = t; off = 0; }
                    else if (x > 1.6) { s0 = t; off = 0; restAt = gOf[i]; }                                         // 쉼 뒤에 엇나간 타격: 박자를 여기에 다시 맞춤
                    else
                    {
                        j = (int)Math.Floor(x); s0 += j * S;
                        // 바로 앞 타격도 박자에서 벗어나 있었는데 그 타격과 이번 타격이 정확히 정수 칸만큼 떨어져 있으면, 어긋난 쪽은 박자 기준이다:
                        // 느린 1키 구간(1키 한계보다 긴 간격) 끝에서 빠른 연타가 시작되는 자리면 여기에 다시 맞춘다
                        // (1.5박 간격의 느린 타격 뒤에 기준이 반 박 밀린 채 연타가 시작되지 않게).
                        double gp = (t - grp[gOf[i] - 1]) / S;
                        bool pairOn = OptOffPair && offAt == gOf[i] - 1 && gSize[gOf[i] - 1] == 1 && i >= 2 && sOne < 1e6 && notes[i - 1].t - notes[i - 2].t >= sOne * 0.999 && gOf[i] + 2 < grp.Count && grp[gOf[i] + 1] - grp[gOf[i]] < sMin * 0.999 && grp[gOf[i] + 2] - grp[gOf[i] + 1] < sMin * 0.999 && Math.Round(gp) >= 1 && Math.Abs(gp - Math.Round(gp)) <= Tol;
                        // 앞 타격이 긴 쉼 뒤에 박자에서 벗어나 혼자 떨어진 느린 타격이었고(거기에 박자를 다시 맞췄음) 이번 타격이 그로부터 딱 반 칸 어긋나 있으면,
                        // 엇박은 앞 타격 쪽이다: 빠른 연타의 첫 타격을 기준으로 삼는다.
                        bool runOn = OptRunAnchor && !pairOn && restAt == gOf[i] - 1 && Math.Abs(x - Math.Floor(x) - 0.5) <= Tol && gSize[gOf[i] - 1] == 1 && i >= 2 && sOne < 1e6 && notes[i - 1].t - notes[i - 2].t >= sOne * 0.999 && gp >= 0.9 && gOf[i] + 2 < grp.Count && grp[gOf[i] + 1] - grp[gOf[i]] < sMin * 0.999 && grp[gOf[i] + 2] - grp[gOf[i] + 1] < sMin * 0.999;
                        if (runOn && StatLog != null) StatLog.Add(notes[i].tile + " runanchor");
                        if (pairOn && StatLog != null) StatLog.Add(notes[i].tile + " offpair");
                        bool gridFix = gridOn && GridAnchor && !pairOn && !runOn && off + 1 < 3;
                        if (gridFix && StatLog != null) StatLog.Add(notes[i].tile + " gridanchor");
                        int ni = i + gSize[gOf[i]];
                        bool keepGrid = OptOffGridKeep && useGrid && !gridOn && off + 1 >= 3 && ni < N
                            && Math.Abs((notes[ni].t - s0) / S - 1.0) <= Tol && GridOn(notes, ni, sFresh, gOf, gSize);
                        if (keepGrid && StatLog != null) StatLog.Add(notes[i].tile + " offgridkeep");
                        if ((!keepGrid && ++off >= 3) || pairOn || runOn || gridFix) { s0 = t; off = 0; } else offAt = gOf[i];
                    }
                    slot += j;
                }
                // 정박에 놓인 타격이 칸 한가운데로 들어가려 하면(= 이 칸이 엇박 타격에서 시작됐다) 여기서 새 칸을 시작하고 박자를 여기에 맞춘다.
                else if (gridMid && gMiss >= GridNeed)
                {
                    if (StatLog != null) StatLog.Add(notes[i].tile + " gridsplit");
                    slot++; s0 = t; off = 0; gMiss = 0;
                }
                // 느린 구간(양손 교대)을 4타 넘게 치다가 빠른 구간이 시작되면 주손부터 친다.
                if (newGroup && (slot & 1) == 1 && notes[i - 1].slot != slot)
                {
                    int gi = gOf[i];
                    bool fastNext = gi + 2 < grp.Count && grp[gi + 1] - grp[gi] < sMin * 0.999 && grp[gi + 2] - grp[gi + 1] < sMin * 0.999;
                    bool slowPrev = gi >= 4;
                    for (int q = gi; slowPrev && q > gi - 4; q--) if (grp[q] - grp[q - 1] < sMin * 0.999) slowPrev = false;
                    // 단, 주손이 방금 3키 이상(큰 동타·굴림)을 쳐서 같은 키를 다시 누를 시간이 없으면 그대로 부손이 받는다.
                    // 주손이 방금(2칸 안에) 동타를 쳤으면 넘기지 않는다: 주손 동타 바로 뒤의 빠른 두 타는 반대 손이 받는다.
                    bool mainJust = OptBumpSoon && gSize[gOf[i - 1]] >= 2 && (notes[i - 1].slot & 1) == 0 && t - notes[i - 1].t < 2 * sMin * 0.999;
                    if (fastNext && slowPrev && mainJust && StatLog != null) StatLog.Add(notes[i].tile + " nobump");
                    // 주손이 바로 앞 칸에서 낱개를 쳤고 그 간격이 1키로 칠 만큼 느리지 않으면 넘기지 않는다(넘기면 주손이 연달아 친다).
                    bool mainRep = OptBumpRep && notes[i - 1].slot == slot - 1 && t - notes[i - 1].t < (BumpRepOne ? sOne : minRepeat) * 0.999;
                    // 양손이 한 칸씩 번갈아 치던 중이면(바로 앞 칸 주손 낱개, 그 앞 칸 부손) 1키 한계보다 빠른 간격에서는 넘기지 않는다: 넘기면 주손이 연달아 치고 그 뒤 박이 뒤집힌다.
                    if (OptBumpAlt && !mainRep && gSize[gOf[i]] >= 2 && notes[i - 1].slot == slot - 1 && t - notes[i - 1].t < sOne * 0.999 && gSize[gOf[i - 1]] == 1 && i >= 4 && notes[i - 2].slot == slot - 2 && BumpAltRun(notes, i, slot, S)) mainRep = true;
                    if (fastNext && slowPrev && !mainJust && mainRep && StatLog != null) StatLog.Add(notes[i].tile + " norep");
                    if (fastNext && slowPrev && !mainJust && !mainRep && (cnt < 3 || t - notes[i - 1].t >= minRepeat)) { slot++; mainStart[i] = true; }
                }
                cnt = notes[i - 1].slot == slot ? cnt + 1 : 1;
                notes[i].slot = slot;
                segS[i] = S; segX[i] = sFresh;
                if (tup[i] > 0)
                {
                    // 홀수 잇단: 앞 손이 2개(7타면 3개), 뒷손이 3개(4개). 다음 박의 첫 타격은 그다음 칸 맨 앞에 오게 박자를 맞춘다.
                    int n = tup[i], h = tupHd[i] > 0 ? tupHd[i] : n / 2;
                    double d = notes[i + 1].t - t, half = tupHd[i] > 0 ? tupHf[i] : n * d / 2;
                    double span = tupHd[i] > 0 ? 2 * half : n * d;                    // 묶음 하나의 길이
                    if (cnt > 1 && !(tupHd[i] > 0 && Tri12Join)) { slot++; notes[i].slot = slot; }               // 묶음은 새 칸에서 시작한다(느린 셋잇단 1+2 는 앞 타격과 같은 칸에 붙어 있으면 그대로 둔다: 칸 수의 짝·홀이 바뀌면 뒤쪽 손이 뒤집힌다)
                    // 5타씩 치는 묶음 줄(10타·20타…)은 주손부터 친다(새 손 배정에서, 아래 tupStart). 칸 번호도 주손 칸(짝수)에 맞춰 둔다:
                    // 안 맞추면 그 뒤로 칸 번호의 짝·홀과 실제 손이 어긋나, "빠른 구간은 주손부터" 같은 칸 건너뛰기가 엉뚱한 손을 만든다(FV 5973~5989 가 뒤집혔었다).
                    // 기존 손 배정에서는 뒤의 손 옮기기 단계와 엇갈려 오히려 부손으로 뒤집히는 곳이 생겨(Grabinschrift 2582) 하지 않는다.
                    if (OptTup55Main && (DpMode < 0 ? s.handMode == 1 : DpMode == 1) && n >= (Tup6Bump ? 6 : 10) && n != 7 && tupHd[i] == 0 && !(i >= n && tup[i - n] == n) && (slot & 1) == 1) { slot++; notes[i].slot = slot; }
                    segS[i] = half; segX[i] = half;
                    for (int q = 1; q < n; q++) { notes[i + q].slot = slot + (q >= h ? 1 : 0); segS[i + q] = half; segX[i + q] = half; }
                    slot++; cnt = n - h;
                    // 칸 길이는 묶음의 절반으로 둔다(2타씩 묶는 칸으로 바뀌면 뒤가 한 타씩 어긋난다).
                    bool keepS = (tupHd[i] > 0 && !tupSetS[i]) || (n >= 10 && Math.Abs(Math.Log(half / (2 * S))) <= TolSwitch);   // 5타 묶음 하나가 지금 칸 둘과 같으면 칸 길이는 그대로 둔다
                    if (!keepS && Math.Abs(Math.Log(half / S)) > TolSwitch) { hist.Add(S); histAt.Add(i); prevS = S; prevSlow = sSlow; S = half; sFresh = half; sBeat = notes[i].beat; sRef = half; sSlow = false; sTri = false; StatSwitch++; }
                    s0 = t + span - S; off = 0;
                    i += n - 1;
                }
            }
            }

            // 굴림으로 표시하지 못한 마지막 굴림(착지 묶음 바로 앞까지)이 두 칸에 4+2처럼 치우쳐 나뉘었으면 반반으로 나눈다:
            // 앞 손이 네 손가락을 다 쓰고 두 타 뒤에 바로 착지 묶음을 치면 방금 쓴 손가락이 막혀 엄지만 따로 친다(Bismuth 3649~3654 → 3+3, 착지 3655·3656·3657).
            foreach (var rs in rollSplit)
            {
                int a0 = rs[0], b0 = rs[1]; if (a0 < 1) continue;
                { int s1 = notes[a0 - 1].slot; while (a0 < b0 && notes[a0].slot == s1) a0++; }      // 앞 굴림의 착지 타격(앞 칸에 든 것)은 빼고 센다
                int n0 = b0 - a0;
                if (a0 < 1 || n0 < 4 || n0 % 2 != 0 || notes[b0 - 1].slot != notes[a0].slot + 1 || notes[a0 - 1].slot == notes[a0].slot || notes[b0].slot == notes[b0 - 1].slot) continue;
                double g0 = notes[a0 + 1].t - notes[a0].t; bool even = true;
                for (int q = a0 + 1; q < b0; q++) if (Math.Abs((notes[q].t - notes[q - 1].t) / g0 - 1) > 0.1 || gOf[q] == gOf[q - 1]) even = false;
                if (!even) continue;
                int sa = notes[a0].slot; for (int q = a0; q < b0; q++) notes[q].slot = q - a0 < n0 / 2 ? sa : sa + 1;
            }
            // 따로 떨어진 고른 굴림(같은 간격 6타 이상, 앞뒤는 그 간격의 1.9배 이상 빔)이 두 칸에 걸쳐 치우쳐 나뉘었으면(6+2, 8+1: 꼬리 1~2타만 다음 손) 반반으로 나눈다
            // (홀수면 앞손이 하나 더). 그대로 두면 굴림을 시작한 손이 거의 다 치고 반대 손은 꼬리만 받아, 굴림이 이어지는 구간에서 한 손에 몰린다(One One 1851~1858, 1859~1867).
            if (OptRollEven)
                for (int a0 = 1; a0 + 5 < N; a0++)
                {
                    double d0 = notes[a0 + 1].t - notes[a0].t;
                    if (d0 <= 0.012 || d0 >= 0.5 * sMin || notes[a0].t - notes[a0 - 1].t < 1.9 * d0 || tup[a0] != 0) continue;
                    int b0 = a0 + 1; while (b0 + 1 < N && Math.Abs((notes[b0 + 1].t - notes[b0].t) / d0 - 1) < 0.06) b0++;
                    int n0 = b0 - a0 + 1;
                    if (n0 >= 6 && n0 <= 2 * handCap && (b0 + 1 >= N || notes[b0 + 1].t - notes[b0].t >= 1.9 * d0) && notes[b0].slot == notes[a0].slot + 1 && notes[a0 - 1].slot != notes[a0].slot && (b0 + 1 >= N || notes[b0 + 1].slot != notes[b0].slot))
                    {
                        int tail = 0; for (int q = b0; q >= a0 && notes[q].slot == notes[b0].slot; q--) tail++;
                        bool plain = true; for (int q = a0; q <= b0; q++) if (tup[q] != 0 || (q > a0 && gOf[q] == gOf[q - 1])) plain = false;
                        if (plain && tail <= 2 && n0 - tail > (n0 + 1) / 2)
                        {
                            int sa = notes[a0].slot, hd = (n0 + 1) / 2;
                            for (int q = a0; q <= b0; q++) notes[q].slot = q - a0 < hd ? sa : sa + 1;
                            if (StatLog != null) StatLog.Add(notes[a0].tile + " rolleven " + (n0 - tail) + "+" + tail);
                        }
                    }
                    a0 = b0;
                }
            // 2-0L) 박 고정 구간(구간 지정 ":박"): 그 구간은 칸 길이 판단을 쓰지 않고 채보의 박을 그대로 칸으로 쓴다. 한 박 = 한 손, 박마다 손이 바뀐다.
            //       박 안에 들쭉날쭉한 굴림(드럼 필)이 든 구간은 굴림 간격으로 칸을 잡으면 칸이 박을 걸쳐 같은 악구가 매번 다르게 끊긴다.
            //       박의 시작 자리는 구간 안에서 타격이 가장 많이 놓이는 자리로 잡는다(지정한 첫 타일이 박 위가 아니어도 된다).
            var locks = new List<int[]>();
            if (triForce != null) foreach (var f0 in triForce) if (f0[2] == 5) locks.Add(new[] { f0[0], f0[1], 0 });
            // 자동 판별: 칸 길이가 "박의 2배수"와 "박과 무관한 길이(굴림 간격 2개 등)" 사이를 짧은 시간 안에 여러 번 오가는 구간.
            // 박 안의 굴림이 박마다 다른 드럼 필이라는 뜻이다. 오간 횟수가 BeatAutoFlips 이상이고(아래) 박 머리에 타격이 충분히 놓여야 고정한다.
            BeatAutoFound = new List<string>(); bool autoApply = OptBeatAutoApply;
            if (triForce != null) foreach (var f0 in triForce) if (f0[2] == 7) autoApply = true;
            if (triForce != null) foreach (var f0 in triForce) if (f0[2] == 6) autoApply = false;
            if (OptBeatAuto)
            {
                int cls = 0, fa = -1, fb = -1, nf = 0; double lastFlipT = 0;
                for (int q = 0; q <= N; q++)
                {
                    int c1 = 0; double bS = 0;
                    if (q < N && notes[q].beat > 0 && segS[q] > 0)
                    {
                        double r = segS[q] / notes[q].beat; bS = notes[q].beat; while (bS < sMin * 0.999) bS *= 2; if (OptBeatAutoBsCap) while (bS >= 2 * sMin * 0.999) bS /= 2;
                        if (Pow2x(r, 0.03)) c1 = 1; else if (!Pow2x(r, 0.06) && !Pow2x(r / 3, 0.06) && !Pow2x(r / 5, 0.06) && !Pow2x(r / 7, 0.06)) c1 = 2;
                    }
                    bool end = q == N || (nf > 0 && notes[q].t - lastFlipT > BeatAutoGap * (bS > 0 ? bS : sMin));
                    if (end && nf > 0)
                    {
                        if (nf >= BeatAutoFlips) { bool man = false; if (triForce != null) foreach (var f0 in triForce) if (notes[fa].tile <= f0[1] && notes[fb].tile >= f0[0]) man = true; if (!man) locks.Add(new[] { notes[fa].tile, notes[fb].tile, 1 }); }
                        nf = 0; fa = -1; cls = 0;
                    }
                    if (q == N || c1 == 0) continue;
                    if (cls != 0 && c1 != cls)
                    {
                        if (nf == 0) { fa = q; if (c1 == 1) { int s1 = q - 1; while (s1 > 0 && Math.Abs(segS[s1 - 1] - segS[q - 1]) < 1e-9) s1--; fa = s1; } }
                        nf++; lastFlipT = notes[q].t; fb = q;
                        if (c1 == 1) fb = q - 1;
                    }
                    else if (nf > 0 && c1 == 2) { fb = q; lastFlipT = notes[q].t; }
                    cls = c1;
                }
            }
            if (OptBeatAuto2 && autoApply)
            {
                if (beatForce != null) { foreach (var r0 in beatForce) locks.Add(new[] { r0[0], r0[1], 2 }); }
                else
                {
                    // 창(48타)마다 불규칙도와 빽빽함(평균 간격이 한 손 한계보다 짧음)을 보고, 둘 다 넘는 타격이 32타 넘게 이어지는 곳을 후보로 삼는다.
                    var mark = new bool[N]; int W = BeatAuto2Win;
                    for (int c0 = 0; c0 + W / 2 < N; c0 += 8)
                    {
                        int c1 = Math.Min(N - 1, c0 + W - 1);
                        double avg = (notes[c1].t - notes[c0].t) / (c1 - c0);
                        bool dense = avg < sMin;
                        double domB = 0;
                        // 평균 간격이 한 손 한계(sMin)를 살짝 넘더라도, 박이 일정(90% 이상)하고 박당 1타를 넘으며(avg < domB, 1키 한계 미만)
                        // 불규칙도가 높으면(BeatAuto2BeatIrr 이상) 박 고정 후보로 올려 A/B 검증(RoughCount)에 맡긴다.
                        if (!dense && OptBeatAuto2Beat && sOne < 1e6 && avg < sOne * 0.999)
                        {
                            var bc = new Dictionary<long, int>(); int top = 0;
                            for (int q = c0; q <= c1; q++)
                            {
                                double bq = notes[q].beat; if (!(bq > 0)) continue;
                                while (bq < sMin * (1 + LockMargin) * 0.999) bq *= 2; while (bq >= 2 * sMin * (1 + LockMargin) * 0.999) bq /= 2;   // 개박 구간의 박은 한 손 한계보다 10% 여유 있게 잡는다(사용자 2026-12-07)
                                long key = (long)Math.Round(bq * 20000); int cn; bc.TryGetValue(key, out cn); bc[key] = ++cn;
                                if (cn > top) { top = cn; domB = bq; }
                            }
                            if (domB > 0 && top >= 0.9 * (c1 - c0 + 1) && avg < domB) dense = true;
                        }
                        if (!dense) continue;
                        double needIrr = avg < sMin ? BeatAuto2Irr : BeatAuto2BeatIrr;
                        if (Irregularity(notes, c0, c1, 16) < needIrr) continue;
                        for (int q = c0; q <= c1; q++)
                            if (domB <= 0 || (notes[q].beat > 0 && Pow2x(notes[q].beat / domB, 0.03))) mark[q] = true;
                    }
                    // 이미 박 고정된 구간(자동·수동)과 겹치는 부분은 후보에서 빼고 나머지만 남긴다(겹친다고 후보 전체를 버리면 바로 앞 구간이 통째로 빠진다).
                    if (OptBeatAuto2Beat)
                        for (int q = 0; q < N; q++)
                            if (mark[q]) foreach (var l0 in locks) if (l0[2] != 1 && notes[q].tile <= l0[1] && notes[q].tile >= l0[0]) { mark[q] = false; break; }
                    beatCandOut = new List<int[]>();
                    for (int q = 0; q < N; q++)
                    {
                        if (!mark[q]) continue;
                        int e = q; while (e + 1 < N && mark[e + 1]) e++;
                        bool clash = false;
                        foreach (var l0 in locks) if ((!OptBeatAuto2Beat || l0[2] != 1) && notes[q].tile <= l0[1] && notes[e].tile >= l0[0]) clash = true;
                        if (triForce != null) foreach (var f0 in triForce) if (f0[1] >= f0[0] && notes[q].tile <= f0[1] && notes[e].tile >= f0[0]) clash = true;
                        if (e - q + 1 >= BeatAuto2Min && !clash) beatCandOut.Add(new[] { notes[q].tile, notes[e].tile });
                        q = e;
                    }
                }
            }
            // 구간은 타일 순서로 처리한다(수동·자동이 섞여 있어도). 넓히는 과정에서 앞 구간의 끝이나 뒤 구간(수동·시도 구간)의 시작을 넘지 않게 막는다.
            locks.Sort((x, y) => x[0] != y[0] ? x[0].CompareTo(y[0]) : x[2].CompareTo(y[2]));
            int lockPrev = -1;      // 앞에서 박 고정한 마지막 타격
            for (int li = 0; li < locks.Count; li++)
            {
                var f = locks[li]; int lockNext = int.MaxValue;
                for (int lj = li + 1; lj < locks.Count; lj++) if (locks[lj][2] != 1) { lockNext = locks[lj][0]; break; }
                int la = 0; while (la < N && notes[la].tile < f[0]) la++;
                if (la <= lockPrev) la = lockPrev + 1;
                while (la < N && notes[la].tile <= f[1])
                {
                    // 칸으로 쓸 박: 구간 안에서 가장 많은 타격이 가리키는 박(한계 안으로 2배씩 맞춘 값). 굴림 속도를 맞추려고 잠깐 바꾼 BPM 은 따르지 않는다.
                    int lb = la; while (lb + 1 < N && notes[lb + 1].tile <= f[1]) lb++;
                    var bCnt = new Dictionary<long, int>(); double B = 0; int bTop = 0;
                    for (int q = la; q <= lb; q++)
                    {
                        double bq = notes[q].beat; if (!(bq > 0)) continue;
                        while (bq < sMin * (1 + LockMargin) * 0.999) bq *= 2; while (bq >= 2 * sMin * (1 + LockMargin) * 0.999) bq /= 2;   // 개박 구간의 박은 한 손 한계보다 10% 여유 있게 잡는다(사용자 2026-12-07)
                        long key = (long)Math.Round(bq * 20000); int cN; bCnt.TryGetValue(key, out cN); bCnt[key] = ++cN;
                        if (cN > bTop) { bTop = cN; B = bq; }
                    }
                    if (!(B > 0)) break;
                    // 박의 시작 자리: 덩어리 머리가 가장 많이 겹치는 자리
                    double t0 = notes[la].t; int bestN = -1;
                    for (int c0 = la; c0 <= lb && c0 < la + 256; c0++)
                    {
                        if (c0 > la && gOf[c0] == gOf[c0 - 1]) continue;
                        int hit = 0;
                        for (int q = la; q <= lb; q++) { if (q > la && gOf[q] == gOf[q - 1]) continue; double x = (notes[q].t - notes[c0].t) / B; if (Math.Abs(x - Math.Round(x)) < 0.012) hit++; }
                        if (hit > bestN) { bestN = hit; t0 = notes[c0].t; }
                    }
                    // 구간의 양 끝을 박 경계까지 넓힌다(박 한가운데에서 시작하면 그 박이 두 손으로 갈린다).
                    while (la - 1 > lockPrev && Math.Floor((notes[la - 1].t - t0) / B + 0.05) == Math.Floor((notes[la].t - t0) / B + 0.05)) la--;
                    while (lb + 1 < N && notes[lb + 1].tile < lockNext && Math.Floor((notes[lb + 1].t - t0) / B + 0.05) == Math.Floor((notes[lb].t - t0) / B + 0.05)) lb++;
                    // 구간 끝이 걸음 단계의 칸 한가운데면(끝 타격과 그다음 타격이 원래 한 칸) 그 칸이 끝나는 박까지 넓힌다: 거기서 자르면 칸의 남은 꼬리가
                    // 한두 타짜리 칸으로 혼자 남는다(1KXYZ∅ 4804·4805·4806 | 4807). 자동으로 찾은 구간만, 최대 네 박까지.
                    if (OptLockEdge && f[2] != 0)
                    {
                        for (int ext = 0; ext < 4 && lb + 1 < N && notes[lb + 1].tile < lockNext && notes[lb + 1].slot == notes[lb].slot; ext++)
                        { lb++; while (lb + 1 < N && notes[lb + 1].tile < lockNext && Math.Floor((notes[lb + 1].t - t0) / B + 0.05) == Math.Floor((notes[lb].t - t0) / B + 0.05)) lb++; }
                        for (int ext = 0; ext < 4 && la - 1 > lockPrev && notes[la - 1].slot == notes[la].slot; ext++)
                        { la--; while (la - 1 > lockPrev && Math.Floor((notes[la - 1].t - t0) / B + 0.05) == Math.Floor((notes[la].t - t0) / B + 0.05)) la--; }
                    }
                    if (f[2] == 2) BeatAutoFound.Add(notes[la].tile + "-" + notes[lb].tile + ":박");
                    if (f[2] == 1)
                    {
                        int heads = 0; for (int q = la; q <= lb; q++) if (q == la || gOf[q] != gOf[q - 1]) heads++;
                        double beats = (notes[lb].t - notes[la].t) / B + 1;
                        // 박을 고르게 나눈 자리(1/2·1/3·1/4…)에 놓이지 않는 간격의 비율: 박 안의 굴림이 박과 따로 노는 정도
                        int ivN = 0, ivOdd = 0, flam = 0;
                        for (int q = la + 1; q <= lb; q++)
                        {
                            double dq = notes[q].t - notes[q - 1].t;
                            if (dq < 0.012) { flam++; continue; }
                            if (dq >= B * 1.02) continue;
                            double rq = B / dq; ivN++;
                            if (Math.Abs(rq - Math.Round(rq)) > 0.04 * rq || Math.Round(rq) > 8) ivOdd++;
                        }
                        double oddShare = ivN > 0 ? (double)ivOdd / ivN : 0;
                        // 불규칙도: 간격이 1~16개 앞의 간격과 같은 비율이 가장 높은 주기를 골라, 그 주기로도 예측되지 않는 간격의 비율.
                        // 같은 각도가 되풀이되는 길(직선·120도·다각형)이나 두세 간격이 번갈아 나오는 길은 0에 가깝다.
                        // 길게 이어지는 고른 연타가 차지하는 비율(runShare)도 같이 본다: 같은 간격이 8번 넘게 이어진 부분.
                        double irr = Irregularity(notes, la, lb, BeatAutoLag); int ivAll = lb - la, runN = 0, runLen = 1;
                        for (int q = la + 2; q <= lb + 1; q++)
                        {
                            bool same = q <= lb && Math.Abs((notes[q].t - notes[q - 1].t) - (notes[q - 1].t - notes[q - 2].t)) <= Math.Max(0.001, 0.06 * (notes[q - 1].t - notes[q - 2].t));
                            if (same) runLen++; else { if (runLen >= 8) runN += runLen; runLen = 1; }
                        }
                        double runShare = ivAll > 0 ? (double)runN / ivAll : 0;
                        // 비일반각 비중: 타격 간격을 그 타일의 박으로 나눠 각도로 바꾼다(한 박 = 180도). 30·45·60·90·120·135·150·180도(와 거기에 180도를 더한 각)가 아닌 각의 비율.
                        int angN = 0, angOdd = 0;
                        for (int q = la + 1; q <= lb; q++)
                        {
                            if (!(notes[q].beat > 0)) continue;
                            double ang = (notes[q].t - notes[q - 1].t) / notes[q].beat * 180.0, am = ang % 180.0; angN++;
                            bool std = false;
                            foreach (double sa in StdAng) if (Math.Abs(am - sa) < 1.5) std = true;
                            if (!std) angOdd++;
                        }
                        double angShare = angN > 0 ? (double)angOdd / angN : 0;
                        if (StatLog != null) StatLog.Add(notes[la].tile + "~" + notes[lb].tile + " beatauto hit=" + bestN + " beats=" + beats.ToString("0") + " heads=" + heads);
                        if (Environment.GetEnvironmentVariable("BAUTO") != null) Console.Error.WriteLine("BAUTO " + notes[la].tile + "~" + notes[lb].tile + " B=" + (B * 1000).ToString("0.0") + " hit=" + bestN + " beats=" + beats.ToString("0") + " heads=" + heads + " odd=" + oddShare.ToString("0.00") + " flam=" + flam + " irr=" + irr.ToString("0.00") + " run=" + runShare.ToString("0.00") + " ang=" + angShare.ToString("0.00"));
                        // 박 안이 빽빽하고(박당 덩어리 2.5개 이상), 간격의 절반 넘게 박과 따로 놀고, 비일반각이 40% 이상이며, 간격이 되풀이되지 않는(불규칙도 0.35 이상) 구간만 후보로 본다.
                        // 박 하나에 고른 굴림이 한 손 타수(3~5타)만큼 딱 들어가는 구간(75ms 박 = 15ms 5타)은 간격이 박의 등분 자리에 놓여 "박과 따로 노는 비율"이 낮게 나온다.
                        // 그래도 틈이 불규칙하게 끼면 줄 타수가 4·3·4·1·3·3·2 로 흔들리므로, 이런 구간은 그 비율 기준을 낮춰(BeatAutoOddFit) 한 박 = 한 손으로 손속을 일정하게 한다
                        // (Grabinschrift 10458~10912. 사용자 2026-12-07 "일정 손속 유지").
                        double oddNeed = BeatAutoOdd;
                        {
                            var fc = new Dictionary<long, int>(); long fk = 0; int ft = 0;
                            for (int q = la + 1; q <= lb; q++) { double dq = notes[q].t - notes[q - 1].t; if (dq < 0.012) continue; long key = (long)Math.Round(dq * 2000); int cn; fc.TryGetValue(key, out cn); fc[key] = ++cn; if (cn > ft) { ft = cn; fk = key; } }
                            double fine = fk / 2000.0, per = fine > 0 ? B / fine : 0;
                            if (per >= 2.9 && per <= s.maxChord + 0.1 && Math.Abs(per - Math.Round(per)) < 0.03 * per && ft >= 0.5 * (lb - la)) oddNeed = BeatAutoOddFit;
                        }
                        if (bestN < BeatAutoHit * beats || heads < BeatAutoDense * beats || oddShare < oddNeed || angShare < BeatAutoAng || irr < BeatAutoIrr) break;
                        BeatAutoFound.Add(notes[la].tile + "-" + notes[lb].tile + ":박");
                        if (!autoApply) break;
                    }
                    // 구간 앞에서 시작해 구간 안까지 걸친 잇단 표시(셋잇단 1+2 등)는 지운다: 머리만 남으면 뒤 단계가 구간 안의 타격을 그 잇단의 뒤쪽으로 잘못 본다.
                    if (OptLockTupCut) for (int j = la - 1; j >= 0 && j >= la - 16; j--) if (tup[j] > 0 && j + tup[j] > la) { tup[j] = 0; tupHd[j] = 0; tupHf[j] = 0; tupSetS[j] = false; }
                    // 타격마다 박 번호를 먼저 매긴다.
                    var biA = new int[lb - la + 1];
                    for (int q = la; q <= lb; q++)
                    {
                        // 박 경계에 걸친 동타(앞 타격은 경계 바로 앞, 뒤 타격은 경계 위)는 박 머리다: 마지막 타격이 놓인 박으로 센다(앞 박에 붙이면 박 머리가 앞 손으로 간다).
                        int ce = q; if (OptLockChordHead) while (ce + 1 <= lb && gOf[ce + 1] == gOf[ce] && notes[ce + 1].t - notes[ce].t < 0.012) ce++;
                        int bi = (int)Math.Floor((notes[ce].t - t0) / B + 0.05);
                        if (q > la && gOf[q] == gOf[q - 1] && notes[q].t - notes[q - 1].t < 0.012) bi = biA[q - 1 - la];      // 동타는 가르지 않는다
                        // 박 머리 바로 앞의 꾸밈음(다음 타격과 20ms 안, 앞 타격과는 그 1.9배 이상 떨어짐)은 그 박에 넣는다: 박 경계로만 자르면 꾸밈음은 앞 손이,
                        // 본 타격은 다음 손이 쳐서 붙은 두 타가 손으로 갈린다(One One 1435|1436, 1439|1440).
                        else if (OptLockGrace && q < lb && notes[q + 1].t - notes[q].t < 0.020 && (q == la || notes[q].t - notes[q - 1].t >= 1.9 * (notes[q + 1].t - notes[q].t)))
                        { int bn = (int)Math.Floor((notes[q + 1].t - t0) / B + 0.05); if (bn == bi + 1) bi = bn; }
                        biA[q - la] = bi;
                    }
                    // 한 손에 다 안 들어가는 박(handCap 초과)은 앞에서부터 꽉 채우지 않고 고르게 나눈다(9타 = 5+4. 8+1 로 자르면 꼬리 한 타만 반대 손이 친다).
                    var capA = new int[lb - la + 1];
                    for (int q = la; q <= lb; )
                    {
                        int e2 = q; while (e2 + 1 <= lb && biA[e2 + 1 - la] == biA[q - la]) e2++;
                        int nb2 = e2 - q + 1, parts = (nb2 + handCap - 1) / handCap, cap = OptLockEven ? (nb2 + parts - 1) / parts : handCap;
                        for (int z = q; z <= e2; z++) capA[z - la] = cap;
                        q = e2 + 1;
                    }
                    int orig = notes[lb].slot, ns = (la > 0 ? notes[la - 1].slot : -1) + 1, lastBi = int.MinValue, inBeat = 0;
                    for (int q = la; q <= lb; q++)
                    {
                        int bi = biA[q - la];
                        if (lastBi != int.MinValue && bi != lastBi) { ns += Math.Max(1, bi - lastBi); inBeat = 0; }
                        else if (inBeat >= capA[q - la] && !(OptLockChordHead && gOf[q] == gOf[q - 1] && notes[q].t - notes[q - 1].t < 0.012)) { ns++; inBeat = 0; }       // 한 손에 다 안 들어가는 박은 다음 손으로 넘긴다
                        lastBi = bi; inBeat++;
                        notes[q].slot = ns; segS[q] = B; segX[q] = B; tup[q] = 0; tupHd[q] = 0; tupHf[q] = 0; tupSetS[q] = false;
                    }
                    int delta = ns - orig; if (lb + 1 < N && notes[lb + 1].slot + delta <= ns) delta = ns + 1 - notes[lb + 1].slot;
                    for (int q = lb + 1; q < N; q++) notes[q].slot += delta;
                    if (StatLog != null) StatLog.Add(notes[la].tile + "~" + notes[lb].tile + " beatfix B=" + (B * 1000).ToString("0.0") + " hit=" + bestN);
                    lockPrev = lb; la = lb + 1;
                }
            }

            if (guardProbe) return sch;   // 여유 판은 박 고정 구간(BeatAutoFound)만 쓰므로 여기서 끝낸다(뒤 단계는 그 목록을 바꾸지 않는다)
            // 2-0t) 셋잇단 1+2: 두 칸(한 박)에 타격 3개가 같은 간격으로 놓이면 박 위치(0, 2/3, 4/3칸)대로 앞 칸에 2개·뒤 칸에 1개가 들어간다.
            //       가운데 타격을 뒤 칸으로 옮겨 앞 손 1개 + 뒷손 2개로 친다(사용자 결정 2026-12-04: "오른손2 왼손1 → 오른손1 왼손2", 동타가 낀 것도).
            //       칸 나누기가 끝난 뒤에 옮기므로 박자 기준과 다른 칸은 그대로다(나누는 도중에 칸을 바꾸면 그 뒤 칸 길이 판단이 달라져 뒤쪽 손이 밀린다).
            //       조건: 앞 칸 = 덩어리 둘, 뒤 칸 = 덩어리 하나, 세 덩어리의 간격이 같고 칸 길이의 2/3, 그다음 타격이 정확히 다음 박(2칸 뒤)이거나 한 칸 넘게 쉰 뒤 박 위.
            if (OptTri12)
            {
                bool[] inRamp = null;
                if (rampTo != null) { inRamp = new bool[N]; for (int q = 0; q < N; q++) if (rampTo[q] > 0) for (int w = q; w <= rampTo[q] && w < N; w++) inRamp[w] = true; }
                for (int a0 = 0; a0 < N;)
                {
                    int sl = notes[a0].slot, a1 = a0; while (a1 + 1 < N && notes[a1 + 1].slot == sl) a1++;
                    int b0 = a1 + 1, g1 = gOf[a0], g2 = gOf[a1]; bool moved = false;
                    if (g2 == g1 + 1 && (a0 == 0 || gOf[a0 - 1] != g1) && b0 < N && gOf[b0] == g2 + 1 && notes[b0].slot == sl + 1 && (inRamp == null || !inRamp[a0]))
                    {
                        int b1 = b0; while (b1 + 1 < N && notes[b1 + 1].slot == sl + 1) b1++;
                        int m = a0 + gSize[g1];                                  // 가운데 덩어리의 첫 타격
                        double S3 = segS[a0], d1 = notes[m].t - notes[a0].t, d2 = notes[b0].t - notes[m].t;
                        bool chordy = gSize[g1] > 1 || gSize[g2] > 1 || gSize[g2 + 1] > 1;
                        bool whole = gOf[b1] == g2 + 1 && (b1 + 1 >= N || gOf[b1 + 1] != g2 + 1);     // 뒤 칸이 덩어리 하나로 끝난다
                        double xl = b1 + 1 < N ? (notes[b1 + 1].t - notes[a0].t) / S3 : 2;
                        bool land = Math.Abs(xl - 2) <= Tri12Tol || (xl >= 3 - Tri12Tol && Math.Abs(xl - Math.Round(xl)) <= Tri12Tol);
                        bool plain = true; for (int q = a0; q <= b1 && plain; q++) if (tup[q] > 0) plain = false;
                        bool fitS = Math.Abs(d1 / S3 - 2.0 / 3) <= Tri12Tol && Math.Abs((d1 + d2) / S3 - 4.0 / 3) <= Tri12Tol && land;
                        // 치던 칸이 셋잇단 칸(간격의 1.5배)보다 몇 % 짧거나 길면(빠르기가 조금씩 변하는 곡) 위 비율이 허용 오차를 벗어나 2+1 로 남았다.
                        // 칸 길이가 8% 안으로 같으면 셋잇단 자체의 길이로 본다: 착지가 첫 타격에서 간격 3개 뒤(또는 한 칸 넘게 쉰 뒤 박 위). 검사 2026-12-07(FV 3623, m30 398).
                        if (!fitS && OptTri12Geo && d1 > 0 && Math.Abs(Math.Log(S3 / (1.5 * d1))) < Tri12GeoTol)
                        {
                            double xg = b1 + 1 < N ? (notes[b1 + 1].t - notes[a0].t) / (1.5 * d1) : 2;
                            fitS = Math.Abs(xg - 2) <= Tri12Tol || (xg >= 3 - Tri12Tol && Math.Abs(xg - Math.Round(xg)) <= Tri12Tol);
                        }
                        if (whole && plain && S3 > 0 && d1 > 0 && d2 > 0 && (OptTri12Chord || !chordy) && gSize[g2] + gSize[g2 + 1] <= handCap
                            && Math.Abs(Math.Log(segS[b0] / S3)) < 0.02 && !(sOne < 1e6 && d1 >= sOne * 0.999)
                            && Math.Abs(Math.Log(d2 / d1)) < 0.05 && fitS)
                        {
                            for (int q = m; q <= a1; q++) notes[q].slot = sl + 1;
                            if (StatLog != null) StatLog.Add(notes[m].tile + " tri12" + (chordy ? "c" : ""));
                            a0 = b1 + 1; moved = true;
                        }
                    }
                    if (!moved) a0 = a1 + 1;
                }
            }

            // 2-0u) 단위 셋잇단 1+2: "동타 + 낱개" 단위(예: 3동타 + 20ms 뒤 1타 = 4타 뭉치)가 한 손 한계보다 빠르게 3의 배수만큼 이어지고, 그 앞에서 치던 칸이 단위 주기의 1.5배(= 단위 3개가 한 박)이면
            //       박마다 첫 단위는 앞 손, 나머지 두 단위는 뒷손이 친다(INVERSION 2375~·5907~·7596~: 8·8·8 → 4·8·4·8. 사용자 2026-12-08 "오4 왼8 가능함?"). 2-0t(셋잇단 1+2)의 단위판이다.
            //       워커는 이런 연타를 두 단위 = 한 칸(unitS)으로 깔끔하게 나눠 둔다: 그 배치일 때만, 첫 칸에서 시작해 박마다 두 칸씩 다시 매기고 늘어난 칸 수만큼 뒤 타격의 칸 번호를 민다
            //       (손 정하기는 이 뒤 단계들이 하므로 뒤쪽은 평소처럼 다시 맞춰진다).
            if (OptUnit12)
            {
                for (int a0 = 1; a0 < N; a0++)
                {
                    if (gOf[a0 - 1] == gOf[a0]) continue;
                    int ug = gOf[a0]; int un = UnitRun(grp, gSize, ug, out int uFirst, out double uU);
                    if (un < 3 || un % 3 != 0 || uFirst != ug) continue;
                    int usz = gSize[ug] + 1; int aEnd = a0 + un * usz - 1; if (2 * usz > handCap || aEnd >= N) continue;
                    int k0 = notes[a0].slot; bool uok = segS[a0 - 1] > 0 && Math.Abs(Math.Log(1.5 * uU / segS[a0 - 1])) < 0.08 && notes[a0 - 1].slot < k0 && uU < sMin * 0.999;
                    for (int j = 0; j < un && uok; j++) for (int q = a0 + j * usz; q < a0 + (j + 1) * usz && uok; q++) if (tup[q] > 0 || notes[q].slot != k0 + j / 2) uok = false;
                    int oldEnd = k0 + (un - 1) / 2, newEnd = k0 + 2 * (un / 3) - 1;
                    if (uok && (aEnd + 1 >= N || notes[aEnd + 1].slot > oldEnd))
                    {
                        for (int q = aEnd + 1; q < N; q++) notes[q].slot += newEnd - oldEnd;
                        for (int j = 0; j < un; j++) { int ns = k0 + 2 * (j / 3) + (j % 3 == 0 ? 0 : 1); for (int q = a0 + j * usz; q < a0 + (j + 1) * usz; q++) notes[q].slot = ns; }
                        if (StatLog != null) StatLog.Add(notes[a0].tile + " unit12");
                    }
                    a0 = aEnd;
                }
            }

            // 2-0h) 박 앞의 꾸밈음은 정박과 같은 칸: 느슨한 2타 덩어리(사이 12ms 이상·0.4칸 이하)가 칸의 끝에 걸렸는데 둘째 타격이 정확히 다음 칸의 시작 자리(이 칸 첫 타격에서 한 칸 뒤)이고
            //       그 다음 칸이 비어 있으면, 첫째는 꾸밈음이고 둘째가 정박이다: 둘 다 다음 칸(반대 손)으로 옮겨 꾸밈음 + 정박을 한 손이 굴린다
            //       (MAXIMUM BLASTER 1921~1931: 45도 타일 + 정박. 오·왼 번갈아 치는 박에서 꾸밈음이 앞 박의 손에 붙어 같은 손이 71ms 만에 또 치던 것. 사용자 2026-12-08 "45도짜리 왼손으로").
            //       다음 칸에 이미 타격이 있는 자리(꾸밈음을 빼면 고른 연타)는 2-1b 가 예전대로 처리한다.
            if (OptPickupKeep)
            {
                for (int b = 2; b < N; b++)
                {
                    int sl = notes[b].slot;
                    if (!pkRun[b] || gOf[b] != gOf[b - 1] || gSize[gOf[b]] != 2 || notes[b - 1].slot != sl || tup[b] > 0 || tup[b - 1] > 0) continue;
                    double Sg = segS[b], pg = notes[b].t - notes[b - 1].t; if (Sg <= 0 || pg < 0.012 || pg > 0.4 * Sg) continue;
                    int f = b - 1; while (f > 0 && notes[f - 1].slot == sl) f--;
                    if (f == b - 1 || Math.Abs((notes[b].t - notes[f].t) / Sg - 1) > 0.06) continue;      // 칸의 첫 타격이 아니고, 둘째 타격이 한 칸 뒤 자리
                    if (b + 1 < N && notes[b + 1].slot <= sl + 1) continue;                                // 다음 칸이 비어 있어야 한다
                    if (b + 1 < N && notes[b + 1].t - notes[b].t < 0.5 * Sg) continue;                     // 정박 뒤가 반 칸 넘게 빈다(연타 속 쌍이 아니다)
                    notes[b - 1].slot = sl + 1; notes[b].slot = sl + 1;
                    if (StatLog != null) StatLog.Add(notes[b - 1].tile + " pickup");
                }
            }

            // 2-0p) 못갖춘 3타 + 착지: 낱개 3타가 한 칸에 몰리고(한 손 3키) 같은 간격으로 바로 다음 박의 타격이 이어지면, 같은 손이 3키를 굴린 직후 또 쳐야 해서
            //       착지 타격이 검지가 아닌 손가락으로 밀린다. 가운데 2타를 비어 있는 다음 칸(반대 손)으로 옮겨 1 + 2 + 착지 1 로 친다
            //       (사용자 2026-12-04: "오른손3+오른손중지 → Down 2 E Down"). 딱 4타짜리 고른 연타일 때만(앞뒤 간격이 1.5배 이상 김), 번갈아 칠 수 없는 빠르기일 때만.
            if (OptPick121)
            {
                for (int a0 = 0; a0 + 3 < N;)
                {
                    int sl = notes[a0].slot, a1 = a0; while (a1 + 1 < N && notes[a1 + 1].slot == sl) a1++;
                    if (a1 == a0 + 2 && notes[a0 + 3].slot == sl + 2 && tup[a0] == 0 && tup[a0 + 1] == 0 && tup[a0 + 2] == 0 && tup[a0 + 3] == 0
                        && gSize[gOf[a0]] == 1 && gSize[gOf[a0 + 1]] == 1 && gSize[gOf[a0 + 2]] == 1 && gSize[gOf[a0 + 3]] == 1)
                    {
                        double d1 = notes[a0 + 1].t - notes[a0].t, d2 = notes[a0 + 2].t - notes[a0 + 1].t, d3 = notes[a0 + 3].t - notes[a0 + 2].t;
                        double before = a0 > 0 ? notes[a0].t - notes[a0 - 1].t : 9, after = a0 + 4 < N ? notes[a0 + 4].t - notes[a0 + 3].t : 9;
                        if (d1 > 0 && Math.Abs(Math.Log(d2 / d1)) < 0.05 && Math.Abs(Math.Log(d3 / d1)) < 0.05 && d1 < sMin * 0.999 && before >= d1 * 1.5 && after >= d1 * 1.5)
                        {
                            notes[a0 + 1].slot = sl + 1; notes[a0 + 2].slot = sl + 1;
                            if (StatLog != null) StatLog.Add(notes[a0].tile + " pick121");
                        }
                    }
                    a0 = a1 + 1;
                }
            }

            // 2-0a) 순간 손속 천장: 한 손 키를 다 쓰는 칸(예: 8키 꽉 참)은, 반 칸 길이가 천장 안이고 칸의 한가운데(0.5칸)에서 새 덩어리가 시작하면
            //       거기서 갈라 두 손이 나눠 친다(동타 둘씩 4번 = 8타 → 4+4, 3동타·3동타·2동타 → 6+2).
            //       가르면 칸이 하나 늘어 그 뒤 박이 뒤집히므로, 바로 이어지는 꽉 찬 칸 둘을 짝지어 가른다(늘어난 칸이 2개 = 박 그대로).
            //       짝이 없는 칸은 뒤에 빈 칸이 있을 때만(늘어난 칸이 그 빈 칸에 들어감) 가르고, 아니면 그대로 둔다. 다른 칸의 손은 바뀌지 않는다.
            if (burstOn && OptBurstSplit)
            {
                var gs = new List<int>();
                for (int q = 0; q < N; q++) if (q == 0 || notes[q].slot != notes[q - 1].slot) gs.Add(q);
                gs.Add(N);
                int G = gs.Count - 1, half = Math.Max(1, handCap * 3 / 4);
                var cut = new int[G]; var os = new int[G];
                for (int u = 0; u < G; u++)
                {
                    int a0 = gs[u], b0 = gs[u + 1] - 1;
                    cut[u] = -1; os[u] = notes[a0].slot;
                    if (b0 - a0 + 1 < handCap || segS[a0] / 2 < sBurst * 0.999) continue;
                    bool plain = true; for (int q = a0; q <= b0 && plain; q++) if (tup[q] > 0 || mainStart[q] || Math.Abs(Math.Log(segS[q] / segS[a0])) > 0.02) plain = false;
                    for (int q = a0 + 1; q <= b0 && plain; q++)
                    {
                        if (gOf[q] == gOf[q - 1]) continue;
                        double xq = (notes[q].t - notes[a0].t) / segS[a0];
                        if (xq < 0.5 - BurstTol) continue;
                        // 갈라진 두 묶음의 시작, 그리고 뒤 묶음과 다음 칸의 시작이 모두 천장 간격 이상 떨어져 있어야 한다.
                        double tq = notes[q].t - notes[a0].t, tn = gs[u + 1] < N ? notes[gs[u + 1]].t - notes[q].t : 10.0;
                        if (xq <= 0.5 + BurstTol && tq >= sBurst * 0.999 && tn >= sBurst * 0.999 && q - a0 <= half && b0 - q + 1 <= half) cut[u] = q;
                        break;
                    }
                }
                int add = 0;
                for (int u = 0; u < G;)
                {
                    if (cut[u] < 0) { if (add != 0) for (int q = gs[u]; q < gs[u + 1]; q++) notes[q].slot += add; u++; continue; }
                    int v = u; while (v + 1 < G && cut[v + 1] >= 0 && os[v + 1] == os[v] + 1) v++;
                    int len = v - u + 1;
                    if (len > BurstMaxRun) { for (int w = u; w <= v; w++) cut[w] = -1; continue; }   // 길게 이어지는 꽉 찬 연타는 "잠깐"이 아니다: 그대로 둔다
                    bool room = v + 1 >= G || os[v + 1] - os[v] >= 2;
                    if (len % 2 == 1 && !room) { cut[v] = -1; len--; }     // 짝이 없는 마지막 칸은 그대로 둔다
                    for (int w = u; w < u + len; w++)
                    {
                        for (int q = gs[w]; q < gs[w + 1]; q++) notes[q].slot = os[w] + add + (q >= cut[w] ? 1 : 0);
                        if (StatLog != null) StatLog.Add(notes[gs[w]].tile + " burstsplit " + (cut[w] - gs[w]) + "+" + (gs[w + 1] - cut[w]));
                        add++;
                    }
                    if (len % 2 == 1) add--;                                // 마지막으로 늘어난 칸은 뒤의 빈 칸에 들어갔다
                    u += len;
                }
            }

            // 2-0) 낱개 뒤의 동타: 칸이 낱개 하나로 시작하고 그 뒤에 낱개와 떨어진 동타·뭉치(안쪽 간격이 낱개와의 간격의 1/1.9 이하)가 이어지면
            //      같은 손의 새끼손가락이 낱개를 먼저 치고 나머지 손가락이 동타를 잇게 된다(4타 이상인 칸). 그 낱개만 앞 칸(반대 손)의 끝으로 옮겨
            //      동타가 칸을 시작하게 한다. 칸 나누기와 박자 기준은 건드리지 않으므로 다른 타격의 배정은 바뀌지 않는다.
            //      옮기는 낱개: 앞뒤가 다 넉넉히 비었거나(앞 타격에서 동타까지 한 칸 길이 이상이고 앞의 틈이 뒤의 틈보다 짧지 않음),
            //      동타보다 앞 타격에 뚜렷이 더 가까운 것(앞 굴림의 꼬리). 같은 간격으로 이어지는 촘촘한 연타 속의 낱개는 어느 쪽에도 속하지 않으므로 둔다.
            //      긴 쉼 뒤의 첫 타격(주손부터 친다)과 이미 6타 이상인 앞 칸(7타부터는 키 배열이 통째로 바뀐다)에도 손대지 않는다.
            if (OptSingleCut)
            {
                for (int sa = 1; sa + 2 < N; sa++)
                {
                    int sl = notes[sa].slot;
                    if (notes[sa - 1].slot == sl || notes[sa + 1].slot != sl || notes[sa + 2].slot != sl) continue;      // 칸의 첫 타격이고 뒤에 2타 이상
                    if (gSize[gOf[sa]] != 1 || mainStart[sa] || tup[sa] > 0) continue;
                    int sb = sa; while (sb + 1 < N && notes[sb + 1].slot == sl) sb++;
                    if (sb - sa + 1 < SingleCutMin) continue;
                    double g1 = notes[sa + 1].t - notes[sa].t, g0 = notes[sa].t - notes[sa - 1].t;
                    double d1 = notes[sa + 2].t - notes[sa + 1].t;
                    if (d1 >= 0.025 || d1 > g1 / 1.9) continue;                                                        // 낱개 뒤가 동타·뭉치가 아님
                    bool near = g0 <= SingleCutNear * g1;
                    bool room = g0 + g1 >= SingleCutRoom * segS[sa + 1] && g0 >= SingleCutPrev * g1;
                    if (!near && !room) continue;
                    if (OptSingleCutGap && !near && g0 >= sMin * 0.999 && segS[sa - 1] > 0 && g0 >= 0.75 * segS[sa - 1]) continue;
                    if (sl - notes[sa - 1].slot >= 4 || (sOne < 1e6 && g0 >= sOne * 0.999)) continue;                 // 쉼 뒤의 첫 타격
                    int pc = 0; for (int q = sa - 1; q >= 0 && notes[q].slot == sl - 1; q--) pc++;
                    if (pc >= SingleCutPc) continue;                                                                    // 앞 칸이 이미 네 손가락을 다 쓰면 옮긴 낱개를 엄지가 혼자 치게 된다 → 옮기지 않는다
                    if (StatLog != null) StatLog.Add(notes[sa + 1].tile + " singlecut");
                    notes[sa].slot = sl - 1; relBreak[sa] = !near;
                }
            }

            // 2-0f) 붙은 타격이 혼자 떨어진 칸: 앞 타격에 바짝 붙은(한 손 한계의 0.75배 안쪽) 낱개가 칸이 바뀌는 자리에 걸려 혼자 한 칸이 되고,
            //       그 칸이 앞 칸과 같은 손이면(칸 번호 차이가 짝수) 같은 손이 30~40ms 만에 따로 한 번 더 누르게 된다. 앞 칸에 붙여 한 칸(키 2개)으로 친다.
            //       (One One (low detail) 3025·3026: 320ms 쉰 뒤의 36ms 두 타가 오른손 두 칸으로 갈림. 뒤의 3029·3030 은 한 칸. 사용자 2026-12-07)
            if (OptPairJoin)
            {
                for (int sa = 1; sa < N; sa++)
                {
                    int sl = notes[sa].slot, sp = notes[sa - 1].slot;
                    if (sp == sl || ((sl - sp) & 1) != 0 || (sa + 1 < N && notes[sa + 1].slot == sl)) continue;       // 혼자 한 칸이고 앞 칸과 같은 손
                    if (tup[sa] > 0 || tup[sa - 1] > 0 || mainStart[sa]) continue;
                    double g0 = notes[sa].t - notes[sa - 1].t; if (g0 < 0.012 || g0 >= 0.75 * sMin) continue;
                    if (sa + 1 < N && notes[sa + 1].t - notes[sa].t < 2 * g0) continue;                              // 뒤 타격에도 붙어 있으면 연타의 한가운데다
                    int pc = 0; for (int q = sa - 1; q >= 0 && notes[q].slot == sp; q--) pc++;
                    if (pc >= s.maxChord) continue;
                    if (StatLog != null) StatLog.Add(notes[sa].tile + " pairjoin");
                    notes[sa].slot = sp;
                }
            }

            // 2-0g) 두 칸으로 갈린 꾸밈 덩어리: 간격이 한 손 한계의 0.4배 안쪽인 타격 3~5개(앞뒤는 그보다 넓게 비어 있음)가 칸 경계에 걸려 두 손으로 갈리면 한 칸으로 모은다.
            //       덩어리 머리가 칸의 첫 타격이면 꼬리를 그 칸으로 당기고, 아니면 머리 쪽을 뒤 칸으로 민다(Grabinschrift 5801~5804, 5807~5810: 6·12·19ms 로 벌어지는 4타가 2|2 로 갈림. 사용자 2026-12-07 "5801 손속 안맞음").
            if (OptClusterFix)
            {
                double tight = 0.4 * sMin;
                for (int ca = 0; ca < N; ca++)
                {
                    if (ca > 0 && notes[ca].t - notes[ca - 1].t < tight) continue;                       // 덩어리의 머리만
                    int cb = ca; while (cb + 1 < N && notes[cb + 1].t - notes[cb].t < tight) cb++;
                    int cn = cb - ca + 1; if (cn < 3 || cn > s.maxChord) { ca = cb; continue; }
                    int sA = notes[ca].slot, sB = notes[cb].slot; if (sB != sA + 1) { ca = cb; continue; }   // 바로 이웃한 두 칸(= 두 손)에 걸친 것만
                    bool ok = true; for (int q = ca; q <= cb; q++) if (tup[q] > 0 || (q > ca && mainStart[q])) ok = false;
                    // 점점 벌어지는 꾸밈만(간격이 매번 1.3배 이상 커짐: 6·12·19ms). 고른 연타 조각이나 동타 묶음은 건드리지 않는다(넓게 잡으면 다른 곡 수백 타가 뒤집힌다).
                    for (int q = ca + 2; q <= cb; q++) if (notes[q].t - notes[q - 1].t < 1.3 * (notes[q - 1].t - notes[q - 2].t)) ok = false;
                    if (notes[ca + 1].t - notes[ca].t < 0.003) ok = false;
                    if (!ok) { ca = cb; continue; }
                    int k = ca; while (notes[k].slot == sA) k++;                                          // k = 뒤 칸의 첫 타격
                    bool headFirst = ca == 0 || notes[ca - 1].slot != sA;
                    int rowB = 0; for (int q = k; q < N && notes[q].slot == sB; q++) rowB++;
                    int rowA = 0; for (int q = k - 1; q >= 0 && notes[q].slot == sA; q--) rowA++;
                    // 타격을 내주는 칸에 1타 이상 남을 때만(칸이 통째로 비면 앞뒤 칸이 같은 손으로 이어진다)
                    if (headFirst && rowA + (cb - k + 1) <= s.maxChord && rowB - (cb - k + 1) >= 1) { for (int q = k; q <= cb; q++) notes[q].slot = sA; if (StatLog != null) StatLog.Add(notes[ca].tile + " clusterfix"); }
                    else if (!headFirst && rowB + (k - ca) <= s.maxChord && rowA - (k - ca) >= 1) { for (int q = ca; q < k; q++) notes[q].slot = sB; if (StatLog != null) StatLog.Add(notes[ca].tile + " clusterfix"); }
                    ca = cb;
                }
            }

            // 2-0e) 빈 다음 칸 채우기: 칸의 끝자락(0.80칸 이상, 앞 덩어리와 sMin 이상 떨어짐)에 꼬리 덩어리가 붙어 있고
            //       바로 다음 칸(반대손)이 비어 있으면, 그 꼬리만 빈 다음 칸으로 옮겨 한 손 3타+빈 칸(예: 3011) 대신 교대(2111)로 친다.
            if (OptTailToEmpty)
            {
                for (int sa = 0; sa < N; )
                {
                    int sl = notes[sa].slot, sb = sa;
                    while (sb + 1 < N && notes[sb + 1].slot == sl) sb++;
                    if (sb + 1 < N && notes[sb + 1].slot >= sl + 2 && tup[sa] == 0)
                    {
                        int tb = sb; while (tb > sa && gOf[tb - 1] == gOf[sb]) tb--;
                        double seg = segS[sa];
                        if (tb > sa && tup[tb] == 0 && seg > 0
                            && (notes[tb].t - notes[sa].t) / seg >= 0.80
                            && notes[tb].t - notes[sa].t >= sMin * 0.999
                            && notes[tb].t - notes[tb - 1].t >= 0.5 * seg
                            && notes[sb + 1].t - notes[sb].t >= 0.5 * seg)
                        {
                            bool ok = true;
                            for (int q = sa - 1; ok && q >= 0 && notes[tb].t - notes[q].t < minRepeat; q--)
                                if (((notes[q].slot ^ (sl + 1)) & 1) == 0) ok = false;
                            for (int q = sb + 1; ok && q < N && notes[q].t - notes[sb].t < minRepeat; q++)
                                if (((notes[q].slot ^ (sl + 1)) & 1) == 0) ok = false;
                            if (ok && (guardAllOff || (guardSkip != null && guardSkip.Contains(tb)))) ok = false;
                            if (ok)
                            {
                                for (int q = tb; q <= sb; q++) notes[q].slot = sl + 1;
                                if (StatLog != null) StatLog.Add(notes[tb].tile + " tail2empty");
                                if (guardOut != null) guardOut.Add(new[] { tb, 1 });
                            }
                        }
                    }
                    sa = sb + 1;
                }
            }

            // 2-1) 주손 복귀: 부손 칸에만 타격이 연달아 떨어지면(주손이 계속 쉼) 그 지점부터 박자를 한 칸 밀어 주손이 치게 한다.
            var pins = ParsePins(s.handPins, s.rightMain, null);
            bool useDp = DpMode < 0 ? s.handMode == 1 : DpMode == 1;
            int[] slot0 = null;
            if (useDp) { slot0 = new int[N]; for (int q = 0; q < N; q++) slot0[q] = notes[q].slot; }
            if (s.maxSubRun >= 0)
            {
                int shift = 0; bool pending = false; int debt = -1, accTarget = -1;
                int runAt = -1;   // 부손 연속을 주손으로 넘긴 자리(그 뒤로 주손 칸만 이어지는 동안 유지)
                for (int i = 0; i < N;)
                {
                    int sl = notes[i].slot + shift;
                    // 넘치는 굴림(한 손 한도 초과)을 두 손으로 나누면 칸이 하나 더 들어가 그 뒤로 박이 뒤집힌다. 바로 뒤(4칸 안)에서 갚는다:
                    // 느린 낱개 몇 타뿐인 칸(4타 이하, 간격 0.3칸 이상)을 앞 칸과 같은 손이 이어 친다 — 앞 칸 시작에서 같은 키를 다시 누를 시간이 지났을 때만.
                    if (OptCapDebt)
                    {
                        if (capDebt[i]) debt = i;
                        else if (debt >= 0)
                        {
                            int pS = i - 1; while (pS > 0 && notes[pS - 1].slot == notes[pS].slot) pS--;
                            int eS = i; while (eS + 1 < N && notes[eS + 1].slot == notes[i].slot) eS++;
                            bool slow = eS - i + 1 <= 4 && eS - pS + 1 <= handCap;   // 두 칸을 합쳐도 한 손 키 수 안
                            for (int q = i; q <= eS && slow; q++) if (gSize[gOf[q]] != 1 || (q > i && notes[q].t - notes[q - 1].t < 0.3 * segS[i])) slow = false;
                            if (notes[i].t - notes[debt].t > 4.1 * segS[debt]) debt = -1;
                            else if (pS > debt && slow && sl == notes[pS].slot + 1 && notes[i].t - notes[pS].t >= minRepeat)
                            { shift++; sl++; debt = -1; if (StatLog != null) StatLog.Add(notes[i].tile + " capdebt"); }
                        }
                    }
                    // 손 지정 목록: 이 칸의 타일에 손이 지정돼 있으면 그대로 따른다(다른 규칙보다 먼저).
                    if (pins.Count > 0)
                    {
                        int pin = -1;
                        for (int q = i; q < N && notes[q].slot == notes[i].slot; q++) { int pv; if (pins.TryGetValue(notes[q].tile, out pv)) pin = pv; }
                        if (pin >= 0)
                        {
                            if ((sl & 1) != pin) { shift++; sl++; if (StatLog != null) StatLog.Add(notes[i].tile + " pin"); }
                            int ep = i; while (ep < N && notes[ep].slot == notes[i].slot) ep++;
                            while (i < ep) { notes[i].slot += shift; i++; }
                            pending = false; runAt = -1; debt = -1; accTarget = -1;
                            continue;
                        }
                    }
                    if ((sl & 1) == 0)
                    {
                        while (i < N && notes[i].slot + shift == sl) { notes[i].slot = sl; i++; }
                        pending = false;
                        continue;
                    }
                    // 빠른 구간의 첫 타격을 주손으로 옮겨 두었는데, 바로 앞의 느린 한 손 연타를 주손으로 넘기느라 박자를 민 탓에 다시 부손 칸이 됐으면
                    // 한 칸 더 민다(같은 키를 다시 누를 시간이 있을 때만).
                    // 잇단 구간을 지나 예전 칸 길이로 돌아온 첫 타격: 예전 격자로 세면 주손 차례인데 잇단 구간의 칸 수 때문에 부손 칸이 됐으면 한 칸 민다
                    // (그대로 두면 그 뒤 구간 전체에서 부손이 정박을 친다).
                    // 쉼 뒤에 부손이 이어 친 흐름에서, 그 뒤 첫 강박 칸(5타 이상이거나 3동타로 시작)이 부손 차례가 되면 주손이 받는다(같은 키를 다시 누를 시간이 있을 때).
                    if (OptRestGrid && OptAccFix && i == accTarget) { accTarget = -1; if (i > 0 && notes[i].t - notes[i - 1].t >= 0.5 * minRepeat) { shift++; runAt = -1; if (StatLog != null) StatLog.Add(notes[i].tile + " accfix"); continue; } }
                    if (OptGridBack && backFrom[i] >= 0 && ((sl - notes[backFrom[i]].slot - backN[i]) & 1) != 0)
                    { if (StatLog != null) StatLog.Add(notes[i].tile + " gridback n=" + backN[i] + " from=" + notes[backFrom[i]].tile + " slots=" + (sl - notes[backFrom[i]].slot)); backFrom[i] = -1; shift++; runAt = -1; continue; }
                    if (OptFastMain && mainStart[i] && runAt >= 0 && i > 0 && notes[i].t - notes[i - 1].t >= minRepeat) { shift++; runAt = -1; if (StatLog != null) StatLog.Add(notes[i].tile + " fastmain"); continue; }
                    // 빠른 구간의 첫 타격을 주손으로 옮긴다고 한 칸 건너뛰었는데, 그보다 앞에서 박자가 밀려 있어 실제로는 부손 → (주손 쉼) → 부손이 된 자리:
                    // 건너뛴 것을 되돌려 주손이 받게 한다(부손이 연달아 치지 않게).
                    if (OptBumpUndo && mainStart[i] && i > 0 && notes[i - 1].slot == sl - 2) { shift--; runAt = -1; if (StatLog != null) StatLog.Add(notes[i].tile + " bumpundo"); continue; }
                    // 부손이 낱개 하나를 치고 1키로 칠 만큼 느린 간격(1키 한계 이상, 3칸 이하)이 지난 뒤의 타격은 그 부손이 그대로 친다(느린 간격 = 같은 키를 한 번 더):
                    // 주손으로 넘기면 그 뒤의 교대가 뒤집혀 정박 동타가 부손으로 간다. 부손이 묶음(2타 이상)을 치고 쉰 경우는 아래 규칙대로 주손이 받는다.
                    if (OptSubKeep && i > 0 && sOne < 1e6 && (notes[i - 1].slot & 1) == 1 && notes[i - 1].slot != sl && sl - notes[i - 1].slot < 4
                        && notes[i].t - notes[i - 1].t >= sOne * 0.999 && (i < 2 || notes[i - 2].slot != notes[i - 1].slot)
                        && i >= 2 && (notes[i - 2].slot & 1) == 0 && notes[i - 1].t - notes[i - 2].t < sOne * 0.999
                        && (i + 1 >= N || notes[i + 1].slot != notes[i].slot))      // 이 타격도 낱개일 때만(동타·묶음은 주손이 받는다)
                    {
                        if (StatLog != null) StatLog.Add(notes[i].tile + " subkeep");
                        runAt = -1; pending = false;
                        int ek = i; while (ek < N && notes[ek].slot == notes[i].slot) ek++;
                        while (i < ek) { notes[i].slot += shift; i++; }
                        continue;
                    }
                    // 1키 한계보다 길게 쉰 뒤의 첫 타격도 주손으로 시작한다(느린 타격은 주손이라는 것과 같은 이치: 묶음을 치고 쉰 뒤 같은 부손이 또 치지 않게).
                    // 단, 칸마다 빠짐없이 번갈아 치던 흐름 한가운데의 짧은 쉼(2~3칸, 박에 딱 맞음)이면 박을 그대로 둔다: 쉼 앞뒤로 같은 박이 이어지는데
                    // 여기서 주손으로 넘기면 그 뒤 악구 전체에서 주손·부손이 뒤바뀐다(쉴 때마다 정박 손이 바뀜).
                    if (OptRestGrid && OptRestMain && i > 0 && sOne < 1e6 && (notes[i - 1].slot & 1) == 1 && notes[i].t - notes[i - 1].t >= sOne * 0.999
                        && sl - notes[i - 1].slot < Math.Max(4, 2 + RestShortMax) && (!RestGridSingle || i + 1 >= N || notes[i + 1].slot != notes[i].slot) && RestOnGrid(notes, i, segS[i]) && NextAccent(notes, gOf, gSize, i - 1, segS[i]) > i)   // 쉰 직후가 바로 강박이면 주손이 받는다
                    {
                        if (StatLog != null) StatLog.Add(notes[i].tile + " restgrid");
                        accTarget = NextAccent(notes, gOf, gSize, i, segS[i]);   // 그 뒤 첫 강박 칸은 주손이 받게 한다(아래)
                        runAt = -1; pending = false;
                        int ek = i; while (ek < N && notes[ek].slot == notes[i].slot) ek++;
                        while (i < ek) { notes[i].slot += shift; i++; }
                        continue;
                    }
                    // 쉰 뒤의 낱개 바로 다음 칸이 동타로 시작하면(낱개 → 동타 → 낱개 → 동타 꼴의 첫머리) 낱개는 부손이 치고 동타를 주손이 받는다.
                    if (OptRestLead && i > 0 && sOne < 1e6 && notes[i].t - notes[i - 1].t >= sOne * 0.999 && sl - notes[i - 1].slot < 4 && RestLead(notes, gOf, gSize, i, segS[i]))
                    {
                        if (StatLog != null) StatLog.Add(notes[i].tile + " restlead");
                        runAt = -1; pending = false;
                        notes[i].slot += shift; i++;
                        continue;
                    }
                    if (OptRestMain && i > 0 && sOne < 1e6 && (RestAny || (notes[i - 1].slot & 1) == 1) && notes[i].t - notes[i - 1].t >= sOne * 0.999) { shift++; runAt = -1; if (StatLog != null) StatLog.Add(notes[i].tile + " rest"); continue; }
                    // 3칸 넘게 쉰 뒤의 첫 타격은 주손으로 시작한다
                    if (i > 0 && sl - notes[i - 1].slot >= 4) { shift++; runAt = -1; if (StatLog != null) StatLog.Add(notes[i].tile + " rest"); continue; }
                    // 부손이 방금 쳤는데(그 사이 주손은 쉼) 또 부손 차례면 이번 것은 주손이 친다: 부손은 주손과 번갈아 칠 때만 쓴다.
                    // (부손 연속 허용 횟수를 3 이상으로 올려 둔 경우에는 그 설정을 따른다.)
                    if (OptSubAlt && s.maxSubRun <= 2 && i > 0 && (notes[i - 1].slot & 1) == 1 && notes[i - 1].slot != sl)
                    { shift++; runAt = -1; if (StatLog != null) StatLog.Add(notes[i].tile + " subalt"); continue; }
                    // 부손 칸: 여기서부터 부손 칸만 몇 번 연속인지 센다
                    int run = 0, j = i, last = int.MinValue;
                    while (j < N && ((notes[j].slot + shift) & 1) == 1)
                    {
                        if (j > i && notes[j].slot - notes[j - 1].slot >= 4) break;   // 긴 쉼은 여기서 끊고 따로 판정
                        if (notes[j].slot != last) { run++; last = notes[j].slot; }
                        j++;
                    }
                    if (run > s.maxSubRun || pending)
                    {
                        // 주손으로 넘기면 주손이 방금 친 직후에 또 치게 되는 자리(손이 순간적으로 두 배 빨라짐)에서는 넘기지 않고,
                        // 이 타격은 부손이 치게 둔 뒤 다음 타격에서 넘긴다.
                        bool prevMain = i > 0 && (notes[i - 1].slot & 1) == 0;
                        bool tooSoon = OptDefer && prevMain && notes[i].t - notes[i - 1].t < 2 * sMin * 0.999;
                        if (!tooSoon)
                        {
                            shift++; pending = false; runAt = i;
                            if (StatLog != null) StatLog.Add(notes[i].tile + " run");
                            continue;                                 // 주손으로 넘김 (i 는 그대로, 다시 판정)
                        }
                        pending = true;
                    }
                    runAt = -1;
                    // 이 칸 하나만 확정하고, 이어지는 부손 칸은 다시 판정한다.
                    int e2 = i; while (e2 < N && notes[e2].slot == notes[i].slot) e2++;
                    while (i < e2) { notes[i].slot += shift; i++; }
                }
            }

            // 2-1') 새 손 배정: 칸(한 손이 굴리는 묶음)마다 주손·부손 중 하나를 고르되, 맵 전체에서 벌점 합이 가장 작은 배정을 한 번에 찾는다.
            //   벌점: 쉰 뒤 부손이 시작 / 큰 묶음(5타 이상·3동타 시작)을 부손이 받음 / 부손이 연달아 침(주손은 쉼) / 한 칸 차이인데 같은 손이 또 침 / 빈 칸을 사이에 두고 손이 바뀜.
            //   손 지정 목록은 어길 수 없는 조건이다. 칸 나누기는 그대로 두고 칸 번호의 홀짝만 다시 매긴다.
            if (useDp)
            {
                var oldSub = new bool[N];
                for (int q = 0; q < N; q++) { oldSub[q] = (notes[q].slot & 1) == 1; notes[q].slot = slot0[q]; }
                var ua = new List<int>(); for (int q = 0; q < N; q++) if (q == 0 || notes[q].slot != notes[q - 1].slot) ua.Add(q);
                int U = ua.Count; const double INF = 1e15;
                var cost = new double[U, 2]; var from = new int[U, 2];
                // 기존 규칙 두 가지를 "자리 표시 + 벌점"으로 옮긴다.
                //  repayAt: 넘치는 굴림을 두 손으로 나눠 박이 뒤집힌 뒤, 4칸 안에서 느린 낱개 칸을 앞 칸과 같은 손이 이어 쳐서 되돌릴 수 있는 첫 자리.
                //  accFixAt: 고른 흐름 속 짧은 쉼 뒤의 첫 큰 묶음(5타 이상·3동타 시작). 부손 차례가 되면 주손이 연달아 쳐서 받는 자리.
                var repayAt = new bool[N]; var accFixAt = new bool[N];
                for (int u = 1, debt = -1; u < U; u++)
                {
                    int a1 = ua[u], b1 = (u + 1 < U ? ua[u + 1] : N) - 1, p1 = ua[u - 1];
                    if (capDebt[a1]) { debt = a1; continue; }
                    if (debt < 0) continue;
                    if (notes[a1].t - notes[debt].t > 4.1 * segS[debt]) { debt = -1; continue; }
                    bool slowU = b1 - a1 + 1 <= 4 && b1 - p1 + 1 <= handCap;
                    for (int q = a1; q <= b1 && slowU; q++) if (gSize[gOf[q]] != 1 || (q > a1 && notes[q].t - notes[q - 1].t < 0.3 * segS[a1])) slowU = false;
                    if (p1 > debt && slowU && slot0[a1] - slot0[a1 - 1] == 1 && notes[a1].t - notes[p1].t >= minRepeat) { repayAt[a1] = true; debt = -1; }
                }
                if (sOne < 1e6 && OptAccFix)
                    for (int u = 1; u < U; u++)
                    {
                        int a1 = ua[u];
                        if (notes[a1].t - notes[a1 - 1].t < sOne * 0.999 || slot0[a1] - slot0[a1 - 1] >= 4 || !RestOnGrid(notes, a1, segS[a1])) continue;
                        if (RestGridSingle && u + 1 < U && ua[u + 1] - a1 > 1) continue;                  // 쉰 뒤가 낱개가 아니면(동타·묶음) 주손이 받으므로 해당 없음
                        if (NextAccent(notes, gOf, gSize, a1 - 1, segS[a1]) <= a1) continue;   // 쉰 직후가 바로 큰 묶음
                        int na = NextAccent(notes, gOf, gSize, a1, segS[a1]);
                        if (na > a1 && na < N && ((slot0[na] - slot0[a1]) & 1) == 0) accFixAt[na] = true;   // 쉰 뒤를 부손이 이어 쳤을 때 번갈아 치면 부손 차례가 되는 자리만
                    }
                for (int u = 0; u < U; u++)
                {
                    int a0 = ua[u], b0 = (u + 1 < U ? ua[u + 1] : N) - 1, k = b0 - a0 + 1, pin = -1;
                    for (int q = a0; q <= b0; q++) { int pv; if (pins.TryGetValue(notes[q].tile, out pv)) pin = pv; }
                    bool acc = k >= 5 || gSize[gOf[a0]] >= 3;
                    for (int h = 0; h < 2; h++)
                    {
                        cost[u, h] = INF; from[u, h] = 0;
                        if (pin >= 0 && pin != h) continue;
                        double own = 0;
                        if (h == 1) { own += DpSub + DpSubN * k; if (acc) own += DpAcc; else if (gSize[gOf[a0]] == 2) own += DpAcc2; if (mainStart[a0]) own += DpFast; }
                        if (u == 0) { cost[u, h] = own + (h == 1 ? DpLong : 0); continue; }
                        int pa = ua[u - 1], pk = a0 - pa, d = slot0[a0] - slot0[a0 - 1];
                        double gap = notes[a0].t - notes[a0 - 1].t, ss = notes[a0].t - notes[pa].t;
                        // 칸 번호는 "빠른 구간은 주손부터"처럼 일부러 한 칸 건너뛴 자리에서 실제 박과 어긋난다. 앞 칸과의 시간 차가 칸 길이의 정수배에 가까우면 그 값을 쓴다.
                        if (DpTimeD && d < 4 && segS[a0] > 0 && Math.Abs(segS[pa] - segS[a0]) < 1e-9)
                        { double r = ss / segS[a0]; int rn = (int)Math.Round(r); if (rn >= 1 && rn <= 3 && Math.Abs(r - rn) < DpTimeTol) d = rn; }
                        bool longRest = d >= 4 && !(d <= 1 + RestShortMax && RestOnGrid(notes, a0, segS[a0]));
                        // 느린 간격(1키로 칠 빠르기)인지는 1키 한계에서 딱 끊지 않고 DpSlowBand 폭만큼 서서히 넘어간다(한계 바로 아래·위가 정반대로 판정되지 않게).
                        double wSlow = sOne >= 1e6 ? 0 : DpSlowBand <= 0 ? (gap >= sOne * 0.999 ? 1 : 0) : Clamp((gap / sOne - (1 - DpSlowBand)) / (2 * DpSlowBand), 0, 1);
                        // 부손이 낱개 하나를 치고 느린 간격 뒤에 또 낱개: 같은 키를 한 번 더 치는 셈이라 부손이 그대로 쳐도 된다(직전에 주손과 빠르게 번갈아 치던 흐름일 때)
                        bool keep = wSlow > 0 && k == 1 && pk == 1 && u >= 2 && notes[pa].t - notes[pa - 1].t < sOne * 0.999;
                        // 쉬운 연타: 두 칸을 합쳐도 한 손 키 수 안이고, 앞 칸 시작에서 같은 키를 다시 누를 시간이 지났고, 바로 앞 타격과도 붙어 있지 않다 → 한 손이 이어 굴리는 것과 같다.
                        bool lead = OptRestLead && wSlow > 0 && k == 1 && RestLead(notes, gOf, gSize, a0, segS[a0]);
                        bool easyDbl = d == 1 && ss >= minRepeat && k + pk <= handCap;
                        // 고르게 이어지던 흐름 한가운데의 짧은 쉼(박에 딱 맞음): 쉼 앞뒤로 같은 박이 이어지므로 "쉰 뒤는 주손"을 약하게만 적용하고, 박을 바꾸는 쪽에 벌점을 준다.
                        bool steady = wSlow > 0 && !acc && (!RestGridSingle || k == 1) && RestOnGrid(notes, a0, segS[a0]);   // 쉰 직후가 바로 큰 묶음이면 예전대로 주손이 받는다
                        // 큰 묶음이 이어지는 줄의 첫 묶음(바로 앞 칸은 큰 묶음이 아님)을 부손이 받는 것: 눈에 보이는 "주손 바뀜".
                        bool accOn = acc && !(pk >= 5 || gSize[gOf[pa]] >= 3);
                        if (accOn && DpAccRun) { int na = b0 + 1; if (na >= N) accOn = false; else { int nb = u + 2 < U ? ua[u + 2] - 1 : N - 1; accOn = nb - na + 1 >= 5 || gSize[gOf[na]] >= 3; } }
                        // 5타씩 치는 묶음 줄(10타·20타…)의 첫 묶음: 앞을 어느 손이 쳤든 주손이 받는다(같은 키를 다시 누를 시간이 안 되는 경우만 막는다). 사용자 결정 2026-12-04.
                        // 새 손 배정에만 있다(기존 손 배정은 그대로).
                        bool tupStart = OptTup55Main && (tupHd[a0] > 0 || tup[a0] >= 10) && !(a0 >= tup[a0] && tup[a0 - tup[a0]] == tup[a0]);
                        for (int hp = 0; hp < 2; hp++)
                        {
                            double c = cost[u - 1, hp]; if (c >= INF) continue;
                            if (tupStart) { if (h == 1) c += DpTupMain; else if (hp == 0 && ss < minRepeat && k + pk > handCap) c += 1e6; }
                            else if (longRest) { if (h == 1) c += DpLong; }
                            else
                            {
                                double cs = 0, cf = 0;
                                if (lead) { if (h == 1) cs = DpKeep; else cs = DpLeadMain; }
                                else if (keep && hp == 1 && h == 1) cs = DpKeep;
                                else if (steady) { int dS = d; if (RestUnit && RestUnitD && segS[a0] > 0) { double r9 = ss / segS[a0]; int rn9 = (int)Math.Round(r9); if (rn9 >= 1 && Math.Abs(r9 - rn9) < 0.15) dS = rn9; } bool keepSub = RestUnit && RestUnitKeep && h == 1 && hp == 1 && (dS & 1) == 0;   // 부손이 한 칸 쉬고 이어 침: 벌점을 거의 주지 않는다(그래야 이 벌점을 피하려고 앞 구간을 뒤집지 않는다)
                                    if (h == 1) cs = keepSub ? DpKeep - (mainStart[a0] ? DpFast : 0) : DpRestSteady; if ((h == hp) != ((dS & 1) == 0)) cs += DpFlipSteady; }
                                else if (h == 1) cs = DpRest;      // 느린 간격 뒤는 주손이 받는다
                                if (h == 1 && accOn) c += DpAccOn;
                                if (h == 1 && hp == 1) cf += DpSubRun;
                                if (h == hp && (d & 1) == 1)
                                {
                                    if (ss < minRepeat && k + pk > handCap) cf += 1e6;
                                    if (repayAt[a0]) cf += DpRepay;
                                    else if (accFixAt[a0] && gap >= 0.5 * minRepeat) cf += DpDblAcc;
                                    else cf += d == 1 ? (easyDbl ? DpDblEasy : DpDbl) : DpDbl3;
                                }
                                if (h == 1 && accFixAt[a0]) cf += DpAccFix;
                                if (h != hp && (d & 1) == 0) cf += DpSkip;
                                c += wSlow * cs + (1 - wSlow) * cf;
                            }
                            c += own;
                            if (c < cost[u, h]) { cost[u, h] = c; from[u, h] = hp; }
                        }
                    }
                    if (cost[u, 0] >= INF && cost[u, 1] >= INF) { cost[u, 0] = 0; cost[u, 1] = 1; }   // (있을 수 없지만) 막히면 주손부터 다시
                }
                var hand = new int[U]; hand[U - 1] = cost[U - 1, 0] <= cost[U - 1, 1] ? 0 : 1;
                for (int u = U - 1; u > 0; u--) hand[u - 1] = from[u, hand[u]];
                if (StatLog != null)
                {
                    // 기존 배정과 새 배정을 같은 잣대로 센다: 빠른 연타(한 칸 차이에 같은 손) / 빈 칸 두고 교대 / 부손 연속 / 느린 간격 뒤 부손 / 긴 쉼 뒤 부손 / 큰 묶음 부손 / 부손 타수
                    DpMetrics = "";
                    for (int w = 0; w < 2; w++)
                    {
                        int nDbl = 0, nSkip = 0, nRun = 0, nRest = 0, nLong = 0, nAcc = 0, nSubN = 0;
                        for (int u = 0; u < U; u++)
                        {
                            int a0 = ua[u], b0 = (u + 1 < U ? ua[u + 1] : N) - 1, k = b0 - a0 + 1;
                            int h = w == 0 ? (oldSub[a0] ? 1 : 0) : hand[u];
                            if (h == 1) { nSubN += k; if (k >= 5 || gSize[gOf[a0]] >= 3) nAcc++; }
                            if (u == 0) continue;
                            int hp = w == 0 ? (oldSub[a0 - 1] ? 1 : 0) : hand[u - 1], d = slot0[a0] - slot0[a0 - 1];
                            if (d >= 4) { if (h == 1) nLong++; }
                            else if (sOne < 1e6 && notes[a0].t - notes[a0 - 1].t >= sOne * 0.999) { if (h == 1) nRest++; }
                            else { if (h == 1 && hp == 1) nRun++; if (h == hp && (d & 1) == 1) nDbl++; if (h != hp && (d & 1) == 0) nSkip++; }
                        }
                        DpMetrics += (w == 0 ? "old" : " | new") + " dbl=" + nDbl + " skip=" + nSkip + " subrun=" + nRun + " restsub=" + nRest + " longsub=" + nLong + " accsub=" + nAcc + " subnotes=" + nSubN;
                    }
                }
                if (DpFacts != null)
                {
                    var facts = ParsePins(DpFacts, s.rightMain, null); DpFactBad = 0;
                    for (int u = 0; u < U; u++) { int fv; if (facts.TryGetValue(notes[ua[u]].tile, out fv) && fv != hand[u]) DpFactBad++; }
                }
                int sh = 0; DpDiff = 0; DpUnits = U;
                for (int u = 0; u < U; u++)
                {
                    int a0 = ua[u], b0 = (u + 1 < U ? ua[u + 1] : N) - 1;
                    if (((slot0[a0] + sh) & 1) != hand[u]) sh++;
                    for (int q = a0; q <= b0; q++) notes[q].slot = slot0[q] + sh;
                    bool df = oldSub[a0] != (hand[u] == 1); if (df) DpDiff++;
                    if (StatLog != null && notes[a0].tile >= DpDbgA && notes[a0].tile <= DpDbgB && u > 0)
                    {
                        int pa2 = ua[u - 1]; double S2 = segS[a0];
                        StatLog.Add(notes[a0].tile + " k=" + (b0 - a0 + 1) + " g=" + gSize[gOf[a0]] + " d=" + (slot0[a0] - slot0[a0 - 1]) + " gap=" + ((notes[a0].t - notes[a0 - 1].t) * 1000).ToString("0") + " ss=" + ((notes[a0].t - notes[pa2].t) * 1000).ToString("0") + " S=" + (S2 * 1000).ToString("0") + (mainStart[a0] ? " fast" : "") + " old=" + (oldSub[a0] ? "S" : "M") + " new=" + (hand[u] == 1 ? "S" : "M") + " c=" + cost[u, 0].ToString("0.00") + "/" + cost[u, 1].ToString("0.00") + " dpu");
                    }
                    if (StatLog != null && df && (u == 0 || oldSub[ua[u - 1]] == (hand[u - 1] == 1)))
                    {
                        int ln = 1; while (u + ln < U && oldSub[ua[u + ln]] != (hand[u + ln] == 1)) ln++;
                        int dd = u > 0 ? slot0[a0] - slot0[a0 - 1] : 0; double gp = u > 0 ? notes[a0].t - notes[a0 - 1].t : 0;
                        StatLog.Add(notes[a0].tile + " dprun len=" + ln + " sig=d" + Math.Min(dd, 5) + (sOne < 1e6 && gp >= sOne * 0.999 ? "s" : "f") + " k" + Math.Min(b0 - a0 + 1, 5) + (gSize[gOf[a0]] >= 3 ? "c" : "") + " p" + (u > 0 ? (oldSub[ua[u - 1]] ? "S" : "M") : "-") + " old" + (oldSub[a0] ? "S" : "M") + " pk" + (u > 0 ? Math.Min(a0 - ua[u - 1], 5) : 0) + " dpdiff");
                    }
                }
            }

            // 2-1g) 박 격자 고정: 칸 길이가 같은 구간 안에서는 "박 격자의 짝수 칸 = 주손"이 처음부터 끝까지 유지돼야 한다.
            //   위 단계들은 칸 번호를 차례로 밀어 가며 손을 정하므로, 한 번 어긋나면(넘치는 굴림을 두 손에 나눔, 쉰 뒤 주손부터 등) 그 뒤가 통째로 뒤집힌 채 이어진다.
            //   여기서는 타격 시각으로 박 격자를 따라가고(느린 밀림은 보정), 구간에서 더 많이 쓰인 쪽의 박(주손이 짝수 칸인지 홀수 칸인지)을 그 구간의 박으로 정한 뒤
            //   격자 위에 놓인 칸을 모두 그 박에 맞춘다. 격자 사이에 낀 칸(한 손 한도를 넘어 나눠 친 굴림 등)은 앞 칸과의 교대 관계만 유지한다.
            //   1키로 치는 느린 타격(앞뒤 간격이 모두 1키 한계 이상)과, 맞추면 같은 손이 바로 이어 치게 되는 칸은 건드리지 않는다.
            if (OptGridLock && N > 0)
            {
                var ub = new List<int>(); for (int q = 0; q < N; q++) if (q == 0 || notes[q].slot != notes[q - 1].slot) ub.Add(q);
                int U2 = ub.Count; var gk = new int[U2]; var on = new bool[U2]; var ong = new bool[U2]; var gres = new double[U2]; var keepAbs = new bool[U2]; var sec = new int[U2]; var oh = new int[U2];
                int nsec = -1; double off = 0;
                for (int u = 0; u < U2; u++)
                {
                    int a1 = ub[u], b1 = (u + 1 < U2 ? ub[u + 1] : N) - 1; double S1 = segS[a1], t1 = notes[a1].t;
                    oh[u] = notes[a1].slot & 1;
                    bool brk = u == 0 || S1 <= 0 || Math.Abs(S1 - segS[ub[u - 1]]) > 0.02 * S1 || t1 - notes[ub[u - 1]].t > GridLockBreak * S1;
                    if (brk) { nsec++; off = t1; }
                    sec[u] = nsec;
                    if (S1 <= 0) continue;
                    double x = (t1 - off) / S1; int kk = (int)Math.Round(x); double res = x - kk;
                    keepAbs[u] = sOne < 1e6 && a1 > 0 && notes[a1].t - notes[a1 - 1].t >= sOne * 0.999 && (b1 + 1 >= N || notes[b1 + 1].t - notes[b1].t >= sOne * 0.999);
                    // 앞뒤 칸이 모두 한 칸 넘게 떨어진 타격(띄엄띄엄 치는 엇박 등)은 번갈아 치는 흐름이 아니므로 위 단계가 정한 손(주손 복귀 등)을 그대로 둔다.
                    if (!(u > 0 && t1 - notes[ub[u - 1]].t < 1.5 * S1) && !(u + 1 < U2 && notes[ub[u + 1]].t - t1 < 1.5 * S1)) keepAbs[u] = true;
                    if (Math.Abs(res) <= GridLockTol) { gk[u] = kk; ong[u] = true; gres[u] = Math.Abs(res); on[u] = !keepAbs[u]; off += 0.5 * res * S1; }
                }
                var cnt = new int[nsec + 1, 2]; var wsum = new double[nsec + 1, 2]; var wn = new int[nsec + 1, 2]; var secP = new int[nsec + 1];
                for (int u = 0; u < U2; u++) if (on[u]) { cnt[sec[u], (gk[u] & 1) ^ oh[u]]++; wsum[sec[u], gk[u] & 1] += (u + 1 < U2 ? ub[u + 1] : N) - ub[u]; wn[sec[u], gk[u] & 1]++; }
                // 구간의 박: 지금 배정이 한쪽으로 뚜렷하면(GridLockFrac 이상) 그쪽. 반반으로 갈려 있으면 타격이 더 많이 몰린 칸(칸당 평균 타수)이 정박 = 주손.
                for (int z = 0; z <= nsec; z++)
                {
                    int c0 = cnt[z, 0], c1 = cnt[z, 1]; secP[z] = -1;
                    if (c0 + c1 < GridLockMin) continue;
                    if (Math.Max(c0, c1) >= GridLockFrac * (c0 + c1)) { if (GridLockMode >= 2) secP[z] = c0 >= c1 ? 0 : 1; continue; }   // 한쪽으로 뚜렷한 구간은 기본 설정에서는 건드리지 않는다
                    double dw = wsum[z, 0] / Math.Max(1, wn[z, 0]) - wsum[z, 1] / Math.Max(1, wn[z, 1]);
                    if (Math.Abs(dw) >= GridLockW) secP[z] = dw > 0 ? 0 : 1;
                }
                // 타일 방향 근거(OptDirBeat, 설정 restMode = 1): 주변(앞뒤 DirWin 칸)에서 수평이 아닌 타일이 한쪽 박에만 몰려 있고 반대쪽 박은 수평 타일이면
                // "수평 = 정박"으로 본다(사용자 2026-12-05). 그 자리의 칸만 박 격자에 맞춘다(정박 = 주손). 타일이 전부 수평인 구간은 근거가 없으므로 건드리지 않는다.
                int[] locP = null, weakP = null;
                if (OptDirBeat)
                {
                    locP = new int[U2]; weakP = new int[U2]; var hz = new int[U2];   // 1 = 수평, 2 = 수평 아님, 0 = 모름
                    for (int u = 0; u < U2; u++)
                    {
                        locP[u] = -1; weakP[u] = -1; double dd = notes[ub[u]].dir;
                        if (!double.IsNaN(dd)) { double m = Math.Abs(dd) % 180; hz[u] = (m < DirTol || m > 180 - DirTol) ? 1 : 2; }
                    }
                    for (int u = 0; u < U2; u++)
                    {
                        if (!ong[u]) continue;
                        int v0 = 0, v1 = 0, h0 = 0, h1 = 0;
                        for (int v = Math.Max(0, u - DirWin); v <= Math.Min(U2 - 1, u + DirWin); v++)
                        {
                            if (sec[v] != sec[u] || !ong[v] || hz[v] == 0 || gres[v] > DirRes) continue;   // 박에서 살짝 벗어난 타격(1/4칸 등)은 근거로 세지 않는다
                            if (hz[v] == 2) { if ((gk[v] & 1) == 0) v0++; else v1++; } else { if ((gk[v] & 1) == 0) h0++; else h1++; }
                        }
                        int nv = v0 + v1, vp = v0 >= v1 ? 0 : 1;
                        if (nv >= DirMinV && Math.Max(v0, v1) >= DirFrac * nv && (vp == 0 ? h1 : h0) >= DirMinH) locP[u] = 1 - vp;
                        // 약한 근거(수평 아닌 타일이 DirMinVWeak 개뿐): 번지지 않고, 쉬었다 들어오는 칸 하나에만 쓴다(뒤집힌 흐름을 쉼 뒤에 그대로 잇지 않게).
                        else if (nv >= DirMinVWeak && Math.Max(v0, v1) == nv && (vp == 0 ? h1 : h0) >= DirMinH) weakP[u] = 1 - vp;
                    }
                    // 근거가 잡힌 자리와 끊김 없이 이어진 흐름(한 칸 간격, 또는 한 칸 쉼)은 같은 박이다: 앞뒤로 번져 나간다(DirSpread 칸까지).
                    if (DirSpread > 0)
                    {
                        var dist = new int[U2];
                        for (int u = 1; u < U2; u++)
                            if (locP[u] < 0 && locP[u - 1] >= 0 && dist[u - 1] < DirSpread && sec[u] == sec[u - 1] && ong[u] && notes[ub[u]].t - notes[ub[u - 1]].t < 2.2 * segS[ub[u]]) { locP[u] = locP[u - 1]; dist[u] = dist[u - 1] + 1; }
                        for (int u = U2 - 2; u >= 0; u--)
                            if (locP[u] < 0 && locP[u + 1] >= 0 && dist[u + 1] < DirSpread && sec[u] == sec[u + 1] && ong[u] && notes[ub[u + 1]].t - notes[ub[u]].t < 2.2 * segS[ub[u]]) { locP[u] = locP[u + 1]; dist[u] = dist[u + 1] + 1; }
                    }
                }
                var nh = new int[U2]; int lockN = 0;
                for (int u = 0; u < U2; u++)
                {
                    int a1 = ub[u]; int c0 = cnt[sec[u], 0], c1 = cnt[sec[u], 1];
                    int P = secP[sec[u]];
                    bool onU = on[u];
                    if (locP != null && locP[u] < 0 && weakP[u] >= 0 && u > 0 && ong[u] && !keepAbs[u] && sec[u] == sec[u - 1]
                        && notes[a1].t - notes[ub[u - 1]].t >= 1.5 * segS[a1] && notes[a1].t - notes[ub[u - 1]].t < 2.2 * segS[a1]) { P = weakP[u]; onU = true; }
                    if (locP != null && locP[u] >= 0)
                    {
                        P = locP[u];
                        // 한 칸 쉰 자리의 타격(앞뒤가 모두 느린 간격)도, 쉼이 두 칸 남짓이면 박에 맞춘다
                        if (!onU && ong[u] && ((u > 0 && notes[a1].t - notes[ub[u - 1]].t < 2.2 * segS[a1]) || (u + 1 < U2 && notes[ub[u + 1]].t - notes[a1].t < 2.2 * segS[a1]))) onU = true;
                    }
                    // 바로 앞 칸과 붙어 있으면(1.5칸 안) 구간이 달라도 앞 칸과의 교대 관계를 그대로 잇는다(구간 경계에서 같은 손이 연달아 치지 않게).
                    bool tight = u > 0 && notes[a1].t - notes[ub[u - 1]].t < 1.5 * segS[a1];
                    bool same = u > 0 && sec[u] == sec[u - 1];
                    int rel = u > 0 ? (oh[u] == oh[u - 1] ? nh[u - 1] : 1 - nh[u - 1]) : oh[u];
                    int cand = keepAbs[u] ? oh[u] : tight ? rel : (same && P >= 0 ? rel : oh[u]);
                    if (onU && P >= 0)
                    {
                        int want = (gk[u] & 1) ^ P;
                        if (!(tight && want == nh[u - 1])) cand = want;
                    }
                    nh[u] = cand;
                    if (StatLog != null && notes[a1].tile >= DpDbgA && notes[a1].tile <= DpDbgB) StatLog.Add(notes[a1].tile + " sec=" + sec[u] + " k=" + gk[u] + (on[u] ? " on" : " off") + (keepAbs[u] ? " keep" : "") + " n=" + ((u + 1 < U2 ? ub[u + 1] : N) - a1) + " g=" + gSize[gOf[a1]] + " oh=" + oh[u] + " nh=" + cand + " P=" + P + " c=" + c0 + ":" + c1 + " S=" + (segS[a1] * 1000).ToString("0.00") + " glu");
                    if (cand != oh[u]) { lockN++; if (StatLog != null && (u == 0 || nh[u - 1] == oh[u - 1])) StatLog.Add(notes[a1].tile + " gridlock"); }
                }
                if (lockN > 0)
                {
                    int prevOld = 0, prevNew = 0;
                    for (int u = 0; u < U2; u++)
                    {
                        int a1 = ub[u], b1 = (u + 1 < U2 ? ub[u + 1] : N) - 1, so = notes[a1].slot;
                        int sn = u == 0 ? so : prevNew + Math.Max(1, so - prevOld);
                        if ((sn & 1) != nh[u]) sn++;
                        for (int q = a1; q <= b1; q++) notes[q].slot = sn;
                        prevOld = so; prevNew = sn;
                    }
                }
                GridLockCount = lockN;
            }

            // 2-1c) 떨어진 2타 묶음(느슨한 동타): 두 타격이 한 손 한계보다 짧은 간격으로 붙어 있고 앞뒤는 그 1.9배 이상 비었는데, 양손에 하나씩 갈려 있으면
            // 한 손이 둘 다 친다(One One 3039·3040: 박에서 1.5칸 뒤에 시작해 둘째 타격이 칸 경계에 걸려 왼·오 연타로 갈렸다).
            // 박 엔진(2-1h)보다 먼저 합친다: 갈린 채로 두면 둘째 타격이 격자 밖 칸으로 세어져 엔진이 박 기준을 다시 잡는다(One One 3046~3048 뒤로 정박 묶음이 전부 왼손).
            // 뒤따르는 타격은 다음 쉼(1.6칸 이상)까지 손을 하나씩 당긴다. 묶음 뒤에 타격이 둘 넘게 바로 이어지면(이어지는 연타의 일부) 건드리지 않는다: 합친 뒤 엔진이 손을 다시 정하면서 같은 손이 연달아 칠 수 있다(m27 1033·1035).
            if (OptPairAnchor)
            {
                for (int a2 = 1; a2 + 1 < N; a2++)
                {
                    int b2 = a2 + 1; double d1 = notes[b2].t - notes[a2].t, Sg = segS[a2];
                    if (Sg <= 0 || d1 < 0.012 || d1 >= sMin * 0.999 || d1 > 0.55 * Sg) continue;
                    if (((notes[a2].slot ^ notes[b2].slot) & 1) == 0) continue;                       // 이미 같은 손
                    if (notes[a2 - 1].slot == notes[a2].slot || (b2 + 1 < N && notes[b2 + 1].slot == notes[b2].slot)) continue;   // 각자 칸에 혼자여야 한다
                    if (notes[a2].t - notes[a2 - 1].t < 1.9 * d1 || (b2 + 1 < N && notes[b2 + 1].t - notes[b2].t < 1.9 * d1)) continue;
                    if (tup[a2] != 0 || tup[b2] != 0) continue;
                    int e2 = b2; while (e2 + 1 < N && notes[e2 + 1].t - notes[e2].t < 1.6 * Sg) e2++;
                    if (e2 - b2 > 1) continue;
                    int dl = notes[b2].slot - notes[a2].slot;
                    for (int q = b2; q <= e2; q++) notes[q].slot -= dl;
                    if (StatLog != null) StatLog.Add(notes[a2].tile + " pairjoin");
                    if (Environment.GetEnvironmentVariable("BAUTO") != null) Console.Error.WriteLine("PJ " + notes[a2].tile);
                }
            }

            // 2-1h) 주손 판별 엔진(Beat.cs, 설정 restMode = 2 "박 엔진"): 엔진이 확신하는 칸은 정박 = 주손, 엇박 = 부손으로 맞춘다.
            //   확신이 낮거나 박 격자 밖인 칸은 위 단계가 정한 손을 두되, 바로 앞 칸과 붙어 있으면 앞 칸과의 교대 관계를 그대로 잇는다.
            //   맞추면 붙어 있는 앞 칸과 같은 손이 되는 자리(격자 밖 굴림 바로 뒤 등)는 건드리지 않는다. 손 지정 목록이 걸린 칸도 그대로 둔다.
            if (OptBeatEng && N > 0)
            {
                var be = BeatEngine.Run(notes, segS, gOf, gSize);
                var tupBlocked = new List<int>();   // 머리를 주손으로 못 맞춘 셋잇단(바로 앞에 주손이 붙어 있음)의 머리 타격
                int U3 = be.start.Length; var oh3 = new int[U3]; var nh3 = new int[U3]; var mergePrev3 = new bool[U3]; int chg = 0;
                for (int u = 0; u < U3; u++)
                {
                    int a1 = be.start[u], b1 = a1 + be.size[u] - 1;
                    oh3[u] = notes[a1].slot & 1;
                    bool tight = u > 0 && notes[a1].t - notes[be.start[u - 1]].t < 1.5 * segS[a1];
                    int rel = u > 0 ? (oh3[u] == oh3[u - 1] ? nh3[u - 1] : 1 - nh3[u - 1]) : oh3[u];
                    // 정확히 1.5칸 떨어진 자리는 소수점 끝자리에 따라 붙음/안 붙음이 갈린다(앞쪽 칸 길이 계산 경로만 달라져도 뒤 200타가 뒤집혔다).
                    // 그 자리가 격자 밖이고 바로 뒤에 엔진이 확신하는 칸이 붙어 있으면, 그 칸이 제 박의 손을 잡을 수 있는 쪽(반대 손)으로 정한다.
                    if (OptBeatTie && u > 0 && u + 1 < U3 && !be.onGrid[u] && Math.Abs((notes[a1].t - notes[be.start[u - 1]].t) / (1.5 * segS[a1]) - 1) < 0.001
                        && be.onGrid[u + 1] && be.conf[u + 1] >= BeatConf && notes[be.start[u + 1]].t - notes[a1].t < 1.499 * segS[be.start[u + 1]])
                    {
                        int need = be.onBeat[u + 1] ? 1 : 0;      // 뒤 칸이 원하는 손의 반대
                        if (rel == need && oh3[u] != need) tight = true; else if (oh3[u] == need && rel != need) tight = false;
                    }
                    int cand = tight ? rel : oh3[u];
                    bool pinned = false;
                    if (pins.Count > 0) for (int q = a1; q <= b1; q++) if (pins.ContainsKey(notes[q].tile)) pinned = true;
                    // 느린 셋잇단 1+2(tup = 3): 셋잇단의 첫 타격은 주손, 나머지 둘은 부손(엔진이 뒤집지 않는다).
                    int t6 = -1; for (int j = a1; j >= 0 && j > a1 - 16; j--) if (tupHd[j] > 0) { if (a1 < j + tup[j]) t6 = j; break; }
                    // 줄의 머리가 앞 타격의 칸에 붙어 있고(칸의 첫 타격이 아님) 그 머리가 끼움음일 수 있으면, 머리를 한 타 뒤로 잡아 다시 짜게 알린다.
                    for (int j = a1 + 1; j <= b1; j++) if (tupHd[j] > 0 && tupPick[j] && tupShiftOut != null) tupShiftOut.Add(j);
                    if (pinned) cand = oh3[u];
                    else if (t6 >= 0)
                    {
                        bool headMain = t6 == a1 && (tupSetS[t6] || !(t6 >= tup[t6] && tupHd[t6 - tup[t6]] > 0));
                        // 머리를 주손으로 맞추면 바로 앞 칸도 주손인데 그 사이가 2키 기준의 1.5배(TupHeadAltGap)보다 짧을 때(예: 오4 바로 뒤 54ms 에 또 오3)는 번갈아 친다:
                        // 셋잇단이 부손에서 시작해 왼1 + 오2 가 된다(2026-12-04 에 알린 것과 같은 꼴). 120ms 쯤 떨어진 낱개 뒤는 지금처럼 주손(사용자 지정 m44 1003: 오2 왼4). 검사 2026-12-07.
                        if (headMain && OptTupHeadAlt && u > 0 && nh3[u - 1] == 0 && a1 > 0 && notes[a1].t - notes[a1 - 1].t < TupHeadAltGap * sMin * 0.999) { headMain = false; tupBlocked.Add(t6); if (tupBlockedOut != null) tupBlockedOut.Add(t6); }
                        cand = headMain ? 0 : (u > 0 ? 1 - nh3[u - 1] : 1);
                    }   // 머리가 앞 타격과 한 칸이면(t6 가 칸 중간) 그 칸의 손을 따르고, 뒤 둘은 그 반대 손
                    else if (be.onGrid[u] && be.conf[u] >= BeatConf)
                    {
                        int want = be.onBeat[u] ? 0 : 1;
                        if (!(tight && want == nh3[u - 1])) cand = want;
                        // 엔진이 확신하는 정박의 묶음(2타 이상)인데 바로 앞 칸(격자 밖의 낱개)이 같은 손을 먼저 잡아 막힌 경우: 앞 칸을 반대 손으로 돌리고 이 칸이 제 손을 잡는다.
                        // 앞 칸이 그 앞 칸과 넉넉히(1.6칸 이상) 떨어져 있어 손을 바꿔도 연달아 치지 않을 때만(One One 3038·3039: 정박의 2타 묶음이 왼손으로 밀림).
                        else if (OptBeatBack && u >= 1 && want == 0 && be.size[u] >= 2 && be.size[u - 1] == 1 && !(be.onGrid[u - 1] && be.conf[u - 1] >= BeatConf) && tup[be.start[u - 1]] == 0
                            && !pins.ContainsKey(notes[be.start[u - 1]].tile) && notes[a1].t - notes[be.start[u - 1]].t >= 0.99 * segS[a1]
                            && (u < 2 || notes[be.start[u - 1]].t - notes[be.start[u - 2] + be.size[u - 2] - 1].t >= 1.6 * segS[a1]))
                        {
                            nh3[u - 1] = 1 - nh3[u - 1]; cand = want;
                            if (StatLog != null) StatLog.Add(notes[a1].tile + " beatback");
                        }
                        // 앞의 짧은 비격자·저확신 구간 때문에 확신 높은 정박 구간(6칸 이상)이 통째로 뒤집힌 경우:
                        // 그 사이 전환 구간 안에 sMin 미만으로 바짝 붙어 불필요하게 갈린 두 칸이 있으면 하나로 합쳐 뒤쪽 박을 되살린다.
                        else if (OptBeatBridge && u >= 2)
                        {
                            int runFlips = 0, simH = cand;
                            for (int w = u; w < U3 && runFlips < 6; w++)
                            {
                                if (w > u)
                                {
                                    bool tw = notes[be.start[w]].t - notes[be.start[w - 1]].t < 1.5 * segS[be.start[w]];
                                    if (!tw) break;
                                    int ohw = notes[be.start[w]].slot & 1, ohp = notes[be.start[w - 1]].slot & 1;
                                    simH = ohw == ohp ? simH : 1 - simH;
                                }
                                if (be.onGrid[w] && be.conf[w] >= BeatConf)
                                {
                                    if ((be.onBeat[w] ? 0 : 1) != simH) runFlips++; else break;
                                }
                            }
                            if (runFlips >= 6)
                            {
                                int bestV = -1; double bestDt = 1e9;
                                for (int v = u - 2; v >= Math.Max(0, u - 8); v--)
                                {
                                    if ((be.onGrid[v] && be.conf[v] >= BeatConf) || (be.onGrid[v + 1] && be.conf[v + 1] >= BeatConf)) break;
                                    int av = be.start[v], bv = av + be.size[v] - 1, av2 = be.start[v + 1], bv2 = av2 + be.size[v + 1] - 1;
                                    if (tup[av] != 0 || tup[av2] != 0) break;
                                    bool pinV = false;
                                    if (pins.Count > 0) for (int q = av; q <= bv2 && !pinV; q++) if (pins.ContainsKey(notes[q].tile)) pinV = true;
                                    if (pinV) break;
                                    if (mergePrev3[v] || mergePrev3[v + 1]) continue;
                                    double dt = notes[av2].t - notes[av].t;
                                    double span = notes[bv2].t - notes[av].t;
                                    double sLim = Math.Max(segS[av], segS[av2]);
                                    if (dt < sMin * 0.999 && be.size[v] + be.size[v + 1] <= handCap && span < sLim * 0.95 && dt < bestDt)
                                    { bestDt = dt; bestV = v; }
                                }
                                if (bestV >= 0)
                                {
                                    mergePrev3[bestV + 1] = true;
                                    for (int v = bestV + 1; v < u; v++) nh3[v] = 1 - nh3[v];
                                    cand = want;
                                    if (StatLog != null) StatLog.Add(notes[be.start[bestV]].tile + " beatbridge->" + notes[a1].tile);
                                }
                            }
                        }
                    }
                    // 셋잇단 줄의 착지: 1+2 셋잇단의 뒤 둘 바로 다음에 같은 간격으로 이어지는 타격은 뒤 둘을 친 손이 또 칠 수 없다(같은 손이 그 간격으로 세 번 연달아 침).
                    // 엔진의 박 격자(낱개 간격 기준)로는 엇박이어도 반대 손이 받는다(One One (low detail) 608·609 왼 → 610 도 왼).
                    if (OptTupLand && !pinned && t6 < 0 && u > 0 && cand == nh3[u - 1] && a1 > 0)
                    {
                        int pa = be.start[u - 1], tp = -1;
                        for (int j = pa; j >= 0 && j > pa - 16; j--) if (tupHd[j] > 0) { if (pa < j + tup[j]) tp = j; break; }
                        if (tp >= 0 && pa > tp && a1 == tp + tup[tp] && tupHf[tp] > 0 && notes[a1].t - notes[a1 - 1].t < 1.1 * tupHf[tp] / 1.5 && notes[a1].t - notes[a1 - 1].t < TupHeadAltGap * sMin * 0.999)
                        { cand = 1 - nh3[u - 1]; if (StatLog != null) StatLog.Add(notes[a1].tile + " tupland"); }
                    }
                    nh3[u] = cand;
                }
                chg = 0; for (int u = 0; u < U3; u++) if (nh3[u] != oh3[u] || mergePrev3[u]) chg++;
                if (chg > 0)
                {
                    int prevOld = 0, prevNew = 0;
                    for (int u = 0; u < U3; u++)
                    {
                        int a1 = be.start[u], b1 = a1 + be.size[u] - 1, so = notes[a1].slot;
                        int sn;
                        if (u > 0 && mergePrev3[u]) sn = prevNew;
                        else
                        {
                            sn = u == 0 ? so : prevNew + Math.Max(1, so - prevOld);
                            if ((sn & 1) != nh3[u]) sn++;
                        }
                        for (int q = a1; q <= b1; q++) notes[q].slot = sn;
                        prevOld = so; prevNew = sn;
                    }
                }
                BeatEngChanged = chg;
                // 부손에서 시작하게 된 1+2 셋잇단은 풀어서 한 묶음씩 번갈아 친다: 머리(부손) · 뒤 둘(주손) 다음의 착지도 정박이라 주손이 받으면
                // 주손이 뒤 둘을 친 직후 또 쳐야 한다(예: 왼 · 오2 · 오). "주손 1 + 부손 2"를 만들 수 없는 자리이므로 예전처럼 교대로 둔다. 검사 2026-12-07.
                foreach (int h in tupBlocked)
                {
                    if (!(tupHd[h] > 0 && tupHf[h] > 0) || tupSetS[h]) continue;
                    int p0 = h + tupHd[h], L = h + tup[h];
                    if (p0 >= N || L >= N || L <= p0 + 1) continue;
                    int gp = gOf[p0]; int m2 = p0; while (m2 < L && gOf[m2] == gp) m2++;      // 뒤 둘 가운데 둘째 묶음의 첫 타격
                    if (m2 >= L) continue;
                    int ps = notes[p0].slot; bool one = true; for (int q = p0; q < L && one; q++) if (notes[q].slot != ps) one = false;
                    if (!one || (notes[h].slot & 1) != 1 || (ps & 1) != 0 || notes[L].slot < ps + 2 || (notes[L].slot & 1) != 0) continue;
                    for (int q = m2; q < L; q++) notes[q].slot = ps + 1;
                    if (StatLog != null) StatLog.Add(notes[h].tile + " tupdissolve");
                }
            }

            // 2-1b) 박 앞의 꾸밈음: 느슨한 2타 묶음(20ms 이상 벌어짐)이 칸의 끝에 걸렸는데 둘째 타격이 정확히 다음 칸의 시작 자리(이 칸 첫 타격에서 한 칸 뒤)면
            // 첫째는 꾸밈음이고 둘째가 정박이다: 둘째 타격은 다음 칸(반대손)이 친다 (4+1 이 아니라 3+2).
            if (OptGraceSplit)
            {
                for (int b = 2; b + 1 < N; b++)
                {
                    int sl = notes[b].slot;
                    if (gOf[b] != gOf[b - 1] || gSize[gOf[b]] != 2 || notes[b - 1].slot != sl || notes[b + 1].slot == sl) continue;
                    if (notes[b].t - notes[b - 1].t < GraceGap) continue;
                    int f = b; while (f > 0 && notes[f - 1].slot == sl) f--;
                    double Sg = segS[b]; if (Sg <= 0 || b - f < 2) continue;
                    if (Math.Abs((notes[b].t - notes[f].t) / Sg - 1) > GraceTol) continue;
                    // 둘째 타격이 앞뒤 타격과 반 칸 눈금으로 이어져야 한다(꾸밈음을 빼면 고른 연타). 묶음 뒤가 길게 비는 쌍(플램 두 번 등)은 그대로 한 손이 친다.
                    double ga = (notes[b].t - notes[b - 2].t) / (Sg / 2), gb = (notes[b + 1].t - notes[b].t) / (Sg / 2);
                    if (ga < 0.9 || gb < 0.9 || gb > 2.1 || Math.Abs(ga - Math.Round(ga)) > 2 * GraceTol || Math.Abs(gb - Math.Round(gb)) > 2 * GraceTol) continue;
                    int ne = b + 1, ns = notes[b + 1].slot; while (ne + 1 < N && notes[ne + 1].slot == ns) ne++;
                    int room = ns == sl + 1 ? ne - b : 0;
                    if (room + 1 > handCap || notes[b + 1].t - notes[b].t < 2 * (notes[b].t - notes[b - 1].t)) continue;
                    notes[b].slot = sl + 1;
                    if (StatLog != null) StatLog.Add(notes[b].tile + " gracesplit");
                }
            }

            // 2-2) 폭타 직후의 동타: 이 칸의 손이 방금 키를 거의 다 눌러서(재입력 시간 안) 동타를 칠 키가 모자라고,
            // 바로 앞 칸(반대손)은 한두 타뿐이라 그 손에 키가 남아 있으면 동타를 앞 칸에 붙여 반대손이 친다(양손이 섞이지 않게).
            // 그 뒤의 칸은 다음 긴 쉼까지 한 칸씩 당긴다(손 교대는 그대로 이어진다).
            if (OptBusyMerge)
            {
                for (int g = 1; g < N;)
                {
                    int e = g; while (e + 1 < N && notes[e + 1].slot == notes[g].slot) e++;
                    int k = e - g + 1, pg = g - 1; while (pg > 0 && notes[pg - 1].slot == notes[g - 1].slot) pg--;
                    int c = g - pg;
                    if (k >= 2 && c <= BusyPrev && notes[g - 1].slot == notes[g].slot - 1 && notes[e].t - notes[g].t < ClusterGap)
                    {
                        var HH = (notes[g].slot & 1) == 0 ? mainH : subH; var OH = (notes[g].slot & 1) == 0 ? subH : mainH;
                        int bh = 0, bo = 0;
                        for (int q = g - 1; q >= 0 && notes[q].t > notes[g].t - minRepeat; q--)
                            if (((notes[q].slot ^ notes[g].slot) & 1) == 0) bh++; else bo++;
                        if (HH.all.Count - bh < k && bo + k <= OH.all.Count && c + k <= OH.all.Count)
                        {
                            if (StatLog != null) StatLog.Add(notes[g].tile + " busymerge");
                            for (int q = g; q <= e; q++) notes[q].slot--;
                            for (int q = e + 1; q < N && notes[q].t - notes[q - 1].t < BusyStop; q++) notes[q].slot--;
                        }
                    }
                    g = e + 1;
                }
            }

            // 2-8p) 3타 + 같은 손 착지 → 2 + 2: 손 정하기가 끝난 뒤에도 고른 낱개 4타가 "한 칸에 3타 + 한 칸 건너(같은 손) 착지 1타"로 남아 있으면, 뒤의 두 타를 비어 있는 사이 칸(반대 손)으로 옮긴다.
            //       2-0p 는 워커 배치가 그 모양일 때만 걸리는데, 워커가 착지를 반대 손 칸에 두었다가 뒤 단계(주손 복귀)가 같은 손으로 돌려놓은 자리는 놓친다(One One 782~785: 오3 · 오1 → 오2 · 왼2. 사용자 2026-12-08).
            if (OptPick22)
            {
                for (int a0 = 0; a0 + 3 < N;)
                {
                    int sl = notes[a0].slot, a1 = a0; while (a1 + 1 < N && notes[a1 + 1].slot == sl) a1++;
                    if (a1 == a0 + 2 && notes[a0 + 3].slot == sl + 2 && (a0 + 4 >= N || notes[a0 + 4].slot > sl + 2) && (a0 == 0 || notes[a0 - 1].slot < sl)
                        && tup[a0] == 0 && tup[a0 + 1] == 0 && tup[a0 + 2] == 0 && tup[a0 + 3] == 0
                        && gSize[gOf[a0]] == 1 && gSize[gOf[a0 + 1]] == 1 && gSize[gOf[a0 + 2]] == 1 && gSize[gOf[a0 + 3]] == 1)
                    {
                        double d1 = notes[a0 + 1].t - notes[a0].t, d2 = notes[a0 + 2].t - notes[a0 + 1].t, d3 = notes[a0 + 3].t - notes[a0 + 2].t;
                        double before = a0 > 0 ? notes[a0].t - notes[a0 - 1].t : 9, after = a0 + 4 < N ? notes[a0 + 4].t - notes[a0 + 3].t : 9;
                        if (d1 > 0 && Math.Abs(Math.Log(d2 / d1)) < 0.05 && Math.Abs(Math.Log(d3 / d1)) < 0.05 && d1 < sMin * 0.999 && before >= d1 * 1.5 && after >= d1 * 1.5)
                        {
                            notes[a0 + 2].slot = sl + 1; notes[a0 + 3].slot = sl + 1;
                            if (StatLog != null) StatLog.Add(notes[a0].tile + " pick22");
                        }
                    }
                    a0 = a1 + 1;
                }
            }

            // 2-8q) 3·3·2 박(같은 간격 두 번 + 그 2/3 간격: 90·90·60ms 처럼 두 칸에 세 타가 걸친 뒤 다음 박 머리가 오는 꼴)에서 워커는 칸 경계대로 "머리 + 둘째 / 셋째 / 다음 머리"로 잘라
            //       머리를 친 손이 둘째까지 굴리고 반대 손은 셋째 하나만 친 뒤 곧바로(짧은 간격 뒤) 머리 손이 다시 친다. 둘째를 셋째와 같은 칸(반대 손)으로 옮겨 "머리 / 둘째 + 셋째 / 다음 머리"로 친다:
            //       박 머리는 한 손이 여유 있게 잇고 사이의 두 타는 반대 손이 굴린다(Mare Tranquillitatis 1160~1163: 오2 · 왼1 · 오 → 오1 · 왼2 · 오. 사용자 2026-12-08 "1161 1162 왼손으로 치게").
            if (OptPick332)
            {
                for (int a0 = 0; a0 + 3 < N; a0++)
                {
                    int sl = notes[a0].slot;
                    if (a0 > 0 && notes[a0 - 1].slot >= sl) continue;
                    if (notes[a0 + 1].slot != sl || notes[a0 + 2].slot != sl + 1 || notes[a0 + 3].slot != sl + 2) continue;
                    if (tup[a0] != 0 || tup[a0 + 1] != 0 || tup[a0 + 2] != 0 || gSize[gOf[a0]] != 1 || gSize[gOf[a0 + 1]] != 1 || gSize[gOf[a0 + 2]] != 1) continue;
                    if (pins.ContainsKey(notes[a0].tile) || pins.ContainsKey(notes[a0 + 1].tile) || pins.ContainsKey(notes[a0 + 2].tile)) continue;
                    double d1 = notes[a0 + 1].t - notes[a0].t, d2 = notes[a0 + 2].t - notes[a0 + 1].t, d3 = notes[a0 + 3].t - notes[a0 + 2].t;
                    double before = a0 > 0 ? notes[a0].t - notes[a0 - 1].t : 9;
                    if (d1 >= Pick332Min * sMin * 0.999 && Math.Abs(Math.Log(d2 / d1)) < 0.05 && Math.Abs(Math.Log(d3 / (d1 * 2 / 3))) < 0.08 && before >= d1 * 0.95)
                    {
                        notes[a0 + 1].slot = sl + 1;
                        if (StatLog != null) StatLog.Add(notes[a0].tile + " pick332");
                    }
                }
            }

            // 2-9) 같은 손 줄이 바짝 붙어 이어지는 자리: 앞 줄의 끝 타격과 뒤 줄의 첫 타격이 한 손 한계의 절반 안쪽인데 둘 다 같은 손이면(사이에 반대 손 줄 없음)
            //      뒤 줄의 첫 타격 하나만 반대 손으로 넘긴다. 뒤 줄의 나머지는 그대로라 그 뒤의 박(손)은 바뀌지 않는다.
            //      (Fractal Vertex 8583~8587 왼5 | 8588~8590 왼3: 앞 박이 9타라 두 손으로 갈리며 손이 한 번 밀린 자리 → 왼5 | 오1 | 왼2. 사용자 2026-12-07)
            if (OptSameSplit)
            {
                for (int g = 1; g < N; g++)
                {
                    int sl = notes[g].slot, sp = notes[g - 1].slot;
                    if (sl != sp + 2) continue;                                                   // 같은 손, 사이에 빈 칸 하나
                    double g0 = notes[g].t - notes[g - 1].t; if (g0 < 0.012 || g0 >= 0.5 * sMin) continue;
                    int e = g; while (e + 1 < N && notes[e + 1].slot == sl) e++;
                    if (tup[g] > 0 || tup[g - 1] > 0 || pins.ContainsKey(notes[g].tile)) continue;
                    // 넘겨받는 손이 마지막으로 친 타격(앞 줄보다 앞)과, 그 손이 다음에 치는 타격(뒤 줄 다음 줄)이 모두 한 손 한계 이상 떨어져 있어야 한다
                    int pa = g - 1; while (pa >= 0 && notes[pa].slot == sp) pa--;
                    if (pa >= 0 && ((notes[pa].slot ^ sl) & 1) == 1 && notes[g].t - notes[pa].t < sMin * 0.999) continue;
                    if (e + 1 < N && ((notes[e + 1].slot ^ sl) & 1) == 1 && notes[e + 1].t - notes[g].t < sMin * 0.999) continue;
                    // 뒤 줄에 남는 타격은 앞 줄의 끝에서 한 손 한계 이상 떨어져 있어야 한다(아니면 여전히 같은 손이 바로 또 친다)
                    if (e > g && notes[g + 1].t - notes[g - 1].t < sMin * 0.999) continue;
                    notes[g].slot = sp + 1; if (StatLog != null) StatLog.Add(notes[g].tile + " samesplit");
                }
            }

            // 진단: 주손 판별 엔진(Beat.cs)의 판정을 지금 배정과 견준다. 배정에는 영향을 주지 않는다.
            if (BeatReport != null) BeatEngine.Report(notes, segS, gOf, gSize, BeatReport);

            // 3) 칸 안에서 밖→안으로 손가락 배정
            var lastDown = new Dictionary<ushort, double>();
            var heldOpen = new Dictionary<ushort, Note>();
            var used = new HashSet<ushort>();
            var burstAt = new bool[N];   // 순간 손속 천장으로 재입력 간격을 줄여 제자리에서 치게 한 타격(누르는 시각을 조금 늦출 수 있다)
            var burstRoll = new bool[N]; // 5~8키 초고속 굴림에서 재입력 한계를 지키기 위해 굴림 전체가 순서대로 소폭 늦춰질 수 있는 타격
            var rollEnd = new double[N]; // burstRoll 의 끝 상한 시각(다음 칸을 침범하지 않음)
            int lastKMain = 0, lastKSub = 0;
            for (int g = 0; g < N;)
            {
                int e = g;
                while (e + 1 < N && notes[e + 1].slot == notes[g].slot) e++;
                if (e - g + 1 > sch.maxKeys) sch.maxKeys = e - g + 1;
                // 같은 손이 반대손 없이 바로 이어서 또 치는데 같은 키를 다시 누를 시간이 안 되면,
                // 두 칸을 한 번의 굴림으로 묶어 밖→안으로 이어 친다 (예: 2+E → C+SP 가 아니라 1+2 → E+SP).
                for (int st = g; e + 1 < N && notes[e + 1].slot == notes[e].slot + 2 && notes[e + 1].t - notes[st].t < minRepeat;)
                {
                    int e2 = e + 1;
                    while (e2 + 1 < N && notes[e2 + 1].slot == notes[e + 1].slot) e2++;
                    var hh = (notes[g].slot & 1) == 0 ? mainH : subH;
                    if (e2 - g + 1 > hh.fingers.Count + hh.thumbs.Count) break;
                    // 묶지 않고 각 칸을 평소대로(밖→안) 쳐도 같은 키를 너무 빨리 다시 누르는 일이 없으면 묶지 않는다
                    // (묶으면 앞 칸의 낱개를 새끼손가락이 치게 된다: N9 → N/+= PgDn. 안 묶으면 PgDn → N/+= PgDn).
                    if (OptMergeNeed)
                    {
                        bool clash = false; int ka = e - st + 1, kb = e2 - e;
                        for (int ia = 0; ia < ka && !clash; ia++)
                            for (int ib = 0; ib < kb && !clash; ib++)
                                if (hh.Key(ka, ia) == hh.Key(kb, ib) && notes[e + 1 + ib].t - notes[st + ia].t < minRepeat) clash = true;
                        if (!clash) break;
                    }
                    st = e + 1; e = e2;
                }
                int k = e - g + 1;
                bool isMain = (notes[g].slot & 1) == 0;
                var H = isMain ? mainKeys : subKeys;
                var other = isMain ? subKeys : mainKeys;
                var HH = isMain ? mainH : subH; var OH = isMain ? subH : mainH;
                // 끝난 홀드는 손가락을 고르기 전에 풀어 둔다(이미 뗀 키를 아직 눌린 것으로 보고 굴림을 바깥 손가락으로 옮기지 않게).
                if (OptHoldFree && heldOpen.Count > 0)
                {
                    var doneKeys = new List<ushort>();
                    foreach (var kv in heldOpen) if (kv.Value.release <= notes[g].t + 0.05) doneKeys.Add(kv.Key);
                    // 홀드를 뗀 손가락(검지)은 그 순간의 동타를 다시 누를 수 없다: 뗀 뒤 30ms 동안은 막아 두어 굴림이 한 칸 바깥 손가락(중지·약지·새끼)으로 옮겨지게 한다.
                    foreach (var dk in doneKeys) { lastDown[dk] = Math.Max(lastDown.TryGetValue(dk, out var ldk) ? ldk : -1e9, heldOpen[dk].release - minRepeat + HoldRelBlock); heldOpen.Remove(dk); }
                }
                bool split = k > s.maxChord && gOf[g] == gOf[e];   // 큰 동타는 양손으로 나눠 친다 (앞 절반 = 이 칸의 손)
                // 나누면 양손이 같은 키를 너무 빨리 다시 눌러야 하고, 한 손으로 치면 그렇지 않을 때는 나누지 않는다
                // (큰 동타가 빠르게 이어질 때: 양손이 번갈아 한 덩어리씩 친다).
                if (split && OptUnsplit && k <= HH.Seq(99).Count)
                {
                    int costSplit = 0, costWhole = 0;
                    for (int m = 0; m < k; m++)
                    {
                        int h = (k + 1) / 2;
                        ushort ws = m < h ? HH.Key(h, m) : OH.Key(k - h, m - h), ww = HH.Key(k, m);
                        double tm = notes[g + m].t;
                        if (heldOpen.ContainsKey(ws) || (lastDown.TryGetValue(ws, out var l1) && tm - l1 < minRepeat)) costSplit++;
                        if (heldOpen.ContainsKey(ww) || (lastDown.TryGetValue(ww, out var l2) && tm - l2 < minRepeat)) costWhole++;
                    }
                    // 바로 뒤에 또 쳐야 하는데 양손을 다 써 버리면 다음 타격을 칠 손가락이 없다 → 한 손으로 치고 다음은 반대손이 받는다.
                    bool crowded = e + 1 < N && notes[e + 1].t - notes[e].t < minRepeat;
                    if (costWhole < costSplit || (crowded && costWhole <= costSplit)) split = false;
                }

                // 엄지는 칸의 마지막 동타(검지 자리)에만 붙인다. 앞쪽 동타는 손가락으로 밖→안 굴린다 (예: 1+2 → E).
                int firstLast = e; while (firstLast > g && gOf[firstLast - 1] == gOf[e]) firstLast--;
                // 마지막 3뭉치: 뒤가 바로 이어져 동타로 묶이지 않았어도(예: 9.8·19.6ms 간격, 그 뒤 29ms) 앞 타격과 뚜렷이 떨어진 3타 뭉치면
                // 동타처럼 검지+엄지 둘로 친다 (낱개 + 3뭉치 = 중지, 검지+엄지+엄지). 새끼가 낱개를 먼저 치고 나머지 세 손가락이 뭉치를 치는 꼴을 피한다.
                if (OptThumbCluster && !split && HH.thumbs.Count >= 2 && e - 2 > g && firstLast > e - 2)
                {
                    int fl = e - 2;
                    double d1 = notes[e - 1].t - notes[fl].t, d2 = notes[e].t - notes[e - 1].t, mx = Math.Max(d1, d2);
                    double lead = notes[fl].t - notes[fl - 1].t, after = e + 1 < N ? notes[e + 1].t - notes[e].t : 10.0;
                    if (mx < ThumbClusterGap && lead >= ThumbClusterRatio * mx && after >= ThumbClusterAfter * mx && k - 2 <= HH.fingers.Count && !(OptOneThumb5 && k == HH.fingers.Count + 1))
                    { firstLast = fl; if (StatLog != null) StatLog.Add(notes[g].tile + " tcluster"); }
                }
                int exLast = e - firstLast, nF = k - exLast;
                bool thumbChord = !split && firstLast > g && exLast >= 1 && exLast <= HH.thumbs.Count && nF <= HH.fingers.Count;
                // 한 손 5타는 손가락 넷 + 엄지 하나(맨 안쪽 엄지 키: Down / Space)로 친다. 끝이 3뭉치여도 엄지 키를 둘(Up+Down, C+Space) 쓰지 않는다:
                // 새끼·약지가 낱개 둘을, 중지+검지+엄지가 뭉치를 친다(예: N9 N/ =+PgDn+Down). 둘째 엄지 키(Up·C)는 한 손 6타부터 쓴다.
                if (OptOneThumb5 && thumbChord && k == HH.fingers.Count + 1 && exLast >= 2) thumbChord = false;
                // 굴릴 손가락이 방금 쓴 키와 겹치면, 엄지 같은 대체 키를 끼워 넣기 전에 굴림 전체를 한 칸씩 바깥 손가락으로 옮겨 본다
                // (예: 2+E 를 못 치면 1+2). 옮겨도 안 되면 원래 자리에서 막힌 키만 대체한다.
                // 느린 8키 박자(한 손이 칸을 넷으로 나눠 치고, 칸 길이가 4키로 넘어가는 빠르기에 가까움)에 6타가 4+2로 들어오는 칸:
                // 앞 절반에 4타, 뒤 절반에 2타 (예: 3뭉치·1 / 1·1, 2쌍 / 1쌍, 4동타 / 1쌍). 손가락 4개 + 엄지 2개 대신 14키 순서의 앞 여섯 키로 친다:
                // 새끼 → 손날 → 약지 → 손날 → 중지 → 검지 (예: Tab Caps 1 LCtrl 2 E).
                // 같은 간격으로 굴리는 6연타(12키 연타), 한 번에 누르는 6동타, 3+3, 2쌍+1쌍처럼 자리마다 타수가 같은 꼴, 빠른 칸은 지금처럼 엄지를 쓴다.
                bool blade6 = OptBlade6 && !split && !thumbChord && k == 6 && HH.seven.Count >= 6
                              && segS[g] >= Blade6Slow * sMin && (FourPlusTwo(notes, g, segS[g], false) || (OptBlade24 && FourPlusTwo(notes, g, segS[g], true)));
                if (blade6 && StatLog != null) StatLog.Add(notes[g].tile + " blade6 S=" + (segS[g] * 1000).ToString("0"));
                int nRoll = thumbChord ? nF : k, win = 0;
                if (OptWindow && !split && nRoll <= HH.fingers.Count)
                {
                    int F0 = HH.fingers.Count;
                    bool RollOk(int n, int d)
                    {
                        for (int m = 0; m < n; m++)
                        {
                            ushort w = HH.fingers[F0 - n - d + m];
                            if (heldOpen.ContainsKey(w) || (lastDown.TryGetValue(w, out var lw) && notes[g + m].t - lw < minRepeat)) return false;
                        }
                        return true;
                    }
                    if (!RollOk(nRoll, 0))
                    {
                        // 순간 손속 천장: 방금 친 키를 다시 눌러야 해서 굴림이 바깥 손가락으로 밀리는 자리(검지로 칠 낱개가 중지·새끼로 감).
                        // 겹치는 키가 전부 "누르고 있는 중이 아니고 재입력 간격만 조금 모자란" 것이고 그 간격이 천장 안이면 제자리에서 친다.
                        // 누르는 시각은 4)에서 재입력 최소 간격을 지키도록 조금 늦춘다. 짧은 굴림(BurstKeepMax 타 이하)에만 쓴다.
                        // 늦춰 누를 여유가 있어야 한다: 앞서 누른 시각(오차 한계만큼 늦었을 수 있음)에서 재입력 최소 간격이 지난 때가 다음 타격까지의 45% 안이어야 한다.
                        // (바짝 붙은 동타는 늦출 틈이 없으므로 예전처럼 다른 손가락으로 친다.)
                        bool keepOk = burstOn && OptBurstKeep && !thumbChord && nRoll <= BurstKeepMax;
                        double keepGap = 10;
                        for (int m = 0; m < nRoll && keepOk; m++)
                        {
                            ushort w = HH.fingers[F0 - nRoll + m];
                            if (heldOpen.ContainsKey(w)) { keepOk = false; break; }
                            if (!lastDown.TryGetValue(w, out var lw)) continue;
                            double tw = notes[g + m].t, gapw = tw - lw, nextw = g + m + 1 < N ? notes[g + m + 1].t - tw : 1.0;
                            if (gapw >= minRepeat) continue;
                            double need = lw + minRepeat + 0.003 - tw;                 // 늦춰야 하는 시간(앞 타격을 제때 눌렀을 때)
                            // 늦춰 눌러도 다음 타격보다는 먼저여야 한다: 다음 타격이 흔들려 일찍 눌리는 몫과 2ms 여유를 뺀 만큼까지 허용.
                            double me = Math.Max(0, s.jitterMs) / 1000.0, roomw = nextw - Math.Min(me, 0.3 * nextw) - 0.002;
                            if (gapw < burstRep || need > BurstLateMax || need + me > roomw) keepOk = false;
                            keepGap = Math.Min(keepGap, gapw);
                        }
                        if (keepOk)
                        {
                            for (int m = 0; m < nRoll; m++) burstAt[g + m] = true;
                            if (StatLog != null) StatLog.Add(notes[g].tile + " burstkeep k" + nRoll + " " + (keepGap * 1000).ToString("0"));
                        }
                        // 엄지는 검지와 같이 쳐야 하므로, 엄지를 붙이는 칸은 옮기지 않고 엄지 없이 손가락만으로 굴릴 수 있는지 본다.
                        else if (thumbChord) { if (k <= F0 && RollOk(k, 0)) thumbChord = false; }
                        else for (int d = 1; d + nRoll <= F0; d++) if (RollOk(nRoll, d)) { win = d; break; }
                        if (win > 0 && StatLog != null) StatLog.Add(notes[g].tile + " win" + win + " k" + nRoll);
                    }
                }
                // 4키 기반 굴림(중지·검지가 반 칸 간격으로 침) 끝에 타격 하나가 더 붙은 3타 칸(검지 타이밍 뒤 90도 이내): 약지까지 세 손가락으로 밀지 않고
                // 중지·검지는 그대로 두고 붙은 타격만 엄지로 친다(2 E SP / = PgDn Down). 가운데 낀 타격(중지 뒤·검지 앞)은 대상이 아니다.
                // 사용자 지정(2026-12-07, Underscore 121: "엄지로 치는게 자연스러움", "121은 검지E 타이밍 다음에 오잖아").
                bool tailThumb = false;
                if (OptTailThumb && !split && !thumbChord && !blade6 && win == 0 && k == 3 && HH.thumbs.Count >= 1 && HH.fingers.Count >= 2
                    && gSize[gOf[g]] == 1 && gSize[gOf[g + 1]] == 1 && gSize[gOf[g + 2]] == 1 && !notes[g].hold && !notes[g + 1].hold && !notes[g + 2].hold)
                {
                    double b1 = notes[g + 1].t - notes[g].t, b2 = notes[g + 2].t - notes[g + 1].t;
                    ushort tk = HH.thumbs[HH.thumbs.Count - 1];
                    if (Math.Abs(Math.Log(b1 / (segS[g] / 2))) < 0.1 && b2 <= 0.55 * b1
                        && !heldOpen.ContainsKey(tk) && !(lastDown.TryGetValue(tk, out var ltk) && notes[g + 2].t - ltk < minRepeat)
                        && Usable(HH.Key(2, 0), notes[g].t, lastDown, heldOpen, used, minRepeat) && Usable(HH.Key(2, 1), notes[g + 1].t, lastDown, heldOpen, used, minRepeat))
                    { tailThumb = true; if (StatLog != null) StatLog.Add(notes[g].tile + " tailthumb"); }
                }
                int prevHandK = isMain ? lastKMain : lastKSub;
                bool keep16 = false;
                if (OptKeep16 && !split && !thumbChord && !blade6 && !tailThumb && win == 0
                    && k >= HH.fingers.Count + 1 && k < HH.full.Count && HH.full.Count >= 8 && prevHandK >= HH.full.Count)
                {
                    // 직전 같은 손이 16키(8키) 굴림이었고, 이번 5~7타가 기본(12·14키) 순서로는 재입력 한계에 걸리면
                    // 16키 손모양을 유지해 앞 k키 순서로 굴려 재입력 간격을 넓힌다.
                    double defMin = 1e9, fullMin = 1e9;
                    bool fullHeld = false;
                    for (int m = 0; m < k; m++)
                    {
                        ushort dw = HH.Key(k, m);
                        if (OptThumb2First && k == HH.fingers.Count + 1 && m >= k - 2) dw = HH.Key(k, m == k - 2 ? k - 1 : k - 2);
                        else if (OptThumb2First && k == HH.fingers.Count + 2 && m >= k - 3) dw = m < k - 1 ? HH.thumbs[m - (k - 3)] : HH.fingers[HH.fingers.Count - 1];
                        if (lastDown.TryGetValue(dw, out var ldw)) defMin = Math.Min(defMin, notes[g + m].t - ldw);
                        ushort fw = HH.full[m];
                        if (heldOpen.ContainsKey(fw)) { fullHeld = true; break; }
                        if (lastDown.TryGetValue(fw, out var lfw)) fullMin = Math.Min(fullMin, notes[g + m].t - lfw);
                    }
                    if (!fullHeld && defMin < minRepeat && fullMin > defMin + 0.002)
                    {
                        keep16 = true;
                        if (StatLog != null) StatLog.Add(notes[g].tile + " keep16 k" + k + " " + (defMin * 1000).ToString("0") + "->" + (fullMin * 1000).ToString("0"));
                    }
                }
                double[] simRoll = null;
                if (burstOn && OptBurstRoll && !split && !thumbChord && !blade6 && !tailThumb && win == 0 && (k > BurstKeepMax || keep16))
                {
                    double req = minRepeat + Math.Max(0.002, RepGuard + RepEps);
                    var sim = new double[k];
                    bool needShift = false, rollOk = true;
                    for (int m = 0; m < k; m++)
                    {
                        ushort w = keep16 ? HH.full[m] : HH.Key(k, m);
                        if (!keep16 && OptThumb2First && k == HH.fingers.Count + 1 && m >= k - 2) w = HH.Key(k, m == k - 2 ? k - 1 : k - 2);
                        else if (!keep16 && OptThumb2First && k == HH.fingers.Count + 2 && m >= k - 3) w = m < k - 1 ? HH.thumbs[m - (k - 3)] : HH.fingers[HH.fingers.Count - 1];
                        if (heldOpen.ContainsKey(w)) { rollOk = false; break; }
                        double tm = notes[g + m].t, dm = tm;
                        if (lastDown.TryGetValue(w, out var lw))
                        {
                            if (tm - lw < burstRep) { rollOk = false; break; }
                            if (tm - lw < req) { needShift = true; dm = Math.Max(dm, lw + req); }
                        }
                        if (m > 0)
                        {
                            double sep = Math.Min(tm - notes[g + m - 1].t, 0.0015);
                            if (dm < sim[m - 1] + sep) dm = sim[m - 1] + sep;
                        }
                        if (dm - tm > BurstLateMax) { rollOk = false; break; }
                        sim[m] = dm;
                    }
                    double limEnd = e + 1 < N ? notes[e + 1].t - 0.002 : 1e9;
                    if (rollOk && needShift && sim[k - 1] <= limEnd)
                    {
                        simRoll = sim;
                        for (int m = 0; m < k; m++) { burstAt[g + m] = true; burstRoll[g + m] = true; rollEnd[g + m] = limEnd; }
                        if (StatLog != null) StatLog.Add(notes[g].tile + " burstroll k" + k + " +" + ((sim[k - 1] - notes[e].t) * 1000).ToString("0.0"));
                    }
                }
                used.Clear();
                for (int m = 0; m < k; m++)
                {
                    var nt = notes[g + m];
                    nt.mainHand = isMain;
                    // 끝난 홀드 풀기: 홀드→홀드 이어치기(release 가 다음 홀드 시작보다 20ms 뒤)에서는 앞 홀드 키를 미리 풀지 않는다.
                    if (heldOpen.Count > 0)
                    {
                        List<ushort> done = null;
                        foreach (var kv in heldOpen)
                        {
                            bool ended = kv.Value.release <= nt.t || (!nt.hold && kv.Value.release <= nt.t + 0.005);
                            if (ended) (done ?? (done = new List<ushort>())).Add(kv.Key);
                        }
                        if (done != null)
                            foreach (var free in done)
                            {
                                lastDown[free] = Math.Max(lastDown.TryGetValue(free, out var ldf) ? ldf : -1e9, heldOpen[free].release - minRepeat + HoldRelBlock);
                                heldOpen.Remove(free);
                            }
                    }
                    int km = k, mm = m; var Hq = HH;
                    if (split) { int h = (k + 1) / 2; if (m < h) km = h; else { km = k - h; mm = m - h; Hq = OH; } }
                    ushort want = Hq.Key(km, mm);
                    if (win > 0 && !thumbChord) want = HH.fingers[HH.fingers.Count - k - win + m];
                    if (blade6) want = HH.seven[m];
                    if (keep16) want = HH.full[m];
                    if (tailThumb) want = m < 2 ? HH.Key(2, m) : HH.thumbs[HH.thumbs.Count - 1];
                    if (thumbChord)
                    {
                        want = g + m <= firstLast ? HH.Key(nF, m) : HH.thumbs[HH.thumbs.Count - exLast + (g + m - firstLast - 1)];
                        // 검지 + 엄지 둘(3타)은 엄지 둘을 먼저, 검지를 마지막에 친다 (C SP E / Up Down PgDn).
                        //   엄지 하나일 때도 엄지 먼저 (SP E / Down PgDn).
                        if (OptThumb2First && exLast <= 2 && g + m >= firstLast)
                            want = g + m < e ? HH.thumbs[HH.thumbs.Count - exLast + (g + m - firstLast)] : HH.Key(nF, nF - 1);
                    }
                    // 한 손 5타(손가락 넷 + 엄지 하나)도 엄지를 검지보다 먼저 (Tab 1 2 SP E).
                    else if (OptThumb2First && !split && !blade6 && !keep16 && win == 0 && k == HH.fingers.Count + 1 && m >= k - 2)
                        want = HH.Key(k, m == k - 2 ? k - 1 : k - 2);
                    if (!Usable(want, nt.t, lastDown, heldOpen, used, burstAt[g + m] ? burstRep : minRepeat))
                    {
                        ushort alt = 0;
                        bool inChord = gSize[gOf[g + m]] > 1;
                        foreach (var c in inChord ? HH.subsChord : HH.subs) if (Usable(c, nt.t, lastDown, heldOpen, used, minRepeat)) { alt = c; break; }
                        if (alt == 0) foreach (var c in inChord ? OH.subsChord : OH.subs) if (Usable(c, nt.t, lastDown, heldOpen, used, minRepeat)) { alt = c; break; }
                        if (alt != 0) { want = alt; StatSub++; } else StatBlocked++;
                        if (StatLog != null) StatLog.Add(nt.tile + (alt != 0 ? " sub" : " blocked"));
                    }
                    nt.vk = want;
                    used.Add(want);
                    lastDown[want] = simRoll != null ? Math.Max(nt.t, simRoll[m]) : nt.t;
                    if (nt.hold) heldOpen[want] = nt;
                }
                // 어떤 순서(12·14·16키 굴림 포함)로 치든 엄지 키는 같은 손 검지보다 먼저 친다: 검지 바로 뒤에 그 손 엄지 키가 오면 자리를 바꾼다.
                if (OptThumb2First && !tailThumb && !keep16)
                    for (int pass2 = 0; pass2 < 2; pass2++)
                        for (int q = e - 1; q >= g; q--)
                        {
                            Note na = notes[q], nb = notes[q + 1];
                            if (na.hold || nb.hold) continue;
                            foreach (var Hx in new[] { HH, OH })
                                if (Hx.fingers.Count > 0 && na.vk == Hx.fingers[Hx.fingers.Count - 1] && Hx.thumbs.Contains(nb.vk))
                                { ushort tv = na.vk; na.vk = nb.vk; nb.vk = tv; lastDown[na.vk] = na.t; lastDown[nb.vk] = nb.t; break; }
                        }
                if (isMain) lastKMain = k; else lastKSub = k;
                g = e + 1;
            }

            // 4) 누르는 시각: 느린 흔들림 + 잔떨림 + 손가락별 버릇
            var rng = new Random();
            double a = 0.97, drift = 0;
            // 흔들림은 하나로 줄였다(사용자 결정 2026-12-07): 타격마다 따로 흔들리는 값 하나뿐이고 그 값이 곧 상한이다.
            // 천천히 밀리고 당겨지는 흐름과 손가락별 버릇은 없앴다.
            double sd = 0, sj = Math.Max(0, s.jitterMs) / 1000.0, maxErr = sj;
            var bias = new Dictionary<ushort, double>();
            var holdFactor = new Dictionary<ushort, double>();
            var lastReal = new Dictionary<ushort, double>();   // 키마다 마지막으로 실제 누른 시각
            foreach (var k in all)
            {
                var kr = new Random(k * 7919 + 12345);
                bias[k] = 0;
                holdFactor[k] = 0.93 + 0.14 * kr.NextDouble();   // 키마다 자연스러운 미세 편차(±7%, E/PgDn 격차 과도 방지)
            }
            for (int i = 0; i < N; i++)
            {
                var nt = notes[i];
                double dPrev = i > 0 ? nt.t - notes[i - 1].t : 1.0;
                double dNext = i + 1 < N ? notes[i + 1].t - nt.t : 1.0;
                drift = a * drift + Math.Sqrt(1 - a * a) * sd * Gauss(rng);
                double err = drift + sj * Gauss(rng) + bias[nt.vk];
                double lim = Math.Min(maxErr, 0.3 * Math.Min(dPrev, dNext));
                double dn = nt.t + Clamp(err, -lim, lim);
                if (burstRoll[i] && i > 0 && notes[i - 1].slot == nt.slot)
                {
                    double sep = Math.Min(dPrev, 0.0015);
                    if (dn < notes[i - 1].down + sep) dn = Math.Min(notes[i - 1].down + sep, rollEnd[i]);
                }
                // 같은 키를 다시 누르는 간격은 "실제 누르는 시각" 기준으로 지킨다. 키 배정은 타격 시각으로 따지므로,
                // 간격이 한계에 딱 붙은 자리에서 흔들림이 겹치면 채터 차단에 걸려 입력이 씹힌다. 그때는 이 타격을 조금 늦춘다
                // (다음 타격을 넘기지 않는 범위에서).
                if (lastReal.TryGetValue(nt.vk, out var pd) && dn - pd < minRepeat + Math.Max(0.002, RepGuard + RepEps))
                {
                    // 순간 손속 천장으로 제자리에서 치게 한 타격은 재입력 최소 간격을 채울 만큼(오차 한계와 상관없이) 늦춰도 된다.
                    double cap = burstRoll[i]
                        ? Math.Min(nt.t + BurstLateMax, rollEnd[i])
                        : nt.t + (burstAt[i] ? Math.Max(0, dNext - Math.Min(maxErr, 0.3 * dNext) - 0.002) : Math.Min(Math.Max(maxErr, RepGuard), 0.45 * dNext));   // 오차 한계가 0 이어도 이 보호용 지연(RepGuard)은 허용한다: 안 그러면 간격이 채터 차단 값과 똑같은 자리에서 입력이 씹힌다
                    dn = Math.Max(dn, Math.Min(pd + minRepeat + Math.Max(0.002, RepGuard + RepEps), cap));   // 보호 지연이 크면 그만큼 간격을 더 벌린다(재입력 최소 간격 + 보호 지연)
                }
                lastReal[nt.vk] = dn;
                nt.down = dn;
            }

            // 5) 떼는 시각
            var nextSame = new Dictionary<ushort, double>();
            double hb = s.holdMs / 1000.0;
            var upLim = new double[N];   // 같은 키를 다시 누르기 전에 떼야 하는 시각
            // 한 손이 한 칸에 3키 이상 굴리면 칸은 길어도 손가락은 빠르게 움직인다(133ms 칸에 33ms 간격 4타 = 66ms 칸에 2타와 같은 빠르기).
            // 그때는 칸 길이 대신 굴림 간격의 두 배를 빠르기로 본다. 동시에 누르는 동타(전체 폭 15ms 미만)는 해당 없음.
            var spd = new double[N];
            var slotK = new int[N];
            for (int g = 0; g < N;)
            {
                int e = g; while (e + 1 < N && notes[e + 1].slot == notes[g].slot && !relBreak[e + 1]) e++;
                int k = e - g + 1; double span = notes[e].t - notes[g].t; double d = k > 1 ? span / (k - 1) : 0;
                for (int q = g; q <= e; q++)
                {
                    slotK[q] = k;
                    spd[q] = OptRollHold && k >= 3 && span >= 0.015 ? Math.Min(segS[q], 2 * d) : segS[q];
                }
                g = e + 1;
            }
            for (int i = N - 1; i >= 0; i--)
            {
                var nt = notes[i];
                double gap = nextSame.TryGetValue(nt.vk, out var ns) ? ns - nt.down : 10.0;
                // 고속 다중키(한 손 3키 이상, spd 55ms 미만)에서만 속도에 비례해 0→1로 완만히 빨라진다.
                double hi = slotK[i] >= 3 ? Clamp((0.055 - spd[i]) / 0.040, 0.0, 1.0) : 0.0;
                // 같은 키가 빨리 다시 올수록 일찍 뗀다: 고속 다중키에서는 속도에 비례해 조금 더 여유 있게 뗀다.
                upLim[i] = nt.down + Math.Min(gap - (0.016 + 0.002 * hi), (0.62 - 0.05 * hi) * gap);
                if (nt.hold && !double.IsNaN(nt.release))
                {
                    nt.up = nt.release + Clamp(0.002 * Gauss(rng), -0.004, 0.004);
                    // 홀드 끝이 다음 타격과 동타면 먼저 떼고 나서 누른다(떼는 것이 앞 타일, 누르는 것이 뒤 타일).
                    // 단, 홀드→홀드 이어치기(release 가 다음 홀드 시작보다 뒤에 있음)는 새 홀드를 누른 뒤에 떼야 하므로 앞당기지 않는다.
                    for (int j = i + 1; j < N && notes[j].t < nt.release + HoldRelBlock; j++)
                        if (notes[j].t > nt.release - HoldRelBlock && !(notes[j].hold && nt.release > notes[j].t + 0.005))
                            nt.up = Math.Min(nt.up, notes[j].down - 0.0015);
                }
                else
                {
                    double h = hb * holdFactor[nt.vk] * Math.Exp(0.12 * Gauss(rng));
                    // 한 손 1타는 굴림(2타 이상)처럼 앞 키가 같이 들리며 길어지지 않으므로,
                    // 1타만 유독 짧아 보이지 않게 빠른 구간 축소를 덜 걸어 2타와 비슷한 길이감을 맞춘다.
                    // 고속 다중키(한 손 3키 이상, spd < 55ms)에서만 속도에 비례해 조금씩(최대 25%) 더 빨리 뗀다.
                    bool singleSlot = slotK[i] == 1;
                    h *= singleSlot ? Clamp(spd[i] / 0.085, 0.78, 1.0) : Clamp(spd[i] / 0.105, 0.62, 1.0);
                    h *= 1.0 - 0.25 * hi;
                    h = Math.Min(h, (0.52 - 0.05 * hi) * gap);
                    h = Math.Min(h, gap - (0.016 + 0.002 * hi));
                    nt.up = nt.down + Math.Max(0.012, h);
                }
                nextSame[nt.vk] = nt.down;
            }

            // 5-1) 한 손으로 굴린 키(같은 칸)는 손을 한 번에 들듯 거의 같이 뗀다: 먼저 누른 키일수록 길게 눌린다.
            //      느린 4키(간격 ~65ms)까지도 거의 같이 떼어 자연스럽게 붙어 보이게 하고, 아주 느린 간격(65~100ms)에서만 서서히 풀린다.
            //      고속 다중키(한 손 3키 이상, spd < 55ms)에서만 속도에 비례해 떼는 계단을 조금씩 넓혀 과도하게 끌리지 않게 한다.
            if (s.rollRelease)
            {
                var topKeys = new HashSet<ushort>(mainH.fingers);
                foreach (var fk in subH.fingers) topKeys.Add(fk);
                for (int g = 0; g < N;)
                {
                    int e = g;
                    while (e + 1 < N && notes[e + 1].slot == notes[g].slot && !relBreak[e + 1]) e++;
                    int k = e - g + 1;
                    if (k >= 2 && !notes[e].hold)
                    {
                        double dRoll = (notes[e].down - notes[g].down) / (k - 1);
                        double blend = Clamp((0.100 - dRoll) / 0.035, 0.55, 1.0);
                        double hi = k >= 3 ? Clamp((0.055 - spd[g]) / 0.040, 0.0, 1.0) : 0.0;
                        double step = Math.Min(0.004 + 0.0015 * hi, (0.15 + 0.08 * hi) * dRoll);   // 고속 다중키에서만 비례해 조금 더 빨리 떼진다
                        for (int m = 0; m < k - 1; m++)
                        {
                            var nt = notes[g + m];
                            if (nt.hold) continue;
                            double targetUp = Math.Min(notes[e].up - (k - 1 - m) * step, upLim[g + m]);
                            double up = nt.up + blend * Math.Max(0.0, targetUp - nt.up);
                            if (up > nt.up) nt.up = up;
                        }
                        // 엄지 키(Space·C·Up·Down)는 윗줄보다 살짝 일찍 뗀다.
                        for (int q = g; q <= e; q++)
                            if (!notes[q].hold && (mainH.thumbs.Contains(notes[q].vk) || subH.thumbs.Contains(notes[q].vk)))
                                notes[q].up = notes[q].down + Math.Max(0.012, Math.Max(0.78, ThumbHoldRatio) * (notes[q].up - notes[q].down));
                        // 아랫줄 키(윗줄 손가락 키가 아닌 것)는 누른 순서대로 둘씩 짝지어 같이 뗀다 (C+SP, Up+Down, Caps+LCtrl, N6+N.).
                        int lowA = -1;
                        for (int q = g; q <= e; q++)
                        {
                            if (notes[q].hold || topKeys.Contains(notes[q].vk)) continue;
                            if (lowA < 0) { lowA = q; continue; }
                            double up = Math.Max(Math.Min(notes[q].up, Math.Max(upLim[lowA], notes[lowA].down + 0.012)), notes[q].down + 0.012);
                            notes[lowA].up = up; notes[q].up = up; lowA = -1;
                        }
                    }
                    g = e + 1;
                }
            }

            // 안전장치: 어떤 경우에도 같은 키를 다시 누르기 전에 반드시 떼어지도록 보장한다(겹치면 Engine.pressed 에서 새 누름이 무시됨).
            nextSame.Clear();
            for (int i = N - 1; i >= 0; i--)
            {
                var nt = notes[i];
                if (nextSame.TryGetValue(nt.vk, out var ns) && nt.up > ns - 0.002)
                    nt.up = Math.Max(nt.down + 0.001, ns - 0.002);
                nextSame[nt.vk] = nt.down;
            }

            var evs = new List<Ev>(N * 2);
            foreach (var nt in notes)
            {
                evs.Add(new Ev { t = nt.down, vk = nt.vk, up = false });
                evs.Add(new Ev { t = nt.up, vk = nt.vk, up = true });
            }
            evs.Sort((p, q) => { int c = p.t.CompareTo(q.t); return c != 0 ? c : (p.up == q.up ? 0 : (p.up ? -1 : 1)); });
            sch.ev = evs.ToArray();

            // 화면 표시용 표: 박(칸 두 개 = 주손 칸 + 부손 칸)마다 왼손·오른손이 치는 키 수. 큰 동타를 양손으로 나눈 경우도 실제로 치는 손으로 센다.
            {
                var rt = new List<double>(); var rl = new List<byte>(); var rr = new List<byte>(); int curRow = int.MinValue;
                foreach (var nt in notes)
                {
                    int row = nt.slot >> 1;
                    if (row != curRow) { curRow = row; rt.Add(nt.t); rl.Add(0); rr.Add(0); }
                    int ri = rt.Count - 1;
                    if (nt.mainHand == s.rightMain) { if (rr[ri] < 99) rr[ri]++; } else if (rl[ri] < 99) rl[ri]++;
                }
                sch.rowT = rt.ToArray(); sch.rowL = rl.ToArray(); sch.rowR = rr.ToArray();
            }
            double medS = segS[N / 2];
            sch.summary = $"타격 {N}개 · 칸 {medS * 1000:0}ms · 한 손 최대 {sch.maxKeys}키";
            LastSegS = segS;
            if (plan != null) WritePlan(notes, plan, s, segS);
            return sch;
        }

        /// <summary>i(칸의 첫 타격) 앞뒤로 칸 시작 타격이 한 칸(S) 간격으로 n번씩 고르게 이어지는가. i와 그 앞 칸 사이의 쉼은 칸의 정수배여야 한다.</summary>
        /// <summary>i 가 칸에 혼자 있는 낱개이고, 바로 다음 칸(한 칸 뒤)이 동타로 시작하며 2타 이상인가.</summary>
        private static bool RestLead(List<Note> notes, int[] gOf, int[] gSize, int i, double S)
        {
            int N = notes.Count;
            if (i + 2 >= N || notes[i + 1].slot == notes[i].slot || notes[i + 1].slot != notes[i].slot + 1) return false;
            if (gSize[gOf[i + 1]] < 2 || gOf[i + 1] == gOf[i]) return false;
            double g = notes[i + 1].t - notes[i].t;
            return g > 0.8 * S && g < 1.2 * S;
        }

        // (2026-12-04 좁힘: 사용자가 "크게 바꿀 것이 아니었다"고 함 → 낱개끼리 번갈아 치던 흐름에서, 딱 한 칸 쉬었고, 그 간격이 1키 한계의 RestShortGap 배 미만일 때만.
        //  2칸·3칸 쉼, 동타·묶음이 낀 자리, 1키 한계 근처의 느린 박(한 칸 쉬면 300ms)은 예전처럼 주손부터.)
        // 짧은 쉼은 무시: 빠르게 치던 흐름에서 박에 딱 맞게 RestShortMax 칸까지만 쉰 자리는(간격이 1키 한계보다 길어도) 쉼으로 치지 않고 박을 그대로 잇는다.
        // 사용자 결정(2026-12-04): "한 2개까지는 무시" → "3박까지". 0 이면 끔(앞뒤 6칸이 고르게 이어질 때만 박을 유지하던 예전 기준).
        public static int RestShortMax = 1, RestShortBack = 4; public static bool RestShortSingle = true; public static double RestShortGap = 1.5;
        // (2026-12-04 추가) 불규칙한 박(쉼이 곡 전체에 깔린 맵)에서 박 유지가 줄줄이 번지지 않게 두 가지를 더 본다.
        //  RestShortPrev: 쉬기 전까지 이어진 흐름(빠른 간격, 또는 박에 맞는 한 칸 쉼으로 이어진 타격)이 이 개수 이상일 때만 박을 잇는다. 두 칸 쉼·박에 안 맞는 간격에서 흐름이 끊긴다.
        //  RestShortNext: 쉰 뒤에 빠른 간격으로 이어지는 타격이 이 개수 이상이면(긴 연타의 첫머리) 예전처럼 주손부터 친다. 0 이면 끔.
        public static int RestShortPrev = 3, RestShortNext = 6;
        // RestUnit(설정 restMode = 1 "박 유지"): 짧은 쉼(한 칸 비움) 뒤에 박을 잇는 규칙을 2~3타 묶음(꾸밈 동타·짧은 굴림)에도 적용한다. 앞뒤 흐름은 타격이 아니라 칸 시작끼리 잰다.
        // 엇박 타격이 한 칸씩 띄워 이어지는 리듬(왼 · 쉼 · 왼 · 쉼 · 왼)에서 부손이 계속 받는다(사용자 2026-12-05 "왼손 유지"). Main 이 OptDirBeat 와 함께 켠다(처음에는 GridLockMode = 2 와 함께 켰으나, 사용자가 "수평인 게 정박" 조건으로 좁히자고 해서 타일 방향 근거가 있는 자리만 박 격자에 맞춘다).
        public static bool RestUnit = false; public static int RestUnitMax = 3; public static bool RestUnitD = true, RestUnitKeep = true;
        // OptDeferFine: 한 타씩 양손이 번갈아 치는 빠르기(칸 = 간격, 2키 기준 이상·1키 기준 미만)에서, 몇 타 뒤에 올 잘게 쪼개진 연타를 미리 보고 칸을 줄이지 않는다.
        // 미리 줄이면 그 사이의 타격이 두 칸에 하나씩 놓여 한 손이 연달아 친다(사용자 2026-12-05 "27쯤부터 왜 왼손으로 침?"). 연타가 실제로 시작되는 타격에서 바꾼다.
        // OptTailStay: 뭉치의 꼬리 타격(앞 타격에 20ms 안으로 붙고 뒤는 0.4칸 이상 빔, 이미 시작된 칸의 앞쪽)에서는, 바로 뒤의 뭉치 두 개가 지금 칸에 맞고 새 칸에 안 맞으면 칸 길이를 바꾸지 않는다.
        public static bool OptTailStay = true;
        // OptChord30: 채보의 박 길이로 30도 이하인 타일 쌍은 25ms 를 넘어도 Chord30Max(26ms = 385BPM 의 30도)까지 동타로 묶는다. 30ms 까지 넓히면 가속 맵(m24)의 플램 98타가 바뀐다.
        public static bool OptChord30 = true; public static double Chord30Max = 0.026;
        public static bool OptTailKeepAny = true, OptKeepSlotS = true;
        public static bool OptDeferFine = true; public static double DeferFineRatio = 0.75;
        public static List<string> BeatReport;   // 진단용(주손 판별 엔진 보고)
        public static bool OptBeatEng = false; public static double BeatConf = 6; public static int BeatEngChanged;   // 주손 판별 엔진을 배정에 쓴다(설정 restMode = 2 "박 엔진")
        public static bool OptDirBeat = false; public static int DirWin = 8, DirMinV = 4, DirMinVWeak = 99, DirMinH = 3; public static double DirFrac = 1.0, DirTol = 3; public static int DirSpread = 100000; public static double DirRes = 0.12;   // 3개·80% 기준은 Fractal Vertex 에서 우연히 맞아떨어진 자리가 많아 2011~ 등 100타 넘는 구간을 잘못 뒤집었다
        // 셋잇단(두 칸 = 한 박에 낱개 3타가 고르게): 박의 첫 타격만 앞 손이 치고 나머지 둘은 뒷손이 굴린다(오 / 왼왼). 사용자 결정(2026-12-04).
        // 예전에는 박 위치(0, 2/3, 4/3칸)대로 앞의 둘이 같은 칸에 들어가 앞 손 2타 + 뒷손 1타였다. false 면 예전대로.
        // OptTri12Chord: 세 타격 가운데 동타(여러 키를 한꺼번에)가 끼어 있어도 똑같이 나눈다(사용자 2026-12-04 "동타도 적용되지?"). 뒷손이 맡는 키 수가 한 손 키 수를 넘으면 제외.
        public static bool OptTri12 = true, OptTri12Chord = true; public static double Tri12Tol = 0.06;
        // OptPick121: 낱개 3타가 한 칸에 몰리고 같은 간격으로 다음 박 타격이 이어지는 4타 연타는 1 + 2 + 1 로 친다(가운데 2타를 반대 손으로).
        // Pick332Min: 3·3·2 박 규칙(2-8q)은 간격이 2키 한계 이상(낱개로도 칠 수 있는 느린 꼴)일 때만. 더 빠른 자리(Phantigma 60~62, 통과 맵)는 그대로 둔다
        public static bool OptPick121 = true, OptPick22 = true, OptRestTake = true, OptPickupKeep = true, OptSwPhase = true, OptBeatKeep3 = true, OptPick332 = true; public static double Pick332Min = 1.0; public static int BeatKeepHeads = 3;
        // OptRollSpan: 25ms 안쪽 간격으로 붙은 4타 이상 뭉치라도 전체 길이가 2키 기준 칸의 RollSpan 배 이상이면 동타가 아니라 낱개 연타로 본다.
        public static bool OptRollSpan = true; public static double RollSpan = 2.0, RollGap = 0.020;
        // RepGuard: 같은 키 재입력 간격이 한계에 딱 붙은 자리에서, 오차 한계 설정과 상관없이 누름을 늦출 수 있는 최대 시간(초).
        public static double RepGuard = 0.002;   // 설정 repGuardMs(보호 지연, 초 단위로 받음). 0 = 끔
        // OptGraceBeat: 꾸밈 간격(박의 1/6 이하)이 25ms 를 넘는 느린 곡에서도 그 간격을 박자 칸의 근거로 쓰지 않는다(가속 뒤 79ms 교대 구간이 4키로 남던 문제).
        public static bool OptGraceBeat = true; public static double GraceBeatMax = 0.030;
        // OptTriBeat: 빠른 연타를 2타씩 끊은 칸이 채보의 박과 어긋나고 3타씩 끊은 칸이 박에 맞으면 3타씩 끊는다. TriBeatMax = 그 칸에 들어가는 타격(묶음) 수 상한.
        public static bool OptAccentTake = true, OptAccent34 = true, OptEvenFirst = true, OptDeferFineGrp = true, OptTup5Bin = true; public static int Accent34Min = 16; public static bool OptTriFirst = true; public static bool OptTriAccent = true; public static double AccentMargin = 0.15; public static bool OptTriBeatKeep = true; public static bool OptTriBeatHalf = true; public static double TriBeatTol = 0.06; public static bool OptTriBeat = false; private static bool lastTriBeat, lastAccentEven; public static int TriBeatMax = 6, TriBeatMinRun = 3;   // 기본 끔: 켜면 승인된 맵들의 셋잇단 연타가 크게 바뀐다(설정 triBeat 로 켬) private static bool lastTriBeat;
        public static bool OptTup55 = true, OptTup55Main = true, OptTup77 = true, OptTriSlow = true; public static double TriSlowMax = 1.5; public static int TriSlowRuns = 1; public static bool OptTri3One = true; public static bool OptBeatTie = true, OptTri3Chord = true, OptTailThumb = true, OptBeatRoll = true, OptTri9Chord = true, OptTri9Single = true, OptTri3Cum = true, OptTri3Head = true, OptTri12Geo = true, OptTupHeadAlt = true; public static double Tri12GeoTol = 0.08, TupHeadAltGap = 1.5; public static int BeatRollMin = 7;   /* 한 박 굴림은 7타 이상만(6타 이하는 3·3 등으로 원래 박에 맞게 갈리고, 넣으면 앞 타격과 같은 손이 이어진다) */   /* 셋잇단 1+2 는 6개짜리 짧은 줄만(사용자 2026-12-06: "키 6개 같은 짧은 것만 3키") */ public static bool Tup6Bump = false, Tri12Join = true; public static int Tup55Max = 4; public static double DpTupMain = 6;   // TriSlowMax: 느린 셋잇단 3개씩 묶기는 간격이 2키 한계의 이 배수 미만일 때만(그보다 느리면 번갈아 침)

        private static bool RestOnGrid(List<Note> notes, int i, double S)
        {
            if (SteadyAround(notes, i, S, RestGridN)) return true;
            if (RestShortMax <= 0 || i < 2 || !(S > 0)) return false;
            int p = i - 1; while (p > 0 && notes[p - 1].slot == notes[p].slot) p--;      // 앞 칸의 첫 타격
            double x = (notes[i].t - notes[p].t) / S; int r = (int)Math.Round(x);
            if (r < 2 || r > 1 + RestShortMax || Math.Abs(x - r) > 0.08) return false;
            if (RestUnit) { int e9 = i; while (e9 + 1 < notes.Count && notes[e9 + 1].slot == notes[i].slot) e9++; if (i - p > RestUnitMax || e9 - i + 1 > RestUnitMax) return false; }
            else if (RestShortSingle && (p != i - 1 || (i + 1 < notes.Count && notes[i + 1].slot == notes[i].slot))) return false;   // 낱개끼리 번갈아 치던 흐름에서만
            if (RestShortGap > 0 && notes[i].t - notes[i - 1].t >= RestShortGap * sOne) return false;                              // 1키 한계를 조금 넘는 쉼만
            // 쉬기 조금 전까지는 빠르게 치고 있었다(느린 1키 구간 한가운데가 아님): 앞의 간격 RestShortBack 개 안에 1키 한계보다 빠른 간격이 있어야 한다.
            // 바로 앞 간격만 보면 "낱개 · 쉼 · 낱개 · 쉼 · 두 타"처럼 쉼이 연달아 나오는 리듬에서 둘째 쉼부터 박이 끊긴다.
            bool fast = false;
            for (int q = p, c = 0; q > 0 && c < RestShortBack; q--, c++) if (notes[q].t - notes[q - 1].t < sOne * 0.999) { fast = true; break; }
            if (!fast) return false;
            if (RestUnit)
            {
                int c = 1, cur = p; double lim = RestShortGap > 0 ? RestShortGap * sOne : 2.5 * S;
                while (cur > 0 && c < RestShortPrev)
                {
                    int pp = cur - 1; while (pp > 0 && notes[pp - 1].slot == notes[pp].slot) pp--;
                    double g = notes[cur].t - notes[pp].t;
                    if (g < sOne * 0.999 || (Math.Abs(g / S - 2) <= 0.16 && g < lim)) c++; else break;
                    cur = pp;
                }
                if (c < RestShortPrev) return false;
                c = 1; cur = i;
                while (RestShortNext > 0 && c < RestShortNext)
                {
                    int nx = cur + 1; while (nx < notes.Count && notes[nx].slot == notes[cur].slot) nx++;
                    if (nx >= notes.Count || notes[nx].t - notes[cur].t >= sOne * 0.999) break;
                    c++; cur = nx;
                }
                if (RestShortNext > 0 && c >= RestShortNext) return false;
                return true;
            }
            if (RestShortPrev > 1)
            {
                int c = 1; double lim = RestShortGap > 0 ? RestShortGap * sOne : 2.5 * S;
                for (int q = i - 1; q > 0 && c < RestShortPrev; q--)
                {
                    double g = notes[q].t - notes[q - 1].t;
                    if (g < sOne * 0.999 || (Math.Abs(g / S - 2) <= 0.16 && g < lim)) c++; else break;
                }
                if (c < RestShortPrev) return false;
            }
            if (RestShortNext > 0)
            {
                int c = 1;
                for (int q = i + 1; q < notes.Count && c < RestShortNext && notes[q].t - notes[q - 1].t < sOne * 0.999; q++) c++;
                if (c >= RestShortNext) return false;
            }
            return true;
        }

        private static bool SteadyAround(List<Note> notes, int i, double S, int n)
        {
            int p = i - 1; while (p > 0 && notes[p - 1].slot == notes[p].slot) p--;      // 앞 칸의 첫 타격
            double x = (notes[i].t - notes[p].t) / S;
            if (Math.Round(x) < 2 || Math.Abs(x - Math.Round(x)) > 0.08) return false;
            double tp = notes[p].t; int c = 0;
            for (int q = p - 1; q >= 0 && c < n; q--)
            {
                if (q > 0 && notes[q - 1].slot == notes[q].slot) continue;
                if (Math.Abs(Math.Log((tp - notes[q].t) / S)) > 0.08) return false;
                tp = notes[q].t; c++;
            }
            if (c < n) return false;
            tp = notes[i].t; c = 0;
            for (int q = i + 1; q < notes.Count && c < n; q++)
            {
                if (notes[q].slot == notes[q - 1].slot) continue;
                if (Math.Abs(Math.Log((notes[q].t - tp) / S)) > 0.08) return false;
                tp = notes[q].t; c++;
            }
            return c >= n;
        }

        /// <summary>i 뒤 12칸 안에서 처음 나오는 강박 칸(5타 이상이거나 3동타로 시작)의 첫 타격. 없으면 -1.</summary>
        private static int NextAccent(List<Note> notes, int[] gOf, int[] gSize, int i, double S)
        {
            for (int q = i + 1; q < notes.Count; q++)
            {
                if (notes[q].slot == notes[q - 1].slot) continue;
                if ((notes[q].t - notes[i].t) / S > 12.5) return -1;
                int e = q; while (e + 1 < notes.Count && notes[e + 1].slot == notes[q].slot) e++;
                if (e - q + 1 >= 5 || gSize[gOf[q]] >= 3) return q;
            }
            return -1;
        }

        /// <summary>바로 앞 세 칸(slot-1, slot-2, slot-3)에 모두 타격이 있고, 칸 시작 타격들이 한 칸 간격으로 고르게 이어졌는가.</summary>
        private static bool BumpAltRun(List<Note> notes, int i, int slot, double S)
        {
            double tPrev = notes[i].t; int need = slot - 1;
            for (int q = i - 1; q >= 0 && need >= slot - 3; q--)
            {
                if (notes[q].slot > need) continue;
                if (notes[q].slot < need) return false;
                if (q > 0 && notes[q - 1].slot == need) continue;   // 칸의 첫 타격까지 내려간다
                if (Math.Abs(Math.Log((tPrev - notes[q].t) / S)) > 0.06) return false;
                tPrev = notes[q].t; need--;
            }
            return need < slot - 3;
        }

        /// <summary>칸(길이 S)을 넷으로 나눈 자리에 6타가 앞 절반 4타 + 뒤 절반 2타로 놓였는가.
        /// 뭉치·동타(3·1·1·1, 4·1·1, 4·2)뿐 아니라 같은 간격 4타 뒤에 두 배 간격 2타가 오는 꼴(2·2·1·1, 느리면 한 손 4타 + 반대 손 2타)도 포함한다.</summary>
        private static bool FourPlusTwo(List<Note> notes, int g, double S, bool mirror)
        {
            double Q = S / 4, t0 = notes[g].t; var cnt = new int[4]; int pos = 0;
            for (int m = 1; m < 6; m++)
            {
                double x = (notes[g + m].t - t0) / Q; int r = (int)Math.Round(x);
                if (r > pos && r <= 3 && Math.Abs(x - r) <= 0.15) pos = r;                              // 눈금 위의 타격 = 새 자리
                else if (notes[g + m].t - notes[g + m - 1].t >= 0.6 * Q) return false;                  // 눈금 밖인데 앞 타격과도 떨어져 있음(셋잇단 쌍, 같은 간격 6연타 등)
                cnt[pos]++;                                                                             // 눈금 사이의 타격은 앞 자리에 붙인다
            }
            cnt[0]++;
            // 자리마다 타수가 같은 고른 꼴(2 2 2 등)은 손날을 쓰지 않고 지금처럼 엄지로 친다.
            int same = 0; bool even = true;
            foreach (int c in cnt) if (c > 0) { if (same == 0) same = c; else if (c != same) even = false; }
            // 뒤집힌 꼴(앞 절반 2타 + 뒤 절반 4타: 16분 둘을 치고 32분 넷으로 다음 박에 들어가는 칸)도 같은 식으로 친다.
            if (mirror)
            {
                if (even || cnt[0] + cnt[1] != 2 || cnt[2] + cnt[3] != 4) return false;
                var dm = new[] { notes[g + 3].t - notes[g + 2].t, notes[g + 4].t - notes[g + 3].t, notes[g + 5].t - notes[g + 4].t };
                Array.Sort(dm);
                return Math.Min(notes[g + 1].t - notes[g].t, notes[g + 2].t - notes[g + 1].t) >= 1.5 * dm[1];
            }
            if (even || cnt[0] + cnt[1] != 4 || cnt[2] + cnt[3] != 2) return false;
            // 같은 간격으로 굴리다 끝에 쉬는 6연타가 아니어야 한다: 뒤 2타 쪽 간격이 앞 타격들의 간격보다 뚜렷이 길다.
            var d = new[] { notes[g + 1].t - notes[g].t, notes[g + 2].t - notes[g + 1].t, notes[g + 3].t - notes[g + 2].t };
            Array.Sort(d);
            double tail = Math.Max(notes[g + 4].t - notes[g + 3].t, notes[g + 5].t - notes[g + 4].t);
            return tail >= 1.5 * d[1];
        }

        private static bool Usable(ushort k, double t, Dictionary<ushort, double> lastDown,
            Dictionary<ushort, Note> held, HashSet<ushort> used, double minRepeat)
        {
            if (used.Contains(k) || held.ContainsKey(k)) return false;
            return !lastDown.TryGetValue(k, out var ld) || t - ld >= minRepeat;
        }

        private static char Digit(int n) => n < 10 ? (char)('0' + n) : (char)('A' + n - 10);

        /// <summary>칸마다 들어간 타격 수를 "2011 2111" 식으로 적는다. 홀수 번째 숫자 = 주손, 짝수 번째 = 부손.</summary>
        private static void WritePlan(List<Note> notes, StringBuilder sb, Settings s, double[] segS)
        {
            sb.AppendLine("# FingerMacro 타법 표");
            sb.AppendLine("# 숫자 = 그 칸에서 한 손이 치는 키 수. 주손·부손 순서로 번갈아 적음 (주손 = " + (s.rightMain ? "오른손" : "왼손") + ").");
            sb.AppendLine("# 예) 2011 = 주손 2키, 부손 쉼, 주손 1키, 부손 1키");
            sb.AppendLine("# 오른손: 1~4키 " + s.rightFingers + " / 12키 추가 " + s.rightAdd + " / 14키 " + s.rightSeq7 + " / 16키 " + s.rightSeq8);
            sb.AppendLine("# 왼손: 1~4키 " + s.leftFingers + " / 12키 추가 " + s.leftThumbs + " / 14키 " + s.left14 + " / 16키 " + s.left16);
            sb.AppendLine("# 줄 맨 앞 = 그 줄 첫 타격의 타일 번호 / 칸 길이(ms)");
            sb.AppendLine();
            int i = 0, N = notes.Count;
            bool blank = false;
            while (i < N)
            {
                int lineStart = notes[i].slot / 16 * 16;
                var counts = new int[16];
                int first = i;
                while (i < N && notes[i].slot < lineStart + 16) { counts[notes[i].slot - lineStart]++; i++; }
                if (first > 0 && notes[first].slot - notes[first - 1].slot > 16 && !blank) sb.AppendLine();
                blank = false;
                sb.Append(notes[first].tile.ToString().PadLeft(6)).Append(" /").Append((segS[first] * 1000).ToString("0").PadLeft(4)).Append("  ");
                for (int c = 0; c < 16; c++)
                {
                    sb.Append(Digit(counts[c]));
                    if (c % 4 == 3) sb.Append(' ');
                }
                sb.AppendLine();
            }
        }
    }
}
