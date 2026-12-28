import type { DnsRouteFailure } from "@/api/dns"
import type { Text, TextKey } from "@/i18n"

const sources: Record<DnsRouteFailure["source"]["kind"], [TextKey, string | null]> = {
  outbound: ["routing.linkedServer", "channels"],
  balancer: ["dns.routeBalancer", "balancers"],
  entry: ["routing.rule", "rules"],
  rule: ["routing.addressSet", "addresses"],
  system: ["dns.system", null],
}

function issue(failure: DnsRouteFailure): [TextKey, TextKey] {
  switch (failure.code) {
    case "no-default-dns":
    case "no-rule-dns":
      return ["dns.routeMissing", "dns.routeSetDns"]
    case "outbound-off":
    case "balancer-off":
      return ["dns.routeOff", "dns.routeEnable"]
    case "unknown-outbound":
      return ["dns.routeGone", "dns.routeSelect"]
    case "outbound-down":
      return ["dns.routeDown", "dns.routeCheckLink"]
    case "no-member":
    case "no-live-member":
      return ["dns.routeNoMember", "dns.routeCheckMembers"]
    default:
      return [failure.severity === "warning" ? "dns.routeWarning" : "dns.routeUnavailable", "dns.routeCheckDns"]
  }
}

// Keeps numeric resolver endpoints without credentials, queries or custom URL paths.
function endpoint(server: string) {
  const match = /^(?:(?:https|tls):\/\/)?(?:\d{1,3}(?:\.\d{1,3}){3}|\[[a-f\d:.]+\])(?::\d{1,5})?/i.exec(server)
  return match && (match[0] === server || server.startsWith(match[0] + "/")) ? match[0] : null
}

export function dnsNotice(t: Text, failure: DnsRouteFailure, mayEdit: boolean, mayReadJournal: boolean) {
  const { kind, id } = failure.source
  const [label, section] = Object.hasOwn(sources, kind) ? sources[kind] : ["dns.routeIssues" as const, null]
  const source = t(label)
  const [cause, action] = issue(failure)
  const identified = id !== null && Number.isSafeInteger(id) && id > 0
  const edit = mayEdit && section && identified ? `/routing/${section}/${id}/edit` : null
  const reference = failure.journalReference
  const event = reference && /^[\da-f]{8}-(?:[\da-f]{4}-){3}[\da-f]{12}$/i.test(reference) ? reference : null
  const check = kind === "system" ? "dns.routeCheckSystem" : action
  const servers = failure.servers.map(endpoint).filter(Boolean).join(", ")
  const details = [
    identified ? `${source} #${id}` : source,
    t(cause),
    servers ? "DNS: " + servers : "",
    event ? t("dns.routeEvent", { event }) : "",
    t(check),
    t("dns.routeVerify"),
  ]

  return {
    title: failure.source.name ? source + " · " + failure.source.name : source,
    text: t(cause) + " " + t(edit ? check : "dns.askAdmin"),
    admin: details.filter(Boolean).join("\n"),
    edit,
    journal: mayReadJournal && event ? "/settings/diagnostics?entry=" + event : null,
  }
}
