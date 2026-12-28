import assert from "node:assert/strict"
import test from "node:test"
import { federationLinkState, federationServiceResult, filterPeers } from "../src/components/federationWords.ts"

const exchange = { enabled: true, lastSuccessAt: "2026-12-12T10:00:00Z", error: null }

test("link observations take precedence over a successful or failed catalog exchange", () => {
  const link = { enabled: true, status: "offline" }
  assert.equal(federationLinkState({ link, exchange }).text, "federation.exchangeUnreachable")
  const online = federationLinkState({ link: { ...link, status: "online" }, exchange: { ...exchange, error: "unauthorized" } })
  assert.equal(online.text, "federation.online")
  assert.equal(online.allowed, true)
})

test("neither a remote check nor an old success can re-enable a link", () => {
  for (const [status, enabled, text, canCheck] of [
    ["disabled", false, "federation.disabled", false],
    ["online", false, "federation.disabled", false],
    ["remote-disabled", true, "federation.remoteDisabled", true],
    ["revoked", true, "federation.revoked", false],
    ["revoked", false, "federation.revoked", false],
  ]) {
    const view = federationLinkState({ link: { status, enabled }, exchange })
    assert.equal(view.text, text)
    assert.equal(view.canCheck, canCheck)
    assert.equal(view.allowed, false)
    assert.equal(view.canEnable, status !== "revoked")
  }
})

test("legacy status and unsupported checks preserve exchange controls", () => {
  const legacy = federationLinkState({ exchange })
  assert.equal(legacy.allowed, true)
  assert.equal(legacy.canCheck, false)
  assert.equal(legacy.canEnable, false)
  assert.equal(legacy.text, "federation.exchangeReady")
  for (const status of ["pending", "unsupported"]) {
    const state = federationLinkState({ link: { status, enabled: true }, exchange })
    assert.equal(state.allowed, true)
    assert.equal(state.canEnable, true)
    assert.equal(state.canCheck, true)
    assert.notEqual(state.text, "federation.online")
  }
})

test("a service catalog does not establish that profiles arrived", () => {
  const role = { role: "subscriptions", direction: "receive" }
  const catalog = { role: role.role, available: true, items: [{ id: "service", port: 443 }] }
  const peer = { exchange: { ...exchange, catalogs: [catalog] } }
  const result = federationServiceResult(peer, role)
  assert.equal(result.summary, "federation.catalogReceived")
  assert.equal(result.lastSuccessAt, undefined)
  assert.equal(result.subscriptions, undefined)
  assert.equal(result.profiles, undefined)
  for (const [subscriptions, profiles] of [[0, 0], [1, 2]]) {
    const services = [{ role: role.role, lastSuccessAt: exchange.lastSuccessAt, subscriptions, profiles }]
    const synced = federationServiceResult({ ...peer, services }, role)
    assert.equal(synced.lastSuccessAt, exchange.lastSuccessAt)
    assert.equal(synced.subscriptions, subscriptions)
    assert.equal(synced.profiles, profiles)
  }
})

test("service errors stay with the failing role and retain its last successful sync", () => {
  const peer = {
    link: { enabled: true, status: "online" },
    services: [
      { role: "subscriptions", lastSuccessAt: exchange.lastSuccessAt, error: "replica-failed" },
      { role: "amnezia", lastSuccessAt: exchange.lastSuccessAt, error: null, profiles: 2 },
      { role: "proxy", error: "service-unavailable" },
    ],
  }
  const failed = federationServiceResult(peer, { role: "subscriptions", direction: "receive" })
  const vpn = federationServiceResult(peer, { role: "amnezia", direction: "both", profiles: true })
  assert.equal(federationLinkState(peer).text, "federation.online")
  assert.equal(failed.lastSuccessAt, exchange.lastSuccessAt)
  assert.equal(failed.error, "federation.copiesFailed")
  assert.equal(vpn.error, null)
  assert.equal(vpn.profiles, 2)
  assert.equal(vpn.subscriptions, null)
  assert.equal(federationServiceResult(peer, { role: "proxy", direction: "receive" }).error, "federation.serviceUnavailable")
})

