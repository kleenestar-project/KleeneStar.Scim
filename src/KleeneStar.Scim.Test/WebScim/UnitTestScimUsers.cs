using KleeneStar.Model;
using KleeneStar.Model.Entities;
using KleeneStar.Scim.Test.Fixture;
using KleeneStar.Scim.WebScim;
using System.Text.Json.Nodes;
using static KleeneStar.Scim.Test.Fixture.ScimHubFixture;

namespace KleeneStar.Scim.Test.WebScim
{
    /// <summary>
    /// Tests how a provider creates, changes, disables and deletes accounts, and what is out of
    /// its reach.
    /// </summary>
    [Collection("NonParallelTests")]
    public class UnitTestScimUsers
    {
        /// <summary>
        /// A new account carries every attribute KleeneStar has a place for, belongs to the
        /// source of the connection, and is answered the way it is read later.
        /// </summary>
        [Fact]
        public void CreateMapsEveryAttribute()
        {
            Initialize(nameof(CreateMapsEveryAttribute));

            var (status, body) = Send("POST", "/Users", """
                {
                  "schemas": ["urn:ietf:params:scim:schemas:core:2.0:User", "urn:ietf:params:scim:schemas:extension:enterprise:2.0:User"],
                  "externalId": "701984", "userName": "bjensen@example.com", "password": "secret-that-is-dropped",
                  "name": { "formatted": "Ms. Barbara J Jensen, III", "familyName": "Jensen", "givenName": "Barbara" },
                  "displayName": "Babs Jensen", "title": "Tour Guide", "active": true,
                  "emails": [ { "value": "babs@home.example", "type": "home" }, { "value": "bjensen@example.com", "type": "work", "primary": true } ],
                  "phoneNumbers": [ { "value": "555-555-4444", "type": "mobile" }, { "value": "555-555-5555", "type": "work" } ],
                  "urn:ietf:params:scim:schemas:extension:enterprise:2.0:User": { "employeeNumber": 701984, "costCenter": "4130", "department": "Tour Operations", "manager": { "value": "x" } },
                  "urn:example:params:scim:schemas:extension:custom:2.0:User": { "tag": "701984" }
                }
                """);

            Assert.True(status == 201, body?.ToJsonString());

            var id = Guid.Parse(body["id"].GetValue<string>());
            var account = Account(id);

            Assert.Equal
            (
                ("Babs Jensen", "bjensen@example.com", "bjensen@example.com", "Tour Guide", "555-555-5555", "701984", "4130", "Tour Operations", IdentityState.Active, "entra"),
                (account.Name, account.UserName, account.Email, account.Position, account.Phone, account.PersonnelNumber, account.CostCenter, account.Department, account.State, account.AuthenticationSource)
            );
            Assert.Null(account.PasswordHash);
            Assert.Equal("701984", body["externalId"].GetValue<string>());
            Assert.Equal("Barbara", body["name"]["givenName"].GetValue<string>());
            Assert.True(body["active"].GetValue<bool>());
            Assert.Equal($"{Address}/Users/{id}", body["meta"]["location"].GetValue<string>());
            Assert.DoesNotContain("secret-that-is-dropped", body.ToJsonString());

            var (readStatus, read) = Send("GET", "/Users/" + id);

            Assert.Equal(200, readStatus);
            Assert.True(JsonNode.DeepEquals(body, read), read.ToJsonString());
        }

        /// <summary>
        /// The least a resource can say: a user name.
        /// </summary>
        [Fact]
        public void UserNameSuffices()
        {
            Initialize(nameof(UserNameSuffices));

            var (status, body) = Send("POST", "/Users", """{"userName":"max"}""");
            var account = Account(Guid.Parse(body["id"].GetValue<string>()));

            Assert.Equal(201, status);
            Assert.Equal(("max", "max", string.Empty, IdentityState.Active), (account.Name, account.UserName, account.Email, account.State));
        }

