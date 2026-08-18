using System;
using UnityEngine;
using UnityEngine.UI;

namespace SpiritValeCursorHalo
{
    /// <summary>
    /// 光環本體：一個自己的 Canvas ＋ 兩個同心圓環 Image。
    ///
    /// **為什麼自建 Canvas 而不掛進遊戲的 UI 階層**：
    ///   ・不會被 object pooling 回收或重用（GearScore 在物品格上吃過這個虧）
    ///   ・不必猜遊戲的圖層順序，`sortingOrder` 直接拉到最高就一定在最上面
    ///   ・**不掛 GraphicRaycaster**，這個 Canvas 在物理上就不可能接收任何點擊——
    ///     比只設 `raycastTarget = false` 更徹底（兩個還是都做了，成本為零）
    ///
    /// **為什麼是兩個圈而不是一個**：單一顏色碰到同色系特效就消失。
    /// 外圈深色、內圈亮色，深色從兩側包住亮環 —— 亮背景靠深色描邊、暗背景靠亮環，
    /// 任何底色都至少有一邊對比得起來。這是本插件真正有效的部分，不是把圈畫大。
    ///
    /// 環形貼圖是**程式產生**的（畫個圓）：不必附帶任何資產檔，
    /// 直徑／粗細也就能在設定檔隨意調整而不是綁死在圖片裡。
    /// </summary>
    internal static class Halo
    {
        private const string RootName = "SpiritValeCursorHalo";

        private static GameObject _canvasGo;
        private static Transform _root;
        private static Image _ring;
        private static Image _outline;
        private static Texture2D _ringTex;
        private static Texture2D _outlineTex;

        // 幾何參數的快取：只有變了才重建貼圖，否則每幀重畫圓是純浪費
        private static int _lastDiameter = -1;
        private static int _lastThickness = -1;
        private static int _lastOutline = -1;

        // 顏色快取：每幀寫 Image.color 會把 Canvas 標記為 dirty，沒變就別碰
        private static string _lastRingColor;
        private static string _lastOutlineColor;
        private static float _lastAlpha = -1f;

        internal static void Tick()
        {
            try
            {
                bool on = Plugin.CfgEnabled.Value;

                if (!on)
                {
                    if (_canvasGo != null && _canvasGo.activeSelf) _canvasGo.SetActive(false);
                    return;
                }

                if (!Ensure()) return;

                // 遊戲把游標藏起來時（過場、鎖定視角）光環跟著藏，否則會有個圈孤零零留在畫面上
                if (Plugin.CfgHideWhenCursorHidden.Value && !Cursor.visible)
                {
                    if (_canvasGo.activeSelf) _canvasGo.SetActive(false);
                    return;
                }

                if (!_canvasGo.activeSelf) _canvasGo.SetActive(true);

                ApplyGeometry();
                ApplyColors();

                // ScreenSpaceOverlay 的 Canvas 座標就是螢幕像素，直接指定位置即可
                Vector3 p = Input.mousePosition;
                p.z = 0f;
                _root.position = p;

                float scale = 1f;
                if (Plugin.CfgPulse.Value)
                {
                    // unscaledTime：暫停或慢動作時光環照樣呼吸，它是輔助不是遊戲內容
                    float amt = Mathf.Clamp(Plugin.CfgPulseAmount.Value, 0f, 0.9f);
                    scale = 1f + Mathf.Sin(Time.unscaledTime * Plugin.CfgPulseSpeed.Value) * amt;
                }
                _root.localScale = new Vector3(scale, scale, 1f);
            }
            catch { }
        }

        /// <summary>建立（或在場景切換後重建）Canvas 與兩個圓環。</summary>
        private static bool Ensure()
        {
            try
            {
                if (_canvasGo != null && _root != null && _ring != null && _outline != null) return true;

                Cleanup();

                _canvasGo = new GameObject(RootName);
                UnityEngine.Object.DontDestroyOnLoad(_canvasGo);

                var canvas = _canvasGo.AddComponent<Canvas>();
                canvas.renderMode = RenderMode.ScreenSpaceOverlay;
                canvas.sortingOrder = 30000;   // 壓在所有遊戲 UI 之上
                // 刻意不加 GraphicRaycaster：沒有它，這個 Canvas 不可能吃到任何輸入

                var rootGo = new GameObject("Root");
                rootGo.transform.SetParent(_canvasGo.transform, false);
                var rootRt = rootGo.AddComponent<RectTransform>();
                rootRt.anchorMin = Vector2.zero;
                rootRt.anchorMax = Vector2.zero;
                rootRt.pivot = new Vector2(0.5f, 0.5f);
                _root = rootGo.transform;

                // 順序即圖層：先建的在後面。描邊在下、亮環在上
                _outline = MakeImage(rootGo.transform, "Outline");
                _ring = MakeImage(rootGo.transform, "Ring");

                _lastDiameter = -1;   // 逼下一輪重建貼圖
                _lastRingColor = null;

                Plugin.Logger.LogInfo("[光環] Canvas 已建立。");
                return true;
            }
            catch (Exception ex)
            {
                Plugin.Logger.LogWarning($"[光環] 建立失敗：{ex.Message}");
                return false;
            }
        }

        private static Image MakeImage(Transform parent, string name)
        {
            var go = new GameObject(name);
            go.transform.SetParent(parent, false);
            var rt = go.AddComponent<RectTransform>();
            rt.anchorMin = new Vector2(0.5f, 0.5f);
            rt.anchorMax = new Vector2(0.5f, 0.5f);
            rt.pivot = new Vector2(0.5f, 0.5f);
            rt.anchoredPosition = Vector2.zero;

            var img = go.AddComponent<Image>();
            img.raycastTarget = false;   // 絕不攔截點擊（GearScore 的教訓）
            return img;
        }

