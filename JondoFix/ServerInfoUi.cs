using System;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using Il2CppCore.UILogic.Bindings;
using Il2CppCore.UILogic.Components;
using Il2CppCore.UILogic.Components.Figma;
using Il2CppInterop.Runtime;
using UnityEngine;
using UnityEngine.UIElements;

namespace JondoFix
{
    /// <summary>
    /// Client-shaped windows for the server's welcome line and the Dracorruna element picker.
    /// They open from one-shot flags the server sets; nothing is written in the chat. F9 also
    /// opens the rates window by hand.
    /// </summary>
    public static class ServerInfoUi
    {
        private static readonly HttpClient Http = new HttpClient { Timeout = TimeSpan.FromSeconds(5) };
        private static WindowFigma _info, _draco, _welcome;
        private static TextInput _belideName;
        private static Label _hint;
        private static float _hintUntil;
        private static float _nextPoll;
        private static string _lastDracoKind;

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
                    if (_info != null && _info.panel != null) CloseInfo(); else ShowInfo();
                }
                if (_hint != null && UnityEngine.Time.unscaledTime >= _hintUntil)
                {
                    var old = _hint;
                    _hint = null;
                    AdminItemsUi._toUnity.Enqueue(() => { try { old.RemoveFromHierarchy(); } catch { } });
                }
                if (UnityEngine.Time.unscaledTime >= _nextPoll)
                {
                    _nextPoll = UnityEngine.Time.unscaledTime + 0.5f;
                    _ = PollAsync();
                }
            }
            catch (Exception ex)
            {
                MelonLoader.MelonLogger.Warning($"[JondoFix] Server info: {ex.Message}");
            }
        }

        private static string Token()
            => (Environment.GetEnvironmentVariable("JONDO_PLAYER_TOKEN") ??
                Environment.GetEnvironmentVariable("JONDO_CONTROL_TOKEN") ?? "").Trim();

        private static async Task<string> Post(string route)
        {
            try
            {
                string body = "{\"token\":\"" + Token() + "\"}";
                var response = await Http.PostAsync("http://127.0.0.1:8888/api/" + route,
                    new StringContent(body, Encoding.UTF8, "application/json"));
                return await response.Content.ReadAsStringAsync();
            }
            catch (Exception) { return ""; }
        }

        private static async Task PollAsync()
        {
            string dracoJson = await Post("ui/draco");
            string pending = JsonString(dracoJson, "pendiente");
            if (pending.Length > 0 && (_draco == null || _draco.panel == null))
            {
                _lastDracoKind = pending;
                AdminItemsUi._toUnity.Enqueue(() => ShowDraco(pending));
            }
            else if (pending.Length == 0 && _draco != null && _draco.panel != null)
                AdminItemsUi._toUnity.Enqueue(CloseDraco);

            string welcomeJson = await Post("ui/bienvenida");
            string message = JsonString(welcomeJson, "mensaje");
            if (message.Length > 0)
                AdminItemsUi._toUnity.Enqueue(() => ShowWelcome(message));

            string alquimiaJson = await Post("ui/alquimia");
            string hint = JsonString(alquimiaJson, "mensaje");
            if (hint.Length > 0)
                AdminItemsUi._toUnity.Enqueue(() => ShowCombatHint(hint));
        }

        /// <summary>
        /// The Alchemical Dofus' result of this turn, drawn as a small floating label in the
        /// combat HUD. The server sends it as a one-shot flag, so nothing is written in chat.
        /// </summary>
        public static void ShowCombatHint(string text)
        {
            try
            {
                if (_hint == null)
                {
                    var layer = FindLayer();
                    if (layer == null) return;
                    _hint = new Label();
                    _hint.name = "JondoAlquimiaHint";
                    _hint.style.position = new StyleEnum<Position>(Position.Absolute);
                    _hint.style.top = new StyleLength(70f);
                    _hint.style.left = new StyleLength(0f);
                    _hint.style.right = new StyleLength(0f);
                    _hint.style.unityTextAlign = new StyleEnum<TextAnchor>(TextAnchor.MiddleCenter);
                    _hint.style.fontSize = new StyleLength(22f);
                    _hint.style.color = new StyleColor(new Color(1f, 0.82f, 0.35f, 1f));
                    layer.Add(_hint);
                }
                _hint.text = text;
                _hint.BringToFront();
                _hintUntil = UnityEngine.Time.unscaledTime + 3.5f;
            }
            catch (Exception ex)
            {
                MelonLoader.MelonLogger.Warning($"[JondoFix] Combat hint: {ex.Message}");
            }
        }

        private static string JsonString(string json, string key)
        {
            if (string.IsNullOrEmpty(json)) return "";
            try
            {
                using var document = JsonDocument.Parse(json);
                return document.RootElement.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.String
                    ? value.GetString() ?? "" : "";
            }
            catch (Exception) { return ""; }
        }

        /// <summary>The same choice the chat answer gives, sent by a button to the control API.</summary>
        private static void Choose(string source, string destination = "")
        {
            try
            {
                string body = "{\"token\":\"" + Token() + "\",\"origen\":\"" + source + "\",\"destino\":\"" + destination + "\"}";
                _ = Http.PostAsync("http://127.0.0.1:8888/api/draco",
                    new StringContent(body, Encoding.UTF8, "application/json"));
                CloseDraco();
            }
            catch (Exception ex) { MelonLoader.MelonLogger.Warning($"[JondoFix] Dracorruna: {ex.Message}"); }
        }

        private static async void CreateBelide(string sex)
        {
            try
            {
                string name = _belideName?.text ?? "";
                if (name.Trim().Length == 0) return;
                string body = "{\"token\":\"" + Token() + "\",\"nombre\":\"" + name.Replace("\\", "\\\\").Replace("\"", "\\\"") +
                              "\",\"sexo\":\"" + sex + "\"}";
                var response = await Http.PostAsync("http://127.0.0.1:8888/api/crear-belide",
                    new StringContent(body, Encoding.UTF8, "application/json"));
                string text = await response.Content.ReadAsStringAsync();
                MelonLoader.MelonLogger.Msg("[JondoFix] Crear Belíade: " + text);
                if (response.IsSuccessStatusCode) CloseInfo();
            }
            catch (Exception ex) { MelonLoader.MelonLogger.Warning($"[JondoFix] Crear Belíade: {ex.Message}"); }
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

        private static WindowFigma Build(string name, string title, string text, bool picker, Action onClose)
        {
            var layer = FindLayer();
            if (layer == null) return null;
            const float width = 620f, height = 560f;
            var window = new WindowFigma(true, title, "", true);
            window.showCloseButton = true;
            window.name = name;
            window.style.position = new StyleEnum<Position>(Position.Absolute);
            window.style.width = new StyleLength(width);
            window.style.height = new StyleLength(picker ? 380f : height);
            float layerWidth = layer.resolvedStyle.width, layerHeight = layer.resolvedStyle.height;
            window.style.left = new StyleLength(float.IsNaN(layerWidth) || layerWidth <= 0 ? 300f : Math.Max(0f, (layerWidth - width) / 2f));
            window.style.top = new StyleLength(float.IsNaN(layerHeight) || layerHeight <= 0 ? 160f : Math.Max(0f, (layerHeight - height) / 2f));

            var scroll = new ScrollView(ScrollViewMode.Vertical);
            scroll.style.flexGrow = new StyleFloat(1f);
            scroll.style.paddingLeft = new StyleLength(24f);
            scroll.style.paddingRight = new StyleLength(24f);
            scroll.style.paddingTop = new StyleLength(18f);
            var label = new DofusLabel();
            label.text = text;
            label.AddToClassList("textLong_largeRegular");
            label.AddToClassList("textColor_white_white100");
            label.style.whiteSpace = new StyleEnum<WhiteSpace>(WhiteSpace.Normal);
            label.style.flexShrink = new StyleFloat(0f);
            scroll.Add(label);
            window.Add(scroll);

            if (!picker)
            {
                // The 3.6 creation screen has no Beliade: make one from here instead.
                var creation = new VisualElement();
                creation.style.flexDirection = new StyleEnum<FlexDirection>(FlexDirection.Row);
                creation.style.justifyContent = new StyleEnum<Justify>(Justify.Center);
                creation.style.paddingBottom = new StyleLength(6f);
                _belideName = new TextInput();
                _belideName.placeholderText = "Nombre de la Belíade";
                _belideName.style.width = new StyleLength(220f);
                creation.Add(_belideName);
                creation.Add(new DofusButtonCustom(DelegateSupport.ConvertDelegate<Il2CppSystem.Action>(
                    new Action(() => CreateBelide("0"))), "Crear ♀", AdminItemsUi.NoIcon()));
                creation.Add(new DofusButtonCustom(DelegateSupport.ConvertDelegate<Il2CppSystem.Action>(
                    new Action(() => CreateBelide("1"))), "Crear ♂", AdminItemsUi.NoIcon()));
                window.Add(creation);
            }

            if (picker)
            {
                var row = new VisualElement();
                row.style.flexDirection = new StyleEnum<FlexDirection>(FlexDirection.Row);
                row.style.justifyContent = new StyleEnum<Justify>(Justify.Center);
                row.style.flexWrap = new StyleEnum<Wrap>(Wrap.Wrap);
                row.style.paddingBottom = new StyleLength(6f);
                foreach (var (buttonName, element) in new[]
                {
                    ("Fuerza", "fuerza"), ("Inteligencia", "inteligencia"),
                    ("Suerte", "suerte"), ("Agilidad", "agilidad"),
                })
                {
                    string captured = element;
                    row.Add(new DofusButtonCustom(DelegateSupport.ConvertDelegate<Il2CppSystem.Action>(
                        new Action(() => Choose(captured))), buttonName, AdminItemsUi.NoIcon()));
                }
                window.Add(row);

                var ivory = new VisualElement();
                ivory.style.flexDirection = new StyleEnum<FlexDirection>(FlexDirection.Row);
                ivory.style.justifyContent = new StyleEnum<Justify>(Justify.Center);
                ivory.style.flexWrap = new StyleEnum<Wrap>(Wrap.Wrap);
                foreach (var (buttonName, from, to) in new[]
                {
                    ("T→F", "tierra", "fuego"), ("F→A", "fuego", "agua"),
                    ("A→T", "agua", "aire"), ("T→A", "tierra", "aire"),
                })
                {
                    string capturedFrom = from, capturedTo = to;
                    ivory.Add(new DofusButtonCustom(DelegateSupport.ConvertDelegate<Il2CppSystem.Action>(
                        new Action(() => Choose(capturedFrom, capturedTo))), buttonName, AdminItemsUi.NoIcon()));
                }
                window.Add(ivory);
            }

            var footer = new VisualElement();
            footer.style.flexDirection = new StyleEnum<FlexDirection>(FlexDirection.Row);
            footer.style.justifyContent = new StyleEnum<Justify>(Justify.Center);
            footer.style.paddingBottom = new StyleLength(18f);
            footer.Add(new DofusButtonCustom(DelegateSupport.ConvertDelegate<Il2CppSystem.Action>(
                new Action(onClose)), "Cerrar", AdminItemsUi.NoIcon()));
            window.Add(footer);

            layer.Add(window);
            window.BringToFront();
            var headerClose = window.header?.rightButton;
            if (headerClose != null)
                headerClose.add_Clicked(DelegateSupport.ConvertDelegate<Il2CppSystem.Action>(new Action(onClose)));
            return window;
        }

        public static void ShowInfo()
        {
            CloseInfo();
            _info = Build("JondoServerInfo", "Servidor Jondo", string.Join("\n", Lines), false, CloseInfo);
        }

        public static void ShowDraco(string kind)
        {
            CloseDraco();
            string text = new WindowFigmaText(kind).Value;
            _draco = Build("JondoDracorruna", "Dracorruna", text, true, CloseDraco);
        }

        private readonly struct WindowFigmaText
        {
            public WindowFigmaText(string kind)
                => Value = "Dracorruna " + kind + "\n\nElige el elemento que quieres cambiar " +
                           "(Fuerza, Inteligencia, Suerte o Agilidad)." +
                           "\nPara Marfil elige también el destino con los botones T→F, F→A, A→T o T→A.";
            public string Value { get; }
        }

        public static void ShowWelcome(string message)
        {
            if (_welcome != null && _welcome.panel != null) return;
            _welcome = Build("JondoWelcome", "Bienvenido", message, false, CloseWelcome);
        }

        private static void Remove(WindowFigma window)
        {
            if (window == null) return;
            try { window.RemoveFromHierarchy(); } catch (Exception) { }
        }

        public static void CloseInfo() { Remove(_info); _info = null; }
        public static void CloseDraco() { Remove(_draco); _draco = null; }
        public static void CloseWelcome() { Remove(_welcome); _welcome = null; }
    }
}
