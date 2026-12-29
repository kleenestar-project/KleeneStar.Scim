using KleeneStar.Core;
using KleeneStar.Core.WebPermission;
using KleeneStar.Core.WebRestApi;
using KleeneStar.Core.WebSettingPage;
using WebExpress.WebApp.WebScope;
using WebExpress.WebApp.WebSettingPage;
using WebExpress.WebCore.Internationalization;
using WebExpress.WebCore.WebAttribute;
using WebExpress.WebCore.WebPage;
using WebExpress.WebCore.WebSettingPage;
using WebExpress.WebUI.WebControl;
using WebExpress.WebUI.WebIcon;

namespace KleeneStar.Scim.WWW.Settings.Scim
{
    /// <summary>
    /// The settings page of the SCIM server, in the system settings: its address and the
    /// connections of the identity providers with what keeps them from working.
    /// </summary>
    /// <remarks>
    /// The connections are configured in the settings file or by environment variables; the page
    /// shows them and never a token.
    /// </remarks>
    [Title("kleenestar.scim:scim.title")]
    [WebIcon<IconUsers>]
    [SettingGroup<SettingGroupSystemGeneral>()]
    [SettingSection(SettingSection.Secondary)]
    [Policy<global::WebExpress.WebCore.WebPolicies.AuthenticatedAccessPolicy>]
    [Scope<IScopeAdmin>]
    public sealed class Index : ISettingPage<VisualTreeWebAppSetting>, IScopeAdmin
    {
        /// <summary>
        /// Initializes a new instance of the class.
        /// </summary>
        public Index()
        {
        }

        /// <summary>
        /// Processing of the resource.
        /// </summary>
        /// <param name="renderContext">The context for rendering the page.</param>
        /// <param name="visualTree">The visual tree of the web application.</param>
        public void Process(IRenderContext renderContext, VisualTreeWebAppSetting visualTree)
        {
            if (!AccountAuthorization.IsAdministrator(renderContext?.Request))
            {
                throw PageAuthorization.Refuse();
            }

            string Translate(string key) => I18N.Translate(renderContext, "kleenestar.scim:" + key);

            var connections = ScimHub.Settings.Connections;
            var panel = visualTree.Content.MainPanel;
            var address = CoreHub.GetUri<global::KleeneStar.Scim.WWW.Api._1_.Scim.Index>()?.ToString() ?? "-";

            panel.AddPrimary(new ControlText()
            {
                Text = _ => Translate("scim.description"),
                Margin = _ => new PropertySpacingMargin(PropertySpacing.Space.Two)
            });

            var configuration = new ControlTable() { Striped = _ => TypeStripedTable.Row }
                .AddColumn(Translate("scim.setting"))
                .AddColumn(Translate("scim.value"));

            configuration.AddRow(new ControlTableCell() { Text = _ => Translate("scim.address") }, new ControlTableCell() { Text = _ => address });
            configuration.AddRow(new ControlTableCell() { Text = _ => Translate("scim.server") }, new ControlTableCell() { Text = _ => Translate(connections.Count > 0 ? "scim.on" : "scim.off") });
            panel.AddPrimary(configuration);

            if (connections.Count > 0)
            {
                panel.AddPrimary(new ControlText()
                {
                    Text = _ => Translate("scim.connections"),
                    Format = _ => TypeFormatText.H5,
                    Margin = _ => new PropertySpacingMargin(PropertySpacing.Space.None, PropertySpacing.Space.None, PropertySpacing.Space.Four, PropertySpacing.Space.Two)
                });

                var table = new ControlTable("kleenestar-scim-connections") { Striped = _ => TypeStripedTable.Row }
                    .AddColumn(Translate("scim.connection"))
                    .AddColumn(Translate("scim.source"))
                    .AddColumn(Translate("scim.state"));

                foreach (var connection in connections)
                {
                    var source = connection.Key is null ? null : CoreHub.AuthenticationSourceManager.GetSource(connection.Key);
                    var key = connection.Key ?? "local";
                    var name = source is null ? "-" : I18N.Translate(renderContext, source.Name);
                    var state = Translate(connection.Problem ?? (source is null ? "scim.unregistered" : "scim.ready"));

                    table.AddRow(new ControlTableCell() { Text = _ => key }, new ControlTableCell() { Text = _ => name }, new ControlTableCell() { Text = _ => state });
                }

                panel.AddPrimary(table);
            }

            panel.AddPrimary(new ControlText()
            {
                Text = _ => Translate("scim.configure"),
                TextColor = _ => new PropertyColorText(TypeColorText.Secondary),
                Margin = _ => new PropertySpacingMargin(PropertySpacing.Space.Two)
            });

            panel.AddPrimary(new ControlLink("kleenestar-scim-audit")
            {
                Text = _ => Translate("scim.audit"),
                Icon = _ => new IconClipboardList(),
                Uri = _ => CoreHub.GetUri<global::KleeneStar.Core.WWW.Settings.Audit.Index>()
            });
        }
    }
}
