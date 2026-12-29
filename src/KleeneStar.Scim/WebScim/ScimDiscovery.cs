using System.Collections.Generic;
using System.Text.Json.Nodes;

namespace KleeneStar.Scim.WebScim
{
    /// <summary>
    /// What the server says of itself (RFC 7644, 4): its abilities, its resources and their
    /// attributes.
    /// </summary>
    internal static class ScimDiscovery
    {
        /// <summary>
        /// Describes the abilities.
        /// </summary>
        /// <param name="address">The address of the server.</param>
        /// <param name="maxResults">The most resources one answer lists.</param>
        /// <returns>The resource.</returns>
        public static JsonObject Configuration(string address, int maxResults)
        {
            static JsonObject Supported(bool value) => ScimJson.Object(("supported", value));

            return ScimJson.Object
            (
                ("schemas", ScimJson.List(["urn:ietf:params:scim:schemas:core:2.0:ServiceProviderConfig"])),
                ("patch", Supported(true)),
                ("bulk", ScimJson.Object(("supported", false), ("maxOperations", 0), ("maxPayloadSize", 0))),
                ("filter", ScimJson.Object(("supported", true), ("maxResults", maxResults))),
                ("changePassword", Supported(false)),
                ("sort", Supported(false)),
                ("etag", Supported(false)),
                ("authenticationSchemes", ScimJson.List(
                [
                    ScimJson.Object
                    (
                        ("type", "oauthbearertoken"),
                        ("name", "Bearer token"),
                        ("description", "The access token of the connection, set in the configuration of KleeneStar."),
                        ("specUri", "https://www.rfc-editor.org/info/rfc6750"),
                        ("primary", true)
                    )
                ])),
                ("meta", ScimJson.Object(("resourceType", "ServiceProviderConfig"), ("location", $"{address}/ServiceProviderConfig")))
            );
        }

        /// <summary>
        /// Describes the types of resources.
        /// </summary>
        /// <param name="address">The address of the server.</param>
        /// <returns>The resources.</returns>
        public static IEnumerable<JsonObject> Types(string address)
        {
            yield return Type("User", "/Users", "An account", ScimSchema.User, address, ScimJson.List(
            [
                ScimJson.Object(("schema", ScimSchema.Enterprise), ("required", false))
            ]));
            yield return Type("Group", "/Groups", "A group of accounts", ScimSchema.Group, address, null);
        }

        /// <summary>
        /// Describes the schemas, with the attributes KleeneStar keeps. Others are accepted and
        /// dropped.
        /// </summary>
        /// <param name="address">The address of the server.</param>
        /// <returns>The resources.</returns>
        public static IEnumerable<JsonObject> Schemas(string address)
        {
            yield return Schema(ScimSchema.User, "User", "An account", address,
            [
                Attribute("userName", "The user name; at most 64 characters", required: true, uniqueness: "server"),
                Attribute("externalId", "The id the provider gave the account", exact: true),
                Complex("name", "The name", false,
                [
                    Attribute("formatted", "The full name"),
                    Attribute("familyName", "The family name"),
                    Attribute("givenName", "The given name")
                ]),
                Attribute("displayName", "The name shown everywhere"),
                Attribute("title", "The position"),
                Attribute("active", "Whether the account may sign in; without it, its sessions and access tokens end", type: "boolean"),
                Complex("emails", "The e-mail address; the primary one is kept, and only one account may have it", true, Values()),
                Complex("phoneNumbers", "The phone number; the primary one is kept", true, Values()),
                Complex("groups", "The groups of the account", true,
                [
                    Attribute("value", "The id of the group", readOnly: true),
                    Attribute("$ref", "The address of the group", type: "reference", readOnly: true),
                    Attribute("display", "The name of the group", readOnly: true),
                    Attribute("type", "How the account belongs to it", readOnly: true)
                ], readOnly: true)
            ]);
            yield return Schema(ScimSchema.Enterprise, "EnterpriseUser", "The place of an account in the organization", address,
            [
                Attribute("employeeNumber", "The personnel number"),
                Attribute("costCenter", "The cost center"),
                Attribute("department", "The department")
            ]);
            yield return Schema(ScimSchema.Group, "Group", "A group of accounts", address,
            [
                Attribute("displayName", "The name; at most 64 characters", required: true, uniqueness: "server"),
                Attribute("externalId", "The id the provider gave the group", exact: true),
                Complex("members", "The accounts of the group", true,
                [
                    Attribute("value", "The id of the account", immutable: true),
                    Attribute("$ref", "The address of the account", type: "reference", immutable: true),
                    Attribute("display", "The name of the account", readOnly: true),
                    Attribute("type", "Always User", immutable: true)
                ])
            ]);
        }

