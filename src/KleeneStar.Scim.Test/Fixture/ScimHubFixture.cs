using KleeneStar.Core.WebIdentity;
using KleeneStar.Core.WebManager;
using KleeneStar.Model;
using KleeneStar.Model.Entities;
using KleeneStar.Model.Settings;
using KleeneStar.Scim.WebScim;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Configuration;
using System.Collections.Concurrent;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using WebExpress.WebCore;
using WebExpress.WebCore.WebComponent;

namespace KleeneStar.Scim.Test.Fixture
{
    /// <summary>
    /// Wires the core to an isolated in-memory database and sends requests to the server the way an
    /// identity provider does.
    /// </summary>
    internal static class ScimHubFixture
    {
        /// <summary>
        /// The token of the connection <c>entra</c>.
        /// </summary>
        public const string Token = "entra-0123456789-0123456789-0123456789";

        /// <summary>
        /// The token of the connection <c>okta</c>.
        /// </summary>
        public const string OtherToken = "okta-9876543210-9876543210-9876543210";

        /// <summary>
        /// The address of the server.
        /// </summary>
        public const string Address = "https://kleenestar.example.com/scim";

        /// <summary>
        /// The internal administrator.
        /// </summary>
        public static readonly Guid AdminId = Guid.Parse("5C000000-0000-0000-0000-000000000001");

        /// <summary>
        /// Points the model at a new database, builds every manager of the core and seeds an
        /// internal administrator.
        /// </summary>
        /// <param name="database">The database.</param>
        /// <param name="settings">Further settings, by their path below the plugin.</param>
        public static void Initialize(string database, Dictionary<string, string> settings = null)
        {
            ObjectPathIndex.Disable();

            ModelHub.DatabaseSettings = new DatabaseSettings
            {
                Assembly = typeof(ScimHubFixture).Assembly.GetName().Name,
                ConnectionString = database
            };

            foreach (var field in typeof(CoreHub).GetFields(BindingFlags.NonPublic | BindingFlags.Static))
            {
                var ctor = field.FieldType.IsClass && !field.FieldType.IsAbstract && typeof(IComponentManager).IsAssignableFrom(field.FieldType)
                    ? field.FieldType.GetConstructor(BindingFlags.Instance | BindingFlags.NonPublic, null, [typeof(IComponentHub), typeof(IHttpServerContext)], null)
                    : null;

                if (ctor is not null)
                {
                    field.SetValue(null, ctor.Invoke([null, null]));
                }
            }

            CoreHub.AuthenticationSourceManager.Register(new ExternalSource("entra"));

            ScimHub.Settings = Settings(new(settings ?? [])
            {
                ["Connections:entra:AccessToken"] = Token,
                ["Connections:okta:AccessToken"] = OtherToken
            });

            using var db = InMemoryDbContextFactory.Create(database);
            var administrators = new Group(Group.AdministratorsId) { Name = "Administrators" };

            db.Groups.Add(administrators);
            db.Identities.Add(new Identity(AdminId)
            {
                Name = "Administrator",
                UserName = "admin",
                Email = "admin@example.com",
                GroupMemberships = [new IdentityGroupMembership { Group = administrators }]
            });
            db.SaveChanges();
        }

        /// <summary>
        /// Reads settings the way the plugin does.
        /// </summary>
        /// <param name="values">The values by their path.</param>
        /// <returns>The settings.</returns>
        public static ScimSettings Settings(Dictionary<string, string> values)
        {
            return ScimSettings.From(new ConfigurationBuilder().AddInMemoryCollection(values).Build());
        }

        /// <summary>
        /// Sends a request.
        /// </summary>
        /// <param name="method">The method.</param>
        /// <param name="target">The address below that of the server, for example
        /// <c>/Users?filter=userName eq "max"</c>, not encoded.</param>
        /// <param name="body">The body as JSON, or <see langword="null"/>.</param>
        /// <param name="token">The token, or <see langword="null"/> for that of <c>entra</c>.</param>
        /// <returns>The status and the message.</returns>
        public static (int Status, JsonNode Body) Send(string method, string target, string body = null, string token = null)
        {
            var parts = target.Split('?', 2);
            var parameters = parts.Length > 1
                ? parts[1].Split('&').Select(x => x.Split('=', 2)).ToDictionary(x => x[0], x => x[1])
                : [];
            var answer = ScimServer.Handle(new ScimRequest
            (
                method,
                parts[0].Split('/', StringSplitOptions.RemoveEmptyEntries),
                parameters.GetValueOrDefault,
                Encoding.UTF8.GetBytes(body ?? string.Empty),
                token ?? Token,
                Address
            ));

            // through the text, so that a test sees what a client does
            return (answer.Status, answer.Body is null ? null : JsonNode.Parse(answer.Body.ToJsonString()));
        }

