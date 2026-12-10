using System;
using System.Collections.Generic;
using System.IO;
using Newtonsoft.Json;

namespace GameHelper.Core.Util
{
    /// <summary>
    /// Replaces one object/array inside JSONC text and leaves every other character (comments,
    /// spacing, key order) as it was. Serializing the whole document again would drop the comments.
    /// Written here because no .NET JSON library edits a document in place while keeping comments.
    /// </summary>
    public static class JsoncEdit
    {
        /// <summary>
        /// Replaces the object or array at <paramref name="path"/> (Newtonsoft path syntax, e.g.
        /// "Regions" or "Regions.TopBar") with <paramref name="value"/> serialized as indented JSON.
        /// Returns null when the path isn't in the text or doesn't hold an object/array.
        /// </summary>
        public static string ReplaceContainer(string text, string path, object value)
        {
            if (!FindContainer(text, path, out int start, out int end)) return null;
            return text.Substring(0, start) + Serialize(text, start, value) + text.Substring(end + 1);
        }

        /// <summary>
        /// Adds <paramref name="name"/> as the first property of the object at
        /// <paramref name="objectPath"/> ("" for the root). Use when <see cref="ReplaceContainer"/>
        /// returned null because the property is missing. Returns null when that object isn't there.
        /// </summary>
        public static string InsertProperty(string text, string objectPath, string name, object value)
        {
            if (!FindContainer(text, objectPath, out int start, out int end) || text[start] != '{') return null;
            string newline = text.Contains("\r\n") ? "\r\n" : "\n";
            string indent = LineIndent(text, start) + "  ";
            bool empty = text.Substring(start + 1, end - start - 1).Trim().Length == 0;
            string json = JsonConvert.SerializeObject(value, Formatting.Indented)
                .Replace("\r\n", "\n").Replace("\n", newline + indent);
            string property = newline + indent + JsonConvert.ToString(name) + ": " + json
                + (empty ? newline + LineIndent(text, start) : ",");
            return text.Substring(0, start + 1) + property + text.Substring(start + 1);
        }

        /// <summary>Leading whitespace of the line that <paramref name="offset"/> is on.</summary>
        private static string LineIndent(string text, int offset)
        {
            int lineStart = offset == 0 ? 0 : text.LastIndexOfAny(new[] { '\n', '\r' }, offset - 1) + 1;
            int indentEnd = lineStart;
            while (indentEnd < offset && (text[indentEnd] == ' ' || text[indentEnd] == '\t')) indentEnd++;
            return text.Substring(lineStart, indentEnd - lineStart);
        }

        /// <summary>Indented JSON for <paramref name="value"/>, with the following lines indented like
        /// the line the value starts on and the document's own line endings.</summary>
        private static string Serialize(string text, int start, object value)
        {
            string indent = LineIndent(text, start);
            string newline = text.Contains("\r\n") ? "\r\n" : "\n";
            return JsonConvert.SerializeObject(value, Formatting.Indented)
                .Replace("\r\n", "\n").Replace("\n", newline + indent);
        }

        /// <summary>Character offsets of the opening and closing bracket of the container at <paramref name="path"/>.</summary>
        private static bool FindContainer(string text, string path, out int start, out int end)
        {
            start = end = -1;
            var lineStarts = LineStarts(text);
            using (var reader = new JsonTextReader(new StringReader(text)) { DateParseHandling = DateParseHandling.None })
            {
                while (reader.Read())
                {
                    bool opens = reader.TokenType == JsonToken.StartObject || reader.TokenType == JsonToken.StartArray;
                    if (!opens || reader.Path != path) continue;
                    start = Offset(lineStarts, reader);
                    reader.Skip();
                    end = Offset(lineStarts, reader);
                    // The reader counts lines and columns; make sure they map to the brackets before
                    // anything is cut out of the user's file.
                    bool bracketsFound = start >= 0 && end > start && end < text.Length
                        && (text[start] == '{' || text[start] == '[') && (text[end] == '}' || text[end] == ']');
                    if (!bracketsFound)
                        throw new InvalidDataException($"Cannot locate \"{path}\" in the settings text.");
                    return true;
                }
            }
            return false;
        }

        private static int Offset(List<int> lineStarts, JsonTextReader reader) =>
            lineStarts[reader.LineNumber - 1] + reader.LinePosition - 1;

        /// <summary>Offsets where each line starts, with the reader's line rules (\r\n, \n or \r end a line).</summary>
        private static List<int> LineStarts(string text)
        {
            var starts = new List<int> { 0 };
            for (int i = 0; i < text.Length; i++)
            {
                if (text[i] == '\r' && i + 1 < text.Length && text[i + 1] == '\n') i++;
                else if (text[i] != '\n' && text[i] != '\r') continue;
                starts.Add(i + 1);
            }
            return starts;
        }
    }
}
