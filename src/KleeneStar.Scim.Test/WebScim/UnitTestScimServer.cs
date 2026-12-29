using KleeneStar.Model;
using KleeneStar.Model.Entities;
using KleeneStar.Scim.Test.Fixture;
using KleeneStar.Scim.WebScim;
using System.Text.Json.Nodes;
using WebExpress.WebCore.WebMessage;
using static KleeneStar.Scim.Test.Fixture.ScimHubFixture;

namespace KleeneStar.Scim.Test.WebScim
{
    /// <summary>
    /// Tests who is answered, how lists are filtered and paged, and what the server says of
    /// itself.
    /// </summary>
    [Collection("NonParallelTests")]
    public class UnitTestScimServer
    {
        /// <summary>
        /// Without a connection the server does not exist; with one every address needs its token.
        /// The framework lets every caller through to the endpoint, since it would take the token for
        /// that of an account, so this is the only check there is.
        /// </summary>
        [Fact]
        public void OnlyTheTokenOfAConnectionIsAnswered()
        {
            Initialize(nameof(OnlyTheTokenOfAConnectionIsAnswered));

            Assert.True(typeof(WebExpress.WebCore.WebEndpoint.IPublicEndpoint).IsAssignableFrom(typeof(global::KleeneStar.Scim.WWW.Api._1_.Scim.Index)));

            foreach (var target in new[] { "/Users", "/Users/" + AdminId, "/Groups", "/ServiceProviderConfig", "/Schemas", "/", "/unknown" })
            {
                foreach (var method in new[] { "GET", "POST", "PUT", "PATCH", "DELETE" })
                {
                    Assert.Equal(401, Send(method, target, "{}", "").Status);
                    Assert.Equal(401, Send(method, target, "{}", Token + "x").Status);
                    Assert.Equal(401, Send(method, target, "{}", Token[..^1]).Status);
                }
            }

            Assert.Equal(200, Send("GET", "/Users").Status);

            ScimHub.Settings = Settings([]);

            Assert.Equal((404, null), Send("GET", "/Users"));
        }

        /// <summary>
        /// A connection that is not safe to use is not used and says why.
        /// </summary>
        /// <param name="key">The key.</param>
        /// <param name="token">The token.</param>
        /// <param name="problem">What keeps it from working.</param>
        [Theory]
        [InlineData("entra", Token, null)]
        [InlineData("local", Token, "scim.problem.local")]
        [InlineData("entra", "", "scim.problem.missing")]
        [InlineData("entra", "short", "scim.problem.short")]
        [InlineData("entra", OtherToken, "scim.problem.shared")]
        public void UnsafeConnectionIsNotUsed(string key, string token, string problem)
        {
            var settings = Settings(new()
            {
                [$"Connections:{key}:AccessToken"] = token,
                ["Connections:okta:AccessToken"] = OtherToken
            });
            var connection = settings.Connections.Single(x => x.Key != "okta");

            Assert.Equal(problem, connection.Problem);
            Assert.Equal(problem is null ? connection : null, settings.Authenticate(token));
        }

        /// <summary>
        /// Lists are filtered, paged in a lasting order and reduced to the attributes asked for.
        /// </summary>
        [Fact]
        public void ListsAreFilteredAndPaged()
        {
            Initialize(nameof(ListsAreFilteredAndPaged), new() { ["MaxResults"] = "3" });

            foreach (var name in new[] { "u5", "u2", "u4", "u1", "u3" })
            {
                CreateUser(name);
            }

            static string[] Names(JsonNode list) => [.. list["Resources"].AsArray().Select(x => x["userName"].GetValue<string>())];

            var all = Send("GET", "/Users").Body;

            Assert.Equal((5, 1, 3), (all["totalResults"].GetValue<int>(), all["startIndex"].GetValue<int>(), all["itemsPerPage"].GetValue<int>()));
            Assert.Equal(["u1", "u2", "u3"], Names(all));
            Assert.Equal(["u4", "u5"], Names(Send("GET", "/Users?startIndex=4&count=10").Body));
            Assert.Equal((5, 0), (Send("GET", "/Users?count=0").Body["totalResults"].GetValue<int>(), Send("GET", "/Users?count=0").Body["Resources"].AsArray().Count));
            Assert.Equal(["u2"], Names(Send("GET", "/Users?filter=userName eq \"U2\"").Body));
            Assert.Equal(["u2"], Names(Send("GET", "/Users?filter=externalId eq \"x-u2\"").Body));
            Assert.Equal(["u3"], Names(Send("GET", "/Users?filter=userName gt \"u2\" and active eq true&count=1").Body));
            Assert.Equal(["u5"], Names(Send("GET", "/Users?filter=emails[type eq \"work\" and value sw \"u5\"]").Body));

            var none = Send("GET", "/Users?filter=userName eq \"nobody\"");

            Assert.Equal((200, 0, 0), (none.Status, none.Body["totalResults"].GetValue<int>(), none.Body["Resources"].AsArray().Count));
            Assert.Equal((400, "invalidFilter"), (Send("GET", "/Users?filter=nonsense").Status, Send("GET", "/Users?filter=nonsense").Body["scimType"].GetValue<string>()));
            Assert.Equal(400, Send("GET", "/Users?count=many").Status);
        }

