using KleeneStar.Scim.WebScim;
using System.Text;

namespace KleeneStar.Scim.Test.WebScim
{
    /// <summary>
    /// Tests the filters of RFC 7644, 3.4.2.2.
    /// </summary>
    public class UnitTestScimFilter
    {
        private const string Max = """
            {
              "id": "2819c223-7f76-453a-919d-413861904646", "externalId": "AbC", "userName": "max@example.com", "active": true,
              "name": { "familyName": "O'Malley", "givenName": "Max" },
              "emails": [ { "value": "max@example.com", "type": "work", "primary": true }, { "value": "max@home.example", "type": "home" } ],
              "urn:ietf:params:scim:schemas:extension:enterprise:2.0:User": { "department": "Sales", "employeeNumber": 4711 },
              "meta": { "lastModified": "2026-05-13T04:42:34.000Z" }
            }
            """;

        /// <summary>
        /// Every operator, junction and form of an attribute path answers as specified.
        /// </summary>
        /// <param name="filter">The filter.</param>
        /// <param name="expected">Whether it matches.</param>
        [Theory]
        [InlineData("userName eq \"max@example.com\"", true)]
        [InlineData("USERNAME Eq \"MAX@example.com\"", true)]
        [InlineData("urn:ietf:params:scim:schemas:core:2.0:User:userName sw \"max\"", true)]
        [InlineData("userName ne \"max@example.com\"", false)]
        [InlineData("externalId eq \"AbC\"", true)]
        [InlineData("externalId eq \"abc\"", false)]
        [InlineData("name.familyName co \"O'Malley\"", true)]
        [InlineData("name.familyName ew \"ley\"", true)]
        [InlineData("title pr", false)]
        [InlineData("name pr", true)]
        [InlineData("title eq null", true)]
        [InlineData("not (title pr)", true)]
        [InlineData("active eq true", true)]
        [InlineData("active eq \"True\"", true)]
        [InlineData("active eq false", false)]
        [InlineData("emails co \"home.example\"", true)]
        [InlineData("emails.type eq \"home\"", true)]
        [InlineData("emails[type eq \"work\" and value co \"@example.com\"]", true)]
        [InlineData("emails[type eq \"home\" and value co \"@example.com\"]", false)]
        [InlineData("urn:ietf:params:scim:schemas:extension:enterprise:2.0:User:department eq \"sales\"", true)]
        [InlineData("urn:ietf:params:scim:schemas:extension:enterprise:2.0:User:employeeNumber gt 999", true)]
        [InlineData("meta.lastModified gt \"2026-05-13T06:00:00+02:00\"", true)]
        [InlineData("meta.lastModified lt \"2026-05-13T04:42:34Z\"", false)]
        [InlineData("meta.lastModified le \"2026-05-13T04:42:34Z\"", true)]
        [InlineData("userName eq \"x\" or active eq true and name.givenName eq \"max\"", true)]
        [InlineData("(userName eq \"x\" or active eq true) and name.givenName eq \"x\"", false)]
        [InlineData("unknown eq \"x\"", false)]
        public void FilterMatches(string filter, bool expected)
        {
            Assert.Equal(expected, ScimFilter.Parse(filter).Matches(ScimJson.Parse(Encoding.UTF8.GetBytes(Max))));
        }

        /// <summary>
        /// A text that is no filter is refused with the error of the specification and never
        /// answered as if there was none.
        /// </summary>
        /// <param name="filter">The text.</param>
        [Theory]
        [InlineData("userName")]
        [InlineData("userName eq")]
        [InlineData("userName is \"max\"")]
        [InlineData("userName eq max")]
        [InlineData("userName eq \"max")]
        [InlineData("userName eq \"max\\")]
        [InlineData("userName eq \"max\" and")]
        [InlineData("userName eq \"max\" active eq true")]
        [InlineData("(userName eq \"max\"")]
        [InlineData("emails[type eq \"work\"")]
        [InlineData("not userName eq \"max\"")]
        [InlineData("; drop table")]
        public void NoFilterIsRefused(string filter)
        {
            var refusal = Assert.Throws<ScimException>(() => ScimFilter.Parse(filter));

            Assert.Equal((400, "invalidFilter"), (refusal.Status, refusal.Type));
        }

        /// <summary>
        /// A filter nested without end cannot bring the process down.
        /// </summary>
        [Fact]
        public void DeepNestingIsRefused()
        {
            Assert.Throws<ScimException>(() => ScimFilter.Parse(new string('(', 100000)));
            Assert.Throws<ScimException>(() => ScimFilter.Parse(string.Concat(Enumerable.Repeat("a[", 100000))));
        }

        /// <summary>
        /// Only what every match has to equal narrows a list.
        /// </summary>
        [Fact]
        public void EqualitiesOfAlternativesDoNotNarrow()
        {
            static string[] Of(string filter) => [.. ScimFilter.Parse(filter).Equalities().Select(x => x.Attribute)];

            Assert.Equal(["userName", "active"], Of("userName eq \"max\" and active eq true"));
            Assert.Empty(Of("userName eq \"max\" or active eq true"));
            Assert.Empty(Of("not (userName eq \"max\")"));
            Assert.Empty(Of("userName sw \"max\""));
        }
    }
}
