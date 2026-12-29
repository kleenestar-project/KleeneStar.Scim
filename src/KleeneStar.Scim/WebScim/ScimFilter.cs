using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace KleeneStar.Scim.WebScim
{
    /// <summary>
    /// A filter of RFC 7644, 3.4.2.2, for example
    /// <c>userName eq "max" and emails[type eq "work" and value co "@example.com"]</c>.
    /// </summary>
    internal abstract class ScimFilter
    {
        /// <summary>
        /// Determines whether a resource, or an element of one, satisfies the filter.
        /// </summary>
        /// <param name="resource">The resource.</param>
        /// <returns><see langword="true"/> when it does.</returns>
        public abstract bool Matches(JsonObject resource);

        /// <summary>
        /// Returns what every match has to equal, so that a list can be narrowed before its
        /// resources are built, and an element be created that matches.
        /// </summary>
        /// <returns>The attributes and their texts; those of alternatives are left out.</returns>
        public virtual IEnumerable<(string Attribute, JsonNode Value)> Equalities()
        {
            return [];
        }

        /// <summary>
        /// Reads a filter.
        /// </summary>
        /// <param name="text">The text.</param>
        /// <returns>The filter, or <see langword="null"/> for a blank text.</returns>
        /// <exception cref="ScimException">The text is no filter.</exception>
        public static ScimFilter Parse(string text)
        {
            if (string.IsNullOrWhiteSpace(text))
            {
                return null;
            }

            var reader = new Reader(text);
            var filter = reader.Or(0);

            reader.End();

            return filter;
        }

        /// <summary>
        /// Reads the filter a path carries in brackets.
        /// </summary>
        /// <param name="text">The path.</param>
        /// <param name="position">The position behind the opening bracket; afterwards the one
        /// behind the closing bracket.</param>
        /// <returns>The filter.</returns>
        /// <exception cref="ScimException">The text is no filter.</exception>
        public static ScimFilter ParseBrackets(string text, ref int position)
        {
            var reader = new Reader(text, position);
            var filter = reader.Or(0);

            position = reader.Close();

            return filter;
        }

        /// <summary>
        /// Refuses a filter.
        /// </summary>
        /// <param name="message">What is wrong with it.</param>
        /// <returns>The exception.</returns>
        private static ScimException Invalid(string message)
        {
            return new ScimException(400, "invalidFilter", message);
        }

        /// <summary>
        /// Returns the values an attribute path leads to.
        /// </summary>
        /// <param name="resource">The resource.</param>
        /// <param name="path">The path, for example <c>name.familyName</c>.</param>
        /// <returns>The values.</returns>
        private static IEnumerable<JsonNode> Values(JsonObject resource, string path)
        {
            var name = ScimSchema.Split(path, out var extension);
            var root = extension is null ? resource : resource[extension] as JsonObject;
            IEnumerable<JsonNode> nodes = root is null ? [] : [root];

            foreach (var part in name.Split('.'))
            {
                nodes = nodes.OfType<JsonObject>().SelectMany(x => ScimJson.Items(x[part]));
            }

            // an attribute with several values stands for the values themselves
            return nodes.Select(x => x is JsonObject item && item.ContainsKey("value") ? item["value"] : x).Where(x => x is not null);
        }

        /// <summary>
        /// Both of two filters, or one of them.
        /// </summary>
        /// <param name="left">The first filter.</param>
        /// <param name="right">The second filter.</param>
        /// <param name="both">Whether both have to match.</param>
        private sealed class Junction(ScimFilter left, ScimFilter right, bool both) : ScimFilter
        {
            /// <summary>
            /// Determines whether a resource satisfies the filter.
            /// </summary>
            /// <param name="resource">The resource.</param>
            /// <returns><see langword="true"/> when it does.</returns>
            public override bool Matches(JsonObject resource)
            {
                return both
                    ? left.Matches(resource) && right.Matches(resource)
                    : left.Matches(resource) || right.Matches(resource);
            }

            /// <summary>
            /// Returns what every match has to equal.
            /// </summary>
            /// <returns>The attributes and their values.</returns>
            public override IEnumerable<(string Attribute, JsonNode Value)> Equalities()
            {
                return both ? left.Equalities().Concat(right.Equalities()) : [];
            }
        }

        /// <summary>
        /// The opposite of a filter.
        /// </summary>
        /// <param name="inner">The filter.</param>
        private sealed class Negation(ScimFilter inner) : ScimFilter
        {
            /// <summary>
            /// Determines whether a resource does not satisfy the inner filter.
            /// </summary>
            /// <param name="resource">The resource.</param>
            /// <returns><see langword="true"/> when it does not.</returns>
            public override bool Matches(JsonObject resource)
            {
                return !inner.Matches(resource);
            }
        }

        /// <summary>
        /// A filter one element of an attribute has to satisfy as a whole.
        /// </summary>
        /// <param name="attribute">The attribute.</param>
        /// <param name="inner">The filter of its elements.</param>
        private sealed class Element(string attribute, ScimFilter inner) : ScimFilter
        {
            /// <summary>
            /// Determines whether an element of the attribute satisfies the filter.
            /// </summary>
            /// <param name="resource">The resource.</param>
            /// <returns><see langword="true"/> when one does.</returns>
            public override bool Matches(JsonObject resource)
            {
                var name = ScimSchema.Split(attribute, out var extension);
                var root = extension is null ? resource : resource[extension] as JsonObject;

                return ScimJson.Items(root?[name]).OfType<JsonObject>().Any(inner.Matches);
            }
        }

        /// <summary>
        /// The comparison of an attribute with a value.
        /// </summary>
        /// <param name="attribute">The attribute path.</param>
        /// <param name="operation">The operator, in lower case.</param>
        /// <param name="value">The value, or <see langword="null"/>.</param>
        private sealed class Comparison(string attribute, string operation, JsonNode value) : ScimFilter
        {
            /// <summary>
            /// Determines whether a value of the attribute compares as asked.
            /// </summary>
            /// <param name="resource">The resource.</param>
            /// <returns><see langword="true"/> when one does.</returns>
            public override bool Matches(JsonObject resource)
            {
                var values = Values(resource, attribute).ToList();

                return operation switch
                {
                    "pr" => values.Exists(x => x is JsonObject || ScimJson.Text(x) is not null),
                    "eq" when value is null => values.Count == 0,
                    "ne" when value is null => values.Count > 0,
                    "ne" => !values.Exists(x => Compare(x) == 0),
                    _ when value is null => false,
                    "eq" => values.Exists(x => Compare(x) == 0),
                    "co" => values.Exists(x => Find(x, (text, part, rule) => text.Contains(part, rule))),
                    "sw" => values.Exists(x => Find(x, (text, part, rule) => text.StartsWith(part, rule))),
                    "ew" => values.Exists(x => Find(x, (text, part, rule) => text.EndsWith(part, rule))),
                    "gt" => values.Exists(x => Compare(x) > 0),
                    "ge" => values.Exists(x => Compare(x) >= 0),
                    "lt" => values.Exists(x => Compare(x) < 0),
                    "le" => values.Exists(x => Compare(x) <= 0),
                    _ => false
                };
            }

            /// <summary>
            /// Returns what every match has to equal.
            /// </summary>
            /// <returns>The attribute and its value, for an equality.</returns>
            public override IEnumerable<(string Attribute, JsonNode Value)> Equalities()
            {
                return operation == "eq" && value is not null ? [(attribute, value)] : [];
            }

            /// <summary>
            /// Gets the rule the texts of the attribute are compared by.
            /// </summary>
            private StringComparison Rule => ScimSchema.IsExact(attribute[(attribute.LastIndexOfAny(['.', ':']) + 1)..])
                ? StringComparison.Ordinal
                : StringComparison.OrdinalIgnoreCase;

            /// <summary>
            /// Compares a value of the attribute with that of the filter.
            /// </summary>
            /// <param name="actual">The value of the attribute.</param>
            /// <returns>Less than, equal to or greater than zero, or <see langword="null"/> when
            /// the two do not compare.</returns>
            private int? Compare(JsonNode actual)
            {
                if (actual is not JsonValue)
                {
                    return null;
                }

                var left = ScimJson.Text(actual);
                var right = ScimJson.Text(value);

                if (left is null || right is null)
                {
                    return left is null && right is null ? 0 : null;
                }

                if (actual.GetValueKind() == JsonValueKind.Number
                    && decimal.TryParse(left, NumberStyles.Float, CultureInfo.InvariantCulture, out var number)
                    && decimal.TryParse(right, NumberStyles.Float, CultureInfo.InvariantCulture, out var other))
                {
                    return number.CompareTo(other);
                }

                if (attribute.StartsWith("meta.", StringComparison.OrdinalIgnoreCase)
                    && DateTimeOffset.TryParse(left, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var moment)
                    && DateTimeOffset.TryParse(right, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var bound))
                {
                    return moment.CompareTo(bound);
                }

                return string.Compare(left, right, Rule);
            }

            /// <summary>
            /// Looks for the value of the filter in a text of the attribute.
            /// </summary>
            /// <param name="actual">The value of the attribute.</param>
            /// <param name="test">The test.</param>
            /// <returns><see langword="true"/> when the test succeeds.</returns>
            private bool Find(JsonNode actual, Func<string, string, StringComparison, bool> test)
            {
                return ScimJson.Text(actual) is { } text && ScimJson.Text(value) is { } part && test(text, part, Rule);
            }
        }

        /// <summary>
        /// Reads the text of a filter from left to right.
        /// </summary>
        /// <param name="text">The text.</param>
        /// <param name="position">Where to begin.</param>
        private sealed class Reader(string text, int position = 0)
        {
            /// <summary>
            /// The deepest nesting accepted, so that a request cannot exhaust the stack.
            /// </summary>
            private const int MaxDepth = 40;

            private static readonly HashSet<string> _operators = ["eq", "ne", "co", "sw", "ew", "gt", "ge", "lt", "le"];

            private int _position = position;

            /// <summary>
            /// Reads alternatives.
            /// </summary>
            /// <param name="depth">The nesting so far.</param>
            /// <returns>The filter.</returns>
            public ScimFilter Or(int depth)
            {
                if (depth > MaxDepth)
                {
                    throw Invalid("The filter is nested too deeply.");
                }

                var left = And(depth);

                while (Word("or"))
                {
                    left = new Junction(left, And(depth), false);
                }

                return left;
            }

            /// <summary>
            /// Verifies that the text ends here.
            /// </summary>
            public void End()
            {
                Skip();

                if (_position < text.Length)
                {
                    throw Invalid($"Unexpected text at position {_position + 1} of the filter.");
                }
            }

            /// <summary>
            /// Verifies that the brackets close here.
            /// </summary>
            /// <returns>The position behind them.</returns>
            public int Close()
            {
                Expect(']');

                return _position;
            }

            /// <summary>
            /// Reads conditions that all have to hold.
            /// </summary>
            /// <param name="depth">The nesting so far.</param>
            /// <returns>The filter.</returns>
            private ScimFilter And(int depth)
            {
                var left = Term(depth);

                while (Word("and"))
                {
                    left = new Junction(left, Term(depth), true);
                }

                return left;
            }

            /// <summary>
            /// Reads one condition.
            /// </summary>
            /// <param name="depth">The nesting so far.</param>
            /// <returns>The filter.</returns>
            private ScimFilter Term(int depth)
            {
                Skip();

                if (Take('('))
                {
                    return Group(depth);
                }

                var start = _position;

                if (Word("not"))
                {
                    Skip();

                    if (Take('('))
                    {
                        return new Negation(Group(depth));
                    }

                    _position = start;
                }

                var attribute = Name();

                if (Take('['))
                {
                    var inner = Or(depth + 1);

                    Expect(']');

                    return new Element(attribute, inner);
                }

                var operation = Letters().ToLowerInvariant();

                if (operation == "pr")
                {
                    return new Comparison(attribute, operation, null);
                }

                return _operators.Contains(operation)
                    ? new Comparison(attribute, operation, Value())
                    : throw Invalid($"'{operation}' is no operator of a filter.");
            }

            /// <summary>
            /// Reads what stands in parentheses.
            /// </summary>
            /// <param name="depth">The nesting so far.</param>
            /// <returns>The filter.</returns>
            private ScimFilter Group(int depth)
            {
                var filter = Or(depth + 1);

                Expect(')');

                return filter;
            }

            /// <summary>
            /// Reads the name of an attribute.
            /// </summary>
            /// <returns>The name.</returns>
            private string Name()
            {
                Skip();

                var start = _position;

                while (_position < text.Length && (char.IsAsciiLetterOrDigit(text[_position]) || text[_position] is '.' or ':' or '_' or '-' or '$'))
                {
                    _position++;
                }

                return _position > start ? text[start.._position] : throw Invalid($"An attribute is missing at position {start + 1} of the filter.");
            }

            /// <summary>
            /// Reads a word.
            /// </summary>
            /// <returns>The word.</returns>
            private string Letters()
            {
                Skip();

                var start = _position;

                while (_position < text.Length && char.IsAsciiLetter(text[_position]))
                {
                    _position++;
                }

                return text[start.._position];
            }

            /// <summary>
            /// Reads the value of a comparison.
            /// </summary>
            /// <returns>The value, or <see langword="null"/> for <c>null</c>.</returns>
            private JsonNode Value()
            {
                Skip();

                var start = _position;

                if (Take('"'))
                {
                    while (_position < text.Length && text[_position] != '"')
                    {
                        _position += text[_position] == '\\' ? 2 : 1;
                    }

                    _position++;
                }
                else
                {
                    while (_position < text.Length && !char.IsWhiteSpace(text[_position]) && text[_position] is not (')' or ']'))
                    {
                        _position++;
                    }
                }

                if (_position > text.Length || _position == start)
                {
                    throw Invalid("A value of the filter is missing or does not end.");
                }

                var literal = text[start.._position];

                try
                {
                    return bool.TryParse(literal, out var truth) ? JsonValue.Create(truth) : JsonNode.Parse(literal);
                }
                catch (JsonException)
                {
                    throw Invalid($"{literal} is no value of a filter; a text stands in quotation marks.");
                }
            }

            /// <summary>
            /// Reads a word if it comes next.
            /// </summary>
            /// <param name="word">The word.</param>
            /// <returns><see langword="true"/> when it was read.</returns>
            private bool Word(string word)
            {
                Skip();

                var end = _position + word.Length;

                if (end > text.Length
                    || !text.AsSpan(_position, word.Length).Equals(word, StringComparison.OrdinalIgnoreCase)
                    || (end < text.Length && !char.IsWhiteSpace(text[end]) && text[end] != '('))
                {
                    return false;
                }

                _position = end;

                return true;
            }

            /// <summary>
            /// Reads a character if it comes next.
            /// </summary>
            /// <param name="character">The character.</param>
            /// <returns><see langword="true"/> when it was read.</returns>
            private bool Take(char character)
            {
                if (_position >= text.Length || text[_position] != character)
                {
                    return false;
                }

                _position++;

                return true;
            }

            /// <summary>
            /// Reads a character that has to come next.
            /// </summary>
            /// <param name="character">The character.</param>
            private void Expect(char character)
            {
                Skip();

                if (!Take(character))
                {
                    throw Invalid($"'{character}' is missing at position {_position + 1} of the filter.");
                }
            }

            /// <summary>
            /// Skips blanks.
            /// </summary>
            private void Skip()
            {
                while (_position < text.Length && char.IsWhiteSpace(text[_position]))
                {
                    _position++;
                }
            }
        }
    }
}
