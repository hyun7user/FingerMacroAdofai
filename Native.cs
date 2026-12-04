using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace FingerLab
{
    /// <summary>실제 키보드 입력과 키 이름 표. 윈도우는 SendInput, 맥은 CGEventPost로 보낸다.
    /// 키는 어디서나 윈도우 가상 키 코드(VK)로 다루고, 맥에서는 보낼 때만 맥 키 코드로 바꾼다.</summary>
    internal static class Native
    {
        public static readonly bool IsMac = Environment.OSVersion.Platform == PlatformID.Unix || Environment.OSVersion.Platform == PlatformID.MacOSX;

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

        public static void Send(ushort vk, bool up)
        {
            if (IsMac) { Mac.Send(vk, up); return; }
            var arr = new INPUT[1];
            arr[0].type = 1;
            arr[0].u.ki.wVk = vk;
            arr[0].u.ki.wScan = (ushort)MapVirtualKey(vk, 0);
            arr[0].u.ki.dwFlags = (up ? 2u : 0u) | (IsExtended(vk) ? 1u : 0u);
            SendInput(1, arr, InputSize);
        }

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

    /// <summary>맥용 키 입력. 윈도우 VK를 맥 키 코드로 바꿔 HID 단계에 CGEvent로 넣는다.
    /// 게임(을 띄운 앱)에 손쉬운 사용 권한이 있어야 입력이 실제로 들어간다.</summary>
    internal static class Mac
    {
        private const string AppServices = "/System/Library/Frameworks/ApplicationServices.framework/ApplicationServices";
        private const string CoreFoundation = "/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation";

        [DllImport(AppServices)] private static extern IntPtr CGEventCreateKeyboardEvent(IntPtr source, ushort keycode, bool keyDown);
        [DllImport(AppServices)] private static extern void CGEventSetType(IntPtr ev, uint type);
        [DllImport(AppServices)] private static extern void CGEventSetFlags(IntPtr ev, ulong flags);
        [DllImport(AppServices)] private static extern void CGEventPost(uint tap, IntPtr ev);
        [DllImport(AppServices)] private static extern bool AXIsProcessTrusted();
        [DllImport(CoreFoundation)] private static extern void CFRelease(IntPtr cf);

        private const uint kCGHIDEventTap = 0;
        private const uint kCGEventFlagsChanged = 12;

        // 수식 키: 맥 키 코드, 눌린 동안 켜지는 플래그(장치 무관 비트 | 좌우 구분 비트)
        private static readonly Dictionary<ushort, KeyValuePair<ushort, ulong>> Modifiers = new Dictionary<ushort, KeyValuePair<ushort, ulong>>
        {
            {0xA0, new KeyValuePair<ushort, ulong>(0x38, 0x20000 | 0x02)},   // LShift
            {0xA1, new KeyValuePair<ushort, ulong>(0x3C, 0x20000 | 0x04)},   // RShift
            {0xA2, new KeyValuePair<ushort, ulong>(0x3B, 0x40000 | 0x01)},   // LCtrl
            {0xA3, new KeyValuePair<ushort, ulong>(0x3E, 0x40000 | 0x2000)}, // RCtrl
            {0xA4, new KeyValuePair<ushort, ulong>(0x3A, 0x80000 | 0x20)},   // LAlt → 왼쪽 Option
            {0xA5, new KeyValuePair<ushort, ulong>(0x3D, 0x80000 | 0x40)},   // RAlt → 오른쪽 Option
        };

        private static readonly Dictionary<ushort, ushort> Keys = BuildKeys();
        private static readonly object gate = new object();
        private static ulong heldFlags;
        private static bool warned;

        private static Dictionary<ushort, ushort> BuildKeys()
        {
            var d = new Dictionary<ushort, ushort>();
            // A~Z
            ushort[] letters = { 0x00, 0x0B, 0x08, 0x02, 0x0E, 0x03, 0x05, 0x04, 0x22, 0x26, 0x28, 0x25, 0x2E,
                                 0x2D, 0x1F, 0x23, 0x0C, 0x0F, 0x01, 0x11, 0x20, 0x09, 0x0D, 0x07, 0x10, 0x06 };
            for (int i = 0; i < 26; i++) d[(ushort)('A' + i)] = letters[i];
            // 0~9 (윗줄)
            ushort[] digits = { 0x1D, 0x12, 0x13, 0x14, 0x15, 0x17, 0x16, 0x1A, 0x1C, 0x19 };
            for (int i = 0; i < 10; i++) d[(ushort)('0' + i)] = digits[i];
            // 숫자패드 0~9
            ushort[] pad = { 0x52, 0x53, 0x54, 0x55, 0x56, 0x57, 0x58, 0x59, 0x5B, 0x5C };
            for (int i = 0; i < 10; i++) d[(ushort)(0x60 + i)] = pad[i];
            d[0x6A] = 0x43; d[0x6B] = 0x45; d[0x6D] = 0x4E; d[0x6E] = 0x41; d[0x6F] = 0x4B;   // Num* Num+ Num- Num. Num/
            // F1~F20
            ushort[] fk = { 0x7A, 0x78, 0x63, 0x76, 0x60, 0x61, 0x62, 0x64, 0x65, 0x6D, 0x67, 0x6F,
                            0x69, 0x6B, 0x71, 0x6A, 0x40, 0x4F, 0x50, 0x5A };
            for (int i = 0; i < fk.Length; i++) d[(ushort)(0x70 + i)] = fk[i];
            d[0x09] = 0x30; d[0x0D] = 0x24; d[0x14] = 0x39; d[0x20] = 0x31; d[0x08] = 0x33;   // Tab Enter Caps Space Back
            d[0x21] = 0x74; d[0x22] = 0x79; d[0x23] = 0x77; d[0x24] = 0x73;                   // PgUp PgDn End Home
            d[0x25] = 0x7B; d[0x26] = 0x7E; d[0x27] = 0x7C; d[0x28] = 0x7D;                   // ← ↑ → ↓
            d[0x2D] = 0x72; d[0x2E] = 0x75;                                                     // Ins(Help) Del
            d[0xBA] = 0x29; d[0xBB] = 0x18; d[0xBC] = 0x2B; d[0xBD] = 0x1B; d[0xBE] = 0x2F;   // ; = , - .
            d[0xBF] = 0x2C; d[0xC0] = 0x32; d[0xDB] = 0x21; d[0xDC] = 0x2A; d[0xDD] = 0x1E; d[0xDE] = 0x27; // / ` [ \ ] '
            return d;
        }

        /// <summary>이 프로세스가(정확히는 macOS가 책임자로 보는 앱이) 손쉬운 사용 권한을 가졌는지.</summary>
        public static bool Trusted()
        {
            try { return AXIsProcessTrusted(); } catch { return false; }
        }

        /// <summary>맥에서 보낼 수 있는 키인지.</summary>
        public static bool Supports(ushort vk) => Keys.ContainsKey(vk) || Modifiers.ContainsKey(vk);

        public static void Send(ushort vk, bool up)
        {
            if (!warned)
            {
                warned = true;
                try
                {
                    if (!AXIsProcessTrusted())
                        UnityEngine.Debug.LogWarning("[FingerMacro] 손쉬운 사용 권한이 없어 키 입력이 무시됩니다. 시스템 설정 > 개인정보 보호 및 보안 > 손쉬운 사용에서 게임(또는 게임을 띄운 앱)을 켜 주세요.");
                }
                catch { }
            }

            lock (gate)
            {
                IntPtr ev;
                if (Modifiers.TryGetValue(vk, out var mod))
                {
                    if (up) heldFlags &= ~mod.Value; else heldFlags |= mod.Value;
                    // 같은 쪽 계열(예: 양쪽 Shift)이 하나라도 눌려 있으면 장치 무관 비트를 살려 둔다
                    ulong flags = heldFlags & 0xFFFF;
                    if ((heldFlags & (0x02 | 0x04)) != 0) flags |= 0x20000;
                    if ((heldFlags & (0x01 | 0x2000)) != 0) flags |= 0x40000;
                    if ((heldFlags & (0x20 | 0x40)) != 0) flags |= 0x80000;
                    heldFlags = flags;
                    ev = CGEventCreateKeyboardEvent(IntPtr.Zero, mod.Key, !up);
                    if (ev == IntPtr.Zero) return;
                    CGEventSetType(ev, kCGEventFlagsChanged);
                }
                else
                {
                    if (!Keys.TryGetValue(vk, out var code)) return;
                    ev = CGEventCreateKeyboardEvent(IntPtr.Zero, code, !up);
                    if (ev == IntPtr.Zero) return;
                }
                CGEventSetFlags(ev, heldFlags);
                CGEventPost(kCGHIDEventTap, ev);
                CFRelease(ev);
            }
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
