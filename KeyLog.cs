using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;

namespace FingerLab
{
    /// <summary>
    /// 키 타이밍 기록 파일. KeyViewer 폴더의 viewer.html(브라우저)과 rain.js(node)가 읽어 레이닝으로 보여 준다.
    ///   last_keys.csv  — 레벨을 시작할 때 짠 타법(어느 키를 언제 누르고 뗄지). 키를 실제로 보냈는지와 상관없는 "계획"이다.
    ///   last_input.csv — 레벨을 치는 동안 실제로 들어온 키 입력(설정 "실제 입력 기록"을 켰을 때만).
    /// 형식: '#' 으로 시작하는 주석 줄(곡 정보·키 배치) → 머리글 "tile,key,down_ms,up_ms,hand,slot" → 타격마다 한 줄.
    /// 시각은 곡 위치 0 기준 ms(피치 반영)로, last_notes.csv 의 time_ms 와 같은 시간축이다.
    ///   last_keys.csv 는 계획에 든 시각(Note.down/up)을 그대로 적는다: 벽시계로 잰 값이 아니라서 게임이 렉 걸려도 밀리지 않는다.
    ///   last_input.csv 는 키 이벤트 시각을 곡 위치로 환산한 값이다(InputRec 참고).
    /// 파일 내용 조립·쓰기는 WriteLater 로 백그라운드에서 한다(레벨 시작 렉을 키우지 않게).
    /// hand = 친 손(R/L), slot = 박자 칸 번호(짝수 = 주손 칸). 실제 입력에는 칸이 없어 slot 이 비고, 손은 키 배치로 정한다.
    /// 이 파일은 유니티 없이도 컴파일된다(오프라인 시험용).
    /// </summary>
    internal static class KeyLog
    {
        public const string Columns = "tile,key,down_ms,up_ms,hand,slot";

        internal class Meta
        {
            public string kind = "plan";     // plan = 짠 타법, input = 실제 입력
            public string source = "";       // 실제 입력을 읽은 곳: skyhook(비동기 입력) / frame(매 프레임)
            public string song = "";
            public int floors;               // 맵 타일 수
            public int start;                // 시작 타일(체크포인트에서 시작하면 그 타일)
            public double pitch = 1;
            public bool rightMain = true;    // 주손 = 오른손
            public bool viewOnly;            // 키를 보내지 않는 보기 전용 상태에서 만든 기록
            public string[] top, bot;        // 키 배치: 윗줄·아랫줄 8개씩, 왼쪽부터(왼손 4개 + 오른손 4개)
        }

        /// <summary>실제 입력 한 번: 키 이름, 누름·뗌 시각(ms).</summary>
        internal struct Press { public string key; public double down, up; }

        /// <summary>짠 타법 한 타격의 값만 떼어 둔 것(백그라운드에서 글자로 바꿀 때 쓴다).</summary>
        internal struct Row { public int tile, slot; public string key; public double down, up; public char hand; }

        private static readonly CultureInfo IC = CultureInfo.InvariantCulture;
        private static string Ms(double ms) => ms.ToString("0.###", IC);
        private static string OneLine(string s) => (s ?? "").Replace('\r', ' ').Replace('\n', ' ').Trim();

        private static void Head(StringBuilder sb, Meta m)
        {
            sb.Append("# FingerMacro keys v1 kind=").Append(m.kind);
            if (!string.IsNullOrEmpty(m.source)) sb.Append(" source=").Append(m.source);
            if (m.viewOnly) sb.Append(" viewonly=1");
            sb.AppendLine();
            string song = OneLine(m.song);
            if (song.Length > 0) sb.Append("# song=").AppendLine(song);
            // 시간 기준: 곡 위치 0 기준 ms(피치 반영). 계획은 짠 시각 그대로, 실제 입력은 키 이벤트 시각을 환산한 값.
            sb.Append("# time=song_ms ").AppendLine(m.kind == "input"
                ? "measured=1 (key event time converted to song position, 0 = song position 0, pitch applied, offset setting excluded)"
                : "planned=1 (planned Note.down/up as written in the plan, 0 = song position 0, pitch applied; not wall clock, so game lag does not shift it)");
            sb.Append("# tiles=").Append(m.floors).Append(" start=").Append(m.start)
              .Append(" pitch=").Append(m.pitch.ToString("0.####", IC))
              .Append(" main=").Append(m.rightMain ? 'R' : 'L').AppendLine();
            if (m.top != null && m.bot != null && m.top.Length == 8 && m.bot.Length == 8)
            {
                sb.Append("# top=").AppendLine(string.Join(" ", m.top));
                sb.Append("# bottom=").AppendLine(string.Join(" ", m.bot));
            }
            sb.AppendLine(Columns);
        }

