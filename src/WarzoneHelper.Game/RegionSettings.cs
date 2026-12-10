using System.IO;
using System.Reflection;
using GameHelper.Core.Util;

namespace WarzoneHelper.Game
{
    /// <summary>
    /// Writes edited screen regions back into settings.jsonc without touching the rest of the file:
    /// the settings file is hand-edited and its comments must survive a save from the region editor.
    /// </summary>
    public static class RegionSettings
    {
        private const string Section = nameof(WarzoneConfig.Regions);

        /// <summary>Updates the "Regions" block of the settings file at <paramref name="path"/>.</summary>
        public static void Save(string path, ScreenRegions regions)
        {
            File.WriteAllText(path, Patch(File.ReadAllText(path), regions));
        }

        /// <summary>The settings text with its "Regions" values replaced by <paramref name="regions"/>.</summary>
        public static string Patch(string settingsText, ScreenRegions regions)
        {
            // No "Regions" object yet: add the whole block.
            bool hasSection = JsoncEdit.ReplaceContainer(settingsText, Section, new object()) != null;
            if (!hasSection)
                return JsoncEdit.InsertProperty(settingsText, "", Section, regions)
                    ?? throw new InvalidDataException("The settings file has no JSON object to put \"Regions\" into.");

            // Region by region, so comments between the entries stay too; a region the file
            // doesn't list yet is added to the block.
            string text = settingsText;
            foreach (var p in typeof(ScreenRegions).GetProperties(BindingFlags.Public | BindingFlags.Instance))
            {
                var value = p.GetValue(regions);
                text = JsoncEdit.ReplaceContainer(text, Section + "." + p.Name, value)
                    ?? JsoncEdit.InsertProperty(text, Section, p.Name, value)
                    ?? throw new InvalidDataException("\"Regions\" in the settings file is not an object.");
            }
            return text;
        }
    }
}
