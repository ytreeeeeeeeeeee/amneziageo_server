import { queryClient } from "@/api/queryClient"
import type { Health } from "@/api/health"
import { PageFailure } from "@/components/PageFailure"
import {
  Navigate,
  Outlet,
  Route,
  RouterProvider,
  ScrollRestoration,
  createBrowserRouter,
  createRoutesFromElements,
  useLocation,
  useParams,
} from "react-router-dom"
import { scopes } from "@/api/scopes"
import { Boot } from "@/components/Boot"
import { diagnosticLink } from "@/components/diagnosticTabs"
import { Layout } from "@/components/Layout"
import { RequireAuth, RequireScope } from "@/components/RequireAuth"
import { Sectioned } from "@/components/Section"
import { clients, interfaces, proxies, settings, subscriptions, updates } from "@/components/menu"
import { RoutingSection } from "@/components/RoutingEditor"
import { Balancers } from "@/pages/Balancers"
import { Directions } from "@/pages/Directions"
import { FederationApply } from "@/pages/FederationApply"
import { FederationInvite } from "@/pages/FederationInvite"
import { FederationPeerPage } from "@/pages/FederationPeerPage"
import { About, AboutContent } from "@/pages/About"
import { AboutText } from "@/pages/AboutText"
import { Accounts } from "@/pages/Accounts"
import { BalancerPage } from "@/pages/BalancerPage"
import { ClientExport, ClientInformation, ClientSettings, ClientStart, ClientView, NewClient } from "@/pages/ClientPage"
import { ReleaseSourcePage } from "@/pages/ReleaseSourcePage"
import { ClientReleasePage } from "@/pages/ClientReleasePage"
import { ClientReleaseRemove } from "@/pages/ClientReleaseRemove"
import { ClientUpdates } from "@/pages/ClientUpdates"
import { ClientsRemove } from "@/pages/ClientsRemove"
import { Clients } from "@/pages/Clients"
import { ComponentPage } from "@/pages/ComponentPage"
import { ConfigPage } from "@/pages/ConfigPage"
import { Configs } from "@/pages/Configs"
import { Dashboard } from "@/pages/Dashboard"
import { DefaultTemplate } from "@/pages/DefaultTemplate"
import { Diagnostics } from "@/pages/Diagnostics"
import { Dns } from "@/pages/Dns"
import { Geo } from "@/pages/Geo"
import { GeoPage } from "@/pages/GeoPage"
import { Login } from "@/pages/Login"
import { OwnPassword } from "@/pages/OwnPassword"
import { OutboundPage } from "@/pages/OutboundPage"
import { Password } from "@/pages/Password"
import { RolePage } from "@/pages/RolePage"
import { RouteTest } from "@/pages/RouteTest"
import { Rules } from "@/pages/Rules"
import { RulePage } from "@/pages/RulePage"
import { EntryPage } from "@/pages/EntryPage"
import { RoutingTable } from "@/pages/RoutingTable"
import { PresetPage } from "@/pages/PresetPage"
import { Presets } from "@/pages/Presets"
import { Proxies } from "@/pages/Proxies"
import { ProxyPage } from "@/pages/ProxyPage"
import { ProxyTokenPage, ProxyTokenRemove } from "@/pages/ProxyTokenPage"
import { PanelCertificates, PanelNames, PanelServer } from "@/pages/Settings"
import { Servers } from "@/pages/Servers"
import { SettingsCatalog } from "@/pages/SettingsCatalog"
import { Subscriptions } from "@/pages/Subscriptions"
import { TemplatePage } from "@/pages/TemplatePage"
import { Templates } from "@/pages/Templates"
import { TokenPage } from "@/pages/TokenPage"
import { TokenRemove } from "@/pages/TokenRemove"
import { UserPage } from "@/pages/UserPage"
import { UserPassword } from "@/pages/UserPassword"
import { useSpot } from "@/store/spots"
import { useAppearance } from "@/theme/theme"

const moved: { from: string; to: string }[] = [
  { from: "configs", to: "/interfaces" },
  { from: "rules", to: "/routing/rules" },
  { from: "outbounds", to: "/routing/channels" },
  { from: "balancers", to: "/routing/balancers" },
  { from: "geo", to: "/settings/geo" },
  { from: "dns", to: "/routing/dns" },
  { from: "access/*", to: "/settings/users" },
  { from: "routing/ruleset", to: "/routing" },
]

