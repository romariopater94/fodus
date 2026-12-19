using System;
using System.Net.Http;
using System.Text;
using Il2CppCore.UILogic.Bindings;
using Il2CppCore.UILogic.Components;
using Il2CppCore.UILogic.Components.Figma;
using Il2CppInterop.Runtime;
using UnityEngine.UIElements;

namespace JondoFix
{
    /// <summary>
    /// A small informational window, the same shaped WindowFigma the client uses, with the
    /// server's rates and shortcuts. Opened with F9; F10 is the item window and F11 the console.
    /// </summary>
    public static class ServerInfoUi
    {
        private static WindowFigma _open;
        private static readonly HttpClient Http = new HttpClient { Timeout = TimeSpan.FromSeconds(5) };

        /// <summary>The same choice the chat answer gives, sent by a button to the control API.</summary>
        private static void Choose(string source, string destination = "")
        {
            try
            {
                string token = (Environment.GetEnvironmentVariable("JONDO_PLAYER_TOKEN") ??
                                Environment.GetEnvironmentVariable("JONDO_CONTROL_TOKEN") ?? "").Trim();
                string body = "{\"token\":\"" + token + "\",\"origen\":\"" + source + "\",\"destino\":\"" + destination + "\"}";
                _ = Http.PostAsync("http://127.0.0.1:8888/api/draco",
                    new StringContent(body, Encoding.UTF8, "application/json"));
            }
            catch (Exception ex) { MelonLoader.MelonLogger.Warning($"[JondoFix] Dracorruna: {ex.Message}"); }
        }

        private static readonly string[] Lines =
        {
            "SERVIDOR JONDO — INFORMACIÓN",
            "",
            "Experiencia: ×10 de lunes a jueves",
            "Experiencia: ×100 viernes, sábado y domingo (hora Colombia)",
            "Kamas de combate: ×100",
            "PA / PM: 12 / 7",
            "Kamas iniciales: 50.000.000",
            "Zaaps: todos abiertos desde el inicio",
            "Drop de zona: 20% pieza de set, 1% Dofus (1 por jugador)",
            "Moneda: SLMV (moneda dracónica)",
            "Jyfus equipado: +200% XP adicional",
            "",
            "Atajos: .zaap · .dung · .contrato · .hielo",
            "Héroes: Ctrl+Tab · Item admin: F10 · Consola: F11",
        };

        public static void Tick()
        {
            try
            {
                var keyboard = UnityEngine.InputSystem.Keyboard.current;
                if (keyboard != null && keyboard.f9Key.wasPressedThisFrame)
                {
                    if (_open != null && _open.panel != null) Close(); else Show();
                }
            }
            catch (Exception ex)
            {
                MelonLoader.MelonLogger.Warning($"[JondoFix] Server info: {ex.Message}");
            }
        }

        private static VisualElement FindLayer()
        {
            VisualElement top = null;
            float best = float.MinValue;
            var documents = UnityEngine.Object.FindObjectsOfType(Il2CppType.Of<UIDocument>());
            for (int i = 0; i < documents.Length; i++)
            {
                var document = documents[i]?.TryCast<UIDocument>();
                if (document == null) continue;
                var root = document.rootVisualElement;
                if (root != null && document.sortingOrder >= best)
                {
                    top = root;
                    best = document.sortingOrder;
                }
            }
            return top;
        }

