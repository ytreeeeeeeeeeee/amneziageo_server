import { useEmbedded } from "@/api/components"
import { useConfigs } from "@/api/configs"
import { useProxies } from "@/api/proxies"
import { useClientUpdates } from "@/api/clientUpdates"
import type { Config } from "@/api/configs"
import { usePanel } from "@/api/panel"
import { scopes } from "@/api/scopes"
import { useSubscription } from "@/api/subscription"
import { InvalidPanelPath } from "./pageReport"
import { useText } from "@/i18n"
import type { Text } from "@/i18n"
import { holds } from "@/store/authSlice"
import { useAppSelector } from "@/store/hooks"

export interface PortHolder {
  port: number
  name: string
}

export interface PathHolder {
  port: number | null
  path: string
  name: string
}

export function useServicesHolders(): PortHolder[] {
  return []
}

export function usePathHolders(mine: { proxy?: number; config?: number } = {}): PathHolder[] {
  const t = useText()
  const user = useAppSelector((s) => s.auth.user)
  const may = holds(user, scopes.manageAccess)
  const embedded = useEmbedded()
  const readSubscription = may && embedded("subscriptions")
  const readUpdates = may && holds(user, scopes.manageClientUpdates) && embedded("updates")
  const readProxies = embedded("proxy")
  const panel = usePanel(may).data
  const subscription = useSubscription(readSubscription).data
  const proxies = useProxies(readProxies).data
  const updates = useClientUpdates(readUpdates).data
  const held: PathHolder[] = (readProxies ? proxies ?? [] : [])
    .filter((one) => one.id !== mine.proxy && (mine.config === undefined || one.legacyConfigId !== mine.config))
    .map((one) => ({ port: one.listenPort || one.port, path: one.path, name: one.name }))

  if (may && panel !== undefined && typeof panel?.path !== "string") {
    throw new InvalidPanelPath(panel?.path)
  }
  if (may && panel !== undefined && bare(panel.path).length > 0) {
    held.push({ port: panel.port, path: bare(panel.path), name: t("ports.panel") })
  }

  if (readSubscription && subscription?.isEnabled) {
    held.push({ port: subscription.separate ? subscription.port : null, path: bare(subscription.path), name: t("ports.subscription") })
  }

  if (readUpdates && updates?.isEnabled && updates.source === "own") {
    held.push({ port: updates.port > 0 ? updates.port : panel?.port ?? null, path: bare(updates.path), name: t("tab.clientUpdates") })
  }

  return held
}

function useLocalConfigs() {
  const embedded = useEmbedded()
  const vpn = embedded("amnezia")
  const configs = useConfigs(vpn)
  return vpn ? configs.data ?? [] : []
}

export function useSocketHolders(mine: { config?: number } = {}): PathHolder[] {
  const t = useText()
  const configs = useLocalConfigs()

  return configs
    .filter((one) => one.id !== mine.config && one.webSocket)
    .map((one) => ({ port: servicesPort(one), path: one.webSocketPath, name: t("ports.webSocketOf", { name: one.name }) }))
}

export function usePortHolders(mine: { config?: number } = {}): PortHolder[] {
  const configs = useLocalConfigs()

  return configs.filter((one) => one.id !== mine.config).map((one) => ({ port: one.listenPort, name: one.name }))
}

export function portFault(t: Text, port: number, held: PortHolder[]): string {
  if (!Number.isInteger(port) || port < 1 || port > 65535) {
    return t("error.badPort")
  }

  const holder = held.find((one) => one.port === port)

  return holder === undefined ? "" : t("error.portBusy", { name: holder.name })
}

export function pathFault(t: Text, path: string, port: number | null, held: PathHolder[]): string {
  if (!/^[A-Za-z0-9_-]{1,64}$/.test(path)) {
    return t("error.badWebSocketPath")
  }

  const holder =
    port === null ? undefined : held.find((one) => (one.port === null || one.port === port) && same(one.path, path))

  return holder === undefined ? "" : t("error.pathTaken", { name: holder.name })
}

export function socketFault(t: Text, configs: Config[], port: number | null, path: string): string {
  const socket = configs.find(
    (one) => one.webSocket && (port === null || servicesPort(one) === port) && same(one.webSocketPath, bare(path)),
  )

  return socket === undefined ? "" : t("error.pathTaken", { name: t("ports.webSocketOf", { name: socket.name }) })
}

function servicesPort(config: Config): number {
  return config.servicesPort > 0 ? config.servicesPort : config.listenPort
}

function bare(path: string): string {
  return path.replace(/^\/+|\/+$/g, "")
}

function same(one: string, other: string): boolean {
  return one.length > 0 && one.toLowerCase() === other.toLowerCase()
}
