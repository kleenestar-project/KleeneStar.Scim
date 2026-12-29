using KleeneStar.Model.Entities;
using KleeneStar.Scim.Test.Fixture;
using static KleeneStar.Scim.Test.Fixture.ScimHubFixture;

namespace KleeneStar.Scim.Test.WebScim
{
    /// <summary>
    /// Plays the requests identity providers send, in their order and spelling: creating,
    /// changing and disabling an account and maintaining a group. The requests of Microsoft Entra
    /// ID are those of its documentation.
    /// </summary>
    [Collection("NonParallelTests")]
    public class UnitTestScimProviders
    {
        /// <summary>
        /// Microsoft Entra ID, with the operators in capitals, the state as a text and the members
        /// removed by a list.
        /// </summary>
        [Fact]
        public void MicrosoftEntra()
        {
            Initialize(nameof(MicrosoftEntra));

            // the test of the connection looks a user up that does not exist
            var probe = Send("GET", "/Users?filter=userName eq \"6ad3b7f5-0d1e-4c5a-9d4e-2f2b7c0d1a11\"");

            Assert.Equal((200, 0), (probe.Status, probe.Body["totalResults"].GetValue<int>()));

            var (status, body) = Send("POST", "/Users", """
                {"schemas":["urn:ietf:params:scim:schemas:core:2.0:User","urn:ietf:params:scim:schemas:extension:enterprise:2.0:User"],"externalId":"0a21f0f2-8d2a-4f8e-bf98-7363c4aed4ef","userName":"Test_User_ab6490ee@testuser.com","active":true,"emails":[{"primary":true,"type":"work","value":"Test_User_fd0ea19b@testuser.com"}],"meta":{"resourceType":"User"},"name":{"formatted":"givenName familyName","familyName":"familyName","givenName":"givenName"},"roles":[]}
                """);

            Assert.Equal(201, status);

            var id = Guid.Parse(body["id"].GetValue<string>());

            Assert.Equal("givenName familyName", Account(id).Name);
            Assert.Equal(1, Send("GET", "/Users?filter=userName eq \"test_user_ab6490ee@testuser.com\"").Body["totalResults"].GetValue<int>());

            Assert.Equal(200, Send("PATCH", "/Users/" + id, Patch
            (
                """{"op":"Replace","path":"emails[type eq \"work\"].value","value":"updatedEmail@microsoft.com"}""",
                """{"op":"Replace","path":"name.familyName","value":"updatedFamilyName"}""",
                """{"op":"Add","path":"urn:ietf:params:scim:schemas:extension:enterprise:2.0:User:department","value":"Sales"}""",
                """{"op":"Add","path":"phoneNumbers[type eq \"work\"].value","value":"555"}""",
                """{"op":"Add","path":"urn:ietf:params:scim:schemas:extension:enterprise:2.0:User:manager","value":"x"}"""
            )).Status);

            var account = Account(id);

            Assert.Equal(("updatedEmail@microsoft.com", "givenName updatedFamilyName", "Sales", "555"), (account.Email, account.Name, account.Department, account.Phone));

            Assert.Equal(200, Send("PATCH", "/Users/" + id, Patch("""{"op":"Replace","path":"userName","value":"5b50642d@testuser.com"}""")).Status);
            Assert.Equal("5b50642d@testuser.com", Account(id).UserName);

            // the form with the flag aadOptscim062020
            Assert.Equal(200, Send("PATCH", "/Users/" + id, Patch("""{"op":"replace","value":{"displayName":"Bjfe","name.givenName":"Kjfe","urn:ietf:params:scim:schemas:extension:enterprise:2.0:User:department":"Support"}}""")).Status);
            Assert.Equal(("Bjfe", "Support"), (Account(id).Name, Account(id).Department));

            (status, body) = Send("POST", "/Groups", """
                {"schemas":["urn:ietf:params:scim:schemas:core:2.0:Group","http://schemas.microsoft.com/2006/11/ResourceManagement/ADSCIM/2.0/Group"],"externalId":"8aa1a0c0-c4c3-4bc0-b4a5-2ef676900159","displayName":"displayName","meta":{"resourceType":"Group"}}
                """);

            Assert.Equal(201, status);
            Assert.Empty(body["members"].AsArray());

            var group = Guid.Parse(body["id"].GetValue<string>());

            Assert.Equal(204, Send("PATCH", "/Groups/" + group, Patch($$"""{"op":"Add","path":"members","value":[{"$ref":null,"value":"{{id}}"}]}""")).Status);
            Assert.Single(Members(group));
            Assert.Equal(204, Send("PATCH", "/Groups/" + group, Patch($$"""{"op":"Remove","path":"members","value":[{"$ref":null,"value":"{{id}}"}]}""")).Status);
            Assert.Empty(Members(group));
            Assert.Equal(204, Send("PATCH", "/Groups/" + group, Patch("""{"op":"Replace","path":"displayName","value":"1879db59updatedDisplayName"}""")).Status);

            Assert.Equal(200, Send("PATCH", "/Users/" + id, Patch("""{"op":"Replace","path":"active","value":"False"}""")).Status);
            Assert.Equal(IdentityState.Disabled, Account(id).State);
            Assert.Equal(1, Send("GET", "/Users?filter=userName eq \"5b50642d@testuser.com\"").Body["totalResults"].GetValue<int>());

            Assert.Equal(204, Send("DELETE", "/Users/" + id).Status);
            Assert.Equal(204, Send("DELETE", "/Groups/" + group).Status);
        }

