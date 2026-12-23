using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Newtonsoft.Json.Linq;

namespace GameHelper.Core.Config
{
    /// <summary>Names the settings.jsonc section a derived config's own settings live in
    /// (e.g. "warzone"). Core's settings always live under "core".</summary>
    [AttributeUsage(AttributeTargets.Class, Inherited = false)]
    public sealed class SettingsSectionAttribute : Attribute
    {
        public string Name { get; }
        public SettingsSectionAttribute(string name) { Name = name; }
    }

    /// <summary>
    /// Maps a config class's flat properties to the nested settings.jsonc layout:
    /// <code>{ "core": { "network": { "NetworkPollMs": 1000, ... }, ... }, "warzone": { "sound": { ... } } }</code>
    /// The first level says where a setting comes from (core or the game profile); below it the
    /// settings are grouped by feature. Each class in the config hierarchy declares its groups in a
    /// static <c>SettingsGroups</c> field (group path → property names; a path may contain dots for
    /// deeper nesting). Properties not listed sit directly in their section.
    /// The code keeps using the flat properties; only the file is nested.
    /// </summary>
    public sealed class SettingsLayout
    {
        public const string CoreSection = "core";
        private const string GroupsField = "SettingsGroups";

        private readonly Dictionary<string, string[]> _paths = new Dictionary<string, string[]>(StringComparer.Ordinal);
        private readonly HashSet<string> _sections = new HashSet<string>(StringComparer.Ordinal);

        private static readonly Dictionary<Type, SettingsLayout> Cache = new Dictionary<Type, SettingsLayout>();

        public static SettingsLayout For(Type configType)
        {
            lock (Cache)
            {
                if (!Cache.TryGetValue(configType, out var layout))
                    Cache[configType] = layout = new SettingsLayout(configType);
                return layout;
            }
        }

        private SettingsLayout(Type configType)
        {
            for (var t = configType; t != null && typeof(HelperConfig).IsAssignableFrom(t); t = t.BaseType)
            {
                var section = t == typeof(HelperConfig)
                    ? CoreSection
                    : t.GetCustomAttribute<SettingsSectionAttribute>()?.Name ?? t.Name.Replace("Config", "").ToLowerInvariant();
                _sections.Add(section);

                var groups = t.GetField(GroupsField, BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly)
                    ?.GetValue(null) as IDictionary<string, string[]>;
                var groupOf = new Dictionary<string, string>(StringComparer.Ordinal);
                if (groups != null)
                    foreach (var g in groups)
                        foreach (var name in g.Value) groupOf[name] = g.Key;

                foreach (var p in t.GetProperties(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly))
                {
                    if (!p.CanRead || !p.CanWrite || p.GetCustomAttribute<Newtonsoft.Json.JsonIgnoreAttribute>() != null) continue;
                    var path = new List<string> { section };
                    if (groupOf.TryGetValue(p.Name, out var group)) path.AddRange(group.Split('.'));
                    path.Add(p.Name);
                    _paths[p.Name] = path.ToArray();
                }
            }
        }

        /// <summary>Dotted path of a property in the file, e.g. "warzone.screen.Regions".</summary>
        public string PathOf(string propertyName) =>
            _paths.TryGetValue(propertyName, out var p) ? string.Join(".", p) : propertyName;

        /// <summary>Whether <paramref name="root"/> uses the nested layout (has a "core" or game section).</summary>
        public bool IsNested(JObject root) => root.Properties().Any(p => _sections.Contains(p.Name) && p.Value is JObject);

        /// <summary>Nested file object → flat object the config class deserializes from. Keys that are
        /// not in the layout are ignored; a flat (pre-nesting) file is returned unchanged.</summary>
        public JObject Flatten(JObject root)
        {
            if (!IsNested(root)) return root;
            var flat = new JObject();
            foreach (var kv in _paths)
            {
                JToken node = root;
                foreach (var seg in kv.Value)
                {
                    node = (node as JObject)?[seg];
                    if (node == null) break;
                }
                if (node != null) flat[kv.Key] = node.DeepClone();
            }
            return flat;
        }

        /// <summary>Flat serialized config → nested file object.</summary>
        public JObject Nest(JObject flat)
        {
            var root = new JObject();
            // Sections in a stable order: core first, then the game's.
            root[CoreSection] = new JObject();
            foreach (var prop in flat.Properties())
            {
                if (!_paths.TryGetValue(prop.Name, out var path)) { root[prop.Name] = prop.Value.DeepClone(); continue; }
                var node = root;
                for (int i = 0; i < path.Length - 1; i++)
                {
                    if (!(node[path[i]] is JObject child)) node[path[i]] = child = new JObject();
                    node = child;
                }
                node[path[path.Length - 1]] = prop.Value.DeepClone();
            }
            return root;
        }
    }
}