        /// <summary>
        /// Disabling refuses the account and voids its sign-ins and access tokens at once and for
        /// good; activating it again lets it sign in anew. The provider reads the state back.
        /// </summary>
        /// <param name="operation">The operation, as providers write it.</param>
        [Theory]
        [InlineData("""{"op":"replace","path":"active","value":false}""")]
        [InlineData("""{"op":"Replace","path":"active","value":"False"}""")]
        [InlineData("""{"op":"replace","value":{"active":false}}""")]
        [InlineData("""{"op":"add","path":"urn:ietf:params:scim:schemas:core:2.0:User:active","value":false}""")]
        public void DisablingEndsSessionsAndTokens(string operation)
        {
            Initialize(nameof(DisablingEndsSessionsAndTokens) + operation.GetHashCode());

            var id = CreateUser("max");
            var other = CreateUser("erika");

            foreach (var owner in new[] { id, other })
            {
                ModelHub.TouchIdentitySession(new IdentitySession { OwnerId = owner, GrantId = "grant-" + owner, Device = "Windows", Expires = DateTime.UtcNow.AddDays(7), Created = DateTime.UtcNow, LastActive = DateTime.UtcNow });
                ModelHub.Add(new AccessToken { OwnerId = owner, Name = "ci", Prefix = "eyJ", TokenId = "jti-" + owner, Scopes = "read:tickets", Expires = DateTime.UtcNow.AddDays(30) });
            }

            var before = DateTime.UtcNow;
            var (status, body) = Send("PATCH", "/Users/" + id, Patch(operation));

            Assert.Equal(200, status);
            Assert.False(body["active"].GetValue<bool>());
            Assert.Equal(IdentityState.Disabled, Account(id).State);
            Assert.True(Account(id).CredentialsRevoked >= before);
            Assert.Empty(CoreHub.IdentitySessionManager.GetSessions(id));
            Assert.All(CoreHub.AccessTokenManager.GetAccessTokens(id), x => Assert.True(x.Revoked));

            // the other account keeps what it has
            Assert.Single(CoreHub.IdentitySessionManager.GetSessions(other));
            Assert.All(CoreHub.AccessTokenManager.GetAccessTokens(other), x => Assert.False(x.Revoked));
            Assert.Null(Account(other).CredentialsRevoked);

            (status, body) = Send("PATCH", "/Users/" + id, Patch("""{"op":"replace","path":"active","value":true}"""));

            Assert.Equal(200, status);
            Assert.True(body["active"].GetValue<bool>());
            Assert.Equal(IdentityState.Active, Account(id).State);
            Assert.NotNull(Account(id).CredentialsRevoked);
            Assert.All(CoreHub.AccessTokenManager.GetAccessTokens(id), x => Assert.True(x.Revoked));
        }

        /// <summary>
        /// A lock an administrator set is not lifted by the provider.
        /// </summary>
        [Fact]
        public void LockedStaysLocked()
        {
            Initialize(nameof(LockedStaysLocked));

            var id = CreateUser("max");
            var account = Account(id);

            account.State = IdentityState.Locked;
            CoreHub.IdentityManager.Update(account);

            foreach (var value in new[] { "true", "false", "true" })
            {
                var (status, body) = Send("PATCH", "/Users/" + id, Patch($$"""{"op":"replace","path":"active","value":{{value}}}"""));

                Assert.Equal(200, status);
                Assert.False(body["active"].GetValue<bool>());
                Assert.Equal(IdentityState.Locked, Account(id).State);
            }
        }