function RenderFailure() {
  return <PageFailure routes={router.routes} server={queryClient.getQueryData<Health>(["health"])?.version} />
}

const router = createBrowserRouter(
  createRoutesFromElements(
    <Route element={<Root />} ErrorBoundary={RenderFailure}>
      <Route path="/login" element={<Login />} />
      <Route path="/password" element={<Password />} />
      <Route element={<RequireAuth />}>
        <Route element={<Layout />}>
          <Route path="account/password" element={<OwnPassword />} />
          <Route path="about" element={<About />} />
          <Route path="about/:document" element={<AboutText />} />
          <Route element={<RequireScope scope={scopes.readState} />}>
            <Route index element={<Dashboard />} />
            <Route path="interfaces" element={<Sectioned title="nav.interfaces" to="/interfaces" items={interfaces} />}>
              <Route index element={<Configs />} />
              <Route path=":configId" element={<Navigate to="edit" replace />} />
              <Route element={<RequireScope scope={scopes.manageInterfaces} />}>
                <Route path="new" element={<ConfigPage />} />
                <Route path=":configId/edit" element={<ConfigPage />} />
                <Route path=":configId/delete" element={<RemovalRedirect />} />
              </Route>
            </Route>
            <Route path="clients" element={<Sectioned title="nav.clients" to="/clients" items={clients} tabbed />}>
              <Route index element={<Clients />} />
              <Route path="templates" element={<Templates />} />
              <Route path="templates/default" element={<DefaultTemplate />} />
              <Route path="templates/:templateId" element={<Navigate to="edit" replace />} />
              <Route path="presets" element={<Presets />} />
              <Route path="presets/:presetId" element={<Navigate to="edit" replace />} />
              <Route element={<RequireScope scope={scopes.manageClients} />}>
                <Route path="new" element={<NewClient />} />
                <Route path="delete" element={<ClientsRemove />} />
                <Route path=":clientId/delete" element={<RemovalRedirect client />} />
                <Route path="templates/new" element={<TemplatePage />} />
                <Route path="templates/:templateId/edit" element={<TemplatePage />} />
                <Route path="templates/:templateId/delete" element={<RemovalRedirect />} />
                <Route path="presets/new" element={<PresetPage />} />
                <Route path="presets/:presetId/edit" element={<PresetPage />} />
                <Route path="presets/:presetId/delete" element={<RemovalRedirect />} />
              </Route>
              <Route path=":clientId" element={<ClientView />}>
                <Route index element={<ClientStart />} />
                <Route path="info" element={<ClientInformation />} />
                <Route path="edit" element={<Navigate to="../settings" replace />} />
                <Route element={<RequireScope scope={scopes.manageClients} />}>
                  <Route path="export" element={<ClientExport />} />
                  <Route path="settings" element={<ClientSettings />} />
                </Route>
              </Route>
            </Route>
            <Route path="connections/*" element={<Moved />} />
            <Route path="proxies" element={<Sectioned title="proxies.title" to="/proxies" items={proxies} />}>
              <Route index element={<ComponentPage role="proxy"><Proxies /></ComponentPage>} />
              <Route element={<RequireScope scope={scopes.manageProxies} />}>
                <Route path="new" element={<ProxyPage />} />
                <Route path=":proxyId/edit" element={<ProxyPage />} />
                <Route path=":proxyId/delete" element={<RemovalRedirect />} />
                <Route path=":proxyId/tokens/new" element={<ProxyTokenPage />} />
                <Route path=":proxyId/tokens/:tokenId/delete" element={<ProxyTokenRemove />} />
              </Route>
            </Route>
            <Route path="routing" element={<RoutingSection />}>
              <Route index element={<RoutingIndex />} />
              <Route path="rules" element={<RoutingTable />} />
              <Route path="addresses" element={<Rules />} />
              <Route element={<RequireScope scope={scopes.manageRouting} />}>
                <Route path="addresses/new" element={<RulePage />} />
                <Route path="rules/new" element={<EntryPage />} />
                <Route path="rules/:entryId/edit" element={<EntryPage />} />
                <Route path="rules/:entryId/delete" element={<RemovalRedirect />} />
                <Route path="addresses/:ruleId/edit" element={<RulePage />} />
                <Route path="addresses/:ruleId/delete" element={<RemovalRedirect />} />
              </Route>
              <Route path="basic" element={<Navigate to="/routing/rules" replace />} />
              <Route path="test" element={<RouteTest />} />
              <Route path="channels" element={<Directions />} />
              <Route path="balancers" element={<Balancers />} />
              <Route path="address-groups" element={<RoutingAlias addresses />} />
              <Route path="table" element={<RoutingAlias />} />
              <Route path="table/new" element={<RoutingAlias fresh />} />
              <Route path="table/:entryId/:operation" element={<RoutingAlias />} />
              <Route element={<RequireScope scope={scopes.manageRouting} />}>
                <Route path="channels/new" element={<OutboundPage />} />
                <Route element={<RequireScope scope={scopes.manageAccess} />}>
                  <Route path="channels/peers/:serverId" element={<FederationPeerPage />} />
                  <Route path="channels/invitations/new" element={<FederationInvite />} />
                  <Route path="channels/invitations/apply" element={<FederationApply />} />
                </Route>
                <Route path="channels/groups/new" element={<Navigate to="/routing/balancers/new" replace />} />
                <Route path="channels/groups/:balancerId/edit" element={<BalancerLegacy />} />
                <Route path="channels/groups/:balancerId/delete" element={<BalancerLegacy remove />} />
                <Route path="balancers/new" element={<BalancerPage />} />
                <Route path="balancers/:balancerId/edit" element={<BalancerPage />} />
                <Route path="balancers/:balancerId/delete" element={<RemovalRedirect />} />
                <Route path="channels/:outboundId/edit" element={<OutboundPage />} />
                <Route path="channels/:outboundId/connections/new" element={<OutboundPage addingConnection />} />
                <Route path="channels/:outboundId/delete" element={<RemovalRedirect />} />
              </Route>
              <Route path="dns" element={<Dns />} />
            </Route>
            {moved.map((one) => (
              <Route key={one.from} path={one.from} element={<Navigate to={one.to} replace />} />
            ))}
          </Route>
          <Route element={<RequireScope scope={scopes.manageAccess} or={scopes.readState} />}>
            <Route path="subscriptions" element={<Sectioned title="tab.subscriptions" to="/subscriptions" items={subscriptions} />}>
              <Route index element={<ComponentPage role="subscriptions"><Subscriptions /></ComponentPage>} />
            </Route>
            <Route path="updates" element={<Sectioned title="info.updates" to="/updates" items={updates} />}>
              <Route index element={<ComponentPage role="updates"><ClientUpdates /></ComponentPage>} />
              <Route element={<RequireScope scope={scopes.manageAccess} />}>
                <Route element={<RequireScope scope={scopes.manageClientUpdates} />}>
                  <Route path="sources/:sourceId" element={<ReleaseSourcePage />} />
                  <Route path="new" element={<ClientReleasePage />} />
                  <Route path=":tag/edit" element={<ClientReleasePage />} />
                  <Route path=":tag/delete" element={<ClientReleaseRemove />} />
                </Route>
              </Route>
            </Route>
          </Route>
          <Route path="routing/geo/*" element={<Legacy to="/settings/geo" />} />
          <Route path="routing/proxies/*" element={<Legacy to="/proxies" />} />
          <Route path="settings/services" element={<Legacy to="/settings/diagnostics" services />} />
          <Route path="settings/client-updates/*" element={<Legacy to="/updates" />} />
          <Route path="settings/subscriptions" element={<Legacy to="/subscriptions" />} />
          <Route path="settings/components/updates" element={<Legacy to="/updates" />} />
          <Route path="settings/components/subscriptions" element={<Legacy to="/subscriptions" />} />
          <Route path="settings/components/configs" element={<Legacy to="/subscriptions" />} />
          <Route path="settings/components/proxy" element={<Legacy to="/proxies" />} />
          <Route path="settings" element={<Sectioned title="nav.settings" to="/settings" items={settings} />}>
            <Route element={<RequireScope scope={scopes.manageAccess} or={scopes.readState} />}>
              <Route index element={<SettingsCatalog />} />
              <Route path="diagnostics" element={<Diagnostics />} />
              <Route path="about" element={<AboutContent />} />
            </Route>
            <Route element={<RequireScope scope={scopes.readState} />}>
              <Route path="servers" element={<Servers />} />
              <Route element={<RequireScope scope={scopes.manageAccess} />}>
                <Route element={<RequireScope scope={scopes.manageRouting} />}>
                  <Route path="servers/new" element={<FederationInvite />} />
                  <Route path="servers/apply" element={<FederationApply />} />
                  <Route path="servers/peers/:serverId" element={<FederationPeerPage />} />
                </Route>
              </Route>
            </Route>
            <Route element={<RequireScope scope={scopes.readState} />}>
              <Route path="geo" element={<Geo />} />
              <Route element={<RequireScope scope={scopes.manageRouting} />}>
                <Route path="geo/new" element={<GeoPage />} />
                <Route path="geo/:sourceId/edit" element={<GeoPage />} />
                <Route path="geo/:sourceId/delete" element={<RemovalRedirect />} />
              </Route>
            </Route>
            <Route element={<RequireScope scope={scopes.manageAccess} />}>
              <Route path="server" element={<PanelServer />} />
              <Route path="names" element={<PanelNames />} />
              <Route path="certificates" element={<PanelCertificates />} />
              <Route path="users" element={<Accounts />} />
              <Route path="users/new" element={<UserPage />} />
              <Route path="users/roles/new" element={<RolePage />} />
              <Route path="users/roles/:name/edit" element={<RolePage />} />
              <Route path="users/roles/:name/delete" element={<RemovalRedirect />} />
              <Route path="users/tokens/new" element={<TokenPage />} />
              <Route path="users/tokens/:tokenId/delete" element={<TokenRemove />} />
              <Route path="users/:name/edit" element={<UserPage />} />
              <Route path="users/:name/password" element={<UserPassword />} />
              <Route path="users/:name/delete" element={<RemovalRedirect />} />
            </Route>
          </Route>
        </Route>
      </Route>
      <Route path="*" element={<Navigate to="/" replace />} />
    </Route>,
  ),
  { basename: new URL(".", document.baseURI).pathname },
)

