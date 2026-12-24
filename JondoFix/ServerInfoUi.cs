using System;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using Il2CppCore.UILogic.Bindings;
using Il2CppCore.UILogic.Components;
using Il2CppCore.UILogic.Components.Figma;
using Il2CppInterop.Runtime;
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
