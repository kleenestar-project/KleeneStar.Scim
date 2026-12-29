using KleeneStar.Scim.WebScim;
using WebExpress.WebCore.WebLog;

namespace KleeneStar.Scim
{
    /// <summary>
    /// The plugin's settings and log, reached like the core's managers.
    /// </summary>
    public static class ScimHub
    {
        /// <summary>
        /// Gets or sets the log, or <see langword="null"/>.
        /// </summary>
        public static ILog Log { get; internal set; }

        /// <summary>
        /// Gets or sets the settings; without connections until the plugin read them.
        /// </summary>
        public static ScimSettings Settings { get; internal set; } = new();
    }
}
