using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;

namespace KleeneStar.Scim.WebScim
{
    /// <summary>
    /// Applies the operations of a <c>PATCH</c> (RFC 7644, 3.5.2) to a resource.
    /// </summary>
    /// <remarks>
    /// Beyond the specification it accepts what the large providers send: operators in any case,
    /// objects without a path whose names are paths themselves (<c>"name.familyName"</c>), a
    /// filter that matches no element yet (<c>emails[type eq "work"].value</c>), and members
    /// removed by a list instead of a filter.
    /// </remarks>
    internal static class ScimPatch
    {
        /// <summary>
        /// The most operations of one request.
        /// </summary>
        private const int MaxOperations = 1000;

        /// <summary>
        /// Applies a request to a resource. The resource is changed in place; when an operation is
        /// refused, the caller drops it, so a request takes effect as a whole or not at all.
        /// </summary>
        /// <param name="resource">The resource.</param>
        /// <param name="request">The request.</param>
        /// <exception cref="ScimException">An operation cannot be applied.</exception>
        public static void Apply(JsonObject resource, JsonObject request)
        {
            if (request["Operations"] is not JsonArray operations || operations.Count == 0)
            {
                throw new ScimException(400, "invalidSyntax", "The request names no Operations.");
            }

            if (operations.Count > MaxOperations)
            {
                throw new ScimException(400, "tooMany", $"A request changes at most {MaxOperations} attributes.");
            }

            foreach (var node in operations)
            {
                var operation = node as JsonObject;
                var name = ScimJson.Text(operation?["op"])?.ToLowerInvariant();

                if (name is not ("add" or "replace" or "remove"))
                {
                    throw new ScimException(400, "invalidSyntax", "An operation is add, replace or remove.");
                }

                var path = ScimJson.Text(operation["path"]);
                var value = operation["value"];

                if (path is not null)
                {
                    Apply(resource, name, Target.Parse(path), value, explicitly: true);
                }
                else if (name == "remove")
                {
                    throw new ScimException(400, "noTarget", "Removing needs a path.");
                }
                else if (value is JsonObject attributes)
                {
                    Merge(resource, name, attributes);
                }
                else
                {
                    throw ScimException.Value("An operation without a path needs an object of attributes.");
                }
            }
        }

        /// <summary>
        /// Lays the attributes of an object over a resource.
        /// </summary>
        /// <param name="resource">The resource.</param>
        /// <param name="operation"><c>add</c> or <c>replace</c>.</param>
        /// <param name="attributes">The attributes; those only the server writes are passed over.</param>
        public static void Merge(JsonObject resource, string operation, JsonObject attributes)
        {
            foreach (var (name, value) in attributes.ToList())
            {
                Apply(resource, operation, Target.Parse(name), value, explicitly: false);
            }
        }

        /// <summary>
        /// Applies one operation.
        /// </summary>
        /// <param name="resource">The resource.</param>
        /// <param name="operation">The operation.</param>
        /// <param name="target">What it changes.</param>
        /// <param name="value">The value, or <see langword="null"/>.</param>
        /// <param name="explicitly">Whether the request names the target as a path.</param>
        private static void Apply(JsonObject resource, string operation, Target target, JsonNode value, bool explicitly)
        {
            if (target.Extension is null && ScimSchema.IsReadOnly(target.Attribute))
            {
                // an id among the attributes identifies the resource, one as a path would change it
                if (explicitly)
                {
                    throw new ScimException(400, "mutability", $"'{target.Attribute}' is written by the server only.");
                }

                return;
            }

            if (operation == "add" && value is null && explicitly)
            {
                throw ScimException.Value("Adding needs a value.");
            }

            if (target.Attribute.Length == 0)
            {
                ApplyExtension(resource, operation, target.Extension, value);

                return;
            }

            var remove = operation == "remove" || value is null;
            var root = target.Extension is null ? resource : resource[target.Extension] as JsonObject;

            if (root is null)
            {
                if (remove)
                {
                    return;
                }

                resource[target.Extension] = root = ScimJson.Object();
            }

            if (ScimSchema.IsMultiple(target.Attribute))
            {
                var items = ScimJson.Items(root[target.Attribute]).Select(AsItem).ToList();

                items = remove ? Remove(items, target, operation == "remove" ? value : null) : Set(items, operation, target, value);

                if (items.Count > 0)
                {
                    root[target.Attribute] = ScimJson.List(items.Select(ScimJson.Copy));
                }
                else
                {
                    root.Remove(target.Attribute);
                }
            }
            else if (target.Filter is not null)
            {
                throw new ScimException(400, "invalidPath", $"'{target.Attribute}' has no elements to choose from.");
            }
            else if (target.Part is not null)
            {
                if (root[target.Attribute] is not JsonObject complex)
                {
                    if (remove)
                    {
                        return;
                    }

                    root[target.Attribute] = complex = ScimJson.Object();
                }

                Put(complex, target.Part, remove ? null : value);
            }
            else if (!remove && value is JsonObject parts && root[target.Attribute] is JsonObject present)
            {
                // the parts not named stay as they are
                foreach (var (name, part) in parts.ToList())
                {
                    Put(present, name, part);
                }
            }
            else
            {
                Put(root, target.Attribute, remove ? null : value);
            }
        }

