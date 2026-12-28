import { reason } from "@/api/auth"
import type { ServiceFault, ServiceHealth } from "@/api/overview"
import { certificateWhy } from "@/components/certificateWords"
import type { Text, TextKey } from "@/i18n"

const issues: Record<string, [TextKey, TextKey]> = {
  "no-host": ["services.noHost", "services.adminInterface"],
  "interface-down": ["services.interfaceDown", "services.adminInterface"],
  "port-refused": ["services.portRefused", "services.adminPort"],
  "port-closed": ["services.portClosed", "services.adminPort"],
  "front-down": ["services.frontDown", "services.adminProxy"],
  "front-fell": ["services.frontFell", "services.adminProxy"],
  "front-deaf": ["services.frontDeaf", "services.adminProxy"],
  "no-endpoint": ["services.noEndpoint", "services.adminSubscription"],
  "resolver-down": ["services.resolverDown", "services.adminDns"],
  "resolver-way": ["services.resolverWay", "services.adminDns"],
  "updates-directory": ["services.updatesDirectory", "services.adminUpdates"],
  "updates-address": ["services.updatesAddress", "services.adminUpdates"],
}

export function proxyIssue(t: Text, code: string) {
  const key = code.startsWith("proxy-") ? reason(code) : "error.failed"
  return t(key === "error.failed" ? "services.proxyFault" : key)
}

export function serviceIssue(t: Text, language: string, fault: ServiceFault, shared = true) {
  const { code, detail } = fault
  if (code === "updates-vpn-closed" || code === "updates-vpn-unbound" || code === "updates-vpn-unknown") {
    const path = /^(?!-|\.{1,2} )([\p{L}\p{N}_.-]{1,15}) ([1-9]\d{0,4}) ([46])$/u.exec(detail)
    if (!path || Number(path[2]) > 65535) {
      return { message: t("services.unknownFault"), advice: t("services.adminCheck") }
    }
    const [, name, port, family] = path
    const key = code === "updates-vpn-unknown" ? "services.updatesVpnUnknown" :
      code === "updates-vpn-closed" ? "services.updatesVpnClosed" : "services.updatesVpnUnbound"
    return {
      message: t(key, { name, port, family }),
      advice: t(shared ? "services.adminUpdatesShared" : "services.adminUpdatesSeparate"),
    }
  }
  const why = certificateWhy(code, detail, t, language)
  if (why) {
    return { message: why + " " + t("services.certificateImpact"), advice: t("services.adminCertificate") }
  }
  if (code === "certificate-expiring" && /^\d+$/.test(detail)) {
    const message = detail === "0" ? t("services.certificateToday") :
      detail === "1" ? t("services.certificateOneDay") : t("services.certificateExpiring", { days: detail })
    return { message, advice: t("services.adminCertificate") }
  }
  if (code === "interface-down" && detail === "no-module") {
    return { message: t("services.noModule"), advice: t("services.adminModule"), command: "sudo amneziageo-server" }
  }
  if (code === "proxy-fault") {
    return { message: proxyIssue(t, detail), advice: t("services.adminProxy") }
  }
  if (Object.hasOwn(issues, code)) {
    const [message, advice] = issues[code]
    const port = code === "port-closed" && /^(udp|tcp) \d{1,5}$/.test(detail) ? detail + ". " : ""
    return { message: t(message), advice: port + t(advice) }
  }
  return { message: t("services.unknownFault"), advice: t("services.adminCheck") }
}

export function serviceReference(one: ServiceHealth, t: Text) {
  const ports = one.ports.filter(({ protocol, port }) => /^(udp|tcp)$/.test(protocol) && Number.isInteger(port) && port > 0 && port <= 65535)
    .map(({ protocol, port }) => protocol + " " + port).join(", ")
  const id = one.kind === "endpoint" && /^[\p{L}\p{N}_.-]{1,15}$/u.test(one.name) ? t("services.endpoint", { name: one.name })
    : one.kind === "proxy" && Number.isSafeInteger(one.proxyId) ? t("services.proxy", { name: "#" + one.proxyId })
      : ""

  return [id, ports].filter(Boolean).join(" · ")
}