        /// <summary>
        /// Okta: reads the whole resource and writes it back, disables by a patch without a path, and
        /// names the group once more inside of it.
        /// </summary>
        [Fact]
        public void Okta()
        {
            Initialize(nameof(Okta));

            Assert.Equal(0, Send("GET", "/Users?filter=userName eq \"test.user@okta.local\"&startIndex=1&count=100").Body["totalResults"].GetValue<int>());

            var (status, body) = Send("POST", "/Users", """
                {"schemas":["urn:ietf:params:scim:schemas:core:2.0:User"],"userName":"test.user@okta.local","name":{"givenName":"Test","familyName":"User"},"emails":[{"primary":true,"value":"test.user@okta.local","type":"work"}],"displayName":"Test User","locale":"en-US","externalId":"00ujl29u0le5T6Aj10h7","groups":[],"password":"1mz050nq","active":true}
                """);

            Assert.Equal(201, status);

            var id = Guid.Parse(body["id"].GetValue<string>());

            body["name"]["givenName"] = "Another";
            body["displayName"] = "Another User";

            Assert.Equal(200, Send("PUT", "/Users/" + id, body.ToJsonString()).Status);
            Assert.Equal("Another User", Account(id).Name);

            (status, body) = Send("POST", "/Groups", """{"schemas":["urn:ietf:params:scim:schemas:core:2.0:Group"],"displayName":"Test SCIMv2","members":[]}""");
            Assert.Equal(201, status);

            var group = body["id"].GetValue<string>();

            Assert.Equal(204, Send("PATCH", "/Groups/" + group, Patch($$"""{"op":"replace","value":{"id":"{{group}}","displayName":"Test SCIMv0"} }""")).Status);
            Assert.Equal(204, Send("PATCH", "/Groups/" + group, Patch
            (
                $$"""{"op":"remove","path":"members[value eq \"{{Guid.NewGuid()}}\"]"}""",
                $$"""{"op":"add","path":"members","value":[{"value":"{{id}}","display":"test.user@okta.local"}]}"""
            )).Status);
            Assert.Equal("Test SCIMv0", CoreHub.GroupManager.GetGroup(Guid.Parse(group)).Name);
            Assert.Equal(["test.user@okta.local"], Members(Guid.Parse(group)));

            Assert.Equal(200, Send("PATCH", "/Users/" + id, Patch("""{"op":"replace","value":{"active":false}}""")).Status);
            Assert.Equal(IdentityState.Disabled, Account(id).State);
        }

