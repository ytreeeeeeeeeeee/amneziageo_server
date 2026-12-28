import axios from "axios"
import { bare, client } from "./client"
import { drop, keep } from "./tokens"
import type { TextKey } from "@/i18n/en"

export type Role = "admin" | "operator" | "viewer" | "none"

export interface Account {
  name: string
  displayName: string
  role: Role
  scheme: string
  scopes: string[]
}

export interface Session {
  access: string
  refresh: string | null
  expiresIn: number
  mustChangePassword: boolean
  user: Account
}

const complaints: Record<string, TextKey> = {
  "bad-grouping": "error.badGrouping",
  "bad-log-level": "error.badLogLevel",
  "terms-version": "error.termsVersion",
  "empty-check": "error.emptyCheck",
  "bad-client-import": "error.badClientImport",
  "bad-default-route": "error.badDefaultRoute",
  "use-default-route": "error.useDefaultRoute",
  "sources-gone": "error.sourceClients",
  "bad-criterion": "error.badCriterion",
  "routing-empty": "exchange.empty",
  "routing-kind": "exchange.kind",
  "routing-newer": "exchange.newer",
  "routing-broken": "exchange.broken",
  "routing-profile-exists": "error.profileExists",
  "bad-outbound-connection": "error.badOutboundConnection",
  "bad-probe": "error.badProbe",
  "bad-proxy": "error.badProxy",
  "port-invalid": "error.badPort",
  "certificate-missing": "error.panelCertificateMissing",
  "awg-state-required": "error.awgStateRequired",
  "release-conflict": "error.releaseConflict",
  "bad-release-channel": "error.badReleaseChannel",
  "test-channel-unavailable": "error.testUnavailable",
  "update-channel-save-failed": "error.channelSaveFailed",
  "update-check-failed": "error.updateCheckFailed",
  "update-no-key": "error.updateNoKey",
  "raise-failed": "error.raiseFailed",
  "websocket-down": "error.webSocketDown",
  "config-change-pending": "error.configChangePending",
  "config-change-stale": "error.configChangeStale",
  "federation-invalid": "federation.badRequest",
  "federation-invitation": "federation.badInvitation",
  "federation-direction": "federation.badDirection",
  "federation-busy": "federation.busy",
  "federation-policy-invalid": "federation.policyInvalid",
  "federation-policy-changed": "federation.policyChanged",
  "federation-link-upgrade": "error.linkUpgrade",
  "federation-replica-selection": "federation.replicaInvalidSelection",
  "federation-replica-changed": "federation.replicaChanged",
  "federation-replica-https": "federation.replicaHttps",
  "federation-recovery-https": "federation.recoveryHttps",
  "federation-recovery-invalid": "federation.recoveryInvalid",
  "federation-recovery-unavailable": "federation.recoveryUnavailable",
  "federation-exists": "federation.alreadyLinked",
  "federation-peer-conflict": "federation.peerConflict",
  "federation-role-unavailable": "federation.missingRole",
  "federation-unreachable": "federation.unreachable",
  "awg-state-failed": "overview.awg.failed",
  "certificate-renewing": "certificate.renewing",
  "certificate-renewal-unavailable": "certificate.renewUnavailable",
  "certificate-renewal-failed": "certificate.renewFailed",
  "empty-rule-list": "error.noEntryAddresses",
  "bad-rule-dns": "error.badRuleDns",
  "traffic-rule-in-use": "error.trafficRuleInUse",
  "unknown-traffic-rule": "error.unknownTrafficRule",
  "invalid-addresses": "error.invalidAddresses",
  "empty-addresses": "error.emptyAddresses",
  "bad-proxy-listen-port": "error.badPort",
  "bad-proxy-server-name": "error.proxyHost",
  "bad-proxy-pin": "error.proxyPin",
  "quic-port-requires-one-certificate": "error.proxyQuicCertificate",
  "proxy-quic-port-taken": "error.proxyQuicCertificate",
  "udp-identity-taken": "error.udpIdentityTaken",
  "proxy-listener-unavailable": "error.proxyListenerUnavailable",
  "proxy-restore-failed": "error.proxyRestoreFailed",
  "bad-proxy-token-name": "error.badName",
  "bad-proxy-token": "error.badOutboundProxyToken",
  "unknown-linked-server": "error.outboundParent",
  "outbound-has-connections": "error.outboundHasConnections",
  "outbound-peer-in-use": "error.outboundPeerInUse",
  "outbound-proxy-unavailable": "error.outboundProxyUnavailable",
  "outbound-proxy-conflict": "error.outboundProxyConflict",
  "outbound-path-pending": "error.outboundPathPending",
  "bad-linked-refresh": "error.badLinkedRefresh",
  "proxy-in-use-by-outbound": "error.proxyInUseByOutbound",
  "proxy-token-name-taken": "error.nameTaken",
  "bad-upstream-credential": "error.badUpstreamCredential",
  "proxy-token-limit": "error.proxyTokenLimit",
  "proxy-tls-required": "error.proxyTlsRequired",
  "proxy-certificate-missing": "error.proxyCertificateMissing",
  "proxy-certificate-unreadable": "error.proxyCertificateUnreadable",
  "proxy-certificate-expired": "error.proxyCertificateExpired",
  "proxy-certificate-name": "error.proxyCertificateName",
  "proxy-certificate-pin": "error.proxyCertificatePin",
  "proxy-certificate-untrusted": "error.proxyCertificateUntrusted",
  "bad-proxy-targets": "error.proxyTargets", "bad-proxy-host": "error.proxyHost", "bad-proxy-transport": "error.proxyTransport",
  "bad-proxy-port": "error.badPort", "bad-proxy-path": "error.badWebSocketPath",
  "proxy-path-taken": "error.proxyPathTaken", "bad-proxy-name": "error.proxyName",
  "wrong-credentials": "error.wrongCredentials",
  "update-busy": "error.updateBusy",
  "backup-not-found": "error.updateBackupMissing",
  "backup-unavailable": "error.updateBackupUnavailable",
  "backup-delete-failed": "error.updateBackupDelete",
  "backup-list-failed": "error.updateBackupList",
  "update-unknown": "error.updateUnknown",
  "update-blocked": "error.updateBlocked",
  "wrong-password": "error.wrongPassword",
  "password-reused": "error.passwordReused",
  locked: "error.locked",
  disabled: "error.disabled",
  "no-password": "error.noPassword",
  weak: "error.weak",
  forbidden: "error.forbidden",
  incomplete: "error.incomplete",
  unauthorized: "error.sessionEnded",
  "session-ended": "error.sessionEnded",
  "refresh-expired": "error.sessionExpired",
  "refresh-replayed": "error.sessionEnded",
  "refresh-unknown": "error.sessionEnded",
  "bad-name": "error.badName",
  "bad-days": "error.badDays",
  "name-taken": "error.nameTaken",
  "host-name": "error.hostName",
  "unknown-user": "error.unknownUser",
  "unknown-role": "error.unknownRole",
  "unknown-scope": "error.unknownScope",
  "unknown-config": "error.unknownConfig",
  "port-busy": "error.portHeld",
  "no-module": "error.noModule",
  "no-rights": "error.noRights",
  "forwarding-off": "error.forwardingOff",
  "bad-client-name": "error.badClientName",
  "bad-client-key": "error.badClientKey",
  "bad-client-preshared": "error.badClientPreshared",
  "bad-client-address": "error.badClientAddress",
  "client-ipv6-unavailable": "error.clientIpv6Unavailable",
  "client-ipv6-address-limit": "error.clientIpv6AddressLimit",
  "bad-client-note": "error.badClientNote",
  "client-name-taken": "error.clientNameTaken",
  "client-key-taken": "error.clientKeyTaken",
  "client-address-unavailable": "error.clientAddressUnavailable",
  "client-target-disabled": "error.clientTargetDisabled",
  "client-changed": "error.clientChanged",
  "client-move-refused": "error.clientMoveRefused",
  "client-move-recovery": "error.clientMoveRecovery",
  "client-address-taken": "error.clientAddressTaken",
  "client-address-outside": "error.clientAddressOutside",
  "client-address-reserved": "error.clientAddressReserved",
  "unknown-client": "error.unknownClient",
  "bad-client-subscription": "error.badClientSubscription",
  "bad-client-limit": "error.badClientLimit",
  "bad-traffic-rate": "error.trafficRate",
  "bad-traffic-quota": "error.trafficQuota",
  "bad-traffic-period": "error.trafficPeriod",
  "bad-traffic-quota-action": "error.trafficQuotaAction",
  "bad-traffic-exceeded-rate": "error.trafficReducedRate",
  "client-quota-unavailable": "error.trafficQuotaUnavailable",
  "client-limits-not-applied": "error.trafficNotApplied",
  "bad-client-inbound": "error.badClientInbound",
  "bad-inbound-access": "inbound.badAccess",
  "inbound-access-required": "inbound.required",
  "inbound-access-not-applied": "inbound.notApplied",
  "unknown-inbound-client": "inbound.unknownClient",
  "bad-client-dns": "error.badClientDns",
  "bad-inbound": "error.badInbound",
  "bad-host-key": "error.badHostKey",
  "components-unavailable": "error.componentsUnavailable",
  "component-change-failed": "error.componentChangeFailed",
  "component-managed-by-panel": "error.componentManagedByPanel",
  "component-missing": "error.componentMissing",
  "bad-subscription-path": "error.badSubscriptionPath",
  "subscription-path-taken": "error.subscriptionPathTaken",
  "bad-subscription-interval": "error.badSubscriptionInterval",
  "bad-subscription-title": "error.badSubscriptionTitle",
  "subscription-port-busy": "error.subscriptionPortBusy",
  "subscription-failed": "error.subscriptionFailed",
  "bad-updates-source": "error.badUpdatesSource",
  "bad-updates-directory": "error.badUpdatesDirectory",
  "bad-updates-path": "error.badUpdatesPath",
  "updates-path-taken": "error.updatesPathTaken",
  "bad-updates-address": "error.badUpdatesAddress",
  "bad-additional-update-sources": "error.badAdditionalUpdateSources",
  "bad-updates-token": "error.badUpdatesToken",
  "updates-directory": "error.updatesDirectory",
  "updates-port-busy": "error.updatesPortBusy",
  "updates-failed": "error.updatesFailed",
  "updates-github-source": "error.githubSource",
  "updates-sync-busy": "error.syncBusy",
  "updates-sync-inactive": "error.syncInactive",
  "updates-preset-changed": "error.presetChanged",
  "updates-download-token": "error.downloadToken",
  "updates-no-restore": "error.noRestore",
  "updates-off": "error.updatesOff",
  "updates-address": "error.updatesAddress",
  "updates-token": "error.updatesToken",
  "directory-unwritable": "error.updatesDirectory",
  "bad-version": "error.badReleaseVersion",
  "bad-channel": "error.badReleaseChannel",
  "bad-description": "error.badReleaseDescription",
  "release-exists": "error.releaseExists",
  "release-missing": "error.releaseMissing",
  "bad-file-name": "error.badReleaseFileName",
  "bad-file": "error.badReleaseFile",
  "file-too-large": "error.releaseFileTooLarge",
  "file-missing": "error.releaseFileMissing",
  "bad-archive": "error.badReleaseArchive",
  "bad-manifest": "error.badReleaseManifest",
  "bad-template-name": "error.badTemplateName",
  "default-name-fixed": "error.defaultTemplateNameFixed",
  "unknown-template": "error.unknownTemplate",
  "template-in-use": "error.templateInUse",
  "bad-preset-name": "error.badPresetName",
  "too-many-proxies": "error.tooManyProxies",
  "unknown-preset": "error.unknownPreset",
  "preset-in-use": "error.presetInUse",
  "presets-only-without-presets": "error.presetsOnlyWithoutPresets",
  "bad-entry": "error.badEntry",
  "too-many-entries": "error.tooManyEntries",
  "too-many-preset-entries": "error.tooManyPresetEntries",
  "bad-interface-name": "error.badInterfaceName",
  "bad-ip-families": "error.badIpFamilies",
  "unsupported-ip-family": "error.unsupportedIpFamily",
  "bad-gateway": "error.badGateway",
  "interface-ownership-change": "error.interfaceOwnershipChange",
  "interface-in-use": "error.interfaceInUse",
  "bad-host": "error.badHost",
  "host-needed": "error.hostNeeded",
  "bad-port": "error.badPort",
  "bad-services-port": "error.badPort",
  "bad-address": "error.badAddress",
  "bad-allowed": "error.badAllowed",
  "bad-dns": "error.badDns",
  "template-dns-unavailable": "error.templateDnsUnavailable",
  "template-refresh-conflict": "error.templateRefreshConflict",
  "bad-dns-mode": "error.badDnsMode",
  "bad-dns-selection": "error.badDnsMode",
  "no-dns-outbound": "error.noDnsOutbound",
  "no-outbound-dns": "error.noOutboundDns",
  "bad-mtu": "error.badMtu",
  "bad-ipv6-mtu": "error.badIpv6Mtu",
  "bad-keepalive": "error.badKeepalive",
  "bad-offline-after": "error.badOfflineAfter",
  "bad-key": "error.badKey",
  "bad-preshared": "error.badPreshared",
  "bad-junk": "error.badJunk",
  "bad-type": "error.badType",
  "bad-special": "error.badSpecial",
  "bad-span": "error.badSpan",
  "bad-blocked": "error.badBlocked",
  "bad-header-key": "error.badHeaderKey",
  "bad-header-junk": "error.badHeaderJunk",
  "port-taken": "error.portTaken",
  "websocket-path-taken": "error.webSocketPathTaken",
  "panel-path-taken": "error.panelPathTaken",
  "bad-websocket-path": "error.badWebSocketPath",
  "bad-kind": "error.badKind",
  "bad-url": "error.badUrl",
  "bad-peer-key": "error.badPeerKey",
  "bad-mark": "error.badMark",
  "bad-table": "error.badTable",
  "bad-import": "error.badImport",
  "no-mark": "error.noMark",
  "unknown-outbound": "error.unknownOutbound",
  "outbound-in-use": "error.outboundInUse",
  "host-refused": "error.hostRefused",
  "bad-balancer-name": "error.badBalancerName",
  "bad-strategy": "error.badStrategy",
  "no-members": "error.noMembers",
  "too-many-members": "error.tooManyMembers",
  "rule-for-everyone": "error.ruleForEveryone",
  "rule-keeps-last": "error.ruleKeepsLast",
  "way-keeps-rules": "error.wayKeepsRules",
  "rule-route-changed": "error.ruleRouteChanged",
  "rule-not-out": "error.ruleNotOut",
  "role-keeps-users": "error.roleKeepsUsers",
  "same-member": "error.sameMember",
  "unknown-balancer": "error.unknownBalancer",
  "balancer-in-use": "error.balancerInUse",
  "balancer-off": "error.balancerOff",
  "no-live-member": "error.noLiveMember",
  "no-upstream": "error.noUpstream",
  "bad-upstream": "error.badUpstream",
  "bad-listen": "error.badListen",
  "bad-path": "error.badPath",
  "bad-domain": "error.badDomain",
  "bad-certificate": "error.badCertificate",
  "certificate-no-folder": "error.certificateNoFolder",
  "certificate-not-found": "error.certificateNotFound",
  "certificate-is-folder": "error.certificateIsFolder",
  "certificate-denied": "error.certificateDenied",
  "bad-certificate-name": "error.badName",
  "bad-certificate-path": "certificate.badPaths",
  "bad-certificate-identity": "certificate.badIdentities",
  "bad-certificate-binding": "certificate.badBinding",
  "unknown-certificate": "certificate.notFound",
  "certificate-in-use": "certificate.inUse",
  "certificate-name-mismatch": "certificate.sanMismatch",
  "certificate-binding-conflict": "certificate.bindingConflict",
  "certificate-output-failed": "certificate.outputFailed",
  "certificate-unreadable": "error.certificateUnreadable",
  "certificate-empty": "error.certificateEmpty",
  "certificate-invalid": "error.certificateInvalid",
  "certificate-key-no-folder": "error.certificateKeyNoFolder",
  "certificate-key-not-found": "error.certificateKeyNotFound",
  "certificate-key-is-folder": "error.certificateKeyIsFolder",
  "certificate-key-denied": "error.certificateKeyDenied",
  "certificate-key-unreadable": "error.certificateKeyUnreadable",
  "certificate-key-empty": "error.certificateKeyEmpty",
  "certificate-key-invalid": "error.certificateKeyInvalid",
  "certificate-key-encrypted": "error.certificateKeyEncrypted",
  "certificate-key-mismatch": "error.certificateKeyMismatch",
  "bad-language": "error.badLanguage",
  "bad-name-template": "error.badNameTemplate",
  "long-name-template": "error.longNameTemplate",
  "bad-proxy-name-template": "error.badProxyNameTemplate",
  "long-proxy-name-template": "error.longProxyNameTemplate",
  "bad-lifetime": "error.badLifetime",
  "bad-cache": "error.badCache",
  "bad-ttl": "error.badTtl",
  "bad-rule-name": "error.badRuleName",
  "profile-inbounds": "error.profileInbounds",
  "bad-action": "error.badAction",
  "bad-target": "error.badTarget",
  "bad-rule-client": "error.badRuleClient",
  "bad-rule-inbound": "error.badRuleInbound",
  "bad-source-port": "error.badSourcePort",
  "unknown-inbound": "error.unknownInbound",
  "bad-test-target": "error.badTestTarget",
  "bad-protocol": "error.badProtocol",
  "bad-bittorrent-route": "error.badBitTorrentRoute",
  "no-outbound": "error.noOutbound",
  "too-many": "error.tooMany",
  "unknown-rule": "error.unknownRule",
  "empty-target": "error.emptyTarget",
  "outbound-off": "error.outboundOff",
  "outbound-down": "error.outboundDown",
  "url-taken": "error.urlTaken",
  "unknown-source": "error.unknownSource",
  invalid: "error.invalid",
  "builtin-role": "error.builtinRole",
  "role-in-use": "error.roleInUse",
  "last-admin": "error.lastAdmin",
  self: "error.self",
  "bad-token-name": "error.badTokenName",
  "bad-token-lifetime": "error.badTokenLifetime",
  "unknown-token": "error.unknownToken",
  "unknown-route": "error.unknownRoute",
  "token-name-taken": "error.tokenNameTaken",
  "role-has-tokens": "error.roleHasTokens",
  "backup-empty": "error.backupEmpty",
  "backup-not-database": "error.backupNotDatabase",
  "backup-foreign": "error.backupForeign",
  "backup-damaged": "error.backupDamaged",
  "backup-newer": "error.backupNewer",
  "backup-elsewhere": "error.backupElsewhere",
  "backup-large": "error.backupLarge",
  "tunnel-access-unconfirmed": "error.tunnelAccessUnconfirmed",
  "firewall-refused": "error.firewallRefused",
}

