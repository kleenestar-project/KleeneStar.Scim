using System;
using System.Collections.Generic;

namespace KleeneStar.Scim.WebScim
{
    /// <summary>
    /// The schemas and messages of SCIM 2.0 this server knows, and what it has to know of their
    /// attributes to change them.
    /// </summary>
    internal static class ScimSchema
    {
        /// <summary>
        /// The schema of an account.
        /// </summary>
        public const string User = "urn:ietf:params:scim:schemas:core:2.0:User";

        /// <summary>
        /// The extension of an account by its place in the organization.
        /// </summary>
        public const string Enterprise = "urn:ietf:params:scim:schemas:extension:enterprise:2.0:User";

        /// <summary>
        /// The schema of a group.
        /// </summary>
        public const string Group = "urn:ietf:params:scim:schemas:core:2.0:Group";

        /// <summary>
        /// The message of a list of resources.
        /// </summary>
        public const string ListResponse = "urn:ietf:params:scim:api:messages:2.0:ListResponse";

        /// <summary>
        /// The message of an error.
        /// </summary>
        public const string Error = "urn:ietf:params:scim:api:messages:2.0:Error";

        /// <summary>
        /// The attributes with several values.
        /// </summary>
        private static readonly HashSet<string> _multiple = new(StringComparer.OrdinalIgnoreCase)
        {
            "emails", "phoneNumbers", "members", "groups", "addresses", "ims", "photos", "entitlements", "roles", "x509Certificates"
        };

        /// <summary>
        /// The attributes only the server writes.
        /// </summary>
        private static readonly HashSet<string> _readOnly = new(StringComparer.OrdinalIgnoreCase) { "id", "meta", "groups", "schemas" };

        /// <summary>
        /// The attributes compared letter by letter.
        /// </summary>
        private static readonly HashSet<string> _exact = new(StringComparer.OrdinalIgnoreCase) { "id", "externalId", "$ref" };

        /// <summary>
        /// Determines whether an attribute has several values.
        /// </summary>
        /// <param name="attribute">The attribute.</param>
        /// <returns><see langword="true"/> when it has.</returns>
        public static bool IsMultiple(string attribute)
        {
            return _multiple.Contains(attribute);
        }

        /// <summary>
        /// Determines whether only the server writes an attribute.
        /// </summary>
        /// <param name="attribute">The attribute.</param>
        /// <returns><see langword="true"/> when only the server does.</returns>
        public static bool IsReadOnly(string attribute)
        {
            return _readOnly.Contains(attribute);
        }

        /// <summary>
        /// Determines whether the case of an attribute counts.
        /// </summary>
        /// <param name="attribute">The attribute.</param>
        /// <returns><see langword="true"/> when it does.</returns>
        public static bool IsExact(string attribute)
        {
            return _exact.Contains(attribute);
        }

        /// <summary>
        /// Splits the schema off the name of an attribute.
        /// </summary>
        /// <param name="name">The name, with or without the address of its schema.</param>
        /// <param name="extension">The extension the attribute belongs to, or
        /// <see langword="null"/> for one of the resource itself.</param>
        /// <returns>The name within the resource or the extension; empty for the extension as a
        /// whole.</returns>
        public static string Split(string name, out string extension)
        {
            extension = null;

            foreach (var schema in new[] { Enterprise, User, Group })
            {
                if (!name.StartsWith(schema, StringComparison.OrdinalIgnoreCase)
                    || (name.Length > schema.Length && name[schema.Length] is not (':' or '.')))
                {
                    continue;
                }

                extension = schema == Enterprise ? Enterprise : null;

                return name.Length > schema.Length ? name[(schema.Length + 1)..] : string.Empty;
            }

            return name;
        }
    }
}
