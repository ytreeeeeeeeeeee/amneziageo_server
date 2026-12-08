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
}

export interface Section {
  to: string
  label: TextKey
  icon: GlyphName
  scopes: readonly string[]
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

export const settingsBlocks: { label: TextKey; items: Item[] }[][] = [
  [
    {
      label: "settings.serverServices",
      items: [
        { to: "/settings/server", label: "tab.server", icon: "server", scope: scopes.manageAccess },
        { to: "/settings/services", label: "services.title", icon: "pulse", scope: scopes.readState },
        { to: "/settings/certificates", label: "tab.certificates", icon: "lock", scope: scopes.manageAccess },
        { to: "/settings/diagnostics", label: "tab.diagnostics", icon: "pulse", scope: scopes.manageAccess },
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
        { to: "/settings/geo", label: "routing.geoTool", icon: "map", scope: scopes.readState,
          add: { to: "/settings/geo/new", scope: scopes.manageRouting }, only: "geo" },
        { to: "/settings/names", label: "tab.nameTemplates", icon: "list", scope: scopes.manageAccess },
      ],
    },
  ],
  [
    {
      label: "settings.clientDelivery",
      items: [
        { to: "/settings/subscriptions", label: "tab.subscriptions", icon: "feed", scope: scopes.manageAccess,
          only: "subscriptions" },
        { to: "/settings/client-updates", label: "tab.clientUpdates", icon: "download",
          scope: [scopes.manageAccess, scopes.manageClientUpdates], only: "clientUpdates" },
      ],
    },
  ],
]

export const settings = settingsBlocks.flat().flatMap((group) => group.items)

export const sections: Section[] = [
  { to: "/", label: "nav.overview", icon: "home", scopes: [scopes.readState] },
  { to: "/interfaces", label: "nav.interfaces", icon: "shield", scopes: [scopes.readState] },
  { to: "/clients", label: "nav.clients", icon: "devices", scopes: [scopes.readState] },
  { to: "/routing", label: "nav.routing", icon: "fork", scopes: [scopes.readState] },
  { to: "/proxies", label: "proxies.title", icon: "route", scopes: [scopes.readState] },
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
