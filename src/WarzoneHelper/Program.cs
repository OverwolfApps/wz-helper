using System;
using GameHelper.Host;
using WarzoneHelper.Game;

namespace WarzoneHelper
{
    /// <summary>The Warzone helper exe: the generic GameHelper host driven by the Warzone profile.</summary>
    internal static class Program
    {
        [STAThread]
        private static int Main(string[] args) =>
            HostEntry.Run(new WarzoneProfile(), args, new HostOptions
            {
                RegionEditorExe = "WarzoneHelper.RegionEditor.exe",
            });
    }
}
