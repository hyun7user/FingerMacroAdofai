using System;
using HarmonyLib;
using UnityEngine;
using UnityModManagerNet;

namespace FingerLab
{
    // 지퍼 리소스팩 키뷰어의 맥용 키 매퍼는 키 번호를 옛 맥(Carbon) 번호로 보고 몇 개를 다른 키로 바꾼다.
    // 그런데 이 게임의 SkyHook은 맥에서 USB HID 번호를 준다. 그래서 Tab(43)→',', 1(30)→']', Space(44)→'/'처럼
    // 엉뚱한 키로 잡혀 키뷰어에 안 뜬다. 그 번호 바꾸기를 끄면 키 이름(KeyLabel)으로 제대로 찾는다.
    internal static class JipperFix
    {
        private static bool done;

        public static void TryApply(UnityModManager.ModEntry mod)
        {
            if (done || !Native.IsMac) return;
            var t = AccessTools.TypeByName("JipperResourcePack.KeyViewerContents.KeyMapper.KeyCodeMapperMac");
            if (t == null) return; // 지퍼가 아직 안 올라왔거나 없음
            done = true;
            try
            {
                var m = AccessTools.Method(t, "TryGetCustomKeyCode");
                new Harmony("FingerMacro.JipperFix").Patch(m, prefix: new HarmonyMethod(typeof(JipperFix), nameof(Prefix)));
                mod.Logger.Log("지퍼 키뷰어 맥 키 번호 보정 적용");
            }
            catch (Exception e) { mod.Logger.Log("지퍼 키뷰어 보정 실패: " + e.Message); }
        }

        private static bool Prefix(ref KeyCode key, ref bool __result)
        {
            key = KeyCode.None;
            __result = false;
            return false;
        }
    }
}
