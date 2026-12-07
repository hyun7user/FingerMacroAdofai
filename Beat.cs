using System;
using System.Collections.Generic;

namespace FingerLab
{
    /// <summary>
    /// 주손 판별 엔진: 칸(한 손이 한 번에 치는 묶음)마다 "정박인가 엇박인가"를 한 곳에서 판단한다.
    ///  1) 박 위치: 타격 시각을 칸 길이 단위로 이어 센다. 칸 길이가 간단한 분수배로만 바뀌면 곡의 빠르기는 그대로라고 보고 같은 격자에 놓는다
    ///     (채보가 N배 가속으로 박 길이만 바꾼 자리도 실제 칸 길이는 같으므로 이어진다). 빠르기가 조금씩 바뀌는 구간은 박을 이어 세고,
    ///     한 번에 크게 바뀐 자리에서는 빠르기 구간을 새로 연다(구간끼리는 박을 잇지 않는다).
    ///  2) 근거(+ = 정박 쪽): 곡의 첫 타격, 직선으로 이어지다 나온 동타, 3타 이상 동타, 큰 묶음, 길게 쉬고 들어오는 타격,
    ///     한쪽 박에만 이어지는 타격(1키 구간), 가속(빠르기 배수)이 걸린 타일, 쉬는 타일.
    ///     (Cursed Metamorph 에서 박 격자를 정답으로 놓고 센 비율: 직선 뒤 동타 78%, 3동타 77%, 낱개 32%, 수평 아닌 타일 15%.)
    ///  3) 맵마다 다른 근거는 그 맵에서 배운다: 수평 아닌 타일, 한 칸 쉬고 들어오는 타격, 낱개가 정박·엇박 어느 쪽에 몰리는지를
    ///     1차 판정 결과로 세어, 뚜렷할 때만 2차 판정에 넣는다(Cursed Metamorph 는 수평이 정박이지만 Fractal Vertex 는 아니다).
    ///     곡의 첫 타격부터 박을 이어 센 구간은 "처음부터 센 짝수 번호 = 정박"을 강하게 받친다(당김음이 많은 곡에서 근거가 엇박 쪽으로 쏠려도 뒤집히지 않게).
    ///  4) 연속성: "짝수 번호가 정박"인지 "홀수 번호가 정박"인지를 숨은 상태로 두고 근거 합이 가장 큰 길을 찾는다. 상태를 바꾸는 벌점이
    ///     크므로 근거 몇 개로는 박이 뒤집히지 않는다(같은 빠르기가 이어지는 동안 박은 유지된다).
    /// 결과: 칸마다 정박 여부와 확신 정도(그 칸의 판정을 뒤집었을 때 잃는 점수).
    /// </summary>
    internal static class BeatEngine
    {
        // 어느 맵에나 쓰는 근거의 무게(정박 쪽이 +). 비율을 로그 승산으로 바꾼 값에 가깝게 잡았다.
        public static double WChordStraight = 1.0, WChord3 = 0.6, WBig = 0.5, WLong = 1.2, WFirst = 2.0;
        public static double WMono = 1.0; public static int MonoMin = 6;   // 한쪽 박에만 타격이 이어지는 구간(1키로 치는 느린 구간): 타격이 놓인 쪽이 정박
        public static double WSpeed = 1.0, WPause = 0.8;    // 가속(빠르기 배수)이 걸린 타일 / 쉬는 타일 (사용자 2026-12-05)
        public static double SpeedMin = 0.1;             // 박 길이가 이만큼(로그) 넘게 바뀌어야 가속 타일로 본다(조금씩 빨라지는 구간의 타일은 뺀다)
        public static double WCanon = 0.01;              // 빠르기 구간의 처음부터 센 짝수 번호 = 정박을 아주 약하게 기본으로 둔다(근거가 전혀 없을 때만 힘을 쓴다)
        // 곡의 첫 타격부터 박을 이어 센 구간(첫 빠르기 구간, 박을 다시 잡기 전, 칸 길이가 처음의 2배수)은 칸마다 이만큼 "짝수 번호 = 정박"을 받친다(사실상 고정).
        // 당김음이 많은 곡은 큰 동타·쉬고 들어오는 타격이 줄곧 엇박 자리에 놓여 근거 합이 반대로 쏠린다(3+2+2+2 박의 8동타). 처음부터 센 박이 더 믿을 만하다.
        public static double WCanon0 = 100;
        public static double WSwitch = 40, WBreak = 1.5; // 박을 뒤집는 벌점 / 격자가 끊긴 자리(빠르기가 크게 바뀜, 박을 다시 잡음)에서 뒤집는 벌점
        public static double TempoBreak = 0.035;         // 빠르기가 한 번에 이만큼(로그) 넘게 바뀌면 빠르기 구간을 새로 연다(채보가 2% 안팎으로 흔드는 것은 이어 센다)
        public static double GridTol = 0.2;              // 칸 격자에서 이만큼(칸 단위) 안이면 격자 위
        public static int LearnMin = 30;                 // 맵에서 배우는 근거: 표본이 이만큼은 있어야 쓴다
        public static double LearnConf = 6, LearnMax = 2.0;   // 확신이 이 이상인 칸만 세고, 배운 무게는 이 범위로 자른다
        public static int Rounds = 2;
        public static bool OptResWrap = true;

