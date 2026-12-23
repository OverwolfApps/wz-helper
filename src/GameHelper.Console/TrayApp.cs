using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows.Forms;
using GameHelper.Core;
using GameHelper.Core.Monitors;
using GameHelper.Core.Native;

namespace GameHelper.ConsoleHost
{
    /// <summary>Tray icon with the helper's menu. Runs its own UI thread so the helper's main thread
    /// keeps waiting for the stop signal as before.</summary>
    internal sealed class TrayApp : IDisposable
    {
        private readonly ConsoleRunner.RunnerHost _host;
        private readonly LogBuffer _buffer;
        private readonly string[] _args;
        private readonly Thread _ui;
        private readonly ManualResetEventSlim _ready = new ManualResetEventSlim(false);
        private ApplicationContext _context;
        private Control _invoker;
        private NotifyIcon _icon;
        private LogWindow _console;
        private ToolStripMenuItem _consoleItem;

        public TrayApp(ConsoleRunner.RunnerHost host, LogBuffer buffer, string[] args)
        {
            _host = host;
            _buffer = buffer;
            _args = args;
            _ui = new Thread(RunUi) { IsBackground = true, Name = "tray" };
            _ui.SetApartmentState(ApartmentState.STA);
            _ui.Start();
            _ready.Wait(5000);
        }

        private string Title => $"Game Helper ({_host.Core.Profile.Name})";

        private void RunUi()
        {
            // A tray failure must never take the helper down with it.
            try { RunUiCore(); }
            catch (Exception ex) { _host.Core.Bus.Log($"[tray] UI thread failed: {ex.Message}"); }
            finally { _ready.Set(); }
        }

        private void RunUiCore()
        {
            Application.EnableVisualStyles();
            // Logoff/shutdown: the helper has no console, so the console control handler never fires.
            // Stop gracefully here (sound cues restore Voicemeeter in their own cleanup).
            Microsoft.Win32.SystemEvents.SessionEnding += (s, e) => _host.RequestStop();
            _context = new ApplicationContext();

            _consoleItem = new ToolStripMenuItem("Toggle Console") { CheckOnClick = true };
            _consoleItem.CheckedChanged += (s, e) => ShowConsole(_consoleItem.Checked);
            // One checkbox per monitor the profile lets the user switch (e.g. Warzone's sound cues).
            var toggles = _host.Core.Monitors.OfType<IToggleableMonitor>()
                .Select(m =>
                {
                    var item = new ToolStripMenuItem(m.DisplayName) { CheckOnClick = true, Tag = m };
                    item.Click += (s, e) => m.SetEnabled(item.Checked, "tray");
                    return item;
                }).ToList();

            var menu = new ContextMenuStrip();
            menu.Items.Add(new ToolStripMenuItem(Title) { Enabled = false });
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(_consoleItem);
            foreach (var t in toggles) menu.Items.Add(t);
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("Open settings", null, (s, e) => Open(_host.ConfigPath));
            menu.Items.Add("Open log", null, (s, e) => Open(_host.DiagLogPath));
            var editor = RegionEditorPath();
            if (editor != null) menu.Items.Add("Region editor", null, (s, e) => Open(editor));
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("Restart", null, (s, e) => Restart());
            menu.Items.Add("Exit", null, (s, e) => _host.RequestStop());
            menu.Opening += (s, e) =>
            {
                foreach (var t in toggles) t.Checked = ((IToggleableMonitor)t.Tag).Enabled;
                _consoleItem.Checked = _console != null && _console.Visible;
            };

            _icon = new NotifyIcon
            {
                Icon = LoadIcon(),
                Text = Title.Length > 63 ? Title.Substring(0, 63) : Title,
                ContextMenuStrip = menu,
                Visible = true,
            };
            _icon.DoubleClick += (s, e) => _consoleItem.Checked = !_consoleItem.Checked;

            _invoker = new Control();
            _ = _invoker.Handle; // created on this thread, so Dispose can marshal to it
            _ready.Set();
            Application.Run(_context);
            _icon.Visible = false;
            _icon.Dispose();
        }

