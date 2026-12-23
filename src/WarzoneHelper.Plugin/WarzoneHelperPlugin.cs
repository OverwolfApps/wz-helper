using System.Runtime.InteropServices;
using GameHelper.Plugin;
using WarzoneHelper.Game;

namespace overwolf.plugins.warzonehelper
{
    /// <summary>The Warzone Overwolf plugin: the generic plugin surface driven by the Warzone profile.</summary>
    [ComVisible(true)]
    public sealed class WarzoneHelperPlugin : GameHelperPluginBase
    {
        // Overwolf instantiates with either an empty ctor or (int hostWindowHandle).
        public WarzoneHelperPlugin() : base(new WarzoneProfile()) { }
        public WarzoneHelperPlugin(int hostWindowHandle) : base(new WarzoneProfile()) { }
    }
}
