using System;
using System.Collections.Generic;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace WarzoneHelper.Game
{
    /// <summary>
    /// Reads a string[] setting written either as one string ("a.mp3") or as a list (["a.mp3", "b.mp3"]),
    /// so older settings files keep working. Writes one string when there is a single entry.
    /// </summary>
    public sealed class StringOrListConverter : JsonConverter
    {
        public override bool CanConvert(Type objectType) => objectType == typeof(string[]);

        public override object ReadJson(JsonReader reader, Type objectType, object existingValue, JsonSerializer serializer)
        {
            var token = JToken.Load(reader);
            switch (token.Type)
            {
                case JTokenType.Null: return new string[0];
                case JTokenType.String:
                    var s = (string)token;
                    return string.IsNullOrWhiteSpace(s) ? new string[0] : new[] { s };
                case JTokenType.Array:
                    var list = new List<string>();
                    foreach (var item in token)
                        if (item.Type == JTokenType.String && !string.IsNullOrWhiteSpace((string)item)) list.Add((string)item);
                    return list.ToArray();
                default:
                    throw new JsonSerializationException($"Expected a file name or a list of file names, got {token.Type}.");
            }
        }

        public override void WriteJson(JsonWriter writer, object value, JsonSerializer serializer)
        {
            var arr = value as string[] ?? new string[0];
            if (arr.Length == 1) writer.WriteValue(arr[0]);
            else if (arr.Length == 0) writer.WriteValue("");
            else serializer.Serialize(writer, arr);
        }
    }
}
