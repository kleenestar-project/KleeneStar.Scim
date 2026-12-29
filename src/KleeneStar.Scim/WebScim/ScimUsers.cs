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
    /// Creates, changes and disables accounts for an identity provider.
    /// </summary>
    /// <remarks>
    /// A change is applied to the resource first and the result is written onto the account, so
    /// <c>POST</c>, <c>PUT</c> and <c>PATCH</c> follow the same rules. An account moves between
    /// active and disabled only: one an administrator locked stays locked, whatever the provider
    /// says. That a disabled account loses its sessions and tokens is the rule of the core, not of
    /// this class.
    /// </remarks>
    internal static class ScimUsers
    {
        /// <summary>
        /// The longest user name.
        /// </summary>
        private const int MaxUserName = 64;

        /// <summary>
        /// The longest e-mail address and external id.
        /// </summary>
        private const int MaxIdentifier = 256;

        /// <summary>
        /// Creates an account, or takes over one that is waiting for its provider: prepared by an
        /// administrator, created by a sign-in, or deleted by the provider before.
        /// </summary>
        /// <param name="directory">The directory.</param>
        /// <param name="body">The resource.</param>
        /// <returns>The account's id.</returns>
        public static Guid Create(ScimDirectory directory, JsonObject body)
        {
            var externalId = ExternalIdOf(body);

            if (externalId is not null && directory.UserLinks.Values.Any(x => x.Deleted is null && x.ExternalId == externalId))
            {
                throw ScimException.Taken($"An account with the externalId '{externalId}' already exists.");
            }

            var userName = ScimJson.Text(body["userName"]) ?? throw ScimException.Value("userName is required.");
            var waiting = Waiting(directory, externalId, userName, ScimJson.Preferred(body["emails"]));
            var account = waiting is { } id ? CoreHub.IdentityManager.GetIdentity(id) : null;

            // a resource that does not say so is active (RFC 7643, 4.1.1)
            if (!body.ContainsKey("active"))
            {
                body["active"] = true;
            }

            if (account is null)
            {
                return Write(directory, null, null, body);
            }

            var resource = directory.Read(account);

            ScimPatch.Merge(resource, "replace", body);

            return Write(directory, account, directory.UserLinks.GetValueOrDefault(account.Id), resource, returning: true);
        }

        /// <summary>
        /// Replaces an account. What the resource does not mention stays: RFC 7644, 3.5.1 leaves
        /// that to the server, and a provider that maintains no phone numbers is not to delete
        /// those people entered themselves.
        /// </summary>
        /// <param name="directory">The directory.</param>
        /// <param name="account">The account.</param>
        /// <param name="body">The resource.</param>
        public static void Replace(ScimDirectory directory, Identity account, JsonObject body)
        {
            var resource = directory.Read(account);

            ScimPatch.Merge(resource, "replace", body);
            Write(directory, account, directory.UserLinks.GetValueOrDefault(account.Id), resource);
        }

        /// <summary>
        /// Changes attributes of an account.
        /// </summary>
        /// <param name="directory">The directory.</param>
        /// <param name="account">The account.</param>
        /// <param name="body">The operations.</param>
        public static void Patch(ScimDirectory directory, Identity account, JsonObject body)
        {
            var resource = directory.Read(account);

            ScimPatch.Apply(resource, body);
            Write(directory, account, directory.UserLinks.GetValueOrDefault(account.Id), resource);
        }

        /// <summary>
        /// Deletes an account for the provider. The account itself stays, disabled and without the
        /// provider's groups, because objects, comments and the audit log name it.
        /// </summary>
        /// <param name="directory">The directory.</param>
        /// <param name="account">The account.</param>
        public static void Delete(ScimDirectory directory, Identity account)
        {
            var groups = account.GroupMemberships
                .Where(x => x.Group is not null && directory.GroupLinks.ContainsKey(x.Group.Id))
                .Select(x => x.Group.Id)
                .ToList();

            // disabled first: should anything after it fail, the account is out already and the
            // provider, which still sees it, asks again
            if (account.State == IdentityState.Active)
            {
                account.State = IdentityState.Disabled;
                CoreHub.IdentityManager.Update(account);
            }

            foreach (var group in groups)
            {
                CoreHub.GroupManager.ChangeMembers(group, null, [account.Id]);
            }

            var now = DateTime.UtcNow;
            var link = directory.UserLinks.GetValueOrDefault(account.Id)
                ?? new ScimLink { Connection = directory.Connection.Key, IdentityId = account.Id, Created = now };

            link.Updated = now;
            link.Deleted = now;
            ModelHub.SetScimLink(link);
        }

        /// <summary>
        /// Joins the parts of a name.
        /// </summary>
        /// <param name="givenName">The given name.</param>
        /// <param name="familyName">The family name.</param>
        /// <returns>The name, or <see langword="null"/> without any part.</returns>
        public static string Compose(string givenName, string familyName)
        {
            var name = string.Join(' ', new[] { givenName, familyName }.Where(x => !string.IsNullOrWhiteSpace(x)));

            return name.Length > 0 ? name : null;
        }

        /// <summary>
        /// Finds the account that is waiting for a resource.
        /// </summary>
        /// <param name="directory">The directory.</param>
        /// <param name="externalId">The external id, or <see langword="null"/>.</param>
        /// <param name="userName">The user name.</param>
        /// <param name="email">The e-mail address, or <see langword="null"/>.</param>
        /// <returns>The account, or <see langword="null"/>.</returns>
        private static Guid? Waiting(ScimDirectory directory, string externalId, string userName, string email)
        {
            // deleted by the provider and now back: only the same external id proves that it is the
            // same person, a user name is given again
            if (externalId is not null && directory.UserLinks.Values.FirstOrDefault(x => x.ExternalId == externalId) is { } link)
            {
                return link.IdentityId;
            }

            var waiting = directory.Users()
                .Where(x => !directory.UserLinks.ContainsKey(x.Id))
                .Where(x => Same(x.UserName, userName) || Same(x.Email, userName) || Same(x.Email, email))
                .ToList();

            return waiting.Count switch
            {
                0 => null,
                1 => waiting[0].Id,
                _ => waiting.Where(x => Same(x.UserName, userName)).Select(x => (Guid?)x.Id).FirstOrDefault()
                    ?? throw ScimException.Taken($"Several accounts of this source could be '{userName}'. An administrator has to give the right one this user name.")
            };
        }

        /// <summary>
        /// Writes a resource onto its account. Everything is judged before anything is written, so
        /// a refused request changes nothing.
        /// </summary>
        /// <param name="directory">The directory.</param>
        /// <param name="account">The account, or <see langword="null"/> for a new one.</param>
        /// <param name="link">Its link, or <see langword="null"/> when it has none.</param>
        /// <param name="resource">The resource as it is to be.</param>
        /// <param name="returning">Whether the provider takes the account over, so that its link is
        /// written even when nothing else changes.</param>
        /// <returns>The account's id.</returns>
        private static Guid Write(ScimDirectory directory, Identity account, ScimLink link, JsonObject resource, bool returning = false)
        {
            var now = DateTime.UtcNow;
            var created = account is null;
            var id = account?.Id ?? Guid.NewGuid();

            account ??= new Identity(id) { Email = string.Empty, State = IdentityState.Active, AuthenticationSource = directory.Connection.Key };

            var before = Snapshot(account);
            var userName = ScimJson.Text(resource["userName"]) ?? throw ScimException.Value("userName is required.");
            var email = ScimJson.Preferred(resource["emails"]) ?? string.Empty;

            // only what changes is judged, so that a value from before the rules, or one that came
            // to be taken since, never keeps an account from being disabled
            var renamed = !string.Equals(userName, account.UserName, StringComparison.Ordinal);
            var moved = !string.Equals(email, account.Email ?? string.Empty, StringComparison.Ordinal);

            if (renamed)
            {
                Check(userName);
            }

            if (moved && email.Length > 0)
            {
                CheckEmail(email);
            }

            var active = Active(resource);
            var given = Clip(ScimJson.Text((resource["name"] as JsonObject)?["givenName"]), 128);
            var family = Clip(ScimJson.Text((resource["name"] as JsonObject)?["familyName"]), 128);
            var externalId = ExternalIdOf(resource);

            if (externalId is not null && directory.UserLinks.Values.Any(x => x.IdentityId != id && x.Deleted is null && x.ExternalId == externalId))
            {
                throw ScimException.Taken($"Another account has the externalId '{externalId}'.");
            }

            // while an account is deleted its logins are free, so one that comes back asks for them
            // again although they are the ones it had
            var back = directory.IsDeleted(id);

            // the last thing judged, because it also writes: it takes the user name from an account
            // the provider deleted
            if (renamed || moved || back)
            {
                Claim(directory, id, renamed || back ? userName : null, (moved || back) && email.Length > 0 ? email : null);
            }

            account.Name = Clip(NameOf(account, link, resource, given, family) ?? userName, 128);
            account.UserName = userName;
            account.Position = Clip(ScimJson.Text(resource["title"]), 128);
            account.Phone = Clip(ScimJson.Preferred(resource["phoneNumbers"]), 64);

            if (moved)
            {
                account.Email = email;
                account.EmailVerified = false;
            }

            var enterprise = resource[ScimSchema.Enterprise] as JsonObject;

            account.Department = Clip(ScimJson.Text(enterprise?["department"]), 128);
            account.CostCenter = Clip(ScimJson.Text(enterprise?["costCenter"]), 64);
            account.PersonnelNumber = Clip(ScimJson.Text(enterprise?["employeeNumber"]), 64);

            account.State = (active, account.State) switch
            {
                (true, IdentityState.Disabled) => IdentityState.Active,
                (false, IdentityState.Active) => IdentityState.Disabled,
                _ => account.State
            };

            var changed = before != Snapshot(account);

            if (created)
            {
                account.Avatar = Icon(id);
                CoreHub.IdentityManager.Add(account);
            }
            else if (changed)
            {
                CoreHub.IdentityManager.Update(account);
            }

            var known = link is not null && !returning && link.ExternalId == externalId && link.GivenName == given && link.FamilyName == family;
            var linked = link?.ExternalId;

            if (!known || changed)
            {
                link ??= new ScimLink { Connection = directory.Connection.Key, IdentityId = id, Created = now };
                link.ExternalId = externalId;
                link.GivenName = given;
                link.FamilyName = family;
                link.Updated = now;

                if (returning)
                {
                    link.Created = now;
                    link.Deleted = null;
                }

                ModelHub.SetScimLink(link);
            }

            if (directory.Connection.SubjectFromExternalId && (linked != externalId || account.ExternalSubject != externalId))
            {
                Bind(directory, account, linked, externalId);
            }

            return id;
        }

        /// <summary>
        /// Makes the external id the subject an account signs in with.
        /// </summary>
        /// <remarks>
        /// An external id the account no longer has must not sign in to it any more: the provider
        /// may give it to somebody else. A subject that was no external id, but bound by a sign-in,
        /// stays until the provider names one.
        /// </remarks>
        /// <param name="directory">The directory.</param>
        /// <param name="account">The account.</param>
        /// <param name="former">The external id it had, or <see langword="null"/>.</param>
        /// <param name="externalId">The external id it has, or <see langword="null"/>.</param>
        private static void Bind(ScimDirectory directory, Identity account, string former, string externalId)
        {
            if (externalId is not null && CoreHub.CredentialManager.LinkExternalSubject(account.Id, externalId))
            {
                return;
            }

            var stale = former is not null && former != externalId && account.ExternalSubject == former;
            var released = !stale || CoreHub.CredentialManager.LinkExternalSubject(account.Id, null);

            if (externalId is not null || !released)
            {
                ScimHub.Log?.Warning($"SCIM connection '{directory.Connection.Key}': the subject of the sign-in of the account '{account.UserName}' could not follow its externalId; the source is not registered, or another account has it.");
            }
        }

        /// <summary>
        /// Derives the display name.
        /// </summary>
        /// <remarks>
        /// A provider that writes a display name decides it. One that maintains only the parts of
        /// the name (Keycloak) expects the display name to follow them, which it does as long as it
        /// is made of them.
        /// </remarks>
        /// <param name="account">The account as it is.</param>
        /// <param name="link">Its link, or <see langword="null"/>.</param>
        /// <param name="resource">The resource as it is to be.</param>
        /// <param name="given">The given name to be.</param>
        /// <param name="family">The family name to be.</param>
        /// <returns>The name, or <see langword="null"/> when the resource has none.</returns>
        private static string NameOf(Identity account, ScimLink link, JsonObject resource, string given, string family)
        {
            var display = ScimJson.Text(resource["displayName"]);
            var composed = Compose(given, family);
            var formatted = ScimJson.Text((resource["name"] as JsonObject)?["formatted"]);
            var former = Compose(link?.GivenName, link?.FamilyName);

            if (display is not null && display != account.Name?.Trim())
            {
                return display;
            }

            if (display is null)
            {
                return (formatted != former ? formatted : null) ?? composed ?? formatted;
            }

            if (link is not null && former != account.Name?.Trim())
            {
                return display;
            }

            return formatted is not null && formatted != (former ?? display) ? formatted
                : composed is not null && composed != former ? composed
                : display;
        }

        /// <summary>
        /// Reads whether an account is to be active.
        /// </summary>
        /// <param name="resource">The resource.</param>
        /// <returns><see langword="true"/> when it is.</returns>
        private static bool Active(JsonObject resource)
        {
            return resource["active"] is { } node
                ? ScimJson.Truth(node) ?? throw ScimException.Value("active is true or false.")
                : throw ScimException.Value("active cannot be removed; it is true or false.");
        }

        /// <summary>
        /// Reads the external id.
        /// </summary>
        /// <param name="resource">The resource.</param>
        /// <returns>The external id, or <see langword="null"/>.</returns>
        internal static string ExternalIdOf(JsonObject resource)
        {
            var externalId = ScimJson.Text(resource["externalId"]);

            return externalId?.Length > MaxIdentifier
                ? throw ScimException.Value($"externalId has at most {MaxIdentifier} characters.")
                : externalId;
        }

        /// <summary>
        /// Refuses a user name KleeneStar cannot hold.
        /// </summary>
        /// <param name="userName">The user name.</param>
        private static void Check(string userName)
        {
            if (userName.Length > MaxUserName)
            {
                throw ScimException.Value($"userName has at most {MaxUserName} characters; '{userName}' has {userName.Length}. Map a shorter attribute.");
            }

            // blanks and separators end a user name where people are mentioned and listed
            if (userName.Any(x => char.IsWhiteSpace(x) || char.IsControl(x) || x is ',' or ';' or ':' or '/' or '\\'))
            {
                throw ScimException.Value($"userName '{userName}' contains a blank or one of , ; : / \\ which a user name cannot have.");
            }
        }

        /// <summary>
        /// Refuses an e-mail address that is none.
        /// </summary>
        /// <param name="email">The e-mail address.</param>
        private static void CheckEmail(string email)
        {
            if (email.Length > MaxIdentifier)
            {
                throw ScimException.Value($"An e-mail address has at most {MaxIdentifier} characters.");
            }

            // an account is also signed in by its address, so one that looks like a user name
            // could stand in the way of another account
            if (email.IndexOf('@') is not > 0 || email.EndsWith('@') || email.Any(x => char.IsWhiteSpace(x) || char.IsControl(x)))
            {
                throw ScimException.Value($"'{email}' is no e-mail address.");
            }
        }

        /// <summary>
        /// Makes sure that nobody else signs in with a user name or an e-mail address, whether it is
        /// the user name or the e-mail address of the other account.
        /// </summary>
        /// <param name="directory">The directory.</param>
        /// <param name="id">The account that gets them.</param>
        /// <param name="userName">The user name, or <see langword="null"/> when it stays.</param>
        /// <param name="email">The e-mail address, or <see langword="null"/> when it stays.</param>
        private static void Claim(ScimDirectory directory, Guid id, string userName, string email)
        {
            foreach (var other in directory.Logins.Where(x => x.Id != id && !directory.IsDeleted(x.Id)))
            {
                var taken = Same(other.UserName, userName) || Same(other.Email, userName) ? userName
                    : Same(other.UserName, email) || Same(other.Email, email) ? email
                    : null;

                if (taken is null)
                {
                    continue;
                }

                throw ScimException.Taken(directory.Sees(other.Id, other.Source)
                    ? $"Another account already signs in as '{taken}'."
                    : $"An account that this connection does not maintain already signs in as '{taken}'. To hand it over, an administrator sets its sign-in to '{directory.Connection.Key}'; it is then taken over with the next attempt.");
            }

            // an account the provider deleted gives its user name to the next one
            foreach (var former in directory.Logins.Where(x => x.Id != id && directory.IsDeleted(x.Id) && Same(x.UserName, userName)).ToList())
            {
                if (CoreHub.IdentityManager.GetIdentity(former.Id) is { } account)
                {
                    account.UserName = null;
                    CoreHub.IdentityManager.Update(account);
                }
            }
        }

        /// <summary>
        /// Compares two logins.
        /// </summary>
        /// <param name="left">The first one.</param>
        /// <param name="right">The second one.</param>
        /// <returns><see langword="true"/> when both are the same, ignoring case.</returns>
        private static bool Same(string left, string right)
        {
            return !string.IsNullOrWhiteSpace(left) && !string.IsNullOrWhiteSpace(right)
                && string.Equals(left.Trim(), right.Trim(), StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// Shortens a text that describes and identifies nothing.
        /// </summary>
        /// <param name="value">The text.</param>
        /// <param name="length">The length.</param>
        /// <returns>The text, at most that long.</returns>
        private static string Clip(string value, int length)
        {
            return value is not null && value.Length > length ? value[..length] : value;
        }

        /// <summary>
        /// Returns what the provider maintains of an account, to see whether it changed.
        /// </summary>
        /// <param name="account">The account.</param>
        /// <returns>The values; a blank text counts as none.</returns>
        private static (string, string, string, string, string, string, string, string, IdentityState) Snapshot(Identity account)
        {
            static string Value(string text) => string.IsNullOrWhiteSpace(text) ? null : text;

            return
            (
                Value(account.Name),
                Value(account.UserName),
                Value(account.Email),
                Value(account.Position),
                Value(account.Phone),
                Value(account.Department),
                Value(account.CostCenter),
                Value(account.PersonnelNumber),
                account.State
            );
        }

        /// <summary>
        /// Draws the picture of a new account.
        /// </summary>
        /// <param name="id">The account.</param>
        /// <returns>The picture, or <see langword="null"/> when the host cannot draw one.</returns>
        private static WebExpress.WebUI.WebIcon.ImageIcon Icon(Guid id)
        {
            try
            {
                return CoreHub.GenerateIcon(id);
            }
            catch (Exception)
            {
                return null;
            }
        }
    }
}