        /// <summary>
        /// PUT writes what it says and leaves what it does not mention, the state above all; an
        /// explicit null clears.
        /// </summary>
        [Fact]
        public void PutLeavesWhatItDoesNotMention()
        {
            Initialize(nameof(PutLeavesWhatItDoesNotMention));

            var id = CreateUser("max");
            var account = Account(id);

            account.Phone = "4711";
            account.Position = "Clerk";
            account.State = IdentityState.Disabled;
            CoreHub.IdentityManager.Update(account);

            var (status, body) = Send("PUT", "/Users/" + id, """{"id":"ignored","userName":"max","displayName":"Max P.","title":null,"emails":[{"value":"max.new@example.com"}]}""");

            Assert.True(status == 200, body?.ToJsonString());

            account = Account(id);

            Assert.Equal(("Max P.", "max.new@example.com", "4711", null, IdentityState.Disabled), (account.Name, account.Email, account.Phone, account.Position, account.State));
            Assert.Equal("x-max", body["externalId"].GetValue<string>());
        }

        /// <summary>
        /// The display name follows the parts of the name while it is made of them, and stays when
        /// the provider or the person chose another one.
        /// </summary>
        [Fact]
        public void DisplayNameFollowsTheName()
        {
            Initialize(nameof(DisplayNameFollowsTheName));

            var id = CreateUser("max");

            Assert.Equal("Given max", Account(id).Name);

            Send("PATCH", "/Users/" + id, Patch("""{"op":"replace","path":"name.givenName","value":"Max"}""", """{"op":"replace","path":"name.familyName","value":"Power"}"""));
            Assert.Equal("Max Power", Account(id).Name);

            Send("PATCH", "/Users/" + id, Patch("""{"op":"replace","path":"displayName","value":"Maximilian"}"""));
            Assert.Equal("Maximilian", Account(id).Name);

            Send("PATCH", "/Users/" + id, Patch("""{"op":"replace","path":"name.familyName","value":"Mustermann"}"""));
            Assert.Equal("Maximilian", Account(id).Name);
        }

        /// <summary>
        /// Values that would not fit or could be mistaken for the login of somebody else are refused
        /// before anything is written.
        /// </summary>
        /// <param name="body">The resource.</param>
        /// <param name="status">The status.</param>
        /// <param name="type">The error type.</param>
        [Theory]
        [InlineData("""{"displayName":"nobody"}""", 400, "invalidValue")]
        [InlineData("""{"userName":"with blank"}""", 400, "invalidValue")]
        [InlineData("""{"userName":"0123456789012345678901234567890123456789012345678901234567890123456789"}""", 400, "invalidValue")]
        [InlineData("""{"userName":"new","active":"perhaps"}""", 400, "invalidValue")]
        [InlineData("""{"userName":"new","emails":[{"value":"no address"}]}""", 400, "invalidValue")]
        [InlineData("""{"userName":"ADMIN"}""", 409, "uniqueness")]
        [InlineData("""{"userName":"admin@example.com"}""", 409, "uniqueness")]
        [InlineData("""{"userName":"max"}""", 409, "uniqueness")]
        [InlineData("""{"userName":"new","emails":[{"value":"Admin@example.com"}]}""", 409, "uniqueness")]
        [InlineData("""{"userName":"new","emails":[{"value":"max@mail.example.com"}]}""", 409, "uniqueness")]
        [InlineData("""{"userName":"new","externalId":"x-max"}""", 409, "uniqueness")]
        [InlineData("[]", 400, "invalidSyntax")]
        [InlineData("{", 400, "invalidSyntax")]
        [InlineData("", 400, "invalidSyntax")]
        public void InvalidAccountsAreRefused(string body, int status, string type)
        {
            Initialize(nameof(InvalidAccountsAreRefused) + body.GetHashCode());
            CreateUser("max");

            var count = ModelHub.GetIdentityLogins().Count;
            var (answer, error) = Send("POST", "/Users", body);

            Assert.Equal((status, type), (answer, error["scimType"]?.GetValue<string>()));
            Assert.Equal(status.ToString(), error["status"].GetValue<string>());
            Assert.Equal(count, ModelHub.GetIdentityLogins().Count);
        }

