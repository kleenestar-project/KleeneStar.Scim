using KleeneStar.Core;
using KleeneStar.Model;
using KleeneStar.Model.Entities;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;

namespace KleeneStar.Scim.WebScim
{
    /// <summary>
    /// Creates, changes and removes groups for an identity provider.
    /// </summary>
    /// <remarks>
    /// A provider maintains the groups it created and their members of its own accounts. It cannot
    /// reach a group that existed before, above all not that of the administrators, by giving one of
    /// its groups the same name.
    /// </remarks>
    internal static class ScimGroups
    {
        /// <summary>
        /// The longest name.
        /// </summary>
        private const int MaxName = 64;

        /// <summary>
        /// Creates a group.
        /// </summary>
        /// <param name="directory">The directory.</param>
        /// <param name="body">The resource.</param>
        /// <returns>The group's id.</returns>
        public static Guid Create(ScimDirectory directory, JsonObject body)
        {
            var group = new Group { State = GroupState.Active };

            Write(directory, group, null, body);

            return group.Id;
        }

        /// <summary>
        /// Replaces a group. A list of members that is missing is an empty one: many providers leave
        /// it out when the last member went, and keeping the members would keep their access.
        /// </summary>
        /// <param name="directory">The directory.</param>
        /// <param name="group">The group.</param>
        /// <param name="body">The resource.</param>
        public static void Replace(ScimDirectory directory, Group group, JsonObject body)
        {
            var resource = directory.Read(group);

            resource.Remove("members");
            ScimPatch.Merge(resource, "replace", body);
            Write(directory, group, directory.GroupLinks[group.Id], resource);
        }

        /// <summary>
        /// Changes attributes of a group.
        /// </summary>
        /// <param name="directory">The directory.</param>
        /// <param name="group">The group.</param>
        /// <param name="body">The operations.</param>
        public static void Patch(ScimDirectory directory, Group group, JsonObject body)
        {
            var resource = directory.Read(group);

            ScimPatch.Apply(resource, body);
            Write(directory, group, directory.GroupLinks[group.Id], resource);
        }

        /// <summary>
        /// Removes a group. What it was granted stays behind, held by nobody.
        /// </summary>
        /// <param name="group">The group.</param>
        public static void Delete(Group group)
        {
            CoreHub.GroupManager.Remove(group.Id);
        }

        /// <summary>
        /// Writes a resource onto its group.
        /// </summary>
        /// <param name="directory">The directory.</param>
        /// <param name="group">The group; a new one has no link.</param>
        /// <param name="link">Its link, or <see langword="null"/> for a new group.</param>
        /// <param name="resource">The resource as it is to be.</param>
        private static void Write(ScimDirectory directory, Group group, ScimLink link, JsonObject resource)
        {
            var name = ScimJson.Text(resource["displayName"]) ?? throw ScimException.Value("displayName is required.");
            var externalId = ScimUsers.ExternalIdOf(resource);
            var renamed = name != group.Name;

            if (renamed && name.Length > MaxName)
            {
                throw ScimException.Value($"displayName of a group has at most {MaxName} characters; '{name}' has {name.Length}.");
            }

            if (renamed && directory.GroupNames.Any(x => x.Id != group.Id && string.Equals(x.Name?.Trim(), name, StringComparison.OrdinalIgnoreCase)))
            {
                throw ScimException.Taken($"A group named '{name}' already exists. A group that this connection did not create is not taken over; rename one of the two.");
            }

            if (externalId is not null && directory.GroupLinks.Values.Any(x => x.GroupId != group.Id && x.ExternalId == externalId))
            {
                throw ScimException.Taken($"Another group has the externalId '{externalId}'.");
            }

            // judged before anything is written, so a refused request changes nothing
            var present = directory.Members(group).Select(x => x.Id).ToHashSet();
            var wanted = Members(directory, resource, present);
            var changed = renamed;

            group.Name = name;

            if (link is null)
            {
                CoreHub.GroupManager.Add(group);
            }
            else if (renamed)
            {
                CoreHub.GroupManager.Update(group);
            }

            changed |= CoreHub.GroupManager.ChangeMembers(group.Id, [.. wanted.Except(present)], [.. present.Except(wanted)]) is not null;

            if (changed || link is null || link.ExternalId != externalId)
            {
                var now = DateTime.UtcNow;

                link ??= new ScimLink { Connection = directory.Connection.Key, GroupId = group.Id, Created = now };
                link.ExternalId = externalId;
                link.Updated = now;
                ModelHub.SetScimLink(link);
            }
        }

        /// <summary>
        /// Reads the members a group is to have.
        /// </summary>
        /// <param name="directory">The directory.</param>
        /// <param name="resource">The resource.</param>
        /// <param name="present">The members it has.</param>
        /// <returns>The accounts.</returns>
        private static HashSet<Guid> Members(ScimDirectory directory, JsonObject resource, HashSet<Guid> present)
        {
            var result = new HashSet<Guid>();
            HashSet<Guid> visible = null;

            foreach (var item in ScimJson.Items(resource["members"]))
            {
                var value = ScimJson.ValueOf(item) ?? throw ScimException.Value("A member needs the id of an account as its value.");

                if (item is JsonObject member && string.Equals(ScimJson.Text(member["type"]), "Group", StringComparison.OrdinalIgnoreCase))
                {
                    throw ScimException.Value("A group cannot be a member of another one; provision its accounts as members.");
                }

                if (!Guid.TryParse(value, out var id) || (!present.Contains(id) && !(visible ??= [.. directory.Users().Select(x => x.Id)]).Contains(id)))
                {
                    throw ScimException.Value($"The member {value} is no account of this connection.");
                }

                result.Add(id);
            }

            return result;
        }
    }
}
