using System;
using System.Linq;
using GameHelper.Core;

namespace GameHelper.Host
{
    /// <summary>Options a game's exe passes to <see cref="HostEntry.Run"/>.</summary>
    public sealed class HostOptions
    {
        /// <summary>File name of the game's region editor exe next to the host exe (shown in the tray
        /// menu when present), or null for none.</summary>
        public string RegionEditorExe { get; set; }
    }

    /// <summary>
    /// The whole desktop entry point. A game's exe is just:
    /// <code>[STAThread] static int Main(string[] a) => HostEntry.Run(new MyProfile(), a);</code>
    /// </summary>
    public static class HostEntry
    {
        /// <summary>Arguments that print to a terminal and exit; they get the caller's console.</summary>
        private static readonly string[] CliModes = { "--tail", "--geo", "--help", "-h", "--write-default-config", "--no-tray" };

        /// <summary>Runs the helper for <paramref name="profile"/>: tray mode by default, or one of the
        /// command-line modes. Call from an [STAThread] Main.</summary>
        public static int Run(IGameProfile profile, string[] args, HostOptions options = null)
        {
            if (profile == null) throw new ArgumentNullException(nameof(profile));
            options = options ?? new HostOptions();
            if (args.Any(a => CliModes.Contains(a)))
            {
                ConsoleAttach.ToParent();
                return ConsoleRunner.Run(profile, args);
            }

            // Tray mode: keep everything written to stdout/stderr so the console window can show it.
            var buffer = new LogBuffer(5000);
            Console.SetOut(new TeeWriter(Console.Out, buffer));
            Console.SetError(new TeeWriter(Console.Error, buffer));
            return ConsoleRunner.Run(profile, args, host => new TrayApp(host, buffer, args, options));
        }
    }
}