        /// <summary>
        /// Internal accounts and those of another provider do not exist for a connection, by any
        /// method.
        /// </summary>
        [Fact]
        public void ForeignAccountsAreUnknown()
        {
            Initialize(nameof(ForeignAccountsAreUnknown));

            var foreign = CreateUser("erika", token: OtherToken);

            foreach (var id in new[] { AdminId, foreign })
            {
                var before = Account(id);

                Assert.Equal(404, Send("GET", "/Users/" + id).Status);
                Assert.Equal(404, Send("PUT", "/Users/" + id, """{"userName":"taken","active":false}""").Status);
                Assert.Equal(404, Send("PATCH", "/Users/" + id, Patch("""{"op":"replace","path":"active","value":false}""")).Status);
                Assert.Equal(404, Send("DELETE", "/Users/" + id).Status);
                Assert.Equal((before.UserName, before.State), (Account(id).UserName, Account(id).State));
            }

            Assert.Equal(0, Send("GET", "/Users").Body["totalResults"].GetValue<int>());
            Assert.Equal(0, Send("GET", "/Users?filter=userName eq \"admin\"").Body["totalResults"].GetValue<int>());
            Assert.Equal(404, Send("GET", "/Users/no-id").Status);
        }

        /// <summary>
        /// An account an administrator prepared for the source is taken over instead of a second
        /// one being created.
        /// </summary>
        [Fact]
        public void PreparedAccountIsTakenOver()
        {
            Initialize(nameof(PreparedAccountIsTakenOver));

            var prepared = new Identity { Name = "Max", UserName = "mpower", Email = "max@example.com", Position = "Clerk", AuthenticationSource = "entra", State = IdentityState.Disabled };

            CoreHub.IdentityManager.Add(prepared);

            var (status, body) = Send("POST", "/Users", """{"userName":"max@example.com","externalId":"e1","name":{"givenName":"Max","familyName":"Power"}}""");
            var account = Account(prepared.Id);

            Assert.Equal((201, prepared.Id.ToString()), (status, body["id"].GetValue<string>()));
            Assert.Equal(("Max Power", "max@example.com", "Clerk", IdentityState.Active), (account.Name, account.UserName, account.Position, account.State));
            Assert.Equal(1, Send("GET", "/Users?filter=externalId eq \"e1\"").Body["totalResults"].GetValue<int>());
        }

        /// <summary>
        /// A deleted account is gone for the provider and stays disabled in KleeneStar; the same
        /// external id brings it back, another person of the same user name gets an account of their
        /// own.
        /// </summary>
        [Fact]
        public void DeletedAccountIsKeptAndComesBackByItsExternalId()
        {
            Initialize(nameof(DeletedAccountIsKeptAndComesBackByItsExternalId));

            var id = CreateUser("max", "e1");
            var group = CreateGroup("Team", id);

            Assert.Equal(204, Send("DELETE", "/Users/" + id).Status);
            Assert.Equal(404, Send("GET", "/Users/" + id).Status);
            Assert.Equal(404, Send("DELETE", "/Users/" + id).Status);
            Assert.Equal(0, Send("GET", "/Users").Body["totalResults"].GetValue<int>());
            Assert.Equal(IdentityState.Disabled, Account(id).State);
            Assert.NotNull(Account(id).CredentialsRevoked);
            Assert.Empty(Members(group));

            // the same person again
            Assert.Equal(id, CreateUser("max", "e1"));
            Assert.Equal(IdentityState.Active, Account(id).State);
            Assert.Equal(200, Send("GET", "/Users/" + id).Status);

            // somebody else who was given the user name
            Send("DELETE", "/Users/" + id);

            var successor = CreateUser("max", "e2");

            Assert.NotEqual(id, successor);
            Assert.Equal((null, IdentityState.Disabled), (Account(id).UserName, Account(id).State));
            Assert.Equal("max", Account(successor).UserName);
        }