export function App() {
  return <RouterProvider router={router} />
}

// Every page of the panel: the theme and the language on the root element, the session restored before anything is
// shown, and the place a page was scrolled to brought back on the way back to it.
function Root() {
  useAppearance()

  return (
    <>
      <Boot>
        <Outlet />
      </Boot>
      <ScrollRestoration getKey={({ pathname, search, key }) =>
        pathname === "/routing/channels" || pathname === "/routing/balancers" ? pathname + search : key} />
    </>
  )
}

function RoutingIndex() {
  const rules = useSpot("/routing/rules")
  return <Navigate to={rules} replace />
}

// Leads an address of the part the interfaces, the clients and the templates shared before to where they are now.
function Moved() {
  const { pathname, search } = useLocation()

  return <Navigate to={movedTo(pathname) + search} replace />
}

function movedTo(path: string): string {
  const rest = path.replace(/^\/connections/, "")

  if (rest === "/templates/clients" || rest === "/templates/interfaces") {
    return "/clients/templates"
  }

  if (rest.startsWith("/templates")) {
    return `/clients${rest}`
  }

  if (rest.startsWith("/clients")) {
    return rest.replace(/^(\/clients\/\d+)\/edit$/, "$1/settings")
  }

  return rest.startsWith("/interfaces") ? rest : "/clients"
}

