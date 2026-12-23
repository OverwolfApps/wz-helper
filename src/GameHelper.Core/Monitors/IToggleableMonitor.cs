namespace GameHelper.Core.Monitors
{
    /// <summary>A monitor the user can switch on and off at runtime. A host UI (the tray menu) shows
    /// one checkbox per such monitor without knowing which game it belongs to.</summary>
    public interface IToggleableMonitor : IMonitor
    {
        /// <summary>Label for the menu item, e.g. "Sound cues".</summary>
        string DisplayName { get; }

        bool Enabled { get; }

        /// <param name="source">Who switched it ("tray", "hotkey", ...), for the log and events.</param>
        void SetEnabled(bool enabled, string source);
    }
}