        /// <summary>짠 타법(Planner.Build 를 거친 notes: vk·down·up·mainHand·slot 이 채워진 상태)에서 값만 복사한다. 메인 스레드에서 부른다(타격 수만큼 작은 구조체).</summary>
        public static Row[] Snapshot(List<Note> notes, bool rightMain)
        {
            var rows = new Row[notes.Count];
            for (int i = 0; i < rows.Length; i++)
            {
                var n = notes[i];
                rows[i] = new Row { tile = n.tile, slot = n.slot, key = Native.KeyName(n.vk), down = n.down * 1000, up = n.up * 1000, hand = n.mainHand == rightMain ? 'R' : 'L' };
            }
            return rows;
        }

        /// <summary>last_keys.csv 내용. 시각은 계획 값(Note.down/up) 그대로.</summary>
        public static string PlanCsv(Row[] rows, Meta m)
        {
            var sb = new StringBuilder(512 + rows.Length * 36);
            Head(sb, m);
            foreach (var r in rows)
                sb.Append(r.tile).Append(',').Append(r.key)
                  .Append(',').Append(Ms(r.down)).Append(',').Append(Ms(r.up))
                  .Append(',').Append(r.hand).Append(',').Append(r.slot).AppendLine();
            return sb.ToString();
        }

        public static string PlanCsv(List<Note> notes, Meta m) => PlanCsv(Snapshot(notes, m.rightMain), m);

        private static readonly object seqGate = new object(), fileGate = new object();
        private static readonly Dictionary<string, int> writeSeq = new Dictionary<string, int>();

        /// <summary>파일 내용 조립(build)과 쓰기를 백그라운드 스레드에서 한다. build 는 메인 스레드 값을 건드리면 안 된다(미리 복사한 값만).
        /// 같은 파일에 더 새 쓰기가 들어오면 앞의 것은 버린다(늦게 끝난 옛 내용이 새 내용을 덮지 않게).</summary>
        public static void WriteLater(string path, Func<string> build)
        {
            int seq;
            lock (seqGate) { writeSeq.TryGetValue(path, out seq); writeSeq[path] = ++seq; }
            ThreadPool.QueueUserWorkItem(_ =>
            {
                try
                {
                    string text = build();
                    lock (fileGate)
                    {
                        lock (seqGate) { if (writeSeq[path] != seq) return; }
                        File.WriteAllText(path, text, new UTF8Encoding(false));
                    }
                }
                catch { }
            });
        }

        /// <summary>실제 입력을 last_input.csv 내용으로. 타일 = 누른 시각에 가장 가까운 타일(floorMs[i] = i 번째 타일 시각 ms).</summary>
        public static string InputCsv(List<Press> presses, double[] floorMs, Meta m)
        {
            var list = new List<Press>(presses);
            list.Sort((a, b) => a.down.CompareTo(b.down));
            var sb = new StringBuilder(256 + list.Count * 32);
            Head(sb, m);
            foreach (var p in list)
                sb.Append(NearestTile(floorMs, p.down)).Append(',').Append(p.key)
                  .Append(',').Append(Ms(p.down)).Append(',').Append(Ms(p.up))
                  .Append(',').Append(HandOf(p.key, m)).Append(',').AppendLine();
            return sb.ToString();
        }

        /// <summary>시각 ms 에 가장 가까운 타일 번호(1 이상). 타일 시각을 모르면 0.</summary>
        public static int NearestTile(double[] floorMs, double ms)
        {
            if (floorMs == null || floorMs.Length < 2) return 0;
            int lo = 1, hi = floorMs.Length - 1;
            while (lo < hi) { int mid = (lo + hi) >> 1; if (floorMs[mid] < ms) lo = mid + 1; else hi = mid; }
            // lo = ms 이상인 첫 타일. 바로 앞 타일이 더 가까우면 그쪽.
            if (lo > 1 && Math.Abs(floorMs[lo - 1] - ms) <= Math.Abs(floorMs[lo] - ms)) lo--;
            return lo;
        }

        /// <summary>키 배치에서 그 키가 놓인 손(왼쪽 4자리 = L, 오른쪽 4자리 = R). 배치에 없으면 빈칸.</summary>
        public static string HandOf(string key, Meta m)
        {
            foreach (var row in new[] { m.top, m.bot })
            {
                if (row == null) continue;
                for (int i = 0; i < row.Length; i++)
                    if (string.Equals(row[i], key, StringComparison.OrdinalIgnoreCase)) return i < 4 ? "L" : "R";
            }
            return "";
        }
    }
}
