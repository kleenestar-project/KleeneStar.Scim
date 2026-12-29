using KleeneStar.Core;
using KleeneStar.Model;
using KleeneStar.Model.Entities;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json.Nodes;
using WebExpress.WebIndex.Queries;

namespace KleeneStar.Scim.WebScim
{
    /// <summary>
    /// The accounts and groups one connection sees, for one request.
    /// </summary>
    /// <remarks>
    /// An account belongs to a connection when it signs in with its authentication source, a group
    /// when the connection created it. Everything else - the internal accounts, the administrators,
    /// the accounts of another provider - does not exist for it, and a request naming such an id is
    /// answered as for an unknown one.
    /// </remarks>
    /// <param name="connection">The connection.</param>
    /// <param name="address">The address of the server, without a slash at the end.</param>
    internal sealed class ScimDirectory(ScimConnection connection, string address)
    {
        /// <summary>
        /// How many accounts are read at once, because a database limits the parameters of a
        /// statement.
        /// </summary>
        private const int Portion = 500;

        private readonly IReadOnlyList<ScimLink> _links = ModelHub.GetScimLinks(connection.Key);
        private Dictionary<Guid, ScimLink> _users;
        private Dictionary<Guid, ScimLink> _groups;

        /// <summary>
        /// Gets the connection.
        /// </summary>
        public ScimConnection Connection => connection;

        /// <summary>
        /// Gets the links of the accounts, those of deleted ones included. An account an
        /// administrator moved to another source has none.
        /// </summary>
        public Dictionary<Guid, ScimLink> UserLinks => _users ??= _links.Where(x => x.IdentityId is not null).ToDictionary(x => x.IdentityId.Value);

        /// <summary>
        /// Gets the links of the groups.
        /// </summary>
        public Dictionary<Guid, ScimLink> GroupLinks => _groups ??= _links.Where(x => x.GroupId is not null).ToDictionary(x => x.GroupId.Value);

        /// <summary>
        /// Gets what the accounts sign in with, of every source.
        /// </summary>
        public IReadOnlyList<(Guid Id, string UserName, string Email, string Source)> Logins => field ??= ModelHub.GetIdentityLogins();

        /// <summary>
        /// Gets the names of every group.
        /// </summary>
        public IReadOnlyList<(Guid Id, string Name)> GroupNames => field ??= ModelHub.GetGroupNames();

        /// <summary>
        /// Determines whether the provider deleted an account.
        /// </summary>
        /// <param name="id">The account.</param>
        /// <returns><see langword="true"/> when it did.</returns>
        public bool IsDeleted(Guid id)
        {
            return UserLinks.TryGetValue(id, out var link) && link.Deleted is not null;
        }

        /// <summary>
        /// Determines whether an account of a source is one the connection sees.
        /// </summary>
        /// <param name="id">The account.</param>
        /// <param name="source">Its authentication source.</param>
        /// <returns><see langword="true"/> when it is.</returns>
        public bool Sees(Guid id, string source)
        {
            return IdentitySource.AreEqual(source, connection.Key) && !IsDeleted(id);
        }

        /// <summary>
        /// Returns the accounts the connection sees, in a lasting order.
        /// </summary>
        /// <returns>The accounts.</returns>
        public IEnumerable<(Guid Id, string UserName, string Email, string Source)> Users()
        {
            return Logins.Where(x => Sees(x.Id, x.Source)).OrderBy(x => x.UserName, StringComparer.OrdinalIgnoreCase).ThenBy(x => x.Id);
        }

        /// <summary>
        /// Returns the groups the connection created, in a lasting order.
        /// </summary>
        /// <returns>The groups.</returns>
        public IEnumerable<(Guid Id, string Name)> Groups()
        {
            return GroupNames.Where(x => GroupLinks.ContainsKey(x.Id)).OrderBy(x => x.Name, StringComparer.OrdinalIgnoreCase).ThenBy(x => x.Id);
        }

        /// <summary>
        /// Returns an account.
        /// </summary>
        /// <param name="id">The id of the request.</param>
        /// <returns>The account.</returns>
        /// <exception cref="ScimException">The connection sees no such account.</exception>
        public Identity User(string id)
        {
            var account = Guid.TryParse(id, out var guid) ? CoreHub.IdentityManager.GetIdentity(guid) : null;

            return account is not null && Sees(account.Id, account.AuthenticationSource) ? account : throw ScimException.Unknown(id);
        }

        /// <summary>
        /// Returns a group.
        /// </summary>
        /// <param name="id">The id of the request.</param>
        /// <returns>The group.</returns>
        /// <exception cref="ScimException">The connection sees no such group.</exception>
        public Group Group(string id)
        {
            var group = Guid.TryParse(id, out var guid) && GroupLinks.ContainsKey(guid) ? CoreHub.GroupManager.GetGroup(guid) : null;

            return group ?? throw ScimException.Unknown(id);
        }

        /// <summary>
        /// Reads accounts as resources.
        /// </summary>
        /// <param name="ids">The accounts.</param>
        /// <returns>The resources, in the same order.</returns>
        public IEnumerable<JsonObject> ReadUsers(IEnumerable<Guid> ids)
        {
            foreach (var portion in ids.Chunk(Portion))
            {
                var accounts = CoreHub.IdentityManager.GetIdentities(new Query<Identity>().Where(x => portion.Contains(x.Id))).ToDictionary(x => x.Id);

                foreach (var id in portion.Where(accounts.ContainsKey))
                {
                    yield return Read(accounts[id]);
                }
            }
        }

