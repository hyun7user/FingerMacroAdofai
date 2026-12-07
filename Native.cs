using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace FingerLab
{
    /// <summary>실제 키보드 입력과 키 이름 표. 윈도우는 SendInput, 맥은 SkyHook 키 이벤트를 직접 발생시킨다.
    /// 키는 어디서나 윈도우 가상 키 코드(VK)로 다루고, 맥에서는 보낼 때만 맥 키 코드로 바꾼다.
    /// 보기 전용 빌드(VIEWONLY)에는 키 입력 코드가 아예 없다.</summary>
    internal static class Native
    {
        public static readonly bool IsMac = Environment.OSVersion.Platform == PlatformID.Unix || Environment.OSVersion.Platform == PlatformID.MacOSX;
        /// <summary>SkyHook 키 이벤트 시각과 모드 시계의 차이(맥 입력에서 씀). Mac 클래스가 아니라 여기 둔다: 윈도우에서 키 이벤트마다 Mac 의 키 표 초기화를 건드리지 않게.</summary>
        public static long MacDomainShift;

#if !VIEWONLY
        [StructLayout(LayoutKind.Sequential)]
        private struct MOUSEINPUT { public int dx, dy; public uint mouseData, dwFlags, time; public IntPtr dwExtraInfo; }

        [StructLayout(LayoutKind.Sequential)]
        private struct KEYBDINPUT { public ushort wVk, wScan; public uint dwFlags, time; public IntPtr dwExtraInfo; }

        [StructLayout(LayoutKind.Explicit)]
        private struct InputUnion { [FieldOffset(0)] public MOUSEINPUT mi; [FieldOffset(0)] public KEYBDINPUT ki; }

        [StructLayout(LayoutKind.Sequential)]
        private struct INPUT { public uint type; public InputUnion u; }

        [DllImport("user32.dll", SetLastError = true)]
        private static extern uint SendInput(uint n, INPUT[] inputs, int size);

        [DllImport("user32.dll")]
        private static extern uint MapVirtualKey(uint code, uint mapType);

        [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int vk);
        /// <summary>ESC 가 지금 눌려 있는가(윈도우). 일시정지 메뉴가 뜨는 순간 매크로 키가 메뉴로 새지 않게, 키 보내는 스레드가 누르기 직전에 본다.</summary>
        public static bool EscDown() { if (IsMac) return false; try { return (GetAsyncKeyState(0x1B) & 0x8000) != 0; } catch { return false; } }

        [DllImport("winmm.dll", EntryPoint = "timeBeginPeriod")] private static extern uint WinTimeBeginPeriod(uint ms);
        [DllImport("winmm.dll", EntryPoint = "timeEndPeriod")] private static extern uint WinTimeEndPeriod(uint ms);

        /// <summary>윈도우 타이머 정밀도를 1ms로 올린다. 맥은 원래 정밀해서 할 일이 없다.</summary>
        public static void timeBeginPeriod(uint ms) { if (!IsMac) WinTimeBeginPeriod(ms); }
        public static void timeEndPeriod(uint ms) { if (!IsMac) WinTimeEndPeriod(ms); }

        private static readonly int InputSize = Marshal.SizeOf(typeof(INPUT));

        private static bool IsExtended(ushort vk)
        {
            return (vk >= 0x21 && vk <= 0x28) || vk == 0x2D || vk == 0x2E || vk == 0x6F
                   || vk == 0xA3 || vk == 0xA5 || vk == 0x5B || vk == 0x5C;
        }

        public static void Send(ushort vk, bool up) => Send(vk, up, 0);

        public static void Send(ushort vk, bool up, long targetTick)
        {
            if (IsMac) { Mac.Send(vk, up, targetTick); return; }
            var arr = new INPUT[1];
            arr[0].type = 1;
            arr[0].u.ki.wVk = vk;
            arr[0].u.ki.wScan = (ushort)MapVirtualKey(vk, 0);
            arr[0].u.ki.dwFlags = (up ? 2u : 0u) | (IsExtended(vk) ? 1u : 0u);
            SendInput(1, arr, InputSize);
        }
#endif

        private static readonly Dictionary<string, ushort> Names = new Dictionary<string, ushort>(StringComparer.OrdinalIgnoreCase)
        {
            {"Tab", 0x09}, {"Enter", 0x0D}, {"Caps", 0x14}, {"Space", 0x20}, {"Back", 0x08},
            {"PgUp", 0x21}, {"PgDn", 0x22}, {"End", 0x23}, {"Home", 0x24},
            {"Left", 0x25}, {"Up", 0x26}, {"Right", 0x27}, {"Down", 0x28}, {"Ins", 0x2D}, {"Del", 0x2E},
            {"Num0", 0x60}, {"Num1", 0x61}, {"Num2", 0x62}, {"Num3", 0x63}, {"Num4", 0x64},
            {"Num5", 0x65}, {"Num6", 0x66}, {"Num7", 0x67}, {"Num8", 0x68}, {"Num9", 0x69},
            {"Num*", 0x6A}, {"Num+", 0x6B}, {"Num-", 0x6D}, {"Num.", 0x6E}, {"Num/", 0x6F},
            {"LShift", 0xA0}, {"RShift", 0xA1}, {"LCtrl", 0xA2}, {"RCtrl", 0xA3}, {"LAlt", 0xA4}, {"RAlt", 0xA5},
            {";", 0xBA}, {"=", 0xBB}, {"-", 0xBD}, {".", 0xBE}, {"/", 0xBF}, {"`", 0xC0},
            {"[", 0xDB}, {"\\", 0xDC}, {"]", 0xDD}, {"'", 0xDE},
        };

        private static Dictionary<ushort, string> vkNames;

        /// <summary>가상 키 코드 → 설정에 적는 키 이름(ParseKeys 의 반대). 표에 없는 키는 "vk:코드".</summary>
        public static string KeyName(ushort vk)
        {
            if (vkNames == null)
            {
                var d = new Dictionary<ushort, string>();
                foreach (var kv in Names) if (!d.ContainsKey(kv.Value)) d[kv.Value] = kv.Key;
                vkNames = d;
            }
            if (vkNames.TryGetValue(vk, out var n)) return n;
            if (vk == 0xBC) return "Comma";
            if ((vk >= 0x30 && vk <= 0x39) || (vk >= 0x41 && vk <= 0x5A)) return ((char)vk).ToString();
            if (vk >= 0x70 && vk <= 0x87) return "F" + (vk - 0x6F);
            return "vk:" + vk;
        }

        /// <summary>"Num9,Num/,=,PgDn" 같은 목록을 가상 키 코드로 바꾼다. 쉼표 자체는 "Comma"로 적는다.</summary>
        public static List<ushort> ParseKeys(string text, List<string> bad)
        {
            var res = new List<ushort>();
            if (string.IsNullOrEmpty(text)) return res;
            foreach (var raw in text.Split(','))
            {
                var s = raw.Trim();
                if (s.Length == 0) continue;
                ushort vk;
                if (s.Equals("Comma", StringComparison.OrdinalIgnoreCase)) vk = 0xBC;
                else if (Names.TryGetValue(s, out vk)) { }
                else if (s.Length == 1 && char.IsLetterOrDigit(s[0]) && s[0] < 128) vk = char.ToUpperInvariant(s[0]);
                else if (s.StartsWith("vk:", StringComparison.OrdinalIgnoreCase) && ushort.TryParse(s.Substring(3), out vk)) { }
                else if (s.Length >= 2 && (s[0] == 'F' || s[0] == 'f') && int.TryParse(s.Substring(1), out var fn) && fn >= 1 && fn <= 24) vk = (ushort)(0x6F + fn);
                else { bad?.Add(s); continue; }
                if (!res.Contains(vk)) res.Add(vk);
            }
            return res;
        }
    }

#if !VIEWONLY
    /// <summary>맥용 키 입력. OS 가상 키(CGEventPost)는 같은 프로세스의 SkyHook 이벤트 탭에 잡히지 않아서,
    /// 게임 입력 훅인 SkyHook의 키 이벤트(SkyHookManager.KeyUpdated)를 진짜 키와 같은 형식으로 직접 발생시킨다.
    /// 게임 판정(비동기 입력)과 키뷰어가 모두 이 이벤트를 받는다. 비동기 입력이 꺼져 있으면 게임이 받지 않는다.</summary>
    internal static unsafe class Mac
    {
        // SkyHook.SkyHookEvent와 같은 배치(long, uint, EventType, KeyLabel, ushort)
        [StructLayout(LayoutKind.Sequential)]
        private struct RawEvent { public long TimeSec; public uint TimeSubsecNano; public int Type; public ushort Label; public ushort Key; }

        private static readonly long EpochTicks = new DateTime(1970, 1, 1).Ticks;

        // 윈도우 VK → (SkyHook 키 이름, HID 키 번호)
        private static readonly Dictionary<ushort, KeyValuePair<SkyHook.KeyLabel, ushort>> Keys = BuildKeys();

        private static void Add(Dictionary<ushort, KeyValuePair<SkyHook.KeyLabel, ushort>> d, ushort vk, string label, ushort mac)
        {
            d[vk] = new KeyValuePair<SkyHook.KeyLabel, ushort>((SkyHook.KeyLabel)Enum.Parse(typeof(SkyHook.KeyLabel), label), mac);
        }

        // 키 코드는 USB HID 키보드 사용 번호(Usage Page 0x07). 이 게임의 맥 SkyHook은 키보드 장치를 직접 읽어 이 번호를 준다
        // (지퍼 리소스팩의 맥 키 매핑·게임 키 제한도 같은 번호를 씀).
        private static Dictionary<ushort, KeyValuePair<SkyHook.KeyLabel, ushort>> BuildKeys()
        {
            var d = new Dictionary<ushort, KeyValuePair<SkyHook.KeyLabel, ushort>>();
            for (int i = 0; i < 26; i++) Add(d, (ushort)('A' + i), ((char)('A' + i)).ToString(), (ushort)(0x04 + i));
            for (int i = 1; i <= 9; i++) Add(d, (ushort)('0' + i), "Alpha" + i, (ushort)(0x1E + i - 1));
            Add(d, '0', "Alpha0", 0x27);
            for (int i = 1; i <= 9; i++) Add(d, (ushort)(0x60 + i), "Keypad" + i, (ushort)(0x59 + i - 1));
            Add(d, 0x60, "Keypad0", 0x62);
            Add(d, 0x6F, "KeypadSlash", 0x54); Add(d, 0x6A, "KeypadAsterisk", 0x55); Add(d, 0x6D, "KeypadMinus", 0x56);
            Add(d, 0x6B, "KeypadPlus", 0x57); Add(d, 0x6E, "KeypadDot", 0x63);
            for (int i = 0; i < 12; i++) Add(d, (ushort)(0x70 + i), "F" + (i + 1), (ushort)(0x3A + i));
            for (int i = 12; i < 24; i++) Add(d, (ushort)(0x70 + i), "F" + (i + 1), (ushort)(0x68 + i - 12));
            Add(d, 0x0D, "Enter", 0x28); Add(d, 0x08, "Backspace", 0x2A); Add(d, 0x09, "Tab", 0x2B); Add(d, 0x20, "Space", 0x2C);
            Add(d, 0x14, "CapsLock", 0x39);
            Add(d, 0x2D, "Insert", 0x49); Add(d, 0x24, "Home", 0x4A); Add(d, 0x21, "PageUp", 0x4B);
            Add(d, 0x2E, "Delete", 0x4C); Add(d, 0x23, "End", 0x4D); Add(d, 0x22, "PageDown", 0x4E);
            Add(d, 0x27, "ArrowRight", 0x4F); Add(d, 0x25, "ArrowLeft", 0x50); Add(d, 0x28, "ArrowDown", 0x51); Add(d, 0x26, "ArrowUp", 0x52);
            Add(d, 0xA2, "LControl", 0xE0); Add(d, 0xA0, "LShift", 0xE1); Add(d, 0xA4, "LAlt", 0xE2);
            Add(d, 0xA3, "RControl", 0xE4); Add(d, 0xA1, "RShift", 0xE5); Add(d, 0xA5, "RAlt", 0xE6);
            Add(d, 0xBD, "Minus", 0x2D); Add(d, 0xBB, "Equal", 0x2E); Add(d, 0xDB, "LeftBrace", 0x2F); Add(d, 0xDD, "RightBrace", 0x30);
            Add(d, 0xDC, "BackSlash", 0x31); Add(d, 0xBA, "Semicolon", 0x33); Add(d, 0xDE, "Apostrophe", 0x34); Add(d, 0xC0, "Grave", 0x35);
            Add(d, 0xBC, "Comma", 0x36); Add(d, 0xBE, "Dot", 0x37); Add(d, 0xBF, "Slash", 0x38);
            return d;
        }

        /// <summary>맥에서 보낼 수 있는 키인지.</summary>
        public static bool Supports(ushort vk) => (resolved ?? Keys).ContainsKey(vk);


        /// <summary>이벤트를 만들기만 해서 값이 제대로 읽히는지 적는다(발생시키지 않음).</summary>
        public static string SelfCheck()
        {
            var ev = Make(0x22, false, 0, out _);   // PgDn
            return $"{ev.Label}({ev.Key}) {ev.Type}, 시각차 {(ev.GetTimeInTicks() - Clock.Now) / 10000.0:0.0}ms";
        }

        // 실제 키 번호는 SkyHook 네이티브에 물어본다(키 이름 → 그 플랫폼의 키 번호). 못 물어보면 위 HID 표를 쓴다.
        private static Dictionary<ushort, KeyValuePair<SkyHook.KeyLabel, ushort>> resolved;
        public static string Resolve()
        {
            var r = new Dictionary<ushort, KeyValuePair<SkyHook.KeyLabel, ushort>>();
            var diff = new List<string>();
            foreach (var kv in Keys)
            {
                ushort code = kv.Value.Value;
                try
                {
                    ushort n = SkyHook.SkyHookKeyMapper.KeyLabelToNativeKeyCode(kv.Value.Key);
                    if (n != ushort.MaxValue && n != code) { diff.Add($"{kv.Value.Key} {code}->{n}"); code = n; }
                }
                catch (Exception e) { return "네이티브 키 번호 조회 실패: " + e.GetType().Name; }
                r[kv.Key] = new KeyValuePair<SkyHook.KeyLabel, ushort>(kv.Value.Key, code);
            }
            resolved = r;
            return diff.Count == 0 ? "키 번호 표 일치" : "네이티브 키 번호로 바꿈: " + string.Join(", ", diff);
        }

        private static SkyHook.SkyHookEvent Make(ushort vk, bool up, long targetTick, out bool ok)
        {
            ok = (resolved ?? Keys).TryGetValue(vk, out var k);
            long now = Clock.Now;
            long ts = (targetTick > 0 && targetTick < now ? targetTick : now) + Native.MacDomainShift;
            long ticks = ts - EpochTicks;
            var raw = new RawEvent
            {
                TimeSec = ticks / 10000000,
                TimeSubsecNano = (uint)(ticks % 10000000 * 100),
                Type = up ? 1 : 0,
                Label = (ushort)k.Key,
                Key = k.Value,
            };
            return *(SkyHook.SkyHookEvent*)&raw;
        }

        public static void Send(ushort vk, bool up, long targetTick = 0)
        {
            var ev = Make(vk, up, targetTick, out bool ok);
            if (!ok) return;
            SkyHook.SkyHookManager.KeyUpdated.Invoke(ev);
        }
    }
#endif

    /// <summary>게임이 쓰는 DateTime.Now 눈금에 맞춘 고해상도 시계(100ns 단위).</summary>
    internal static class Clock
    {
        private static long baseTicks, baseSw;
        private static readonly double K = 1e7 / Stopwatch.Frequency;

        public static void Calibrate()
        {
            long local = TimeZoneInfo.Local.GetUtcOffset(DateTime.UtcNow).Ticks;
            long t0 = DateTime.UtcNow.Ticks, t;
            var guard = Stopwatch.StartNew();
            while ((t = DateTime.UtcNow.Ticks) == t0 && guard.ElapsedMilliseconds < 40) { }
            baseSw = Stopwatch.GetTimestamp();
            baseTicks = t + local;
        }

        public static long Now => baseTicks + (long)((Stopwatch.GetTimestamp() - baseSw) * K);
    }
}
