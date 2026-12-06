using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace FingerLab
{
    /// <summary>실제 키보드 입력(SendInput)과 키 이름 표. 보기 전용 빌드(VIEWONLY)에는 키 입력 코드가 아예 없다.</summary>
    internal static class Native
    {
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

        [DllImport("winmm.dll")] public static extern uint timeBeginPeriod(uint ms);
        [DllImport("winmm.dll")] public static extern uint timeEndPeriod(uint ms);

        private static readonly int InputSize = Marshal.SizeOf(typeof(INPUT));

        private static bool IsExtended(ushort vk)
        {
            return (vk >= 0x21 && vk <= 0x28) || vk == 0x2D || vk == 0x2E || vk == 0x6F
                   || vk == 0xA3 || vk == 0xA5 || vk == 0x5B || vk == 0x5C;
        }

        public static void Send(ushort vk, bool up)
        {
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