        /// <summary>
        /// An account an administrator moved to another source after the provider deleted it is out
        /// of that provider's reach: neither its external id nor its user name leads there, and the
        /// person the provider creates again gets an account of their own.
        /// </summary>
        /// <param name="source">The source it was moved to; <see langword="null"/> for the internal one.</param>
        /// <param name="state">The state the administrator left it in.</param>
        [Theory]
        [InlineData(null, IdentityState.Active)]
        [InlineData(null, IdentityState.Disabled)]
        [InlineData("okta", IdentityState.Active)]
        [InlineData("okta", IdentityState.Disabled)]
        public void MovedAccountIsOutOfReach(string source, IdentityState state)
        {
            Initialize(nameof(MovedAccountIsOutOfReach) + source + state);

            var id = CreateUser("max", "e1");

            Assert.Equal(204, Send("DELETE", "/Users/" + id).Status);
            Move(id, source, state);

            // its logins are taken now, whatever the external id
            Assert.Equal(409, Send("POST", "/Users", """{"userName":"max","externalId":"e1"}""").Status);
            Assert.Equal(409, Send("POST", "/Users", """{"userName":"max","externalId":"e2"}""").Status);
            Assert.Equal(409, Send("POST", "/Users", """{"userName":"new","externalId":"e2","emails":[{"value":"max@mail.example.com"}]}""").Status);

            Assert.NotEqual(id, CreateUser("other", "e1"));

            var account = Account(id);

            Assert.Equal(("max", "max@mail.example.com", state, source), (account.UserName, account.Email, account.State, account.AuthenticationSource));
            Assert.Equal(404, Send("GET", "/Users/" + id).Status);
        }

        /// <summary>
        /// An account moved away without having been deleted does not keep its external id from being
        /// given again.
        /// </summary>
        [Fact]
        public void MovedAccountFreesItsExternalId()
        {
            Initialize(nameof(MovedAccountFreesItsExternalId));

            var id = CreateUser("max", "e1");

            Move(id, null, IdentityState.Active);

            Assert.NotEqual(id, CreateUser("other", "e1"));
            Assert.Equal("max", Account(id).UserName);
        }

        /// <summary>
        /// An account that is handed back to the source is taken over like any other, although the
        /// provider deleted it before it was moved away.
        /// </summary>
        [Fact]
        public void AccountHandedBackIsTakenOver()
        {
            Initialize(nameof(AccountHandedBackIsTakenOver));

            var id = CreateUser("max", "e1");

            Send("DELETE", "/Users/" + id);
            Move(id, null, IdentityState.Active);
            Move(id, "entra", IdentityState.Active);

            Assert.Equal(200, Send("GET", "/Users/" + id).Status);
            Assert.Equal(id, CreateUser("max", "e9"));
        }

        /// <summary>
        /// A refused request writes nothing, also not to the deleted account whose user name it asks
        /// for.
        /// </summary>
        [Fact]
        public void RefusedRequestsChangeNothing()
        {
            Initialize(nameof(RefusedRequestsChangeNothing));

            var former = CreateUser("max", "e1");
            var other = CreateUser("otto", "e2");

            CreateUser("erika", "e3");
            Send("DELETE", "/Users/" + former);

            var rename = """{"op":"replace","path":"userName","value":"max"}""";
            var tooLong = new string('x', 257);

            Assert.Equal(400, Send("POST", "/Users", """{"userName":"max","externalId":"e4","active":"perhaps"}""").Status);
            Assert.Equal(400, Send("PUT", "/Users/" + other, """{"userName":"max","active":"perhaps"}""").Status);
            Assert.Equal(400, Send("PATCH", "/Users/" + other, Patch(rename, $$"""{"op":"replace","path":"externalId","value":"{{tooLong}}"}""")).Status);
            Assert.Equal(409, Send("PATCH", "/Users/" + other, Patch(rename, """{"op":"replace","path":"externalId","value":"e3"}""")).Status);

            Assert.Equal(("max", "otto"), (Account(former).UserName, Account(other).UserName));

            // nothing wrong with it, and the name is free
            Assert.Equal(200, Send("PATCH", "/Users/" + other, Patch(rename)).Status);
            Assert.Equal((null, "max"), (Account(former).UserName, Account(other).UserName));
        }