        /// <summary>The icon from the TrayIcon setting (.ico, or an .exe/.dll's icon), else our own.</summary>
        private Icon LoadIcon()
        {
            var path = Environment.ExpandEnvironmentVariables(_host.Core.Config.TrayIcon ?? "").Trim().Trim('"');
            if (path.Length > 0)
            {
                try
                {
                    if (File.Exists(path))
                        return path.EndsWith(".ico", StringComparison.OrdinalIgnoreCase)
                            ? new Icon(path, SystemInformation.SmallIconSize)
                            : Icon.ExtractAssociatedIcon(path);
                    _host.Core.Bus.Log($"[tray] TrayIcon not found: {path}");
                }
                catch (Exception ex) { _host.Core.Bus.Log($"[tray] TrayIcon unusable ({path}): {ex.Message}"); }
            }
            try { return Icon.ExtractAssociatedIcon(Application.ExecutablePath) ?? SystemIcons.Application; }
            catch (Exception ex) { _host.Core.Bus.Log($"[tray] own icon unusable: {ex.Message}"); return SystemIcons.Application; }
        }

        private void ShowConsole(bool show)
        {
            if (show)
            {
                if (_console == null || _console.IsDisposed)
                {
                    _console = new LogWindow(Title, _buffer, _icon.Icon);
                    // Closing the window only hides it; the helper keeps running.
                    _console.VisibleChanged += (s, e) => _consoleItem.Checked = _console.Visible;
                }
                _console.Show();
                _console.Activate();
            }
            else _console?.Hide();
        }

        private void Restart()
        {
            // The new instance waits (--wait-instance) until this one has fully stopped and released
            // the single-instance lock, so it can't race the shutdown for ports or the ETW session.
            var args = _args.Where(a => a != ConsoleRunner.WaitInstanceArg).Concat(new[] { ConsoleRunner.WaitInstanceArg });
            Process.Start(new ProcessStartInfo(Application.ExecutablePath, string.Join(" ", args.Select(QuoteArg)))
            {
                UseShellExecute = false,
                WorkingDirectory = AppDomain.CurrentDomain.BaseDirectory,
            });
            _host.RequestStop();
        }

        /// <summary>Quotes one argument for CommandLineToArgvW / the CLR's argument parser.</summary>
        internal static string QuoteArg(string a)
        {
            if (a.Length > 0 && a.IndexOfAny(new[] { ' ', '\t', '"' }) < 0) return a;
            var sb = new System.Text.StringBuilder("\"");
            int slashes = 0;
            foreach (var c in a)
            {
                if (c == '\\') { slashes++; continue; }
                if (c == '"') sb.Append('\\', slashes * 2 + 1).Append('"');
                else sb.Append('\\', slashes).Append(c);
                slashes = 0;
            }
            return sb.Append('\\', slashes * 2).Append('"').ToString();
        }

        private void Open(string path)
        {
            if (string.IsNullOrEmpty(path) || !File.Exists(path)) { Balloon($"Not found: {path}"); return; }
            // The helper usually runs elevated (ETW), and a direct ShellExecute would start the editor
            // elevated too; the desktop shell opens it with the user's normal rights instead.
            try { UnelevatedShell.Open(path); }
            catch (Exception ex) { Balloon(ex.Message); }
        }

        private void Balloon(string text) => _icon.ShowBalloonTip(3000, Title, text, ToolTipIcon.Warning);

        /// <summary>The region editor next to this exe, or in its build folder in the source tree.</summary>
        private static string RegionEditorPath()
        {
            const string name = "GameHelper.RegionEditor.exe";
            var dir = AppDomain.CurrentDomain.BaseDirectory;
            var local = Path.Combine(dir, name);
            if (File.Exists(local)) return local;
            // bin\Release\net48 -> src\GameHelper.RegionEditor\bin\Release\net48
            var tfm = new DirectoryInfo(dir.TrimEnd('\\'));
            var config = tfm.Parent;
            var src = config?.Parent?.Parent?.Parent;
            if (src == null) return null;
            var built = Path.Combine(src.FullName, "GameHelper.RegionEditor", "bin", config.Name, tfm.Name, name);
            return File.Exists(built) ? built : null;
        }

        public void Dispose()
        {
            var ctx = _context;
            if (ctx == null) return;
            try { _invoker?.BeginInvoke((Action)ctx.ExitThread); } catch (InvalidOperationException) { }
            _ui.Join(2000);
        }
    }
}
