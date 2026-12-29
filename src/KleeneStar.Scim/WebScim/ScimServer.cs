using KleeneStar.Core;
using KleeneStar.Model.Entities;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading;

namespace KleeneStar.Scim.WebScim
{
    /// <summary>
    /// A request of an identity provider.
    /// </summary>
    /// <param name="Method">The method, in upper case.</param>
    /// <param name="Path">The segments of the address behind that of the server.</param>
    /// <param name="Parameters">Returns a parameter of the address by its name.</param>
    /// <param name="Body">The body.</param>
    /// <param name="Token">The token presented, or <see langword="null"/>.</param>
    /// <param name="Address">The address of the server.</param>
    /// <param name="ClientAddress">The address the request came from, for the audit log.</param>
    internal sealed record ScimRequest(string Method, IReadOnlyList<string> Path, Func<string, string> Parameters, byte[] Body, string Token, string Address, string ClientAddress = null);

    /// <summary>
    /// The answer to a request.
    /// </summary>
    /// <param name="Status">The HTTP status.</param>
    /// <param name="Body">The message, or <see langword="null"/>.</param>
    /// <param name="Location">The address of a new resource, or <see langword="null"/>.</param>
    internal sealed record ScimAnswer(int Status, JsonObject Body = null, string Location = null);

    /// <summary>
    /// The SCIM 2.0 server (RFC 7643 and RFC 7644): decides who asks, what for, and answers.
    /// </summary>
    internal static class ScimServer
    {
        /// <summary>
        /// The largest body accepted; a group of ten thousand members takes about one megabyte.
        /// </summary>
        public const int MaxBody = 4 * 1024 * 1024;

        /// <summary>
        /// The lock writing requests share across replicas.
        /// </summary>
        private const string LockName = "kleenestar.scim.write";

        private static readonly TimeSpan _lockLifetime = TimeSpan.FromMinutes(2);
        private static readonly TimeSpan _lockTimeout = TimeSpan.FromSeconds(20);
        private static readonly Lock _gate = new();

        /// <summary>
        /// Answers a request.
        /// </summary>
        /// <param name="request">The request.</param>
        /// <returns>The answer.</returns>
        public static ScimAnswer Handle(ScimRequest request)
        {
            var settings = ScimHub.Settings;

            // an installation that did not set anything up shows nothing
            if (settings.Connections.Count == 0)
            {
                return new ScimAnswer(404);
            }

            try
            {
                if (settings.Authenticate(request.Token) is not { } connection)
                {
                    if (request.Token is not null)
                    {
                        ScimHub.Log?.Warning($"A SCIM request from {request.ClientAddress ?? "an unknown address"} was refused: its token is that of no usable connection.");
                    }

                    throw new ScimException(401, null, "The access token of a connection is required.");
                }

                if (request.Body?.Length > MaxBody)
                {
                    throw new ScimException(413, null, $"A request has at most {MaxBody} bytes.");
                }

                return request.Path.Count == 0
                    ? throw new ScimException(404, null, "The resource type is missing, for example /Users.")
                    : Route(request, settings, connection);
            }
            catch (ScimException ex)
            {
                return Refuse(ex.Status, ex.Type, ex.Message);
            }
            catch (Exception ex)
            {
                ScimHub.Log?.Exception(ex);

                // the reason stands in the log of the server; it may name what is no business of
                // the provider
                return Refuse(500, null, "The request failed; the log of KleeneStar names the reason.");
            }
        }

        /// <summary>
        /// Builds the answer to a refused request.
        /// </summary>
        /// <param name="status">The HTTP status.</param>
        /// <param name="type">The error type, or <see langword="null"/>.</param>
        /// <param name="detail">What is wrong.</param>
        /// <returns>The answer.</returns>
        private static ScimAnswer Refuse(int status, string type, string detail)
        {
            return new ScimAnswer(status, ScimJson.Object
            (
                ("schemas", ScimJson.List([ScimSchema.Error])),
                ("status", status.ToString(System.Globalization.CultureInfo.InvariantCulture)),
                ("scimType", type),
                ("detail", detail)
            ));
        }