        /// <summary>
        /// An e-mail address signs in to one account only, so a change to that of another account is
        /// refused, and so is the return of a deleted account whose address somebody else has by now.
        /// </summary>
        [Fact]
        public void TakenEmailIsRefused()
        {
            Initialize(nameof(TakenEmailIsRefused));

            var id = CreateUser("max", "e1");
            var internalId = Guid.NewGuid();

            CoreHub.IdentityManager.Add(new Identity(internalId) { Name = "Erika", UserName = "erika", Email = "erika@example.com" });

            Assert.Equal(409, Send("PATCH", "/Users/" + id, Patch("""{"op":"replace","path":"emails[type eq \"work\"].value","value":"Erika@example.com"}""")).Status);
            Assert.Equal("max@mail.example.com", Account(id).Email);
            Assert.Equal(internalId, CoreHub.IdentityManager.GetIdentityByLogin("erika@example.com").Id);

            Send("DELETE", "/Users/" + id);

            var internalAccount = Account(internalId);

            internalAccount.Email = "max@mail.example.com";
            CoreHub.IdentityManager.Update(internalAccount);

            Assert.Equal(409, Send("POST", "/Users", """{"userName":"max","externalId":"e1","emails":[{"value":"max@mail.example.com"}]}""").Status);
            Assert.Equal(IdentityState.Disabled, Account(id).State);
            Assert.Equal(404, Send("GET", "/Users/" + id).Status);
        }

        /// <summary>
        /// A locked account that was deleted comes back for the provider although nothing else of it
        /// changes.
        /// </summary>
        [Fact]
        public void DeletedLockedAccountComesBackLocked()
        {
            Initialize(nameof(DeletedLockedAccountComesBackLocked));

            var id = CreateUser("max", "e1");
            var account = Account(id);

            account.State = IdentityState.Locked;
            CoreHub.IdentityManager.Update(account);

            Assert.Equal(204, Send("DELETE", "/Users/" + id).Status);
            Assert.Equal(id, CreateUser("max", "e1"));
            Assert.Equal(200, Send("GET", "/Users/" + id).Status);
            Assert.Equal(IdentityState.Locked, Account(id).State);
        }

        /// <summary>
        /// An account keeps being disabled although its user name and its e-mail address were taken by
        /// somebody else in the meantime.
        /// </summary>
        [Fact]
        public void AConflictDoesNotPreventDisabling()
        {
            Initialize(nameof(AConflictDoesNotPreventDisabling));

            var id = CreateUser("max");

            CoreHub.IdentityManager.Add(new Identity { Name = "Other", UserName = "max", Email = "max@mail.example.com" });

            Assert.Equal(200, Send("PATCH", "/Users/" + id, Patch("""{"op":"replace","path":"active","value":false}""")).Status);
            Assert.Equal(IdentityState.Disabled, Account(id).State);
        }

        /// <summary>
        /// A request that changes nothing writes nothing, so that a provider running every few
        /// minutes does not fill the audit log.
        /// </summary>
        [Fact]
        public void UnchangedAccountIsNotWritten()
        {
            Initialize(nameof(UnchangedAccountIsNotWritten));

            var id = CreateUser("max");
            var writes = 0;
            var before = Send("GET", "/Users/" + id).Body;

            CoreHub.IdentityManager.IdentityUpdated += (_, _) => writes++;

            var (status, after) = Send("PUT", "/Users/" + id, before.ToJsonString());

            Assert.Equal((200, 0), (status, writes));
            Assert.True(JsonNode.DeepEquals(before, after), after.ToJsonString());
        }

        /// <summary>
        /// With the option of the connection the external id becomes the subject of the sign-in,
        /// without it the first sign-in links the account.
        /// </summary>
        /// <param name="option">The option.</param>
        /// <param name="expected">The subject.</param>
        [Theory]
        [InlineData("true", "x-max")]
        [InlineData("false", null)]
        public void ExternalIdIsTheSubjectOnDemand(string option, string expected)
        {
            Initialize(nameof(ExternalIdIsTheSubjectOnDemand) + option, new() { ["Connections:entra:SubjectFromExternalId"] = option });

            Assert.Equal(expected, Account(CreateUser("max")).ExternalSubject);
        }

