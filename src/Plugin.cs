using System;
using System.Reflection;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using BepInEx.Unity.IL2CPP;
using HarmonyLib;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;

namespace SpiritValeCursorHalo
{
    /// <summary>
    /// 在滑鼠游標周圍疊一個高對比光環，讓它在滿畫面技能特效裡也找得到。
    ///
    /// **刻意不去動作業系統游標。** 換游標貼圖看起來更直覺，但有三個坑：
    ///   ・Sprite 的貼圖多半不可讀，要放大得先 RenderTexture blit
    ///   ・Windows 硬體游標有尺寸上限，超過就退回軟體游標——而軟體游標**有輸入延遲**。
    ///     為了看清楚游標而讓游標變鈍，本末倒置
    ///   ・遊戲自己會重新套用游標（`SettingsStorage.CalibrateCursor()` 的存在就是證據），
    ///     我們得一直跟它搶
    /// 疊光環則完全不碰游標本體：指標永遠是零延遲的原生游標，我們只負責「讓你找得到它」。
    ///
    /// 而且真正的問題不是「游標太小」，是**對比不夠**——特效一堆亮色在飛，
    /// 把箭頭放大兩倍照樣被淹沒。所以預設是「亮環 ＋ 深色描邊」：
    /// 不管背景是亮是暗、什麼顏色，一定有一邊跟它對比得起來。
    ///
    /// 全程唯讀：只畫自己的 UI，不送封包、不改遊戲數值、不碰遊戲既有的 UI 階層。
    /// </summary>
    [BepInPlugin(GUID, NAME, VERSION)]
    public class Plugin : BasePlugin
    {
        public const string GUID = "local.spiritvale.cursorhalo";
        public const string NAME = "SpiritVale Cursor Halo (游標光環)";
        public const string VERSION = "1.0.0";

        internal static ManualLogSource Logger;

        internal static ConfigEntry<bool> CfgEnabled;
        internal static ConfigEntry<int> CfgDiameter;
        internal static ConfigEntry<int> CfgThickness;
        internal static ConfigEntry<int> CfgOutline;
        internal static ConfigEntry<string> CfgRingColor;
        internal static ConfigEntry<string> CfgOutlineColor;
        internal static ConfigEntry<float> CfgAlpha;
        internal static ConfigEntry<bool> CfgPulse;
        internal static ConfigEntry<float> CfgPulseAmount;
        internal static ConfigEntry<float> CfgPulseSpeed;
        internal static ConfigEntry<bool> CfgHideWhenCursorHidden;

        internal static ConfigEntry<bool> CfgHotkey;
        internal static ConfigEntry<KeyCode> CfgKey;
        internal static ConfigEntry<bool> CfgCtrl;
        internal static ConfigEntry<bool> CfgAlt;
        internal static ConfigEntry<bool> CfgShift;

        public override void Load()
        {
            Logger = base.Log;

            CfgEnabled = Config.Bind("1.外觀", "啟用", true,
                "在游標周圍畫一個高對比光環。熱鍵切換的就是這一項，切換後會寫回設定檔。");
            CfgDiameter = Config.Bind("1.外觀", "光環直徑", 56,
                "螢幕像素。太小看不到、太大會擋視線，48～72 之間通常剛好。");
            CfgThickness = Config.Bind("1.外觀", "亮環粗細", 3,
                "螢幕像素。細一點精準、粗一點顯眼。");
            CfgOutline = Config.Bind("1.外觀", "描邊粗細", 2,
                "亮環外側再包一圈深色。**這是本插件最有效的一項**——" +
                "單一顏色碰到同色系特效就消失，有深色描邊才保證任何背景都看得見。設 0 關閉。");
            CfgRingColor = Config.Bind("1.外觀", "亮環顏色", "#FFD84D",
                "十六進位色碼（可含 # 可不含）。預設是高亮黃，遊戲裡的技能特效較少用這個色相。");
            CfgOutlineColor = Config.Bind("1.外觀", "描邊顏色", "#0A0A0F",
                "十六進位色碼。預設近黑；亮色背景多的話這一圈就是主要辨識來源。");
            CfgAlpha = Config.Bind("1.外觀", "不透明度", 0.9f,
                "0～1。壓低比較不干擾視線，但太低就失去意義。");

            CfgPulse = Config.Bind("2.脈動", "啟用脈動", false,
                "讓光環規律縮放。靜態畫面上更好找，但持續動的東西看久了會煩，所以預設關閉。");
            CfgPulseAmount = Config.Bind("2.脈動", "脈動幅度", 0.12f,
                "縮放比例的振幅。0.12 代表在 88%～112% 之間呼吸。");
            CfgPulseSpeed = Config.Bind("2.脈動", "脈動速度", 2.5f,
                "每秒的弧度。太快會像在閃，反而更難鎖定。");

            CfgHideWhenCursorHidden = Config.Bind("2.脈動", "游標隱藏時一起隱藏", true,
                "遊戲把游標藏起來時（過場等）光環也跟著藏。關掉的話光環會留在畫面上。");

            CfgHotkey = Config.Bind("3.熱鍵", "啟用熱鍵", true,
                "用熱鍵在遊戲中直接開關光環，不必進設定檔也不必重開遊戲。");
            CfgKey = Config.Bind("3.熱鍵", "切換主鍵", KeyCode.C,
                "與下方三個修飾鍵組合。預設 Ctrl+Alt+C。" +
                "（本系列已用掉：Ctrl+Alt+S 裝備染色、Ctrl+Alt+D 資料匯出，別撞號。）");
            CfgCtrl = Config.Bind("3.熱鍵", "需要按住 Ctrl", true, "三個修飾鍵可任意組合。");
            CfgAlt = Config.Bind("3.熱鍵", "需要按住 Alt", true, "同上。");
            CfgShift = Config.Bind("3.熱鍵", "需要按住 Shift", false, "同上。");

            var harmony = new Harmony(GUID);

            // 每幀入口借遊戲現成的 UIManager.LateUpdate。
            // **絕不 AddComponent／ClassInjector 注入自訂 MonoBehaviour**——本專案實測會
            // AccessViolation 直接閃退（全生態系共通紅線）。
            // 用 LateUpdate 而不是 Update 也有理由：要在遊戲把這一幀的 UI 都擺好之後才跟上游標。
            TryPatch(harmony, "每幀更新(UIManager.LateUpdate)",
                () => AccessTools.Method(typeof(UIManager), "LateUpdate"),
                nameof(Patches.UIManagerLateUpdate_Postfix));

            Logger.LogInfo($"{NAME} v{VERSION} 已載入。{Hotkey.Label()} 開關光環。");
        }