        /// <summary>
        /// Leads a request to what it asks for.
        /// </summary>
        /// <param name="request">The request.</param>
        /// <param name="settings">The settings.</param>
        /// <param name="connection">The connection it belongs to.</param>
        /// <returns>The answer.</returns>
        private static ScimAnswer Route(ScimRequest request, ScimSettings settings, ScimConnection connection)
        {
            var type = request.Path[0].ToLowerInvariant();
            var id = request.Path.Count > 1 ? request.Path[1] : null;
            var query = new ScimQuery(request.Parameters, settings.MaxResults);

            if (request.Path.Count > 2 || id is ".search")
            {
                throw id is ".search"
                    ? new ScimException(501, null, "Searching by POST is not supported; use GET with a filter.")
                    : new ScimException(404, null, "There is no such address.");
            }

            switch (type)
            {
                case "users":
                    return id is null ? Users(request, connection, query) : User(request, connection, query, id);

                case "groups":
                    return id is null ? Groups(request, connection, query) : Group(request, connection, query, id);

                case "serviceproviderconfig" when id is null:
                    Demand(request, "GET");

                    return new ScimAnswer(200, ScimDiscovery.Configuration(request.Address, settings.MaxResults));

                case "resourcetypes":
                    return Describe(request, ScimDiscovery.Types(request.Address), id);

                case "schemas":
                    return Describe(request, ScimDiscovery.Schemas(request.Address), id);

                case "bulk":
                case "me":
                case ".search":
                    throw new ScimException(501, null, $"/{request.Path[0]} is not supported.");

                default:
                    throw new ScimException(404, null, $"There is no resource type '{request.Path[0]}'.");
            }
        }

        /// <summary>
        /// Lists accounts or creates one.
        /// </summary>
        /// <param name="request">The request.</param>
        /// <param name="connection">The connection.</param>
        /// <param name="query">What is asked of the answer.</param>
        /// <returns>The answer.</returns>
        private static ScimAnswer Users(ScimRequest request, ScimConnection connection, ScimQuery query)
        {
            Demand(request, "GET", "POST");

            if (request.Method == "POST")
            {
                var body = ScimJson.Parse(request.Body);

                return Write(request, connection, directory => Created(request, query, "Users", ScimUsers.Create(directory, body), new ScimDirectory(connection, request.Address).ReadUsers));
            }

            var directory = new ScimDirectory(connection, request.Address);

            return new ScimAnswer(200, query.List
            (
                [.. directory.Users().Select(x => new ScimCandidate(x.Id, "userName", Blank(x.UserName), directory.UserLinks.GetValueOrDefault(x.Id)?.ExternalId))],
                directory.ReadUsers
            ));
        }

        /// <summary>
        /// Answers with an account, changes it or deletes it.
        /// </summary>
        /// <param name="request">The request.</param>
        /// <param name="connection">The connection.</param>
        /// <param name="query">What is asked of the answer.</param>
        /// <param name="id">The id of the account.</param>
        /// <returns>The answer.</returns>
        private static ScimAnswer User(ScimRequest request, ScimConnection connection, ScimQuery query, string id)
        {
            Demand(request, "GET", "PUT", "PATCH", "DELETE");

            if (request.Method == "GET")
            {
                var directory = new ScimDirectory(connection, request.Address);

                return new ScimAnswer(200, query.Choose(directory.Read(directory.User(id))));
            }

            var body = request.Method == "DELETE" ? null : ScimJson.Parse(request.Body);

            return Write(request, connection, directory =>
            {
                var account = directory.User(id);

                switch (request.Method)
                {
                    case "PUT":
                        ScimUsers.Replace(directory, account, body);
                        break;

                    case "PATCH":
                        ScimUsers.Patch(directory, account, body);
                        break;

                    default:
                        ScimUsers.Delete(directory, account);

                        return new ScimAnswer(204);
                }

                var after = new ScimDirectory(connection, request.Address);

                return new ScimAnswer(200, query.Choose(after.Read(after.User(id))));
            });
        }

        /// <summary>
        /// Lists groups or creates one.
        /// </summary>
        /// <param name="request">The request.</param>
        /// <param name="connection">The connection.</param>
        /// <param name="query">What is asked of the answer.</param>
        /// <returns>The answer.</returns>
        private static ScimAnswer Groups(ScimRequest request, ScimConnection connection, ScimQuery query)
        {
            Demand(request, "GET", "POST");

            if (request.Method == "POST")
            {
                var body = ScimJson.Parse(request.Body);

                return Write(request, connection, directory => Created(request, query, "Groups", ScimGroups.Create(directory, body), new ScimDirectory(connection, request.Address).ReadGroups));
            }

            var directory = new ScimDirectory(connection, request.Address);

            return new ScimAnswer(200, query.List
            (
                [.. directory.Groups().Select(x => new ScimCandidate(x.Id, "displayName", x.Name, directory.GroupLinks[x.Id].ExternalId))],
                directory.ReadGroups
            ));
        }