        /// <summary>
        /// Applies an operation to an extension as a whole.
        /// </summary>
        /// <param name="resource">The resource.</param>
        /// <param name="operation">The operation.</param>
        /// <param name="extension">The extension, or <see langword="null"/> when the path names the
        /// schema of the resource itself.</param>
        /// <param name="value">The value.</param>
        private static void ApplyExtension(JsonObject resource, string operation, string extension, JsonNode value)
        {
            if (operation == "remove" || value is null)
            {
                if (extension is null)
                {
                    throw new ScimException(400, "mutability", "The schema of a resource cannot be removed.");
                }

                resource.Remove(extension);

                return;
            }

            if (value is not JsonObject attributes)
            {
                throw ScimException.Value("A schema takes an object of attributes.");
            }

            foreach (var (name, part) in attributes.ToList())
            {
                var target = Target.Parse(name);

                Apply(resource, operation, target with { Extension = extension ?? target.Extension }, part, explicitly: false);
            }
        }

        /// <summary>
        /// Adds elements to an attribute with several values, or changes them.
        /// </summary>
        /// <param name="items">The elements.</param>
        /// <param name="operation"><c>add</c> or <c>replace</c>.</param>
        /// <param name="target">What is changed.</param>
        /// <param name="value">The value.</param>
        /// <returns>The elements afterwards.</returns>
        private static List<JsonObject> Set(List<JsonObject> items, string operation, Target target, JsonNode value)
        {
            if (target.Filter is null && target.Part is null)
            {
                var given = ScimJson.Items(value).Select(AsItem).ToList();

                return operation == "replace" ? Distinct(given) : Distinct([.. items, .. given]);
            }

            var chosen = items.Where(x => target.Filter?.Matches(x) ?? true).ToList();

            if (chosen.Count == 0)
            {
                // the element the filter describes does not exist yet
                var created = ScimJson.Object();

                foreach (var (attribute, expected) in target.Filter?.Equalities() ?? [])
                {
                    created[attribute] = ScimJson.Copy(expected);
                }

                if (target.Filter is not null && !target.Filter.Matches(created))
                {
                    throw new ScimException(400, "noTarget", $"No element of '{target.Attribute}' matches the filter.");
                }

                items.Add(created);
                chosen.Add(created);
            }

            foreach (var item in chosen)
            {
                if (target.Part is not null)
                {
                    Put(item, target.Part, value);

                    continue;
                }

                foreach (var (name, part) in AsItem(value).ToList())
                {
                    Put(item, name, part);
                }
            }

            return Distinct(items);
        }

        /// <summary>
        /// Takes elements out of an attribute with several values, or a part out of them.
        /// </summary>
        /// <param name="items">The elements.</param>
        /// <param name="target">What is removed.</param>
        /// <param name="value">The elements to remove, for clients that list them instead of
        /// choosing them by a filter, or <see langword="null"/>.</param>
        /// <returns>The elements afterwards.</returns>
        private static List<JsonObject> Remove(List<JsonObject> items, Target target, JsonNode value)
        {
            if (target.Part is not null)
            {
                foreach (var item in items.Where(x => target.Filter?.Matches(x) ?? true))
                {
                    item.Remove(target.Part);
                }

                return items;
            }

            if (target.Filter is not null)
            {
                return [.. items.Where(x => !target.Filter.Matches(x))];
            }

            if (value is null)
            {
                return [];
            }

            // an empty list names nobody; taking it for "all" would empty the group
            var named = ScimJson.Items(value).Select(ScimJson.ValueOf).Where(x => x is not null).ToHashSet(StringComparer.OrdinalIgnoreCase);

            return [.. items.Where(x => ScimJson.ValueOf(x) is not { } item || !named.Contains(item))];
        }

