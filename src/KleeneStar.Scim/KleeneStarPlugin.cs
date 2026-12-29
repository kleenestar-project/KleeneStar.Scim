using KleeneStar.Core;
using KleeneStar.Scim.WebScim;
using System.Linq;
using WebExpress.WebCore;
using WebExpress.WebCore.Internationalization;
using WebExpress.WebCore.WebAttribute;
using WebExpress.WebCore.WebPlugin;

namespace KleeneStar.Scim
{
    /// <summary>
    /// Plugin entry point of the SCIM server: an identity provider creates, changes and disables
    /// the accounts of its authentication source and maintains groups of them.
    /// </summary>
    [Name("kleenestar.scim:plugin.name")]
    [Description("kleenestar.scim:plugin.description")]
    [Icon("/assets/img/kleenestar.scim.svg")]
    [Application<KleeneStarApplication>()]
    [Dependency("webexpress.webapp")]
    [Dependency("kleenestar.core")]
    public sealed class KleeneStarPlugin : IPlugin
    {
        /// <summary>
        /// Initializes a new instance of the class. Invoked by WebExpress via reflection.
        /// </summary>
        /// <param name="pluginContext">The plugin context, for the settings.</param>
        /// <param name="httpServerContext">The server context, for the log.</param>
        public KleeneStarPlugin(IPluginContext pluginContext, IHttpServerContext httpServerContext)
        {
            ScimHub.Settings = ScimSettings.From(pluginContext?.Settings);
            ScimHub.Log = httpServerContext?.Log;
        }

        /// <summary>
        /// Starts the plugin; it works on request only. Connections that cannot be used are named
        /// in the log, because a provider is only told that its token is refused.
        /// </summary>
        public void Run()
        {
            foreach (var connection in ScimHub.Settings.Connections.Where(x => x.Problem is not null))
            {
                ScimHub.Log?.Warning($"The SCIM connection '{connection.Key ?? "local"}' cannot be used: {I18N.Translate("kleenestar.scim:" + connection.Problem)}");
            }
        }

        /// <summary>
        /// Releases the plugin.
        /// </summary>
        public void Dispose()
        {
        }
    }
}
