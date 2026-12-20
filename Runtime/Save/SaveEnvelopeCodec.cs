using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Text;
using System.Text.RegularExpressions;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace DA2.AdventureFramework
{
    internal static class SaveEnvelopeCodec
    {
        public const int MaxBytes = 4 * 1024 * 1024;
        private const int MaxDepth = 16;
        private static readonly UTF8Encoding Utf8 = new(false, true);

        // JsonTextReader also accepts JavaScript extensions. Limit the input to JSON lexemes.
        private static readonly Regex JsonToken = new(
            @"\G(?:[ \t\r\n]+|(?:true|false|null|-?(?:0|[1-9][0-9]*)(?:\.[0-9]+)?(?:[eE][+-]?[0-9]+)?)(?=[ \t\r\n,\]}]|$)|[{}\[\]:,])");

        public static SaveStatus Read(byte[] bytes, GameId expectedGame, int currentContentVersion,
            out SaveEnvelope envelope, out string diagnostic)
        {
            envelope = null;
            diagnostic = null;
            if (bytes.Length > MaxBytes)
            {
                diagnostic = "SAVE_TOO_LARGE";
                return SaveStatus.Corrupt;
            }

            try
            {
                string json = Utf8.GetString(bytes);
                if (json.Length > 0 && json[0] == '\uFEFF')
                    json = json.Substring(1);
                CheckJsonSyntax(json);
                using var reader = new JsonTextReader(new StringReader(json))
                {
                    MaxDepth = MaxDepth,
                    DateParseHandling = DateParseHandling.None
                };
                var root = JObject.Load(reader, new JsonLoadSettings
                {
                    DuplicatePropertyNameHandling = DuplicatePropertyNameHandling.Error,
                    LineInfoHandling = LineInfoHandling.Ignore
                });
                if (reader.Read())
                    throw new FormatException("Trailing data after envelope.");

                // Protect recognizable foreign and future envelopes before interpreting their payloads.
                var schema = Version(root, "schemaVersion");
                if (schema != SaveEnvelope.CurrentSchema && schema != SaveEnvelope.LegacySchema)
                {
                    diagnostic = "SAVE_SCHEMA_VERSION";
                    return SaveStatus.UnsupportedVersion;
                }

                if (!GameId.TryParse(String(root, "gameId"), out var game))
                    throw new FormatException("Invalid gameId.");
                if (game != expectedGame)
                {
                    diagnostic = "SAVE_WRONG_GAME";
                    return SaveStatus.WrongGame;
                }

                var version = Version(root, "contentVersion");
                if (version > currentContentVersion)
                {
                    diagnostic = "SAVE_CONTENT_VERSION";
                    return SaveStatus.UnsupportedVersion;
                }

                if (!DateTimeOffset.TryParseExact(String(root, "savedAtUtc"),
                        new[] { "yyyy-MM-dd'T'HH:mm:ss'Z'", "yyyy-MM-dd'T'HH:mm:ss.FFFFFFF'Z'",
                            "yyyy-MM-dd'T'HH:mm:sszzz", "yyyy-MM-dd'T'HH:mm:ss.FFFFFFFzzz" },
                        CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var savedAt) ||
                    savedAt.Offset != TimeSpan.Zero)
                    throw new FormatException("Invalid savedAtUtc.");
                if (!SceneId.TryParse(String(root, "sceneId"), out var scene))
                    throw new FormatException("Invalid sceneId.");

                var inventory = Entries(root, "inventory", StringComparer.Ordinal, row =>
                {
                    int quantity = PositiveInt(row, "quantity");
                    if (quantity > 999)
                        throw new FormatException("Inventory quantity exceeds 999.");
                    return quantity;
                });
                var flags = Entries(root, "flags", StringComparer.Ordinal, ReadFlag);
                var objects = Entries(root, "objectStates", StringComparer.OrdinalIgnoreCase,
                    row => new ObjectStateKey(String(row, "state")));
                var progress = new Dictionary<string, string>(StringComparer.Ordinal);
                if (schema == SaveEnvelope.CurrentSchema)
                    progress = Entries(root, "dialogueProgress", StringComparer.Ordinal, row => String(row, "progressId"));
                else if (root.TryGetValue("dialogueProgress", out var dialogue) &&
                    (dialogue is not JArray legacyProgress || legacyProgress.Count != 0))
                    throw new FormatException("dialogueProgress must be empty in schema 1.");

                envelope = new SaveEnvelope(game, (int)version, savedAt, scene, inventory, flags, objects, progress, (int)schema);
                return SaveStatus.Loaded;
            }
            catch (Exception error) when (error is JsonException or FormatException or OverflowException or DecoderFallbackException)
            {
                diagnostic = "SAVE_CORRUPT: " + error.Message;
                return SaveStatus.Corrupt;
            }
        }

        public static SaveStatus Write(SaveEnvelope envelope, out byte[] bytes, out string diagnostic)
        {
            bytes = null;
            diagnostic = null;
            try
            {
                using var buffer = new BoundedBuffer();
                using var text = new StreamWriter(buffer, Utf8, 4096, leaveOpen: true);
                // Explicit tokens keep JSON type names and Unity object metadata out of the save.
                using var writer = new JsonTextWriter(text) { AutoCompleteOnClose = false };
                writer.WriteStartObject();
                Value(writer, "schemaVersion", SaveEnvelope.CurrentSchema);
                Value(writer, "gameId", envelope.GameId.ToString());
                Value(writer, "contentVersion", envelope.ContentVersion);
                Value(writer, "savedAtUtc", envelope.SavedAtUtc.UtcDateTime.ToString("O", CultureInfo.InvariantCulture));
                Value(writer, "sceneId", envelope.SceneId.ToString());
                WriteEntries(writer, "inventory", envelope.Inventory, (w, quantity) => Value(w, "quantity", quantity));
                WriteEntries(writer, "flags", envelope.Flags, (w, value) =>
                {
                    Value(w, "type", value.Type.ToString());
                    Value(w, "value", value.ToSaveValue());
                });
                WriteEntries(writer, "objectStates", envelope.ObjectStates, (w, key) => Value(w, "state", key.ToString()));
                WriteEntries(writer, "dialogueProgress", envelope.DialogueProgress, (w, id) => Value(w, "progressId", id));
                writer.WriteEndObject();
                writer.Flush();
                bytes = buffer.ToArray();
                return SaveStatus.Saved;
            }
            catch (SaveSizeException)
            {
                diagnostic = "SAVE_TOO_LARGE";
                return SaveStatus.WriteFailed;
            }
            catch (EncoderFallbackException)
            {
                diagnostic = "SAVE_INVALID_UTF8";
                return SaveStatus.WriteFailed;
            }
        }

        private static void CheckJsonSyntax(string json)
        {
            char previous = '\0';
            for (int offset = 0; offset < json.Length;)
            {
                if (json[offset] == '"')
                {
                    previous = '"';
                    offset = SkipString(json, offset + 1);
                    continue;
                }

                var match = JsonToken.Match(json, offset);
                if (!match.Success || match.Index != offset)
                    throw new FormatException("Invalid JSON token.");
                char current = json[offset];
                if (current is not (' ' or '\t' or '\r' or '\n'))
                {
                    if ((current is ']' or '}') && previous == ',')
                        throw new FormatException("Trailing comma.");
                    previous = current;
                }
                offset += match.Length;
            }
        }

        private static int SkipString(string json, int offset)
        {
            while (offset < json.Length)
            {
                char current = json[offset++];
                if (current == '"')
                    return offset;
                if (current < ' ')
                    break;
                if (current != '\\')
                    continue;
                if (offset == json.Length)
                    break;

                char escape = json[offset++];
                if (escape == 'u')
                {
                    char code = ReadHexEscape(json, ref offset);
                    if (!char.IsSurrogate(code))
                        continue;
                    if (!char.IsHighSurrogate(code) || offset >= json.Length - 1 ||
                        json[offset] != '\\' || json[offset + 1] != 'u')
                        throw new FormatException("Unpaired Unicode surrogate.");
                    offset += 2;
                    if (!char.IsLowSurrogate(ReadHexEscape(json, ref offset)))
                        throw new FormatException("Unpaired Unicode surrogate.");
                }
                else if ("\"\\/bfnrt".IndexOf(escape) < 0)
                    break;
            }
            throw new FormatException("Invalid JSON string.");
        }

        private static char ReadHexEscape(string json, ref int offset)
        {
            int code = 0;
            for (int digit = 0; digit < 4; digit++)
            {
                if (offset == json.Length || !Uri.IsHexDigit(json[offset]))
                    throw new FormatException("Invalid Unicode escape.");
                code = (code << 4) | Uri.FromHex(json[offset++]);
            }
            return (char)code;
        }

        private static StateValue ReadFlag(JObject row) => String(row, "type") switch
        {
            nameof(StateValueType.Bool) => new StateValue((bool)Require(row, "value", JTokenType.Boolean)),
            nameof(StateValueType.Int32) => new StateValue(Integer(row, "value")),
            nameof(StateValueType.String) => new StateValue((string)Require(row, "value", JTokenType.String)),
            _ => throw new FormatException("Unknown flag type.")
        };

        private static Dictionary<string, T> Entries<T>(JObject root, string field, StringComparer comparer, Func<JObject, T> read)
        {
            var entries = new Dictionary<string, T>(comparer);
            foreach (var entry in (JArray)Require(root, field, JTokenType.Array))
            {
                if (entry is not JObject row || !entries.TryAdd(String(row, "id"), read(row)))
                    throw new FormatException($"Invalid or duplicate entry in {field}.");
            }
            return entries;
        }

        private static JToken Require(JObject source, string field, JTokenType type) =>
            source.TryGetValue(field, out var token) && token.Type == type
                ? token : throw new FormatException($"Expected {type} at {field}.");

        private static string String(JObject source, string field)
        {
            string value = (string)Require(source, field, JTokenType.String);
            return !string.IsNullOrWhiteSpace(value) ? value : throw new FormatException($"Empty {field}.");
        }

        private static int Integer(JObject source, string field) =>
            int.Parse(Require(source, field, JTokenType.Integer).ToString(Formatting.None),
                NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture);

        private static BigInteger Version(JObject source, string field)
        {
            var version = BigInteger.Parse(Require(source, field, JTokenType.Integer).ToString(Formatting.None),
                NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture);
            return version > 0 ? version : throw new FormatException($"Expected positive {field}.");
        }

        private static int PositiveInt(JObject source, string field)
        {
            int value = Integer(source, field);
            return value > 0 ? value : throw new FormatException($"Expected positive {field}.");
        }

        private static void Value(JsonTextWriter writer, string name, object value)
        {
            writer.WritePropertyName(name);
            writer.WriteValue(value);
        }

        private static void WriteEntries<T>(JsonTextWriter writer, string field, Dictionary<string, T> entries,
            Action<JsonTextWriter, T> write)
        {
            writer.WritePropertyName(field);
            writer.WriteStartArray();
            foreach (var entry in entries.OrderBy(item => item.Key, StringComparer.Ordinal))
            {
                writer.WriteStartObject();
                Value(writer, "id", entry.Key);
                write(writer, entry.Value);
                writer.WriteEndObject();
            }
            writer.WriteEndArray();
        }

        private sealed class SaveSizeException : IOException { }

        private sealed class BoundedBuffer : MemoryStream
        {
            public override void Write(byte[] buffer, int offset, int count)
            {
                if (Position + count > MaxBytes)
                    throw new SaveSizeException();
                base.Write(buffer, offset, count);
            }
        }
    }
}