function Legacy({ to, services = false }: { to: string; services?: boolean }) {
  const { search, hash } = useLocation()
  const rest = useParams()["*"]
  const query = services ? diagnosticLink(new URLSearchParams(search), "services") : search
  return <Navigate to={to + (rest ? `/${rest}` : "") + query + hash} replace />
}

function RemovalRedirect({ client = false }: { client?: boolean }) {
  const { search, hash } = useLocation()
  return <Navigate to={{ pathname: client ? "../settings" : "../edit", search, hash }} relative="path" replace />
}

function BalancerLegacy({ remove = false }: { remove?: boolean }) {
  const { balancerId } = useParams()
  const { search, hash } = useLocation()

  return <Navigate to={`/routing/balancers/${balancerId}/${remove ? "delete" : "edit"}${search}${hash}`} replace />
}

function RoutingAlias({ addresses = false, fresh = false }: { addresses?: boolean; fresh?: boolean }) {
  const { entryId, operation } = useParams()
  const { search, hash } = useLocation()
  const params = new URLSearchParams(search)
  const edit = params.get("edit")
  params.delete("edit")
  const id = entryId ?? edit
  const suffix = fresh || id === "new" ? "/new" : id && /^\d+$/.test(id) ? `/${id}/${operation === "delete" ? "delete" : "edit"}` : ""
  const query = params.size ? `?${params.toString()}` : ""
  return <Navigate to={`/routing/${addresses ? "addresses" : "rules"}${suffix}${query}${hash}`} replace />
}
