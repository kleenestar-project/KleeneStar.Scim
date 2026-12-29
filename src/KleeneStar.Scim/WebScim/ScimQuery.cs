using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json.Nodes;

namespace KleeneStar.Scim.WebScim
{
    /// <summary>
    /// What a request asks of a list and of the attributes it is answered with
    /// (RFC 7644, 3.4.2 and 3.9).
    /// </summary>
    internal sealed class ScimQuery
    {
        private readonly IReadOnlyList<string> _attributes;
        private readonly IReadOnlyList<string> _excluded;

        /// <summary>
        /// Initializes a new instance of the class.
        /// </summary>
        /// <param name="parameters">Returns a parameter of the address by its name.</param>
        /// <param name="maxResults">The most resources one answer lists.</param>
        public ScimQuery(Func<string, string> parameters, int maxResults)
        {
            Filter = parameters("filter");
            StartIndex = Math.Max(1, Number(parameters("startIndex")) ?? 1);
            Count = Math.Clamp(Number(parameters("count")) ?? maxResults, 0, maxResults);
            _attributes = Names(parameters("attributes"));
            _excluded = Names(parameters("excludedAttributes"));
        }

        /// <summary>
        /// Gets the filter, or <see langword="null"/>.
        /// </summary>
        public string Filter { get; }

        /// <summary>
        /// Gets the first resource of the answer, counted from 1.
        /// </summary>
        public int StartIndex { get; }

        /// <summary>
        /// Gets the most resources of the answer.
        /// </summary>
        public int Count { get; }

        /// <summary>
        /// Gets a value indicating whether the request chooses attributes.
        /// </summary>
        public bool Chooses => _attributes.Count > 0 || _excluded.Count > 0;

        /// <summary>
        /// Lists the resources the request asks for.
        /// </summary>
        /// <param name="candidates">The resources, with the texts a filter can find them by
        /// without reading them.</param>
        /// <param name="read">Reads resources.</param>
        /// <returns>The message.</returns>
        public JsonObject List(IReadOnlyList<ScimCandidate> candidates, Func<IEnumerable<Guid>, IEnumerable<JsonObject>> read)
        {
            var filter = ScimFilter.Parse(Filter);
            int total;
            List<JsonObject> page;

            if (filter is null)
            {
                total = candidates.Count;
                page = [.. read(candidates.Skip(StartIndex - 1).Take(Count).Select(x => x.Id))];
            }
            else
            {
                // a provider looks nearly every resource up by one attribute; only what can match
                // is read
                var equalities = filter.Equalities().ToList();
                var matches = read(candidates.Where(x => equalities.TrueForAll(x.MayEqual)).Select(x => x.Id)).Where(filter.Matches).ToList();

                total = matches.Count;
                page = [.. matches.Skip(StartIndex - 1).Take(Count)];
            }

            return Message(total, StartIndex, page.Select(Choose));
        }

        /// <summary>
        /// Builds the message of a list.
        /// </summary>
        /// <param name="total">How many resources there are.</param>
        /// <param name="startIndex">The first one of the answer.</param>
        /// <param name="resources">Those of the answer.</param>
        /// <returns>The message.</returns>
        public static JsonObject Message(int total, int startIndex, IEnumerable<JsonObject> resources)
        {
            var list = ScimJson.List(resources);

            return ScimJson.Object
            (
                ("schemas", ScimJson.List([ScimSchema.ListResponse])),
                ("totalResults", total),
                ("startIndex", startIndex),
                ("itemsPerPage", list.Count),
                ("Resources", list)
            );
        }

        /// <summary>
        /// Leaves the attributes of a resource the request asks for. The id and the schemas always
        /// stay.
        /// </summary>
        /// <param name="resource">The resource.</param>
        /// <returns>The resource, changed in place.</returns>
        public JsonObject Choose(JsonObject resource)
        {
            if (_attributes.Count > 0)
            {
                Keep(resource, null);
            }
            else
            {
                foreach (var name in _excluded)
                {
                    Exclude(resource, name);
                }
            }

            return resource;
        }