        private static void TryPatch(Harmony harmony, string label,
            Func<MethodBase> resolver, string postfix)
        {
            try
            {
                var target = resolver();
                if (target == null)
                {
                    Logger.LogWarning($"[光環] {label} 找不到目標方法，略過（遊戲版本可能已更新）。");
                    return;
                }
                harmony.Patch(target, postfix: new HarmonyMethod(typeof(Patches), postfix));
                Logger.LogInfo($"[光環] {label} 掛載成功。");
            }
            catch (Exception ex)
            {
                Logger.LogWarning($"[光環] {label} 掛載失敗，略過：{ex.Message}");
            }
        }
    }

    internal static class Patches
    {
        public static void UIManagerLateUpdate_Postfix()
        {
            try
            {
                Hotkey.Tick();
                Halo.Tick();
            }
            catch { }   // 每幀路徑：絕不讓例外重複噴 log 拖慢遊戲
        }
    }

    /// <summary>開關熱鍵（預設 Ctrl+Alt+C）。</summary>
    internal static class Hotkey
    {
        internal static string Label()
        {
            try
            {
                var sb = new System.Text.StringBuilder();
                if (Plugin.CfgCtrl.Value) sb.Append("Ctrl+");
                if (Plugin.CfgAlt.Value) sb.Append("Alt+");
                if (Plugin.CfgShift.Value) sb.Append("Shift+");
                sb.Append(Plugin.CfgKey.Value.ToString());
                return sb.ToString();
            }
            catch { return "(熱鍵)"; }
        }

        internal static void Tick()
        {
            if (!Plugin.CfgHotkey.Value) return;
            if (IsTypingInInputField()) return;

            if (Plugin.CfgCtrl.Value &&
                !(Input.GetKey(KeyCode.LeftControl) || Input.GetKey(KeyCode.RightControl))) return;
            if (Plugin.CfgAlt.Value &&
                !(Input.GetKey(KeyCode.LeftAlt) || Input.GetKey(KeyCode.RightAlt))) return;
            if (Plugin.CfgShift.Value &&
                !(Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift))) return;

            if (!Input.GetKeyDown(Plugin.CfgKey.Value)) return;

            bool on = !Plugin.CfgEnabled.Value;
            Plugin.CfgEnabled.Value = on;   // 寫回 cfg，下次開遊戲維持同樣狀態
            Plugin.Logger.LogInfo($"[光環] 已{(on ? "開啟" : "關閉")}。");
        }

        /// <summary>正在打字時不吃熱鍵（聊天輸入、搜尋框）。</summary>
        private static bool IsTypingInInputField()
        {
            try
            {
                var es = EventSystem.current;
                var sel = es != null ? es.currentSelectedGameObject : null;
                return sel != null && sel.GetComponent<TMP_InputField>() != null;
            }
            catch { return false; }
        }
    }
}