        internal class Result
        {
            public int[] start;       // 칸의 첫 타격(notes 의 번호)
            public int[] size;        // 칸의 타격 수
            public int[] k;           // 격자 번호
            public bool[] onGrid;     // 격자 위인가
            public int[] state;       // 0 = 짝수 번호가 정박, 1 = 홀수 번호가 정박
            public bool[] onBeat;     // 정박인가(격자 위일 때만 뜻이 있음)
            public double[] conf;     // 확신(판정을 뒤집었을 때 잃는 점수). 격자 밖이면 0
            public double[] ev;       // 그 칸의 근거(+ = 정박 쪽)
            public double[] per;      // 칸 길이 ÷ 기준 칸 길이(1 = 기준, 0.5 = 절반 …). 같은 빠르기 구간의 같은 값끼리 한 줄
            public int segs;          // 빠르기 구간 수
            public int switches;
            public double wVert, wRest, wIso, wSingle;   // 이 맵에서 배운 무게
            public string feat;       // 진단: 특징별 정박/엇박 개수
            public List<string> segAt = new List<string>();   // 진단: 빠르기가 바뀐 자리
        }

        private static readonly double[] Simple = { 0.125, 1.0 / 6, 0.25, 1.0 / 3, 0.5, 2.0 / 3, 0.75, 1, 4.0 / 3, 1.5, 2, 3, 4, 6, 8 };

        /// <summary>x 에 가장 가까운 간단한 배수(로그 오차 tol 안). 없으면 0.</summary>
        private static double Snap(double x, double tol)
        {
            double best = 0, be = tol;
            foreach (double q in Simple) { double e = Math.Abs(Math.Log(x / q)); if (e < be) { be = e; best = q; } }
            return best;
        }

        // 같은 빠르기 안에서 칸 길이가 가질 수 있는 분수배(정확한 칸 길이끼리 견줄 때): 분모 1~8·12·16
        private static readonly int[] FineDen = { 1, 2, 3, 4, 5, 6, 7, 8, 12, 16 };
        private static double SnapFine(double x, double tol)
        {
            double best = 0, be = tol;
            foreach (int b in FineDen)
            {
                int a0 = (int)Math.Round(x * b);
                for (int a = Math.Max(1, a0 - 1); a <= a0 + 1; a++) { double q = (double)a / b, e = Math.Abs(Math.Log(x / q)); if (e < be) { be = e; best = q; } }
            }
            return best;
        }