        /// <summary>
        /// The attributes of the answer are chosen by the request; id and schemas always stay.
        /// </summary>
        [Fact]
        public void AttributesAreChosen()
        {
            Initialize(nameof(AttributesAreChosen));

            var id = CreateUser("max");
            var group = CreateGroup("Team", id);

            static string[] Names(JsonNode resource) => [.. resource.AsObject().Select(x => x.Key).Order(StringComparer.Ordinal)];

            Assert.Equal(["id", "schemas", "userName"], Names(Send("GET", $"/Users/{id}?attributes=USERNAME").Body));
            Assert.Equal("""{"familyName":"max"}""", Send("GET", $"/Users/{id}?attributes=name.familyName").Body["name"].ToJsonString());
            Assert.DoesNotContain("members", Names(Send("GET", $"/Groups/{group}?excludedAttributes=members,id").Body));
            Assert.Contains("id", Names(Send("GET", $"/Groups/{group}?excludedAttributes=members,id").Body));
            Assert.DoesNotContain("members", Names(Send("GET", "/Groups?excludedAttributes=members&filter=displayName eq \"team\"").Body["Resources"][0]));
        }

        /// <summary>
        /// The server describes what it can do; what it cannot is refused by its proper status.
        /// </summary>
        [Fact]
        public void TheServerDescribesItself()
        {
            Initialize(nameof(TheServerDescribesItself));

            var configuration = Send("GET", "/ServiceProviderConfig").Body;

            Assert.True(configuration["patch"]["supported"].GetValue<bool>());
            Assert.True(configuration["filter"]["supported"].GetValue<bool>());
            Assert.False(configuration["bulk"]["supported"].GetValue<bool>());
            Assert.Equal(2, Send("GET", "/ResourceTypes").Body["totalResults"].GetValue<int>());
            Assert.Equal("/Users", Send("GET", "/ResourceTypes/User").Body["endpoint"].GetValue<string>());
            Assert.Equal(3, Send("GET", "/Schemas").Body["totalResults"].GetValue<int>());
            Assert.Equal("Group", Send("GET", "/Schemas/urn:ietf:params:scim:schemas:core:2.0:Group").Body["name"].GetValue<string>());
            Assert.Equal(501, Send("POST", "/Bulk", "{}").Status);
            Assert.Equal(501, Send("GET", "/Me").Status);
            Assert.Equal(405, Send("DELETE", "/Users").Status);
            Assert.Equal(405, Send("POST", "/Schemas", "{}").Status);
            Assert.Equal(404, Send("GET", "/Devices").Status);
            Assert.Equal(404, Send("GET", "/Users/a/b").Status);
        }

        /// <summary>
        /// Every status an answer can have becomes the response of that status, in the media type
        /// of SCIM.
        /// </summary>
        /// <param name="status">The status.</param>
        [Theory]
        [InlineData(200)]
        [InlineData(201)]
        [InlineData(204)]
        [InlineData(400)]
        [InlineData(401)]
        [InlineData(404)]
        [InlineData(405)]
        [InlineData(409)]
        [InlineData(413)]
        [InlineData(500)]
        [InlineData(501)]
        [InlineData(503)]
        public void EveryStatusHasItsResponse(int status)
        {
            var response = (Response)global::KleeneStar.Scim.WWW.Api._1_.Scim.Index.Respond(new ScimAnswer(status, ScimJson.Object(("status", "x"))));

            Assert.Equal(status, response.Status);

            // the framework would replace this one by a page for people
            Assert.IsNotType<ResponseNotFound>(response);
            Assert.Equal("application/scim+json", response.Header.ContentType);
        }

        /// <summary>
        /// The audit log names the connection for every change, the members of a group one by one,
        /// and no token.
        /// </summary>
        [Fact]
        public void ChangesAreAudited()
        {
            Initialize(nameof(ChangesAreAudited));
            ((Core.WebManager.AuditManager)CoreHub.AuditManager).Connect();

            var id = CreateUser("max");
            var group = CreateGroup("Team", id);

            Send("PATCH", "/Users/" + id, Patch("""{"op":"replace","path":"active","value":false}"""));

            var events = CoreHub.AuditManager.GetEvents(new WebExpress.WebIndex.Queries.Query<AuditEvent>()).ToList();

            Assert.All(events, x => Assert.Equal((AuditOrigin.External, "scim:entra"), (x.Origin, x.Agent)));
            Assert.Contains(events, x => x.TargetId == id && x.Action == AuditAction.Updated && x.Deltas.Any(d => d.NewValue == nameof(IdentityState.Disabled)));
            Assert.Contains(events, x => x.TargetId == group && x.Deltas.Any(d => d.Attribute == "member" && d.NewValue == "max"));

            // the member is no attribute of the group, so renaming it does not report it as lost
            Send("PATCH", "/Groups/" + group, Patch("""{"op":"replace","path":"displayName","value":"Team A"}"""));

            var renamed = CoreHub.AuditManager.GetEvents(new WebExpress.WebIndex.Queries.Query<AuditEvent>()).Where(x => x.TargetId == group).MaxBy(x => x.Sequence);

            Assert.Equal(["name"], renamed.Deltas.Select(x => x.Attribute));
        }
    }
}