        /// <summary>
        /// Keycloak with its extension for outgoing SCIM: chooses the attributes of its lookups,
        /// addresses the e-mail as the primary one, and writes empty texts for what is missing.
        /// </summary>
        [Fact]
        public void Keycloak()
        {
            Initialize(nameof(Keycloak));

            Assert.Equal(0, Send("GET", "/Users?filter=externalId eq \"kc-1\"&attributes=id,externalId").Body["totalResults"].GetValue<int>());

            var (status, body) = Send("POST", "/Users", """
                {"schemas":["urn:ietf:params:scim:schemas:core:2.0:User"],"externalId":"kc-1","userName":"max","name":{"givenName":"Max","familyName":"Power"},"emails":[{"value":"","type":"work","primary":true}],"active":true}
                """);

            Assert.Equal(201, status);

            var id = Guid.Parse(body["id"].GetValue<string>());
            var found = Send("GET", "/Users?filter=externalId eq \"kc-1\"&attributes=id,externalId").Body["Resources"][0];

            Assert.Equal((id.ToString(), "kc-1"), (found["id"].GetValue<string>(), found["externalId"].GetValue<string>()));
            Assert.Null(found["userName"]);

            static string Update(string family, string email, string active) => Patch
            (
                """{"op":"add","path":"externalId","value":"kc-1"}""",
                """{"op":"replace","path":"name.givenName","value":"Max"}""",
                $$"""{"op":"replace","path":"name.familyName","value":"{{family}}"}""",
                $$"""{"op":"replace","path":"emails[primary eq true].value","value":"{{email}}"}""",
                $$"""{"op":"replace","path":"active","value":{{active}}}"""
            );

            Assert.Equal(200, Send("PATCH", "/Users/" + id, Update("Mustermann", "max@example.com", "true")).Status);
            Assert.Equal(("Max Mustermann", "max@example.com"), (Account(id).Name, Account(id).Email));

            Assert.Equal(200, Send("PATCH", "/Users/" + id, Update("", "", "false")).Status);
            Assert.Equal(("Max", string.Empty, IdentityState.Disabled), (Account(id).Name, Account(id).Email, Account(id).State));
        }

        /// <summary>
        /// A patch that cannot be applied is refused by the error of the specification and leaves
        /// the account as it was, also when an operation before it was fine.
        /// </summary>
        /// <param name="operation">The operation.</param>
        /// <param name="type">The error type.</param>
        [Theory]
        [InlineData("""{"op":"move","path":"title","value":"x"}""", "invalidSyntax")]
        [InlineData("""{"op":"remove"}""", "noTarget")]
        [InlineData("""{"op":"replace","value":"x"}""", "invalidValue")]
        [InlineData("""{"op":"replace","path":"id","value":"x"}""", "mutability")]
        [InlineData("""{"op":"add","path":"groups","value":[{"value":"x"}]}""", "mutability")]
        [InlineData("""{"op":"replace","path":"emails[type eq \"work\"","value":"x"}""", "invalidPath")]
        [InlineData("""{"op":"replace","path":"emails[type eq \"work\"]value","value":"x"}""", "invalidPath")]
        [InlineData("""{"op":"replace","path":"title[type eq \"work\"]","value":"x"}""", "invalidPath")]
        [InlineData("""{"op":"replace","path":"na me","value":"x"}""", "invalidPath")]
        [InlineData("""{"op":"replace","path":"emails[type co \"wo\" and value pr and type eq \"x\"].value","value":"x"}""", "noTarget")]
        [InlineData("""{"op":"remove","path":"userName"}""", "invalidValue")]
        [InlineData("""{"op":"remove","path":"active"}""", "invalidValue")]
        public void PatchIsAppliedAsAWholeOrNotAtAll(string operation, string type)
        {
            Initialize(nameof(PatchIsAppliedAsAWholeOrNotAtAll) + operation.GetHashCode());

            var id = CreateUser("max");
            var (status, error) = Send("PATCH", "/Users/" + id, Patch("""{"op":"replace","path":"title","value":"Boss"}""", operation));

            Assert.Equal((400, type), (status, error["scimType"].GetValue<string>()));
            Assert.Null(Account(id).Position);
        }
    }
}