        public static Result Run(List<Note> notes, double[] segS, int[] gOf, int[] gSize)
        {
            int N = notes.Count;
            var us = new List<int>();
            for (int q = 0; q < N; q++) if (q == 0 || notes[q].slot != notes[q - 1].slot) us.Add(q);
            int U = us.Count;
            var r = new Result { start = us.ToArray(), size = new int[U], k = new int[U], onGrid = new bool[U], state = new int[U], onBeat = new bool[U], conf = new double[U], ev = new double[U], per = new double[U] };
            if (U == 0) return r;

            // 1) 박 위치와 칸 길이 비율. 칸 길이는 채보의 박 길이에 맞춘 정확한 값으로 고쳐 쓴다. 채보의 박 길이 자체는 기준으로 쓰지 않는다
            //    (타일 모양 때문에 10배·16배 가속을 걸어 박 길이만 바꾸는 채보가 많다. 실제 빠르기는 칸 길이에 드러난다).
            //    기준 칸 길이(sref)의 간단한 분수배면 같은 빠르기로 보고 같은 격자에 놓는다. 분수배가 아니면 빠르기가 바뀐 것:
            //    조금 바뀌었으면(점점 빨라지는 구간) 박을 이어 세고, 한 번에 크게 바뀌었으면 빠르기 구간을 새로 연다(구간끼리는 박을 잇지 않는다).
            var pos = new double[U]; var gq = new double[U]; var seg = new int[U]; var segPos0 = new List<double> { 0 };
            {
                double sref = 0, lastBeat = 0, prevSx = 0; bool prevEx = false; int segNo = 0;
                for (int u = 0; u < U; u++)
                {
                    int i = us[u]; r.size[u] = (u + 1 < U ? us[u + 1] : N) - i;
                    double S = segS[i], bt = notes[i].beat > 0 ? notes[i].beat : lastBeat; if (bt > 0) lastBeat = bt;
                    seg[u] = segNo; pos[u] = u == 0 ? 0 : pos[u - 1] + (sref > 0 ? (notes[i].t - notes[us[u - 1]].t) / sref : 0);
                    if (!(S > 0)) continue;
                    double sx = Planner.ExactS(S, bt, prevSx, prevEx, out bool exact); prevSx = sx; prevEx = exact;
                    double g;
                    if (sref <= 0) { sref = sx; g = 1; }
                    else
                    {
                        double x = sx / sref;
                        g = exact ? SnapFine(x, 0.006) : Snap(x, 0.045);
                        if (g > 0) { }
                        else if (!exact) g = x;      // 박에 맞춰 보지 못한 칸 길이: 기준은 그대로 두고 따로 센다
                        else
                        {
                            double q2 = Snap(x, 0.2);
                            if (!(q2 > 0) || Math.Abs(Math.Log(x / q2)) > TempoBreak)
                            {
                                segNo++; seg[u] = segNo; segPos0.Add(pos[u]);
                                if (WantFeat) r.segAt.Add(notes[i].tile + "(" + (sref * 1000).ToString("0.0") + "→" + (sx * 1000).ToString("0.0") + ")");
                            }
                            g = q2 > 0 ? q2 : 1; sref = sx / g;
                        }
                    }
                    gq[u] = g; r.per[u] = g;
                }
                r.segs = segNo + 1;
            }

            // 2) 칸 격자 번호. 빠르기 구간·칸 길이 비율마다 따로 기준을 둔다(셋잇단 구간에서 기준을 다시 잡아도 원래 칸 길이의 격자는 그대로다).
            //    기준의 처음 값은 그 빠르기 구간이 시작한 자리다. 조금씩 밀리는 것은 따라가고, 격자에서 벗어난 채 세 번 이어지면 그 자리에서 다시 잡는다(끊긴 자리로 표시).
            var brk = new bool[U]; var ckey = new int[U];
            var offs = new Dictionary<int, double[]>();   // 줄 → { 기준, 벗어난 횟수, 벗어난 양 }
            for (int u = 0; u < U; u++)
            {
                double g = gq[u]; if (!(g > 0)) continue;
                int key = seg[u] * 100000 + (int)Math.Min(99999, Math.Round(g * 1000)); ckey[u] = key;
                if (!offs.TryGetValue(key, out var o3)) offs[key] = o3 = new double[] { segPos0[seg[u]], 0, 0 };
                double x = (pos[u] - o3[0]) / g; int kk = (int)Math.Round(x); double res = x - kk;
                if (Math.Abs(res) <= GridTol) { r.k[u] = kk; r.onGrid[u] = true; o3[0] += 0.5 * res * g; o3[1] = 0; }
                else
                {
                    // 벗어난 양은 반 칸 근처에서 +0.5 / -0.5 로 부호가 갈린다(딱 반 칸이면 반올림 방향이 칸마다 번갈아 바뀐다). 한 바퀴 돌려서 견준다:
                    // 그대로 빼면 차이가 1 로 나와 "같은 양만큼 벗어남"으로 세지 못하고, 반 칸 어긋난 구간을 끝내 다시 잡지 못한다.
                    double dr = res - o3[2]; if (OptResWrap) dr -= Math.Round(dr);
                    if (o3[1] > 0 && Math.Abs(dr) < 0.12) o3[1]++; else { o3[1] = 1; o3[2] = res; }
                    if (o3[1] >= 3) { o3[0] += res * g; r.k[u] = kk; r.onGrid[u] = true; brk[u] = true; o3[1] = 0; }
                }
            }

            // 3) 칸의 특징
            var fStraightChord = new bool[U]; var fChord3 = new bool[U]; var fBig = new bool[U]; var fSingle = new bool[U]; var fLong = new bool[U];
            var fVert = new bool[U]; var fRest = new bool[U]; var fIso = new bool[U]; var fSpeed = new bool[U]; var fPause = new bool[U]; var fFirst = new bool[U];
            for (int u = 0; u < U; u++)
            {
                if (!r.onGrid[u]) continue;
                int a = us[u], n = r.size[u], e = a + n - 1; double S = segS[a];
                int gs = gSize[gOf[a]];
                double gapPrev = a > 0 ? notes[a].t - notes[a - 1].t : 1e9, gapNext = e + 1 < N ? notes[e + 1].t - notes[e].t : 1e9;
                bool dirKnown = !double.IsNaN(notes[a].dir);
                bool straightIn = dirKnown && a > 0 && !double.IsNaN(notes[a - 1].dir) && AngDiff(notes[a].dir, notes[a - 1].dir) < 3;   // 앞 타일에서 꺾이지 않고 이어짐
                fStraightChord[u] = gs >= 2 && straightIn;
                fChord3[u] = gs >= 3;
                fBig[u] = n >= 5;
                fSingle[u] = n == 1;
                fFirst[u] = a == 0;
                fLong[u] = a > 0 && gapPrev >= 3.5 * S;
                fRest[u] = gapPrev >= 1.5 * S && gapPrev < 3.5 * S;
                fIso[u] = n == 1 && gapPrev >= 1.5 * S && gapNext >= 1.5 * S;
                if (dirKnown) { double m = Math.Abs(notes[a].dir) % 180; fVert[u] = !(m < 3 || m > 177); }
                for (int q = a; q <= e; q++)
                {
                    // 가속이 걸린 타일: 이 타일 다음 타격부터 채보의 박 길이가 달라진다(배수 이벤트는 이 타일에 놓여 있다)
                    if (q + 1 < N && notes[q].beat > 0 && notes[q + 1].beat > 0 && Math.Abs(Math.Log(notes[q + 1].beat / notes[q].beat)) > SpeedMin) fSpeed[u] = true;
                    if (notes[q].pause > 0) fPause[u] = true;
                }
            }

            var idx = new List<int>(); for (int u = 0; u < U; u++) if (r.onGrid[u]) idx.Add(u);
            if (idx.Count == 0) return r;
            // 칸 길이 비율이 같은 칸끼리 한 줄로 잇는다. 박 위치의 기준이 하나이므로, 셋잇단 구간 등을 지나 같은 칸 길이로 돌아오면
            // 격자 번호의 홀짝이 그대로 이어진다(사이에 다른 칸 길이가 끼어도 박을 새로 정하지 않는다). 박을 다시 잡은 자리를 지나면 끊긴 것으로 본다.
            var epoch = new int[U];   // 같은 줄 안에서 박을 다시 잡은 횟수
            var chains = new Dictionary<int, List<int>>();
            foreach (int u in idx)
            {
                int key = ckey[u]; if (!chains.TryGetValue(key, out var l)) chains[key] = l = new List<int>();
                epoch[u] = (l.Count > 0 ? epoch[l[l.Count - 1]] : 0) + (brk[u] ? 1 : 0);
                l.Add(u);
            }
            // 한쪽 박에만 타격이 MonoMin 번 넘게 이어진 구간
            var fMono = new bool[U];
            foreach (var ch in chains.Values)
                for (int j = 0, j0 = 0; j <= ch.Count; j++)
                    if (j == ch.Count || ((r.k[ch[j]] ^ r.k[ch[j0]]) & 1) != 0 || epoch[ch[j]] != epoch[ch[j0]])
                    {
                        if (j - j0 >= MonoMin) for (int q = j0; q < j; q++) fMono[ch[q]] = true;
                        j0 = j;
                    }

            // 곡의 첫 타격부터 박을 이어 센 칸(첫 빠르기 구간, 박을 다시 잡기 전, 칸 길이가 처음의 2배수): 박을 아는 칸이다.
            var locked = new bool[U]; int nLocked = 0;
            foreach (int u in idx) if (seg[u] == 0 && epoch[u] == 0 && Pow2(r.per[u])) { locked[u] = true; nLocked++; }

            // 근거의 무게. 맵마다 다른 것(낱개·한 칸 쉼·고립 낱개·비수평)은 0 에서 시작해 1차 판정의 확신 높은 칸에서 배운다.
            // (박을 아는 칸에서 센 비율로 모든 무게를 정하는 방법은 버렸다: 도입부의 버릇이 곡 전체와 달라, 도입부가 당김음인 곡에서 뒤가 통째로 뒤집혔다.)
            var F = new bool[][] { fStraightChord, fChord3, fBig, fLong, fMono, fSpeed, fPause, fSingle, fRest, fIso, fVert, fFirst };
            var W = new double[] { WChordStraight, WChord3, WBig, WLong, WMono, WSpeed, WPause, 0, 0, 0, 0, WFirst };
            const int FSingle = 7, FVert = 10, FFirst = 11;
            for (int round = 0; round < Math.Max(1, Rounds); round++)
            {
                foreach (int u in idx)
                {
                    double e = 0;
                    for (int f = 0; f < F.Length; f++) if (F[f][u]) e += W[f];
                    r.ev[u] = e;
                }
                r.switches = 0;
                foreach (var ch in chains.Values) Decode(r, ch, epoch, locked);
                if (round + 1 >= Rounds) break;
                for (int f = FSingle; f <= FVert; f++) W[f] = Learn(r, idx, F[f]);
            }
            r.wVert = W[FVert]; r.wRest = W[8]; r.wIso = W[9]; r.wSingle = W[FSingle];
            if (WantFeat)
            {
                string[] nm = { "직선 뒤 동타", "3동타", "큰 묶음", "길게 쉼", "1키 구간", "가속 타일", "쉬는 타일", "낱개", "한 칸 쉼", "고립 낱개", "비수평" };
                var sbf = new System.Text.StringBuilder(" 박을 아는 칸 " + nLocked + " |");
                for (int f = 0; f < FFirst; f++) sbf.Append(Count(nm[f], r, idx, F[f], W[f]));
                r.feat = sbf.ToString();
            }
            for (int u = 1; u < U; u++) if (!r.onGrid[u]) r.state[u] = r.state[u - 1];
            return r;
        }

