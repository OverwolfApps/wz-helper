using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows.Forms;
using GameHelper.Core;
using WarzoneHelper.Game;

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
        private ToolStripMenuItem _consoleItem, _soundItem;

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

        private SoundCueMonitor Sounds => _host.Core.Monitors.OfType<SoundCueMonitor>().FirstOrDefault();

        private void RunUi()
        {
            Application.EnableVisualStyles();
            _context = new ApplicationContext();

            _consoleItem = new ToolStripMenuItem("Toggle Console") { CheckOnClick = true };
            _consoleItem.CheckedChanged += (s, e) => ShowConsole(_consoleItem.Checked);
            _soundItem = new ToolStripMenuItem("Sound cues") { CheckOnClick = true };
            _soundItem.Click += (s, e) => Sounds?.SetEnabled(_soundItem.Checked, "tray");

            var menu = new ContextMenuStrip();
            menu.Items.Add(new ToolStripMenuItem(Title) { Enabled = false });
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(_consoleItem);
            menu.Items.Add(_soundItem);
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("Open settings", null, (s, e) => Open(_host.ConfigPath));
            menu.Items.Add("Open settings folder", null, (s, e) => OpenFolder(_host.ConfigPath));
            menu.Items.Add("Open log", null, (s, e) => Open(_host.DiagLogPath));
            menu.Items.Add("Open log folder", null, (s, e) => OpenFolder(_host.DiagLogPath ?? _host.EventLogPath));
            var editor = RegionEditorPath();
            if (editor != null) menu.Items.Add("Region editor", null, (s, e) => Open(editor));
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("Restart", null, (s, e) => Restart());
            menu.Items.Add("Exit", null, (s, e) => _host.RequestStop());
            menu.Opening += (s, e) =>
            {
                var snd = Sounds;
                _soundItem.Visible = snd != null;
                if (snd != null) _soundItem.Checked = snd.Enabled;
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
            return Icon.ExtractAssociatedIcon(Application.ExecutablePath) ?? SystemIcons.Application;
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
            // A new instance starts after this one has stopped and released its ports.
            var exe = Application.ExecutablePath;
            var argList = string.Join(" ", _args.Select(a => "'" + a.Replace("'", "''") + "'"));
            var cmd = $"Start-Sleep -Seconds 3; Start-Process -FilePath '{exe.Replace("'", "''")}'" +
                      (argList.Length > 0 ? $" -ArgumentList {argList}" : "");
            Process.Start(new ProcessStartInfo("powershell.exe", $"-NoProfile -WindowStyle Hidden -Command \"{cmd}\"")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
            });
            _host.RequestStop();
        }

        private void Open(string path)
        {
            if (string.IsNullOrEmpty(path) || !File.Exists(path)) { Balloon($"Not found: {path}"); return; }
            try { Process.Start(new ProcessStartInfo(path) { UseShellExecute = true }); }
            catch (Exception ex) { Balloon(ex.Message); }
        }

        private void OpenFolder(string file)
        {
            var dir = string.IsNullOrEmpty(file) ? null : Path.GetDirectoryName(file);
            if (dir == null || !Directory.Exists(dir)) { Balloon($"Not found: {dir}"); return; }
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{dir}\"") { UseShellExecute = true });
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