        /// <summary>
        /// Creates an account.
        /// </summary>
        /// <param name="userName">The user name.</param>
        /// <param name="externalId">The external id.</param>
        /// <param name="token">The token, or <see langword="null"/> for that of <c>entra</c>.</param>
        /// <returns>The id.</returns>
        public static Guid CreateUser(string userName, string externalId = null, string token = null)
        {
            var (status, body) = Send("POST", "/Users", JsonSerializer.Serialize(new
            {
                schemas = new[] { "urn:ietf:params:scim:schemas:core:2.0:User" },
                externalId = externalId ?? "x-" + userName,
                userName,
                name = new { givenName = "Given", familyName = userName },
                emails = new[] { new { value = userName + "@mail.example.com", type = "work", primary = true } },
                active = true
            }), token);

            Assert.True(status == 201, body?.ToJsonString());

            return Guid.Parse(body["id"].GetValue<string>());
        }

        /// <summary>
        /// Creates a group.
        /// </summary>
        /// <param name="name">The name.</param>
        /// <param name="members">The members.</param>
        /// <returns>The id.</returns>
        public static Guid CreateGroup(string name, params Guid[] members)
        {
            var (status, body) = Send("POST", "/Groups", JsonSerializer.Serialize(new
            {
                externalId = "x-" + name,
                displayName = name,
                members = members.Select(x => new { value = x })
            }));

            Assert.True(status == 201, body?.ToJsonString());

            return Guid.Parse(body["id"].GetValue<string>());
        }

        /// <summary>
        /// Builds the body of a <c>PATCH</c>.
        /// </summary>
        /// <param name="operations">The operations as JSON.</param>
        /// <returns>The body.</returns>
        public static string Patch(params string[] operations)
        {
            return $$"""{"schemas":["urn:ietf:params:scim:api:messages:2.0:PatchOp"],"Operations":[{{string.Join(',', operations)}}]}""";
        }

        /// <summary>
        /// Returns the stored account.
        /// </summary>
        /// <param name="id">The id.</param>
        /// <returns>The account.</returns>
        public static Identity Account(Guid id)
        {
            return CoreHub.IdentityManager.GetIdentity(id);
        }

        /// <summary>
        /// Returns the user names of the members of a group, whatever source they are of.
        /// </summary>
        /// <param name="id">The id of the group.</param>
        /// <returns>The user names, in order.</returns>
        public static IEnumerable<string> Members(Guid id)
        {
            return CoreHub.GroupManager.GetGroup(id).GroupMemberships.Select(x => x.Identity.UserName).Order();
        }

        /// <summary>
        /// A registered source, as an OpenID Connect provider is one.
        /// </summary>
        /// <param name="key">The key.</param>
        private sealed class ExternalSource(string key) : IAuthenticationSource
        {
            /// <summary>
            /// Gets the key.
            /// </summary>
            public string Key => key;

            /// <summary>
            /// Gets the name.
            /// </summary>
            public string Name => key;

            /// <summary>
            /// Gets the order.
            /// </summary>
            public int Order => 1;

            /// <summary>
            /// Gets a value indicating whether the source is external.
            /// </summary>
            public bool IsExternal => true;

            /// <summary>
            /// Gets a value indicating whether the source takes passwords.
            /// </summary>
            public bool AcceptsPassword => false;

            /// <summary>
            /// Gets a value indicating whether the source creates accounts.
            /// </summary>
            public bool Provisions => false;

            /// <summary>
            /// Verifies a password.
            /// </summary>
            /// <param name="account">The account.</param>
            /// <param name="password">The password.</param>
            /// <returns>Always <see langword="false"/>.</returns>
            public bool VerifyPassword(Identity account, string password) => false;
        }
    }

    /// <summary>
    /// The provider the model loads by the fixture's assembly name.
    /// </summary>
    public static class InMemoryDbContextFactory
    {
        private static readonly ConcurrentDictionary<string, DbContextOptions<KleeneStarDbContext>> _options = new();

        /// <summary>
        /// Creates a context over the named in-memory database.
        /// </summary>
        /// <param name="connectionString">The database name.</param>
        /// <returns>The context.</returns>
        public static KleeneStarDbContext Create(string connectionString)
        {
            return new KleeneStarDbContext(_options.GetOrAdd(connectionString, name => new DbContextOptionsBuilder<KleeneStarDbContext>()
                .UseInMemoryDatabase(name)
                .ConfigureWarnings(w => w.Ignore(InMemoryEventId.TransactionIgnoredWarning))
                .Options));
        }
    }
}