        /// <summary>한 줄(칸 길이가 같은 칸들)에서 근거 합이 가장 큰 박 상태의 길을 찾고, 칸마다 확신을 매긴다.</summary>
        private static bool Pow2(double x)
        {
            if (!(x > 0)) return false;
            double l = Math.Log(x) / Math.Log(2); return Math.Abs(l - Math.Round(l)) < 0.01;
        }

        /// <param name="locked">곡의 첫 타격부터 박을 이어 센 칸(WCanon0 을 쓴다)</param>
        private static void Decode(Result r, List<int> ch, int[] epoch, bool[] locked)
        {
            int M = ch.Count;
            var em = new double[M, 2]; var fw = new double[M, 2]; var bw = new double[M, 2]; var from = new int[M, 2]; var st = new int[M]; var tr = new double[M];
            for (int j = 0; j < M; j++)
            {
                int u = ch[j], par = r.k[u] & 1; double e = r.ev[u];
                double canon = locked[u] ? WCanon0 : WCanon;
                for (int o = 0; o < 2; o++) em[j, o] = (par == o ? e : -e) - (o == 1 ? canon : 0);
                if (j > 0) tr[j] = epoch[u] == epoch[ch[j - 1]] ? WSwitch : WBreak;
            }
            fw[0, 0] = em[0, 0]; fw[0, 1] = em[0, 1];
            for (int j = 1; j < M; j++)
                for (int o = 0; o < 2; o++)
                {
                    double stay = fw[j - 1, o], sw = fw[j - 1, 1 - o] - tr[j];
                    if (stay >= sw) { fw[j, o] = stay + em[j, o]; from[j, o] = o; } else { fw[j, o] = sw + em[j, o]; from[j, o] = 1 - o; }
                }
            for (int j = M - 2; j >= 0; j--)
                for (int o = 0; o < 2; o++)
                    bw[j, o] = Math.Max(bw[j + 1, o] + em[j + 1, o], bw[j + 1, 1 - o] + em[j + 1, 1 - o] - tr[j + 1]);
            int cur = fw[M - 1, 0] >= fw[M - 1, 1] ? 0 : 1;
            for (int j = M - 1; j >= 0; j--) { st[j] = cur; cur = from[j, cur]; }
            for (int j = 0; j < M; j++)
            {
                int u = ch[j];
                r.state[u] = st[j]; r.onBeat[u] = (r.k[u] & 1) == st[j];
                r.conf[u] = (fw[j, st[j]] + bw[j, st[j]]) - (fw[j, 1 - st[j]] + bw[j, 1 - st[j]]);
                if (j > 0 && st[j] != st[j - 1]) r.switches++;
            }
        }

