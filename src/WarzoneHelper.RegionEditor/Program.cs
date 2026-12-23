using System;
using GameHelper.RegionEditor;
using WarzoneHelper.Game;

namespace WarzoneHelper.RegionEditor
{
    /// <summary>The region editor for Warzone's screen regions.</summary>
    internal static class Program
    {
        [STAThread]
        private static int Main() => RegionEditorApp.Run(new WarzoneProfile());
    }
}
