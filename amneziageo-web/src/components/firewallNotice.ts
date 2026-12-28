import type { TunnelFirewallCheck } from "@/api/firewall"
import type { ServiceFault } from "@/api/overview"
import type { Text } from "@/i18n"
import { parse, span } from "@/address"

export function checkedPath(check: TunnelFirewallCheck): boolean {
  if (typeof check.interface !== "string" || typeof check.source !== "string"
    || typeof check.destination !== "string" || typeof check.protocol !== "string") {
    return false
  }
  const name = /^(?!-|\.{1,2}$)[\p{L}\p{N}_.-]{1,15}$/u
  if (!name.test(check.interface) || !/^[\da-f.:]+\/\d{1,3}$/i.test(check.source) || !span(check.source)) {
    return false
  }
  if (check.kind === "forward") {
    return name.test(check.destination)
  }
  return check.kind === "dns" && parse(check.destination) !== null && /^(udp|tcp)$/i.test(check.protocol)
    && Number.isInteger(check.port) && check.port > 0 && check.port <= 65535
}

// Read reports from servers that only send the formatted path.
function reportedPath(fault: ServiceFault): TunnelFirewallCheck | undefined {
  const code = /^ufw-(dns|forward)-(closed|missing-allow)$/.exec(fault.code)
  if (!code) {
    return undefined
  }
  const state = code[2] === "closed" ? "closed" : "no-user-allow"
  if (fault.firewall) {
    return fault.firewall.kind === code[1] && fault.firewall.state === state ? fault.firewall : undefined
  }
  if (code[1] === "forward") {
    const path = /^(\S+) → (\S+), (\S+)$/.exec(fault.detail)
    return path ? { kind: "forward", state, interface: path[1], source: path[3], destination: path[2], protocol: "", port: 0 } : undefined
  }
  const path = /^(\S+), (\S+) → (\S+), (tcp|udp)\/(\d+)$/i.exec(fault.detail)
  return path ? { kind: "dns", state, interface: path[1], source: path[2], destination: path[3], protocol: path[4], port: Number(path[5]) } : undefined
}

export function firewallCheck(fault: ServiceFault) {
  const path = reportedPath(fault)
  return path && checkedPath(path) ? path : undefined
}

export function firewallNotice(t: Text, check: TunnelFirewallCheck) {
  const dns = check.kind === "dns"
  const closed = check.state === "closed"
  const valid = checkedPath(check)
  const family = valid ? (check.source.includes(":") ? "IPv6" : "IPv4") : "VPN"
  const message = t(dns
    ? closed ? "services.ufwDnsClosed" : "services.ufwDnsMissing"
    : closed ? "services.ufwForwardClosed" : "services.ufwForwardMissing", { family })
  const evidence = valid ? t(dns
    ? closed ? "ports.vpnDnsBlocked" : "ports.vpnDnsMissing"
    : closed ? "ports.vpnForwardBlocked" : "ports.vpnForwardMissing", {
    inbound: check.interface, source: check.source, destination: check.destination,
    protocol: check.protocol.toUpperCase(), port: check.port,
  }) : ""
  const advice = t(dns ? "ports.checkDns" : "ports.checkForward")

  return { message, evidence, advice }
}
