using System;
using System.Collections.Generic;
using System.Net.WebSockets;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using GameHelper.Core.Config;
using GameHelper.Core.Events;
using GameHelper.Core.Monitors;
using Newtonsoft.Json;

namespace WarzoneHelper.Game
{
    /// <summary>
    /// Shows a notification in the Orbolay overlay when one of the configured events arrives
    /// (<see cref="WarzoneConfig.OrbolayNotifications"/>: event name → text; empty disables it).
    /// Orbolay accepts the same "MESSAGE_NOTIFICATION" command its Discord plugin sends, over its local
    /// websocket. Each notification opens a short-lived connection, sends it and closes, so the helper
    /// never stays attached as an Orbolay client.
    /// </summary>
    public sealed class OrbolayNotifier : IMonitor
    {
        public string Name => "orbolay_notify";

        private static readonly Regex Placeholder = new Regex(@"\{(\w+)\}");
        private readonly WarzoneConfig _cfg;
        private readonly EventBus _bus;
        private readonly ConfigWatcher _configWatcher;
        private bool _started;

        public OrbolayNotifier(WarzoneConfig cfg, EventBus bus, ConfigWatcher configWatcher)
        {
            _cfg = cfg;
            _bus = bus;
            _configWatcher = configWatcher;
        }

        public void Start()
        {
            if (_started) return;
            _started = true;
            _bus.OnEvent += OnEvent;
            if (_configWatcher != null) _configWatcher.Changed += OnConfigChanged;
        }

        public void Stop()
        {
            if (!_started) return;
            _started = false;
            _bus.OnEvent -= OnEvent;
            if (_configWatcher != null) _configWatcher.Changed -= OnConfigChanged;
        }

        /// <summary>Applies the Orbolay settings of a reloaded settings file.</summary>
        private void OnConfigChanged(HelperConfig changed)
        {
            if (!(changed is WarzoneConfig fresh)) return;
            _cfg.OrbolayNotifications = fresh.OrbolayNotifications;
            _cfg.OrbolayTitle = fresh.OrbolayTitle;
            _cfg.OrbolayIcon = fresh.OrbolayIcon;
            _cfg.OrbolayPort = fresh.OrbolayPort;
            _bus.Log("[orbolay] Reloaded notification settings from settings.jsonc.");
        }

        public void Dispose() => Stop();

        private void OnEvent(HelperEvent evt)
        {
            var map = _cfg.OrbolayNotifications;
            if (evt?.Name == null || map == null) return;
            if (!map.TryGetValue(evt.Name, out var template) || string.IsNullOrWhiteSpace(template)) return;
            // {field} is replaced with the event's data field of that name (left as-is when missing).
            var body = Placeholder.Replace(template, m =>
                evt.Data != null && evt.Data.TryGetValue(m.Groups[1].Value, out var v) && v != null ? v.ToString() : m.Value);
            ThreadPool.QueueUserWorkItem(_ => Send(_cfg.OrbolayTitle, body));
        }

        /// <summary>Sends one notification to Orbolay. Public so it can be triggered by hand for testing.</summary>
        public void Send(string title, string body)
        {
            var json = JsonConvert.SerializeObject(new
            {
                cmd = "MESSAGE_NOTIFICATION",
                message = new { title = title ?? "", body = body ?? "", icon = _cfg.OrbolayIcon ?? "" },
            });
            try
            {
                using (var cts = new CancellationTokenSource(3000))
                using (var ws = new ClientWebSocket())
                {
                    ws.ConnectAsync(new Uri($"ws://127.0.0.1:{_cfg.OrbolayPort}"), cts.Token).Wait();
                    var bytes = Encoding.UTF8.GetBytes(json);
                    ws.SendAsync(new ArraySegment<byte>(bytes), WebSocketMessageType.Text, true, cts.Token).Wait();
                    // Orbolay reads incoming messages every 10 ms; give it time before hanging up.
                    Thread.Sleep(200);
                    // Orbolay drops the socket without answering the close handshake, so a failed close is expected.
                    try { ws.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "", cts.Token).Wait(500); } catch { }
                }
                _bus.Log($"[orbolay] Notified: {body}");
            }
            catch (Exception ex)
            {
                var inner = ex is AggregateException ae ? ae.Flatten().InnerException ?? ex : ex;
                _bus.Log($"[orbolay] Notification not sent (Orbolay not running?): {inner.Message}");
            }
        }
    }
}