        /// <summary>
        /// An external id that was removed no longer signs in to its former account, but to the one
        /// it is given to next.
        /// </summary>
        /// <param name="method">The method.</param>
        /// <param name="body">The request.</param>
        [Theory]
        [InlineData("PATCH", """{"schemas":["urn:ietf:params:scim:api:messages:2.0:PatchOp"],"Operations":[{"op":"remove","path":"externalId"}]}""")]
        [InlineData("PUT", """{"userName":"max","externalId":null}""")]
        public void RemovedExternalIdIsNoSubject(string method, string body)
        {
            Initialize(nameof(RemovedExternalIdIsNoSubject) + method, new() { ["Connections:entra:SubjectFromExternalId"] = "true" });

            var id = CreateUser("max", "e1");

            // what does not mention the external id leaves both
            Assert.Equal(200, Send("PUT", "/Users/" + id, """{"userName":"max","title":"Clerk"}""").Status);
            Assert.Equal("e1", Account(id).ExternalSubject);

            Assert.Equal(200, Send(method, "/Users/" + id, body).Status);
            Assert.Null(Account(id).ExternalSubject);

            var successor = CreateUser("erika", "e1");

            Assert.Equal("e1", Account(successor).ExternalSubject);
            Assert.Equal(successor, CoreHub.IdentityManager.GetIdentityBySource("entra", "e1").Id);
        }

        /// <summary>
        /// The former external id is given up as the subject also when the new one belongs to the
        /// sign-in of another account.
        /// </summary>
        [Fact]
        public void ReplacedExternalIdIsNoSubject()
        {
            Initialize(nameof(ReplacedExternalIdIsNoSubject), new() { ["Connections:entra:SubjectFromExternalId"] = "true" });

            var id = CreateUser("max", "e1");
            var deleted = CreateUser("erika", "e2");

            Assert.Equal(200, Send("PATCH", "/Users/" + id, Patch("""{"op":"replace","path":"externalId","value":"e3"}""")).Status);
            Assert.Equal("e3", Account(id).ExternalSubject);

            // the deleted account keeps its subject, by which it comes back
            Send("DELETE", "/Users/" + deleted);

            Assert.Equal(200, Send("PATCH", "/Users/" + id, Patch("""{"op":"replace","path":"externalId","value":"e2"}""")).Status);
            Assert.Equal((null, "e2"), (Account(id).ExternalSubject, Account(deleted).ExternalSubject));
        }

        /// <summary>
        /// A subject a sign-in bound is not the provider's: removing the external id leaves it.
        /// </summary>
        /// <param name="option">The option.</param>
        [Theory]
        [InlineData("true")]
        [InlineData("false")]
        public void SubjectOfASignInStays(string option)
        {
            Initialize(nameof(SubjectOfASignInStays) + option, new() { ["Connections:entra:SubjectFromExternalId"] = option });

            var id = CreateUser("max", "e1");

            Assert.True(CoreHub.CredentialManager.LinkExternalSubject(id, "bound-by-sign-in"));
            Assert.Equal(200, Send("PATCH", "/Users/" + id, Patch("""{"op":"remove","path":"externalId"}""")).Status);
            Assert.Equal("bound-by-sign-in", Account(id).ExternalSubject);
        }

        /// <summary>
        /// Moves an account to another source, as an administrator does.
        /// </summary>
        /// <param name="id">The account.</param>
        /// <param name="source">The source; <see langword="null"/> for the internal one.</param>
        /// <param name="state">The state to leave it in.</param>
        private static void Move(Guid id, string source, IdentityState state)
        {
            var account = Account(id);

            account.AuthenticationSource = source;
            account.State = state;
            CoreHub.IdentityManager.Update(account);
        }
    }
}
