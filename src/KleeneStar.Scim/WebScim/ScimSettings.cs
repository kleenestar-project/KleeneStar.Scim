using KleeneStar.Model.Entities;
using Microsoft.Extensions.Configuration;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace KleeneStar.Scim.WebScim
{
    /// <summary>
    /// The settings of the SCIM server, read from <c>Plugins:kleenestar.scim</c>.
    /// </summary>
    public sealed class ScimSettings
    {
        /// <summary>
        /// Gets or sets the most resources one answer lists.
        /// </summary>
        public int MaxResults { get; set; } = 200;

        /// <summary>
        /// Gets the connections, one per identity provider. Without any the server answers 404.
        /// </summary>
        public IReadOnlyList<ScimConnection> Connections { get; init; } = [];

        /// <summary>
        /// Returns the connection a token belongs to.
        /// </summary>
        /// <param name="token">The token of the request.</param>
        /// <returns>The connection, or <see langword="null"/> when the token is none of a usable
        /// one.</returns>
        public ScimConnection Authenticate(string token)
        {
            if (string.IsNullOrEmpty(token))
            {
                return null;
            }

            // hashes have one length, so the time tells neither the length nor the beginning of a
            // token; every connection is compared
            var presented = SHA256.HashData(Encoding.UTF8.GetBytes(token));
            ScimConnection result = null;

            foreach (var connection in Connections.Where(x => x.Problem is null))
            {
                if (CryptographicOperations.FixedTimeEquals(presented, SHA256.HashData(Encoding.UTF8.GetBytes(connection.AccessToken))))
                {
                    result = connection;
                }
            }

            return result;
        }

        /// <summary>
        /// Reads the settings from the plugin settings.
        /// </summary>
        /// <param name="pluginSettings">The plugin settings, or null.</param>
        /// <returns>The settings; the defaults where a value is missing.</returns>
        public static ScimSettings From(IConfiguration pluginSettings)
        {
            var connections = (pluginSettings?.GetSection(nameof(Connections)).GetChildren() ?? [])
                .Select(x => new ScimConnection
                (
                    IdentitySource.Normalize(x.Key),
                    x[nameof(ScimConnection.AccessToken)]?.Trim(),
                    x.GetValue(nameof(ScimConnection.SubjectFromExternalId), false)
                ))
                .ToList();

            foreach (var connection in connections)
            {
                connection.Problem = connection switch
                {
                    { Key: null } => "scim.problem.local",
                    { Key.Length: > ScimConnection.MaxKeyLength } => "scim.problem.key",
                    { AccessToken: null or "" } => "scim.problem.missing",
                    { AccessToken.Length: < ScimConnection.MinTokenLength } => "scim.problem.short",
                    _ when connections.Any(x => x != connection && x.AccessToken == connection.AccessToken) => "scim.problem.shared",
                    _ => null
                };
            }

            return new ScimSettings
            {
                MaxResults = Math.Clamp(pluginSettings?.GetValue(nameof(MaxResults), 200) ?? 200, 1, 1000),
                Connections = connections
            };
        }
    }

    /// <summary>
    /// The connection of an identity provider.
    /// </summary>
    /// <param name="key">The key of the authentication source whose accounts the provider
    /// maintains; <see langword="null"/> for the internal one, which no provider may.</param>
    /// <param name="accessToken">The token the provider presents.</param>
    /// <param name="subjectFromExternalId">Whether the <c>externalId</c> is what the source calls an
    /// account at sign-in (<c>sub</c>), so that the first sign-in finds the account by it.</param>
    public sealed class ScimConnection(string key, string accessToken, bool subjectFromExternalId = false)
    {
        /// <summary>
        /// The longest key.
        /// </summary>
        public const int MaxKeyLength = 64;

        /// <summary>
        /// The shortest token accepted. It opens every account of the source, and nothing slows
        /// down who guesses it but its length.
        /// </summary>
        public const int MinTokenLength = 32;

        /// <summary>
        /// Gets the key of the authentication source.
        /// </summary>
        public string Key { get; } = key;

        /// <summary>
        /// Gets the token the provider presents.
        /// </summary>
        public string AccessToken { get; } = accessToken;

        /// <summary>
        /// Gets a value indicating whether the <c>externalId</c> is the subject of the sign-in.
        /// </summary>
        public bool SubjectFromExternalId { get; } = subjectFromExternalId;

        /// <summary>
        /// Gets or sets the text key of what keeps the connection from being used, or
        /// <see langword="null"/>.
        /// </summary>
        public string Problem { get; internal set; }
    }
}