        /// <summary>
        /// Removes the attributes the request does not name.
        /// </summary>
        /// <param name="target">The resource, or one of its extensions.</param>
        /// <param name="extension">The extension, or <see langword="null"/>.</param>
        private void Keep(JsonObject target, string extension)
        {
            var names = _attributes
                .Select(x => (Name: ScimSchema.Split(x, out var owner), Extension: owner))
                .Where(x => x.Extension == extension)
                .Select(x => x.Name)
                .ToList();

            if (extension is not null && names.Contains(string.Empty))
            {
                return;
            }

            foreach (var (name, value) in target.ToList())
            {
                if (extension is null && name is "id" or "schemas")
                {
                    continue;
                }

                if (extension is null && name == ScimSchema.Enterprise)
                {
                    Keep((JsonObject)value, name);

                    if (((JsonObject)value).Count == 0)
                    {
                        target.Remove(name);
                    }

                    continue;
                }

                if (names.Contains(name, StringComparer.OrdinalIgnoreCase))
                {
                    continue;
                }

                var parts = names
                    .Where(x => x.StartsWith(name + ".", StringComparison.OrdinalIgnoreCase))
                    .Select(x => x[(name.Length + 1)..])
                    .ToHashSet(StringComparer.OrdinalIgnoreCase);

                if (parts.Count == 0)
                {
                    target.Remove(name);

                    continue;
                }

                foreach (var item in ScimJson.Items(value).OfType<JsonObject>())
                {
                    foreach (var part in item.Select(x => x.Key).Where(x => !parts.Contains(x)).ToList())
                    {
                        item.Remove(part);
                    }
                }
            }
        }

        /// <summary>
        /// Removes an attribute the request does not want.
        /// </summary>
        /// <param name="resource">The resource.</param>
        /// <param name="attribute">The attribute.</param>
        private static void Exclude(JsonObject resource, string attribute)
        {
            var name = ScimSchema.Split(attribute, out var extension);
            var target = extension is null ? resource : resource[extension] as JsonObject;

            if (target is null || (extension is null && (name.Equals("id", StringComparison.OrdinalIgnoreCase) || name.Equals("schemas", StringComparison.OrdinalIgnoreCase))))
            {
                return;
            }

            if (name.Length == 0)
            {
                if (extension is not null)
                {
                    resource.Remove(extension);
                }

                return;
            }

            var dot = name.IndexOf('.');

            if (dot < 0)
            {
                target.Remove(name);

                return;
            }

            foreach (var item in ScimJson.Items(target[name[..dot]]).OfType<JsonObject>())
            {
                item.Remove(name[(dot + 1)..]);
            }
        }

        /// <summary>
        /// Reads a number.
        /// </summary>
        /// <param name="value">The text.</param>
        /// <returns>The number, or <see langword="null"/> without one.</returns>
        private static int? Number(string value)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                return null;
            }

            return int.TryParse(value, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var number)
                ? number
                : throw ScimException.Value($"'{value}' is no number.");
        }

        /// <summary>
        /// Reads a list of attributes.
        /// </summary>
        /// <param name="value">The names, separated by commas.</param>
        /// <returns>The names.</returns>
        private static IReadOnlyList<string> Names(string value)
        {
            return (value ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        }
    }

    /// <summary>
    /// A resource before it is read, with the texts it can be found by.
    /// </summary>
    /// <param name="Id">The id.</param>
    /// <param name="NameAttribute">The attribute that names it: <c>userName</c> or
    /// <c>displayName</c>.</param>
    /// <param name="Name">The name, or <see langword="null"/> when it is only known by reading.</param>
    /// <param name="ExternalId">The external id, or <see langword="null"/>.</param>
    internal sealed record ScimCandidate(Guid Id, string NameAttribute, string Name, string ExternalId)
    {
        /// <summary>
        /// Determines whether the resource can satisfy an equality. When in doubt it can: the
        /// filter itself judges what is read.
        /// </summary>
        /// <param name="equality">The attribute and its value.</param>
        /// <returns><see langword="false"/> when it certainly does not.</returns>
        public bool MayEqual((string Attribute, JsonNode Value) equality)
        {
            var name = ScimSchema.Split(equality.Attribute, out var extension);
            var value = ScimJson.Text(equality.Value);

            if (extension is not null || value is null)
            {
                return true;
            }

            if (name.Equals("id", StringComparison.OrdinalIgnoreCase))
            {
                return Id.ToString() == value;
            }

            if (name.Equals("externalId", StringComparison.OrdinalIgnoreCase))
            {
                return ExternalId == value;
            }

            return Name is null
                || !name.Equals(NameAttribute, StringComparison.OrdinalIgnoreCase)
                || string.Equals(Name.Trim(), value, StringComparison.OrdinalIgnoreCase);
        }
    }
}