        /// <summary>直徑／粗細改變時重畫貼圖並重設尺寸。沒變就整段跳過。</summary>
        private static void ApplyGeometry()
        {
            int d = Mathf.Clamp(Plugin.CfgDiameter.Value, 8, 512);
            int t = Mathf.Clamp(Plugin.CfgThickness.Value, 1, 64);
            int o = Mathf.Clamp(Plugin.CfgOutline.Value, 0, 32);

            if (d == _lastDiameter && t == _lastThickness && o == _lastOutline) return;

            _lastDiameter = d; _lastThickness = t; _lastOutline = o;

            // 貼圖解析度取直徑的兩倍（上限 256）：縮放時邊緣才不會糊
            int texSize = Mathf.Clamp(Mathf.NextPowerOfTwo(d * 2), 32, 256);

            float rOuter = d * 0.5f;
            float rInner = Mathf.Max(0.5f, rOuter - t);

            // 亮環：外緣貼齊自己的邊界
            SetRing(ref _ringTex, _ring, texSize, d, rInner / rOuter);

            if (o > 0)
            {
                // 描邊：外擴 o，內縮 o —— 深色因此從兩側各露出 o 像素把亮環包住
                float oOuter = rOuter + o;
                float oInner = Mathf.Max(0.5f, rInner - o);
                SetRing(ref _outlineTex, _outline, texSize, Mathf.RoundToInt(oOuter * 2f), oInner / oOuter);
                _outline.enabled = true;
            }
            else
            {
                _outline.enabled = false;
            }
        }

        private static void SetRing(ref Texture2D tex, Image img, int texSize, int sizePx, float innerFrac)
        {
            var old = tex;
            tex = MakeRingTexture(texSize, innerFrac);
            img.sprite = Sprite.Create(tex,
                new Rect(0f, 0f, texSize, texSize), new Vector2(0.5f, 0.5f));
            img.rectTransform.sizeDelta = new Vector2(sizePx, sizePx);
            if (old != null) UnityEngine.Object.Destroy(old);   // 不留舊貼圖，避免調參數時記憶體一路長
        }

        /// <summary>
        /// 畫一個白色圓環（顏色交給 Image.color 上色）。
        /// 邊緣做約一個像素的漸淡，否則縮放後鋸齒很明顯。
        /// </summary>
        private static Texture2D MakeRingTexture(int size, float innerFrac)
        {
            var tex = new Texture2D(size, size, TextureFormat.RGBA32, false);
            tex.filterMode = FilterMode.Bilinear;
            tex.wrapMode = TextureWrapMode.Clamp;

            float half = size * 0.5f;
            float aa = 1.5f / half;                      // 正規化後的一個像素多一點
            float inner = Mathf.Clamp01(innerFrac);
            var white = new Color(1f, 1f, 1f, 1f);
            var clear = new Color(1f, 1f, 1f, 0f);

            for (int y = 0; y < size; y++)
            {
                float dy = (y + 0.5f - half) / half;
                for (int x = 0; x < size; x++)
                {
                    float dx = (x + 0.5f - half) / half;
                    float r = Mathf.Sqrt(dx * dx + dy * dy);

                    float a = Mathf.Min(
                        Mathf.Clamp01((1f - r) / aa),        // 外緣往內淡入
                        Mathf.Clamp01((r - inner) / aa));    // 內緣往外淡入

                    if (a <= 0f) tex.SetPixel(x, y, clear);
                    else { var c = white; c.a = a; tex.SetPixel(x, y, c); }
                }
            }

            tex.Apply(false, false);
            return tex;
        }

        private static void ApplyColors()
        {
            string rc = Plugin.CfgRingColor.Value;
            string oc = Plugin.CfgOutlineColor.Value;
            float a = Mathf.Clamp01(Plugin.CfgAlpha.Value);

            if (rc == _lastRingColor && oc == _lastOutlineColor && Mathf.Approximately(a, _lastAlpha)) return;
            _lastRingColor = rc; _lastOutlineColor = oc; _lastAlpha = a;

            var ring = Parse(rc, new Color(1f, 0.847f, 0.302f));
            var outl = Parse(oc, new Color(0.039f, 0.039f, 0.059f));
            ring.a = a;
            outl.a = a;
            _ring.color = ring;
            _outline.color = outl;
        }

        /// <summary>解析 #RRGGBB／RRGGBB；解析不出來就用預設色，不要因為打錯字就整個不顯示。</summary>
        private static Color Parse(string hex, Color fallback)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(hex)) return fallback;
                hex = hex.Trim();
                if (hex[0] != '#') hex = "#" + hex;
                Color c;
                if (ColorUtility.TryParseHtmlString(hex, out c)) return c;
            }
            catch { }
            return fallback;
        }

        private static void Cleanup()
        {
            try
            {
                if (_canvasGo != null) UnityEngine.Object.Destroy(_canvasGo);
                if (_ringTex != null) UnityEngine.Object.Destroy(_ringTex);
                if (_outlineTex != null) UnityEngine.Object.Destroy(_outlineTex);
            }
            catch { }
            _canvasGo = null; _root = null; _ring = null; _outline = null;
            _ringTex = null; _outlineTex = null;
        }
    }
}
