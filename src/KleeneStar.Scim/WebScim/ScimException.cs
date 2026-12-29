using System;

namespace KleeneStar.Scim.WebScim
{
    /// <summary>
    /// A request the SCIM server refuses, with the status and the error type of RFC 7644, 3.12.
    /// </summary>
    /// <remarks>
    /// The message is read by whoever operates the identity provider, in its provisioning log:
    /// it says what to change and is always English, as the protocol knows no language.
    /// </remarks>
    /// <param name="status">The HTTP status.</param>
    /// <param name="type">The error type (<c>scimType</c>), or <see langword="null"/>.</param>
    /// <param name="message">What is wrong.</param>
    public sealed class ScimException(int status, string type, string message) : Exception(message)
    {
        /// <summary>
        /// Gets the HTTP status.
        /// </summary>
        public int Status { get; } = status;

        /// <summary>
        /// Gets the error type, or <see langword="null"/>.
        /// </summary>
        public string Type { get; } = type;

        /// <summary>
        /// Refuses a value.
        /// </summary>
        /// <param name="message">What is wrong with it.</param>
        /// <returns>The exception.</returns>
        public static ScimException Value(string message)
        {
            return new ScimException(400, "invalidValue", message);
        }

        /// <summary>
        /// Refuses a value another resource already has.
        /// </summary>
        /// <param name="message">Which value it is, and what to do about it.</param>
        /// <returns>The exception.</returns>
        public static ScimException Taken(string message)
        {
            return new ScimException(409, "uniqueness", message);
        }

        /// <summary>
        /// Refuses a resource the connection does not know.
        /// </summary>
        /// <param name="id">The id it was asked for by.</param>
        /// <returns>The exception.</returns>
        public static ScimException Unknown(string id)
        {
            return new ScimException(404, null, $"Resource {id} not found.");
        }
    }
}
