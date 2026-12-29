using KleeneStar.Model.Entities;
using KleeneStar.Scim.Test.Fixture;
using static KleeneStar.Scim.Test.Fixture.ScimHubFixture;

namespace KleeneStar.Scim.Test.WebScim
{
    /// <summary>
    /// Tests how a provider maintains groups, and which ones it cannot reach.
    /// </summary>
    [Collection("NonParallelTests")]
    public class UnitTestScimGroups
    {
        /// <summary>
        /// A group is created with its members, renamed, changed member by member and removed.
        /// </summary>
        [Fact]
        public void GroupLivesFromCreationToRemoval()
        {
            Initialize(nameof(GroupLivesFromCreationToRemoval));

            Guid max = CreateUser("max"), erika = CreateUser("erika"), paul = CreateUser("paul");
            var id = CreateGroup("Team", max, erika);

            Assert.Equal(["erika", "max"], Members(id));

            var (status, body) = Send("GET", "/Groups/" + id);

            Assert.Equal((200, "Team", "x-Team"), (status, body["displayName"].GetValue<string>(), body["externalId"].GetValue<string>()));
            Assert.Equal([erika, max], body["members"].AsArray().Select(x => Guid.Parse(x["value"].GetValue<string>())));

            Assert.Equal(204, Send("PATCH", "/Groups/" + id, Patch("""{"op":"replace","path":"displayName","value":"Team A"}""")).Status);
            Assert.Equal("Team A", CoreHub.GroupManager.GetGroup(id).Name);
            Assert.Equal(["erika", "max"], Members(id));

            Assert.Equal(204, Send("PATCH", "/Groups/" + id, Patch($$"""{"op":"add","path":"members","value":[{"value":"{{paul}}"},{"value":"{{max}}"}]}""")).Status);
            Assert.Equal(["erika", "max", "paul"], Members(id));

            Assert.Equal(204, Send("PATCH", "/Groups/" + id, Patch($$"""{"op":"remove","path":"members[value eq \"{{max}}\"]"}""")).Status);
            Assert.Equal(["erika", "paul"], Members(id));

            // the groups an account belongs to stand in its resource
            Assert.Equal("Team A", Send("GET", "/Users/" + paul).Body["groups"][0]["display"].GetValue<string>());

            Assert.Equal(204, Send("DELETE", "/Groups/" + id).Status);
            Assert.Null(CoreHub.GroupManager.GetGroup(id));
            Assert.Equal(404, Send("GET", "/Groups/" + id).Status);
            Assert.Equal(IdentityState.Active, Account(paul).State);
        }

        /// <summary>
        /// PUT states the members completely: a list that is missing or empty takes everybody out.
        /// </summary>
        /// <param name="members">The members of the request.</param>
        [Theory]
        [InlineData("")]
        [InlineData(""","members":[]""")]
        [InlineData(""","members":null""")]
        public void PutWithoutMembersEmptiesTheGroup(string members)
        {
            Initialize(nameof(PutWithoutMembersEmptiesTheGroup) + members.GetHashCode());

            var id = CreateGroup("Team", CreateUser("max"));
            var (status, body) = Send("PUT", "/Groups/" + id, $$"""{"displayName":"Team"{{members}}}""");

            Assert.Equal(200, status);
            Assert.Empty(body["members"].AsArray());
            Assert.Empty(Members(id));
        }

        /// <summary>
        /// An empty list of members to remove names nobody and does not empty the group.
        /// </summary>
        [Fact]
        public void RemovingNobodyRemovesNobody()
        {
            Initialize(nameof(RemovingNobodyRemovesNobody));

            var id = CreateGroup("Team", CreateUser("max"));

            Assert.Equal(204, Send("PATCH", "/Groups/" + id, Patch("""{"op":"remove","path":"members","value":[]}""")).Status);
            Assert.Equal(["max"], Members(id));

            Assert.Equal(204, Send("PATCH", "/Groups/" + id, Patch("""{"op":"remove","path":"members"}""")).Status);
            Assert.Empty(Members(id));
        }

        /// <summary>
        /// The groups of KleeneStar cannot be read, changed, removed or taken over by their name -
        /// above all not the administrators.
        /// </summary>
        [Fact]
        public void GroupsOfKleeneStarAreOutOfReach()
        {
            Initialize(nameof(GroupsOfKleeneStarAreOutOfReach));

            var max = CreateUser("max");
            var administrators = Group.AdministratorsId;

            Assert.Equal(404, Send("GET", "/Groups/" + administrators).Status);
            Assert.Equal(404, Send("PUT", "/Groups/" + administrators, """{"displayName":"x"}""").Status);
            Assert.Equal(404, Send("PATCH", "/Groups/" + administrators, Patch($$"""{"op":"add","path":"members","value":[{"value":"{{max}}"}]}""")).Status);
            Assert.Equal(404, Send("DELETE", "/Groups/" + administrators).Status);

            var (status, error) = Send("POST", "/Groups", $$"""{"displayName":"administrators","members":[{"value":"{{max}}"}]}""");

            Assert.Equal((409, "uniqueness"), (status, error["scimType"].GetValue<string>()));
            Assert.Equal(["admin"], Members(administrators));
            Assert.Equal(0, Send("GET", "/Groups").Body["totalResults"].GetValue<int>());
        }

        /// <summary>
        /// Only accounts of the connection become members, and a refused request changes nothing.
        /// </summary>
        [Fact]
        public void ForeignMembersAreRefused()
        {
            Initialize(nameof(ForeignMembersAreRefused));

            var max = CreateUser("max");
            var foreign = CreateUser("erika", token: OtherToken);
            var id = CreateGroup("Team");
            var nested = CreateGroup("Nested");

            foreach (var member in new[] { AdminId.ToString(), foreign.ToString(), Guid.NewGuid().ToString(), nested.ToString(), "no-id" })
            {
                var (status, error) = Send("PATCH", "/Groups/" + id, Patch
                (
                    """{"op":"replace","path":"displayName","value":"Renamed"}""",
                    $$"""{"op":"add","path":"members","value":[{"value":"{{max}}"},{"value":"{{member}}"}]}"""
                ));

                Assert.Equal((400, "invalidValue"), (status, error["scimType"].GetValue<string>()));
            }

            Assert.Equal("Team", CoreHub.GroupManager.GetGroup(id).Name);
            Assert.Empty(Members(id));
        }

        /// <summary>
        /// An account an administrator added to a provider's group is neither shown to the provider
        /// nor taken out by it.
        /// </summary>
        [Fact]
        public void MembersOfOtherSourcesAreKept()
        {
            Initialize(nameof(MembersOfOtherSourcesAreKept));

            var id = CreateGroup("Team", CreateUser("max"));

            CoreHub.GroupManager.ChangeMembers(id, [AdminId], null);

            Assert.Single(Send("GET", "/Groups/" + id).Body["members"].AsArray());
            Assert.Equal(200, Send("PUT", "/Groups/" + id, """{"displayName":"Team","members":[]}""").Status);
            Assert.Equal(["admin"], Members(id));
        }
    }
}
