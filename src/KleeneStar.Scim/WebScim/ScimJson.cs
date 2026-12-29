using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace KleeneStar.Scim.WebScim
{
    /// <summary>
    /// SCIM resources as JSON objects whose attribute names ignore case (RFC 7643, 2.1).
    /// </summary>
    internal static class ScimJson
    {
        /// <summary>
        /// The deepest nesting accepted; a resource needs four levels.
        /// </summary>
        private const int MaxDepth = 32;

        private static readonly JsonNodeOptions _options = new() { PropertyNameCaseInsensitive = true };

        /// <summary>
        /// Creates an object.
        /// </summary>
        /// <param name="properties">Its attributes; those without a value are left out.</param>
        /// <returns>The object.</returns>
        public static JsonObject Object(params (string Name, JsonNode Value)[] properties)
        {
            var result = new JsonObject(_options);

            foreach (var (name, value) in properties)
            {
                if (value is not null)
                {
                    result[name] = value;
                }
            }

            return result;
        }

        /// <summary>
        /// Creates a list.
        /// </summary>
        /// <param name="items">Its elements.</param>
        /// <returns>The list.</returns>
        public static JsonArray List(IEnumerable<JsonNode> items)
        {
            return new JsonArray(_options, [.. items]);
        }

        /// <summary>
        /// Reads the body of a request.
        /// </summary>
        /// <param name="body">The body.</param>
        /// <returns>The object.</returns>
        /// <exception cref="ScimException">The body is no JSON object.</exception>
        public static JsonObject Parse(byte[] body)
        {
            try
            {
                // a byte order mark is no JSON, but some clients send one
                var text = body.AsMemory();

                if (text.Length >= 3 && text.Span[..3].SequenceEqual((ReadOnlySpan<byte>)[0xEF, 0xBB, 0xBF]))
                {
                    text = text[3..];
                }

                using var document = JsonDocument.Parse(text, new JsonDocumentOptions { MaxDepth = MaxDepth });

                if (Convert(document.RootElement) is JsonObject result)
                {
                    return result;
                }
            }
            catch (JsonException)
            {
            }

            throw new ScimException(400, "invalidSyntax", "The body is no JSON object.");
        }

        /// <summary>
        /// Copies an element. An attribute named twice, which the names ignoring case allow, has
        /// its last value.
        /// </summary>
        /// <param name="element">The element.</param>
        /// <returns>The node, or <see langword="null"/> for <c>null</c>.</returns>
        private static JsonNode Convert(JsonElement element)
        {
            switch (element.ValueKind)
            {
                case JsonValueKind.Object:
                    var result = new JsonObject(_options);

                    foreach (var property in element.EnumerateObject())
                    {
                        result[property.Name] = Convert(property.Value);
                    }

                    return result;

                case JsonValueKind.Array:
                    return List(element.EnumerateArray().Select(Convert));

                case JsonValueKind.String:
                    return JsonValue.Create(element.GetString());

                case JsonValueKind.True:
                case JsonValueKind.False:
                    return JsonValue.Create(element.GetBoolean());

                case JsonValueKind.Number:
                    return JsonValue.Create(element.GetDecimal());

                default:
                    return null;
            }
        }

        /// <summary>
        /// Copies a node so that it can stand in another place.
        /// </summary>
        /// <param name="node">The node.</param>
        /// <returns>The copy, or <see langword="null"/>.</returns>
        public static JsonNode Copy(JsonNode node)
        {
            return node?.DeepClone();
        }

        /// <summary>
        /// Reads a text. Numbers and truth values are read as their text, because clients differ
        /// in how they write an employee number.
        /// </summary>
        /// <param name="node">The node.</param>
        /// <returns>The trimmed text, or <see langword="null"/> when there is none.</returns>
        public static string Text(JsonNode node)
        {
            var text = node is JsonValue value
                ? value.GetValueKind() == JsonValueKind.String ? value.GetValue<string>() : value.ToJsonString()
                : null;

            return string.IsNullOrWhiteSpace(text) ? null : text.Trim();
        }

        /// <summary>
        /// Reads a truth value. Microsoft Entra ID writes it as a text by default.
        /// </summary>
        /// <param name="node">The node.</param>
        /// <returns>The value, or <see langword="null"/> when it is none.</returns>
        public static bool? Truth(JsonNode node)
        {
            return bool.TryParse(Text(node), out var value) ? value : null;
        }

        /// <summary>
        /// Returns the elements of an attribute with several values.
        /// </summary>
        /// <param name="node">The attribute.</param>
        /// <returns>The elements; the node itself when it is no list.</returns>
        public static IReadOnlyList<JsonNode> Items(JsonNode node)
        {
            return node switch
            {
                null => [],
                JsonArray array => [.. array.Where(x => x is not null)],
                _ => [node]
            };
        }

        /// <summary>
        /// Returns the value of an element of an attribute with several values.
        /// </summary>
        /// <param name="item">The element: an object with <c>value</c>, or the value itself.</param>
        /// <returns>The text, or <see langword="null"/>.</returns>
        public static string ValueOf(JsonNode item)
        {
            return Text(item is JsonObject x ? x["value"] : item);
        }

        /// <summary>
        /// Returns the element that counts where KleeneStar holds one value only: the primary
        /// one, else the one for work, else the first.
        /// </summary>
        /// <param name="node">The attribute.</param>
        /// <returns>The value, or <see langword="null"/>.</returns>
        public static string Preferred(JsonNode node)
        {
            var items = Items(node).Where(x => ValueOf(x) is not null).ToList();

            return ValueOf
            (
                items.OfType<JsonObject>().FirstOrDefault(x => Truth(x["primary"]) == true)
                ?? items.OfType<JsonObject>().FirstOrDefault(x => string.Equals(Text(x["type"]), "work", StringComparison.OrdinalIgnoreCase))
                ?? items.FirstOrDefault()
            );
        }
    }
}