test("a sending role never reports incoming copies or claims delivery to clients", () => {
  const role = { role: "subscriptions", direction: "send" }
  const services = [{ role: role.role, lastSuccessAt: exchange.lastSuccessAt, subscriptions: 1, profiles: 2 }]
  const peer = { exchange: { ...exchange, catalogs: [{ role: role.role, available: true, items: [] }] }, services }
  const result = federationServiceResult(peer, role)
  assert.equal(result.catalog, undefined)
  assert.equal(result.summary, "federation.catalogSent")
  assert.equal(result.subscriptions, null)
  assert.equal(result.profiles, null)
  assert.equal(federationServiceResult({}, role).summary, "federation.waitingRequest")
})

test("a paused direction hides received data without hiding an active outgoing role", () => {
  const role = { role: "subscriptions", direction: "both" }
  const settings = { role: role.role, receiveEnabled: false, receiveCatalog: true, sendCatalog: true }
  const peer = {
    policy: { roles: [settings] },
    exchange: { ...exchange, catalogs: [{ role: role.role, available: false, items: [] }] },
    services: [{ role: role.role, lastSuccessAt: exchange.lastSuccessAt, subscriptions: 1, profiles: 2 }],
  }
  const outgoing = federationServiceResult(peer, role)
  assert.equal(outgoing.summary, "federation.catalogSent")
  assert.equal(outgoing.error, null)
  assert.equal(outgoing.catalog, undefined)
  assert.equal(outgoing.profiles, null)
  assert.equal(outgoing.subscriptions, null)

  settings.sendCatalog = false
  peer.services[0].error = "replica-failed"
  const paused = federationServiceResult(peer, role)
  assert.equal(paused.summary, "federation.syncOff")
  assert.equal(paused.error, null)
  assert.equal(paused.lastSuccessAt, null)
})

test("peer filters keep the direction of each service and never combine different roles", () => {
  const roles = [
    { role: "subscriptions", direction: "send" },
    { role: "proxy", direction: "receive" },
    { role: "updates", direction: "both" },
  ]
  const peer = { address: "https://node.example/Panel", roles, link: { enabled: true, status: "online" } }
  const peers = [peer, { address: "other.example", roles: [], exchange }]
  assert.deepEqual(filterPeers(peers, {}), peers)
  assert.deepEqual(filterPeers(peers, { find: " NODE.exa ", status: "federation.online" }), [peer])
  assert.deepEqual(filterPeers(peers, { find: "other", status: "federation.online" }), [])
  assert.deepEqual(filterPeers(peers, { status: "federation.exchangeReady" }), [peers[1]])
  assert.deepEqual(filterPeers(peers, { service: "proxy", direction: "send" }), [])
  assert.deepEqual(filterPeers(peers, { service: "subscriptions", direction: "receive" }), [])
  for (const role of roles) {
    const expected = [{ ...peer, roles: [role] }]
    assert.deepEqual(filterPeers(peers, { service: role.role }), expected)
    assert.deepEqual(filterPeers(peers, { direction: role.direction }), expected)
    assert.deepEqual(filterPeers(peers, { service: role.role, direction: role.direction }), expected)
  }
  assert.equal(peer.roles.length, 3)
})

test("peer filtering follows displayed status and groups matches in one row", () => {
  const roles = [{ role: "proxy", direction: "send" }, { role: "amnezia", direction: "send" }]
  const peer = { address: "vpn.example", roles, link: { enabled: false, status: "online" }, exchange }
  assert.deepEqual(filterPeers([peer], { direction: "send", status: "federation.disabled" }), [peer])
  assert.deepEqual(filterPeers([peer], { status: "federation.online" }), [])
  assert.deepEqual(filterPeers([peer], { direction: "both" }), [])
})