        public static void Show()
        {
            Close();
            var layer = FindLayer();
            if (layer == null) return;

            const float width = 620f, height = 560f;
            var window = new WindowFigma(true, "Servidor Jondo", "", true);
            window.showCloseButton = true;
            window.name = "JondoServerInfo";
            window.style.position = new StyleEnum<Position>(Position.Absolute);
            window.style.width = new StyleLength(width);
            window.style.height = new StyleLength(height);
            float layerWidth = layer.resolvedStyle.width, layerHeight = layer.resolvedStyle.height;
            window.style.left = new StyleLength(float.IsNaN(layerWidth) || layerWidth <= 0 ? 300f : Math.Max(0f, (layerWidth - width) / 2f));
            window.style.top = new StyleLength(float.IsNaN(layerHeight) || layerHeight <= 0 ? 160f : Math.Max(0f, (layerHeight - height) / 2f));

            var scroll = new ScrollView(ScrollViewMode.Vertical);
            scroll.style.flexGrow = new StyleFloat(1f);
            scroll.style.paddingLeft = new StyleLength(24f);
            scroll.style.paddingRight = new StyleLength(24f);
            scroll.style.paddingTop = new StyleLength(18f);

            var label = new DofusLabel();
            label.text = string.Join("\n", Lines);
            label.AddToClassList("textLong_largeRegular");
            label.AddToClassList("textColor_white_white100");
            label.style.whiteSpace = new StyleEnum<WhiteSpace>(WhiteSpace.Normal);
            label.style.flexShrink = new StyleFloat(0f);
            scroll.Add(label);
            window.Add(scroll);

            // Element buttons for the Dracorruna on the magus table: one click and the fusion can
            // be confirmed at the bench, with no command and no chat answer.
            var draco = new VisualElement();
            draco.style.flexDirection = new StyleEnum<FlexDirection>(FlexDirection.Row);
            draco.style.justifyContent = new StyleEnum<Justify>(Justify.Center);
            draco.style.flexWrap = new StyleEnum<Wrap>(Wrap.Wrap);
            draco.style.paddingBottom = new StyleLength(6f);
            foreach (var (name, element) in new[]
            {
                ("Fuerza", "fuerza"), ("Inteligencia", "inteligencia"),
                ("Suerte", "suerte"), ("Agilidad", "agilidad"),
            })
            {
                string captured = element;
                draco.Add(new DofusButtonCustom(DelegateSupport.ConvertDelegate<Il2CppSystem.Action>(
                    new Action(() => Choose(captured))), name, AdminItemsUi.NoIcon()));
            }
            window.Add(draco);

            var ivory = new VisualElement();
            ivory.style.flexDirection = new StyleEnum<FlexDirection>(FlexDirection.Row);
            ivory.style.justifyContent = new StyleEnum<Justify>(Justify.Center);
            ivory.style.flexWrap = new StyleEnum<Wrap>(Wrap.Wrap);
            foreach (var (name, from, to) in new[]
            {
                ("T→F", "tierra", "fuego"), ("F→A", "fuego", "agua"),
                ("A→T", "agua", "aire"), ("T→A", "tierra", "aire"),
            })
            {
                string capturedFrom = from, capturedTo = to;
                ivory.Add(new DofusButtonCustom(DelegateSupport.ConvertDelegate<Il2CppSystem.Action>(
                    new Action(() => Choose(capturedFrom, capturedTo))), name, AdminItemsUi.NoIcon()));
            }
            window.Add(ivory);

            var footer = new VisualElement();
            footer.style.flexDirection = new StyleEnum<FlexDirection>(FlexDirection.Row);
            footer.style.justifyContent = new StyleEnum<Justify>(Justify.Center);
            footer.style.paddingBottom = new StyleLength(18f);
            footer.Add(new DofusButtonCustom(
                DelegateSupport.ConvertDelegate<Il2CppSystem.Action>(new Action(Close)),
                "Cerrar", AdminItemsUi.NoIcon()));
            window.Add(footer);

            layer.Add(window);
            window.BringToFront();
            var headerClose = window.header?.rightButton;
            if (headerClose != null)
                headerClose.add_Clicked(DelegateSupport.ConvertDelegate<Il2CppSystem.Action>(new Action(Close)));
            _open = window;
        }

        public static void Close()
        {
            if (_open == null) return;
            try { _open.RemoveFromHierarchy(); } catch (Exception) { }
            _open = null;
        }
    }
}