        /// <summary>
        /// Answers with a group, changes it or deletes it.
        /// </summary>
        /// <param name="request">The request.</param>
        /// <param name="connection">The connection.</param>
        /// <param name="query">What is asked of the answer.</param>
        /// <param name="id">The id of the group.</param>
        /// <returns>The answer.</returns>
        private static ScimAnswer Group(ScimRequest request, ScimConnection connection, ScimQuery query, string id)
        {
            Demand(request, "GET", "PUT", "PATCH", "DELETE");

            if (request.Method == "GET")
            {
                var directory = new ScimDirectory(connection, request.Address);

                return new ScimAnswer(200, query.Choose(directory.Read(directory.Group(id))));
            }

            var body = request.Method == "DELETE" ? null : ScimJson.Parse(request.Body);

            return Write(request, connection, directory =>
            {
                var group = directory.Group(id);

                switch (request.Method)
                {
                    case "PUT":
                        ScimGroups.Replace(directory, group, body);
                        break;

                    case "PATCH":
                        ScimGroups.Patch(directory, group, body);

                        // a list of all members is of no use to whoever added one of them; Microsoft
                        // Entra ID expects no body here
                        if (!query.Chooses)
                        {
                            return new ScimAnswer(204);
                        }

                        break;

                    default:
                        ScimGroups.Delete(group);

                        return new ScimAnswer(204);
                }

                var after = new ScimDirectory(connection, request.Address);

                return new ScimAnswer(200, query.Choose(after.Read(after.Group(id))));
            });
        }

        /// <summary>
        /// Answers with a description of the server.
        /// </summary>
        /// <param name="request">The request.</param>
        /// <param name="resources">The descriptions.</param>
        /// <param name="id">The one asked for, or <see langword="null"/> for all.</param>
        /// <returns>The answer.</returns>
        private static ScimAnswer Describe(ScimRequest request, IEnumerable<JsonObject> resources, string id)
        {
            Demand(request, "GET");

            var all = resources.ToList();

            return new ScimAnswer(200, id is null
                ? ScimQuery.Message(all.Count, 1, all)
                : all.Find(x => string.Equals(ScimJson.Text(x["id"]), id, StringComparison.OrdinalIgnoreCase)) ?? throw ScimException.Unknown(id));
        }

        /// <summary>
        /// Builds the answer to a creation.
        /// </summary>
        /// <param name="request">The request.</param>
        /// <param name="query">What is asked of the answer.</param>
        /// <param name="type">The address of the type.</param>
        /// <param name="id">The new resource.</param>
        /// <param name="read">Reads it.</param>
        /// <returns>The answer.</returns>
        private static ScimAnswer Created(ScimRequest request, ScimQuery query, string type, Guid id, Func<IEnumerable<Guid>, IEnumerable<JsonObject>> read)
        {
            return new ScimAnswer(201, query.Choose(read([id]).First()), $"{request.Address}/{type}/{id}");
        }

        /// <summary>
        /// Runs a request that changes something: one at a time, because whether a name is free is
        /// asked before it is taken; recorded in the audit log under the name of the connection.
        /// </summary>
        /// <param name="request">The request.</param>
        /// <param name="connection">The connection.</param>
        /// <param name="change">What it does with the directory as it is then.</param>
        /// <returns>The answer.</returns>
        private static ScimAnswer Write(ScimRequest request, ScimConnection connection, Func<ScimDirectory, ScimAnswer> change)
        {
            if (!_gate.TryEnter(_lockTimeout))
            {
                throw Busy();
            }

            try
            {
                var cluster = CoreHub.ComponentHub?.ClusterManager;

                using var held = cluster?.IsClustered == true ? cluster.Lock(LockName, _lockLifetime, _lockTimeout) ?? throw Busy() : null;
                using var silent = CoreHub.BeginSilentNotifications();
                using var activity = CoreHub.AuditManager?.BeginActivity(AuditOrigin.External, Guid.Empty, "scim:" + connection.Key, request.ClientAddress);

                return change(new ScimDirectory(connection, request.Address));
            }
            finally
            {
                _gate.Exit();
            }
        }

        /// <summary>
        /// Refuses a method the address does not know.
        /// </summary>
        /// <param name="request">The request.</param>
        /// <param name="methods">The methods it knows.</param>
        private static void Demand(ScimRequest request, params string[] methods)
        {
            if (!methods.Contains(request.Method))
            {
                throw new ScimException(405, null, $"/{string.Join('/', request.Path)} answers {string.Join(", ", methods)}.");
            }
        }

        /// <summary>
        /// Asks the provider to try again.
        /// </summary>
        /// <returns>The exception.</returns>
        private static ScimException Busy()
        {
            return new ScimException(503, null, "Another change is in progress; try again.");
        }

        /// <summary>
        /// Reads a blank text as none.
        /// </summary>
        /// <param name="value">The text.</param>
        /// <returns>The text, or <see langword="null"/>.</returns>
        private static string Blank(string value)
        {
            return string.IsNullOrWhiteSpace(value) ? null : value;
        }
    }
}