        /// <summary>
        /// Leaves one element for every value, the last one, and at most one primary element: the
        /// last that says so.
        /// </summary>
        /// <param name="items">The elements.</param>
        /// <returns>The elements.</returns>
        private static List<JsonObject> Distinct(List<JsonObject> items)
        {
            var result = items
                .GroupBy(x => (Value: ScimJson.ValueOf(x)?.ToUpperInvariant() ?? Guid.NewGuid().ToString(), Type: ScimJson.Text(x["type"])?.ToUpperInvariant()))
                .Select(x => x.Last())
                .ToList();
            var primary = result.LastOrDefault(x => ScimJson.Truth(x["primary"]) == true);

            foreach (var other in result.Where(x => x != primary && x.ContainsKey("primary")))
            {
                other["primary"] = false;
            }

            return result;
        }

        /// <summary>
        /// Returns an element as an object.
        /// </summary>
        /// <param name="node">The element: an object, or a bare value.</param>
        /// <returns>A copy of the object.</returns>
        private static JsonObject AsItem(JsonNode node)
        {
            return node is JsonObject item
                ? (JsonObject)ScimJson.Copy(item)
                : ScimJson.Object(("value", ScimJson.Copy(node)));
        }

        /// <summary>
        /// Writes an attribute.
        /// </summary>
        /// <param name="target">The object it belongs to.</param>
        /// <param name="name">The attribute.</param>
        /// <param name="value">The value, or <see langword="null"/> to remove it.</param>
        private static void Put(JsonObject target, string name, JsonNode value)
        {
            if (value is null)
            {
                target.Remove(name);
            }
            else
            {
                target[name] = ScimJson.Copy(value);
            }
        }

        /// <summary>
        /// What an operation changes.
        /// </summary>
        /// <param name="Extension">The extension, or <see langword="null"/>.</param>
        /// <param name="Attribute">The attribute; empty for the extension as a whole.</param>
        /// <param name="Filter">The filter of its elements, or <see langword="null"/>.</param>
        /// <param name="Part">The part of the attribute, or <see langword="null"/>.</param>
        private sealed record Target(string Extension, string Attribute, ScimFilter Filter, string Part)
        {
            /// <summary>
            /// Reads a path, for example <c>emails[type eq "work"].value</c>.
            /// </summary>
            /// <param name="path">The path.</param>
            /// <returns>The target.</returns>
            public static Target Parse(string path)
            {
                var rest = ScimSchema.Split(path.Trim(), out var extension);

                // a schema this server does not know is kept as one attribute, which nothing reads
                if (rest.StartsWith("urn:", StringComparison.OrdinalIgnoreCase) || rest.StartsWith("http", StringComparison.OrdinalIgnoreCase))
                {
                    return new Target(null, rest, null, null);
                }

                var bracket = rest.IndexOf('[');
                var name = bracket < 0 ? rest : rest[..bracket];
                ScimFilter filter = null;
                string part = null;

                if (bracket >= 0)
                {
                    var position = bracket + 1;

                    try
                    {
                        filter = ScimFilter.ParseBrackets(rest, ref position);
                    }
                    catch (ScimException ex)
                    {
                        throw new ScimException(400, "invalidPath", ex.Message);
                    }

                    part = position < rest.Length && rest[position] == '.' ? rest[(position + 1)..] : null;

                    if (position < rest.Length && string.IsNullOrEmpty(part))
                    {
                        throw Invalid(path);
                    }
                }
                else if (name.IndexOf('.') is var dot and >= 0)
                {
                    part = name[(dot + 1)..];
                    name = name[..dot];
                }

                if ((name.Length == 0 && (part is not null || filter is not null)) || !IsName(name) || (part is not null && (part.Length == 0 || !IsName(part))))
                {
                    throw Invalid(path);
                }

                return new Target(extension, name, filter, part);
            }

            /// <summary>
            /// Determines whether a text is the name of an attribute.
            /// </summary>
            /// <param name="name">The text.</param>
            /// <returns><see langword="true"/> when it is, or is empty.</returns>
            private static bool IsName(string name)
            {
                return name.All(x => char.IsAsciiLetterOrDigit(x) || x is '_' or '-' or '$');
            }

            /// <summary>
            /// Refuses a path.
            /// </summary>
            /// <param name="path">The path.</param>
            /// <returns>The exception.</returns>
            private static ScimException Invalid(string path)
            {
                return new ScimException(400, "invalidPath", $"'{path}' is no path of an attribute.");
            }
        }
    }
}