        /// <summary>
        /// Describes the parts of an attribute with several values.
        /// </summary>
        /// <returns>The parts.</returns>
        private static JsonObject[] Values()
        {
            return
            [
                Attribute("value", "The value"),
                Attribute("type", "What it is for, for example work"),
                Attribute("primary", "Whether it is the preferred one", type: "boolean")
            ];
        }

        /// <summary>
        /// Describes a type of resources.
        /// </summary>
        /// <param name="name">The name.</param>
        /// <param name="endpoint">Its address below that of the server.</param>
        /// <param name="description">What it is.</param>
        /// <param name="schema">Its schema.</param>
        /// <param name="address">The address of the server.</param>
        /// <param name="extensions">Its extensions, or <see langword="null"/>.</param>
        /// <returns>The resource.</returns>
        private static JsonObject Type(string name, string endpoint, string description, string schema, string address, JsonArray extensions)
        {
            return ScimJson.Object
            (
                ("schemas", ScimJson.List(["urn:ietf:params:scim:schemas:core:2.0:ResourceType"])),
                ("id", name),
                ("name", name),
                ("endpoint", endpoint),
                ("description", description),
                ("schema", schema),
                ("schemaExtensions", extensions),
                ("meta", ScimJson.Object(("resourceType", "ResourceType"), ("location", $"{address}/ResourceTypes/{name}")))
            );
        }

        /// <summary>
        /// Describes a schema.
        /// </summary>
        /// <param name="id">Its address.</param>
        /// <param name="name">Its name.</param>
        /// <param name="description">What it describes.</param>
        /// <param name="address">The address of the server.</param>
        /// <param name="attributes">Its attributes.</param>
        /// <returns>The resource.</returns>
        private static JsonObject Schema(string id, string name, string description, string address, JsonObject[] attributes)
        {
            return ScimJson.Object
            (
                ("schemas", ScimJson.List(["urn:ietf:params:scim:schemas:core:2.0:Schema"])),
                ("id", id),
                ("name", name),
                ("description", description),
                ("attributes", ScimJson.List(attributes)),
                ("meta", ScimJson.Object(("resourceType", "Schema"), ("location", $"{address}/Schemas/{id}")))
            );
        }

        /// <summary>
        /// Describes an attribute with parts.
        /// </summary>
        /// <param name="name">The name.</param>
        /// <param name="description">What it means.</param>
        /// <param name="multiple">Whether it has several values.</param>
        /// <param name="parts">Its parts.</param>
        /// <param name="readOnly">Whether only the server writes it.</param>
        /// <returns>The description.</returns>
        private static JsonObject Complex(string name, string description, bool multiple, JsonObject[] parts, bool readOnly = false)
        {
            return ScimJson.Object
            (
                ("name", name),
                ("type", "complex"),
                ("multiValued", multiple),
                ("description", description),
                ("required", false),
                ("mutability", readOnly ? "readOnly" : "readWrite"),
                ("returned", "default"),
                ("subAttributes", ScimJson.List(parts))
            );
        }

        /// <summary>
        /// Describes an attribute with one value.
        /// </summary>
        /// <param name="name">The name.</param>
        /// <param name="description">What it means.</param>
        /// <param name="type">The type of its value.</param>
        /// <param name="required">Whether a resource needs it.</param>
        /// <param name="exact">Whether its case counts.</param>
        /// <param name="readOnly">Whether only the server writes it.</param>
        /// <param name="immutable">Whether it is written once.</param>
        /// <param name="uniqueness">Where its value is unique.</param>
        /// <returns>The description.</returns>
        private static JsonObject Attribute(string name, string description, string type = "string", bool required = false, bool exact = false,
            bool readOnly = false, bool immutable = false, string uniqueness = "none")
        {
            return ScimJson.Object
            (
                ("name", name),
                ("type", type),
                ("multiValued", false),
                ("description", description),
                ("required", required),
                ("caseExact", exact),
                ("mutability", readOnly ? "readOnly" : immutable ? "immutable" : "readWrite"),
                ("returned", "default"),
                ("uniqueness", uniqueness),
                ("referenceTypes", type == "reference" ? ScimJson.List(["User", "Group"]) : null)
            );
        }
    }
}