export async function signIn(user: string, password: string): Promise<Session> {
  const session = (await bare.post<Session>("/auth/login", { user, password })).data
  keep(session)

  return session
}

export async function changePassword(current: string | null, next: string): Promise<Session> {
  const data = current === null ? { next } : { current, next }
  const session = (await client.post<Session>("/auth/password", data)).data
  keep(session)

  return session
}

export async function whoAmI(): Promise<Account> {
  return (await client.get<Account>("/auth/me")).data
}

export async function signOut(): Promise<void> {
  try {
    await client.post("/auth/logout")
  } finally {
    drop()
  }
}

function knownCode(code: unknown): code is string {
  return typeof code === "string" && Object.hasOwn(complaints, code)
}

export function reason(code: string): TextKey {
  return knownCode(code) ? complaints[code] : "error.failed"
}

export function complaintCode(error: unknown): string | null {
  const code: unknown = axios.isAxiosError(error) ? error.response?.data?.error : null

  return knownCode(code) ? code : null
}

export function complaint(error: unknown): TextKey {
  const code = complaintCode(error)
  if (code !== null) {
    return complaints[code]
  }

  if (axios.isAxiosError(error)) {
    const status = error.response?.status
    switch (status) {
      case undefined: return "error.silent"
      case 401: return "error.sessionEnded"
      case 403: return "error.forbidden"
      case 429: return "error.tooManyRequests"
      default: return status >= 500 ? "error.serverFailure" : "error.failed"
    }
  }

  return "error.failed"
}
