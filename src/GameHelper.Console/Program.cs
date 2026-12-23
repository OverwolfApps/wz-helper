using System;
using System.Linq;
using GameHelper.Core;
using WarzoneHelper.Game;

namespace GameHelper.ConsoleHost
{
    internal static class Program
    {
        /// <summary>Arguments that print to a terminal and exit; they get the caller's console.</summary>
        private static readonly string[] CliModes = { "--tail", "--geo", "--help", "-h", "--write-default-config", "--no-tray" };

        [STAThread]
        private static int Main(string[] args)
        {
            // All logic lives in Core so it can also be hosted by a DLL runner. The game plug-in
            // selects which game we monitor — swap WarzoneProfile for another game's profile here.
            if (args.Any(a => CliModes.Contains(a)))
            {
                ConsoleAttach.ToParent();
                return ConsoleRunner.Run(new WarzoneProfile(), args);
            }

            // Tray mode: keep everything written to stdout/stderr so the console window can show it.
            var buffer = new LogBuffer(5000);
            Console.SetOut(new TeeWriter(Console.Out, buffer));
            Console.SetError(new TeeWriter(Console.Error, buffer));
            return ConsoleRunner.Run(new WarzoneProfile(), args, host => new TrayApp(host, buffer, args));
        }
    }
}
