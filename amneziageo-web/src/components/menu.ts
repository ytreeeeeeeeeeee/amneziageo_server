import type { FederationRole } from "@/api/federation"
import { scopes } from "@/api/scopes"
import type { AppOnly } from "@/components/AppMark"
import type { GlyphName } from "@/components/Glyph"
import type { TextKey } from "@/i18n"

export interface Item {
  to: string
  label: TextKey
  tabLabel?: TextKey
  icon: GlyphName
  scope: string | readonly string[]
  add?: { to: string; scope: string }
  unlisted?: boolean
  only?: AppOnly
  or?: string
  needs?: Requirement
}

export interface Section {
  to: string
  label: TextKey
  icon: GlyphName
  scopes: readonly (string | readonly string[])[]
  needs?: Requirement
}

export const interfaces: Item[] = [
  {
    to: "/interfaces",
    label: "tab.interfaces",
    icon: "shield",
    scope: scopes.readState,
    add: { to: "/interfaces/new", scope: scopes.manageInterfaces },
  },
]

// The tabs of the page of the clients: their configurations, the templates they are made from and the routing lists
// the templates hand out.
export const clients: Item[] = [
  {
    to: "/clients",
    label: "tab.configs",
    icon: "devices",
    scope: scopes.readState,
    add: { to: "/clients/new", scope: scopes.manageClients },
  },
  {
    to: "/clients/templates",
    label: "tab.templates",
    icon: "layout",
    scope: scopes.readState,
    add: { to: "/clients/templates/new", scope: scopes.manageClients },
  },
  {
    to: "/clients/presets",
    label: "tab.presets",
    icon: "fork",
    scope: scopes.readState,
    add: { to: "/clients/presets/new", scope: scopes.manageClients },
    only: "presetList",
  },
]

export const routingMain: Item[] = [
  { to: "/routing/rules", label: "routing.table", tabLabel: "routing.tab", icon: "fork", scope: scopes.readState },
  { to: "/routing/channels", label: "routing.linkedServers", icon: "route", scope: scopes.readState },
  { to: "/routing/balancers", label: "routing.balancers", icon: "fork", scope: scopes.readState },
  { to: "/routing/dns", label: "routing.dnsTool", icon: "globe", scope: scopes.readState },
]

export const routing: Item[] = [
  ...routingMain,
  { to: "/routing/addresses", label: "routing.addresses", icon: "fork", scope: scopes.readState, unlisted: true },
  { to: "/routing/basic", label: "tab.basic", icon: "list", scope: scopes.readState, unlisted: true },
  { to: "/routing/test", label: "tab.test", icon: "flask", scope: scopes.readState, unlisted: true },
]

export const proxies: Item[] = [
  { to: "/proxies", label: "proxies.title", icon: "route", scope: scopes.readState },
]

export const updates: Item[] = [
  { to: "/updates", label: "info.updates", icon: "download", scope: scopes.readState, or: scopes.manageAccess },
]

export const subscriptions: Item[] = [
  { to: "/subscriptions", label: "tab.subscriptions", icon: "feed", scope: scopes.readState, or: scopes.manageAccess },
]

type Requirement = FederationRole | "names"

export function applicable(
  needs: Requirement | undefined,
  { installed, embedded }: { installed: (role: FederationRole) => boolean; embedded: (role: FederationRole) => boolean },
) {
  if (needs === "names") {
    return embedded("amnezia") || embedded("proxy")
  }
  return !needs || installed(needs)
}

const panelAdmin = [scopes.readState, scopes.manageAccess]

export const settingsBlocks: { label: TextKey; items: Item[] }[][] = [
  [
    {
      label: "settings.serverServices",
      items: [
        { to: "/settings/server", label: "tab.server", icon: "server", scope: panelAdmin },
        { to: "/settings/servers", label: "servers.title", icon: "server", scope: scopes.readState },
        { to: "/settings/certificates", label: "tab.certificates", icon: "lock", scope: panelAdmin },
        { to: "/settings/diagnostics", label: "tab.diagnostics", icon: "pulse", scope: scopes.manageAccess, or: scopes.readState },
        { to: "/settings/about", label: "nav.about", icon: "info", scope: scopes.manageAccess, or: scopes.readState },
      ],
    },
  ],
  [
    {
      label: "settings.panelAccess",
      items: [
        { to: "/settings/users", label: "tab.users", icon: "people", scope: scopes.manageAccess },
      ],
    },
    {
      label: "settings.dataTemplates",
      items: [
        { to: "/settings/geo", label: "routing.geoTool", icon: "map", scope: scopes.readState, needs: "amnezia",
          add: { to: "/settings/geo/new", scope: scopes.manageRouting }, only: "geo" },
        { to: "/settings/names", label: "tab.nameTemplates", icon: "list", scope: panelAdmin, needs: "names" },
      ],
    },
  ],
]

export const settings = settingsBlocks.flat().flatMap((group) => group.items)

export const sections: Section[] = [
  { to: "/", label: "nav.overview", icon: "home", scopes: [scopes.readState] },
  { to: "/interfaces", label: "nav.interfaces", icon: "shield", scopes: [scopes.readState], needs: "amnezia" },
  { to: "/clients", label: "nav.clients", icon: "devices", scopes: [scopes.readState], needs: "amnezia" },
  { to: "/routing", label: "nav.routing", icon: "fork", scopes: [scopes.readState], needs: "amnezia" },
  { to: "/updates", label: "info.updates", icon: "download", scopes: [scopes.readState, [scopes.manageAccess, scopes.manageClientUpdates]], needs: "updates" },
  { to: "/subscriptions", label: "tab.subscriptions", icon: "feed", scopes: panelAdmin, needs: "subscriptions" },
  { to: "/proxies", label: "proxies.title", icon: "route", scopes: [scopes.readState], needs: "proxy" },
  { to: "/settings", label: "nav.settings", icon: "gear", scopes: [scopes.manageAccess, scopes.readState] },
]

// Leaves out the items that keep their page and stand in no list.
export function shown(items: Item[]): Item[] {
  return items.filter((one) => one.unlisted !== true)
}

// Finds the item a path belongs to, the one with the longest path when several hold it.
export function here(items: Item[], pathname: string): Item | undefined {
  return items
    .filter((one) => under(pathname, one.to))
    .reduce<Item | undefined>((best, one) => (best === undefined || one.to.length > best.to.length ? one : best), undefined)
}

export function under(path: string, to: string): boolean {
  return path === to || path.startsWith(`${to}/`) || path.startsWith(`${to}?`)
}