        private static double Learn(Result r, List<int> idx, bool[] f)
        {
            int on = 0, offc = 0;
            foreach (int u in idx)
            {
                if (!f[u] || r.conf[u] < LearnConf) continue;
                if (r.onBeat[u]) on++; else offc++;
            }
            if (on + offc < LearnMin) return 0;
            double w = Math.Log((on + 5.0) / (offc + 5.0));
            if (Math.Abs(w) < 0.7) return 0;      // 한쪽이 2배 넘게 많을 때만 근거로 쓴다
            return Math.Max(-LearnMax, Math.Min(LearnMax, w));
        }

        private static string Count(string name, Result r, List<int> idx, bool[] f, double w)
        {
            int on = 0, offc = 0;
            foreach (int u in idx) if (f[u]) { if (r.onBeat[u]) on++; else offc++; }
            return on + offc == 0 ? "" : " [" + name + " " + on + ":" + offc + " 무게 " + w.ToString("0.0") + "]";
        }

        private static double AngDiff(double a, double b)
        {
            double d = Math.Abs(a - b) % 360; return d > 180 ? 360 - d : d;
        }

        /// <summary>진단: 엔진의 판정과 지금 배정(칸 번호의 홀짝)을 견준다. 배정에는 영향을 주지 않는다.</summary>
        public static void Report(List<Note> notes, double[] segS, int[] gOf, int[] gSize, List<string> outp)
        {
            WantFeat = true; var r = Run(notes, segS, gOf, gSize); WantFeat = false;
            int U = r.start.Length, on = 0, agree = 0, hi = 0, hiAgree = 0;
            var cs = new SortedDictionary<string, double[]>();
            var runs = new List<string>(); int runAt = -1, runN = 0, runEnd = 0; double runConf = 0;
            for (int u = 0; u <= U; u++)
            {
                bool dis = false;
                if (u < U && !r.onGrid[u]) continue;      // 격자 밖 칸은 이어진 구간을 끊지 않는다
                if (u < U)
                {
                    on++;
                    bool mainNow = (notes[r.start[u]].slot & 1) == 0;
                    bool ok = mainNow == r.onBeat[u];
                    if (ok) agree++;
                    if (r.conf[u] >= LearnConf) { hi++; if (ok) hiAgree++; }
                    string key = r.per[u].ToString("0.##");
                    if (!cs.TryGetValue(key, out var c)) cs[key] = c = new double[6];
                    c[0]++; if (ok) c[5]++; c[1 + (r.k[u] & 1)] += r.ev[u]; c[3 + r.state[u]]++;
                    dis = !ok;
                }
                if (dis) { if (runAt < 0) { runAt = u; runN = 0; runConf = 0; } runN++; runConf += r.conf[u]; runEnd = u; }
                else if (runAt >= 0)
                {
                    if (runN >= 6) runs.Add(notes[r.start[runAt]].tile + "~" + notes[r.start[runEnd]].tile + "(" + runN + "칸, 확신 " + (runConf / runN).ToString("0.#") + ")");
                    runAt = -1;
                }
            }
            outp.Add("BEAT 격자 위 " + on + "/" + U + "칸 | 지금 배정과 일치 " + (100.0 * agree / Math.Max(1, on)).ToString("0.0") + "% | 확신 높은 칸 " + hi + " 중 일치 " + (100.0 * hiAgree / Math.Max(1, hi)).ToString("0.0") + "% | 박 뒤집힘 " + r.switches + "번 | 빠르기 구간 " + r.segs + "개 | 배운 무게: 비수평 " + r.wVert.ToString("0.0") + ", 한 칸 쉼 " + r.wRest.ToString("0.0") + ", 고립 낱개 " + r.wIso.ToString("0.0") + ", 낱개 " + r.wSingle.ToString("0.0"));
            var sb2 = new System.Text.StringBuilder("BEAT 줄별:");
            foreach (var kv in cs) if (kv.Value[0] >= 20) sb2.Append(" [" + kv.Key + ": " + kv.Value[0] + "칸, 일치 " + (100.0 * kv.Value[5] / kv.Value[0]).ToString("0") + "%, 근거 짝 " + kv.Value[1].ToString("0") + " / 홀 " + kv.Value[2].ToString("0") + ", 상태 짝" + kv.Value[3] + "·홀" + kv.Value[4] + "]");
            outp.Add(sb2.ToString());
            outp.Add("BEAT 특징(정박:엇박):" + r.feat);
            outp.Add("BEAT 빠르기 바뀐 자리: " + string.Join(" ", r.segAt.GetRange(0, Math.Min(r.segAt.Count, 60))));
            outp.Add("BEAT 어긋난 구간(6칸 이상) " + runs.Count + "곳: " + string.Join(" ", runs.GetRange(0, Math.Min(runs.Count, 30))));
            if (BeatDump != null)
            {
                var ab = BeatDump.Split('-'); int ta = int.Parse(ab[0]), tb = int.Parse(ab[1]);
                var line = new System.Text.StringBuilder("BEATD");
                for (int u = 0; u < U; u++)
                {
                    int tile = notes[r.start[u]].tile; if (tile < ta || tile > tb) continue;
                    bool mainNow = (notes[r.start[u]].slot & 1) == 0;
                    line.Append(" " + tile + (mainNow ? "오" : "왼") + (r.size[u] > 1 ? r.size[u].ToString() : "") + (r.onGrid[u] ? (r.onBeat[u] ? "정" : "엇") + "k" + r.k[u] + "e" + r.ev[u].ToString("0.#") + "c" + r.conf[u].ToString("0") + (mainNow == r.onBeat[u] ? "" : "✗") : "·"));
                }
                outp.Add(line.ToString());
            }
        }

        public static string BeatDump;   // 진단용: "a-b" 타일 범위의 칸별 판정을 적는다
        private static bool WantFeat;
    }
}
