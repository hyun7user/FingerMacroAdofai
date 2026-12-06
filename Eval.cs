using System;
using System.Collections.Generic;
using System.Text;

namespace FingerLab
{
    /// <summary>
    /// 평가 엔진: 다 짠 타법을 규칙과 상관없이 결과만 보고 점검한다.
    /// 배정을 바꾸지 않는다. "여기를 한번 보라"는 자리만 적어 준다(틀렸다는 뜻은 아니다).
    ///  1) 한 손 줄: 한 손이 1키 기준보다 빠른 간격으로 3번 이상 이어서 침
    ///  2) 들쭉날쭉: 동타 배열이 똑같이 되풀이되는 고른 연타인데 같은 손의 칸 모양이 매번 다름
    ///  3) 동타 갈림: 20ms 안에 붙은 타격이 두 손으로 갈림(고른 굴림은 제외)
    /// </summary>
    internal static class PlanEval
    {
        private class Grp { public int tile; public double t; public int n; public int slot; public bool main; public double last; }

        public static string Check(List<Note> notes, double sOne, bool rightMain)
        {
            var one = new List<string>(); var rag = new List<string>(); var split = new List<string>();
            int N = notes.Count;
            if (N < 4) return "";
            // 칸(같은 손이 한 번에 치는 묶음)과 동타 묶음으로 나눈다.
            var G = new List<Grp>();
            for (int i = 0; i < N; i++)
            {
                var nt = notes[i];
                if (G.Count > 0 && nt.slot == G[G.Count - 1].slot && nt.mainHand == G[G.Count - 1].main && nt.t - notes[i - 1].t < 0.020) { G[G.Count - 1].n++; G[G.Count - 1].last = nt.t; }
                else G.Add(new Grp { tile = nt.tile, t = nt.t, n = 1, slot = nt.slot, main = nt.mainHand, last = nt.t });
            }
            Func<bool, string> hand = m => (m == rightMain) ? "오" : "왼";

            // 1) 한 손 줄
            if (sOne < 1e6)
            {
                var S = new List<Grp>();      // 칸의 첫 묶음들
                for (int k = 0; k < G.Count; k++) if (k == 0 || G[k].slot != G[k - 1].slot || G[k].main != G[k - 1].main) S.Add(G[k]);
                int st = 0;
                for (int k = 1; k <= S.Count; k++)
                {
                    bool same = k < S.Count && S[k].main == S[k - 1].main && S[k].t - S[k - 1].t < sOne * 0.98 && S[k].t - S[k - 1].t > 0.020;
                    if (same) continue;
                    if (k - st >= 3) one.Add(S[st].tile + "~" + S[k - 1].tile + " " + hand(S[st].main) + " " + (k - st) + "번 (" + ((S[k - 1].t - S[st].t) / (k - st - 1) * 1000).ToString("0") + "ms 간격)");
                    st = k;
                }
            }

            // 3) 동타 갈림
            for (int i = 1; i < N; i++)
            {
                double gp = notes[i].t - notes[i - 1].t;
                if (gp >= 0.020 || notes[i].mainHand == notes[i - 1].mainHand) continue;
                double pv = i >= 2 ? notes[i - 1].t - notes[i - 2].t : 1e9, nv = i + 1 < N ? notes[i + 1].t - notes[i].t : 1e9;
                if (Math.Abs(pv - gp) < 0.25 * gp || Math.Abs(nv - gp) < 0.25 * gp) continue;      // 같은 간격으로 이어지는 굴림
                if (nv > 1.8 * gp || pv > 1.8 * gp) split.Add(notes[i].tile.ToString());
            }

            // 2) 들쭉날쭉
            int a = 0;
            for (int i = 1; i <= G.Count; i++)
            {
                bool ok = false;
                if (i < G.Count)
                {
                    double d = G[i].t - G[i - 1].t;
                    if (d >= 0.018 && d < 0.150) ok = i - a < 2 || Math.Abs(Math.Log(d / (G[a + 1].t - G[a].t))) < 0.06;
                }
                if (ok) continue;
                if (i - a >= 8) Ragged(G, a, i - 1, rag);
                a = (i < G.Count && G[i].t - G[i - 1].t >= 0.018 && G[i].t - G[i - 1].t < 0.150) ? i - 1 : i;
            }

            var sb = new StringBuilder();
            sb.AppendLine("# FingerMacro 점검 목록 (자동으로 찾은 \"한번 볼 만한 자리\". 틀렸다는 뜻은 아님)");
            sb.AppendLine("# 숫자는 타일 번호");
            sb.AppendLine();
            sb.AppendLine("[한 손이 1키 기준보다 빠르게 3번 이상 이어 침] " + one.Count + "곳");
            foreach (var x in one) sb.AppendLine("  " + x);
            sb.AppendLine();
            sb.AppendLine("[고른 연타인데 같은 손의 칸 모양이 매번 다름] " + rag.Count + "곳");
            foreach (var x in rag) sb.AppendLine("  " + x);
            sb.AppendLine();
            sb.AppendLine("[붙어 있는 타격(20ms 안)이 두 손으로 갈림] " + split.Count + "곳");
            if (split.Count > 0) sb.AppendLine("  " + string.Join(" ", split.ToArray()));
            return sb.ToString();
        }

        // 묶음 x..y 가 같은 간격으로 이어지는 연타일 때: 동타/낱개 배열이 주기 1~6으로 정확히 되풀이되면, 손마다 칸 모양이 한 가지인지 본다.
        private static void Ragged(List<Grp> G, int x, int y, List<string> outp)
        {
            int n = y - x + 1, per = 0;
            for (int p = 1; p <= 6 && per == 0; p++)
            {
                bool ok = n >= 3 * p;
                for (int k = x; k + p <= y && ok; k++) if ((G[k].n >= 2) != (G[k + p].n >= 2)) ok = false;
                if (ok) per = p;
            }
            if (per == 0) return;
            var shape = new List<string>(); var main = new List<bool>(); var tile = new List<int>();
            for (int k = x; k <= y; k++)
            {
                if (k == x || G[k].slot != G[k - 1].slot || G[k].main != G[k - 1].main) { shape.Add(""); main.Add(G[k].main); tile.Add(G[k].tile); }
                shape[shape.Count - 1] += G[k].n >= 2 ? "C" : "s";
            }
            if (shape.Count < 6) return;      // 첫 칸·끝 칸은 연타 밖과 걸쳐 있을 수 있어 뺀다
            int bad = 0, inner = shape.Count - 2, units = 0;
            for (int h = 0; h < 2; h++)
            {
                var cnt = new Dictionary<string, int>(); int tot = 0;
                for (int k = 1; k + 1 < shape.Count; k++) if (main[k] == (h == 0)) { int c; cnt.TryGetValue(shape[k], out c); cnt[shape[k]] = c + 1; tot++; units += shape[k].Length; }
                int best = 0; foreach (var kv in cnt) if (kv.Value > best) best = kv.Value;
                if (tot >= 2) bad += tot - best;
            }
            if (units <= inner) return;       // 한 묶음씩 번갈아 치는 느린 연타는 대상이 아니다
            if (bad > 0 && bad > 0.15 * inner) outp.Add(G[x].tile + "~" + G[y].tile + " (" + inner + "칸 중 " + bad + "칸)");
        }
    }
}
