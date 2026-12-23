using System.IO;
using System.Reflection;
using GameHelper.Core.Util;

namespace GameHelper.Core.Screen
{
    /// <summary>
    /// Writes edited screen regions back into settings.jsonc without touching the rest of the file:
    /// the settings file is hand-edited and its comments must survive a save from the region editor.
    /// Works for any game's regions object: each public property is one region.
    /// </summary>
    public static class RegionSettings
    {
        public const string DefaultSection = "Regions";

        /// <summary>Updates the <paramref name="section"/> block of the settings file at <paramref name="path"/>.</summary>
        public static void Save(string path, object regions, string section = DefaultSection)
        {
            File.WriteAllText(path, Patch(File.ReadAllText(path), regions, section));
        }

        /// <summary>The settings text with its <paramref name="section"/> values replaced by <paramref name="regions"/>.</summary>
        public static string Patch(string settingsText, object regions, string section = DefaultSection)
        {
            // No regions object yet: add the whole block.
            bool hasSection = JsoncEdit.ReplaceContainer(settingsText, section, new object()) != null;
            int dot = section.LastIndexOf('.');
            string parent = dot < 0 ? "" : section.Substring(0, dot), name = section.Substring(dot + 1);
            if (!hasSection)
                return JsoncEdit.InsertProperty(settingsText, parent, name, regions)
                    ?? throw new InvalidDataException($"The settings file has no JSON object to put \"{section}\" into.");

            // Region by region, so comments between the entries stay too; a region the file
            // doesn't list yet is added to the block.
            string text = settingsText;
            foreach (var p in regions.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance))
            {
                var value = p.GetValue(regions);
                text = JsoncEdit.ReplaceContainer(text, section + "." + p.Name, value)
                    ?? JsoncEdit.InsertProperty(text, section, p.Name, value)
                    ?? throw new InvalidDataException($"\"{section}\" in the settings file is not an object.");
            }
            return text;
        }
    }
}