        /// <summary>
        /// Reads groups as resources.
        /// </summary>
        /// <param name="ids">The groups.</param>
        /// <returns>The resources, in the same order.</returns>
        public IEnumerable<JsonObject> ReadGroups(IEnumerable<Guid> ids)
        {
            foreach (var portion in ids.Chunk(Portion))
            {
                var groups = CoreHub.GroupManager.GetGroups(new Query<Group>().Where(x => portion.Contains(x.Id))).ToDictionary(x => x.Id);

                foreach (var id in portion.Where(groups.ContainsKey))
                {
                    yield return Read(groups[id]);
                }
            }
        }

        /// <summary>
        /// Reads an account as a resource.
        /// </summary>
        /// <param name="account">The account.</param>
        /// <returns>The resource.</returns>
        public JsonObject Read(Identity account)
        {
            var link = UserLinks.GetValueOrDefault(account.Id);
            var enterprise = ScimJson.Object
            (
                ("employeeNumber", Text(account.PersonnelNumber)),
                ("costCenter", Text(account.CostCenter)),
                ("department", Text(account.Department))
            );
            var groups = account.GroupMemberships
                .Where(x => x.Group is not null && GroupLinks.ContainsKey(x.Group.Id))
                .OrderBy(x => x.Group.Name, StringComparer.OrdinalIgnoreCase)
                .Select(x => ScimJson.Object
                (
                    ("value", x.Group.Id.ToString()),
                    ("$ref", $"{address}/Groups/{x.Group.Id}"),
                    ("display", x.Group.Name),
                    ("type", "direct")
                ))
                .ToList();

            return ScimJson.Object
            (
                ("schemas", ScimJson.List(enterprise.Count > 0 ? [ScimSchema.User, ScimSchema.Enterprise] : [ScimSchema.User])),
                ("id", account.Id.ToString()),
                ("externalId", Text(link?.ExternalId)),
                ("userName", Text(account.UserName) ?? Text(account.Email) ?? account.Id.ToString()),
                ("name", ScimJson.Object
                (
                    ("formatted", Text(ScimUsers.Compose(link?.GivenName, link?.FamilyName)) ?? Text(account.Name)),
                    ("familyName", Text(link?.FamilyName)),
                    ("givenName", Text(link?.GivenName))
                )),
                ("displayName", Text(account.Name)),
                ("title", Text(account.Position)),
                ("active", account.State == IdentityState.Active),
                ("emails", Single(account.Email, true)),
                ("phoneNumbers", Single(account.Phone, false)),
                (ScimSchema.Enterprise, enterprise.Count > 0 ? enterprise : null),
                ("groups", groups.Count > 0 ? ScimJson.List(groups) : null),
                ("meta", Meta("User", $"{address}/Users/{account.Id}", link))
            );
        }

        /// <summary>
        /// Reads a group as a resource. Its members are the accounts the connection sees; an
        /// account of another source that an administrator added is not named.
        /// </summary>
        /// <param name="group">The group.</param>
        /// <returns>The resource.</returns>
        public JsonObject Read(Group group)
        {
            var link = GroupLinks.GetValueOrDefault(group.Id);

            return ScimJson.Object
            (
                ("schemas", ScimJson.List([ScimSchema.Group])),
                ("id", group.Id.ToString()),
                ("externalId", Text(link?.ExternalId)),
                ("displayName", group.Name),
                ("members", ScimJson.List(Members(group)
                    .OrderBy(x => x.Name, StringComparer.OrdinalIgnoreCase)
                    .Select(x => ScimJson.Object
                    (
                        ("value", x.Id.ToString()),
                        ("$ref", $"{address}/Users/{x.Id}"),
                        ("display", Text(x.Name)),
                        ("type", "User")
                    )))),
                ("meta", Meta("Group", $"{address}/Groups/{group.Id}", link))
            );
        }

        /// <summary>
        /// Returns the members of a group the connection sees.
        /// </summary>
        /// <param name="group">The group.</param>
        /// <returns>The accounts.</returns>
        public IEnumerable<Identity> Members(Group group)
        {
            return group.GroupMemberships.Select(x => x.Identity).Where(x => x is not null && Sees(x.Id, x.AuthenticationSource));
        }

        /// <summary>
        /// Describes a resource.
        /// </summary>
        /// <param name="type">Its type.</param>
        /// <param name="location">Its address.</param>
        /// <param name="link">Its link, or <see langword="null"/>.</param>
        /// <returns>The description.</returns>
        private static JsonObject Meta(string type, string location, ScimLink link)
        {
            return ScimJson.Object
            (
                ("resourceType", type),
                ("created", Moment(link?.Created)),
                ("lastModified", Moment(link?.Updated)),
                ("location", location)
            );
        }

        /// <summary>
        /// Writes a point in time.
        /// </summary>
        /// <param name="moment">The point in time, in UTC.</param>
        /// <returns>The text, or <see langword="null"/>.</returns>
        private static JsonNode Moment(DateTime? moment)
        {
            return moment is { } value ? value.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture) : null;
        }

        /// <summary>
        /// Writes a text.
        /// </summary>
        /// <param name="value">The text.</param>
        /// <returns>The text, or <see langword="null"/> for a blank one.</returns>
        private static JsonNode Text(string value)
        {
            return string.IsNullOrWhiteSpace(value) ? null : value;
        }

        /// <summary>
        /// Writes the one value KleeneStar holds of an attribute that may have several.
        /// </summary>
        /// <param name="value">The value.</param>
        /// <param name="primary">Whether to mark it as the primary one.</param>
        /// <returns>The list, or <see langword="null"/> without a value.</returns>
        private static JsonArray Single(string value, bool primary)
        {
            return string.IsNullOrWhiteSpace(value)
                ? null
                : ScimJson.List([ScimJson.Object(("value", value), ("type", "work"), ("primary", primary ? true : null))]);
        }
    }
}
