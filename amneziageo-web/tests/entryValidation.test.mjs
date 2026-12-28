import test from "node:test"
import assert from "node:assert/strict"
import { missingDns, targetIssue } from "../src/components/entryValidation.ts"

const start = {
  name: "", clients: [], inbounds: [], ports: [], sourcePorts: [], protocol: "any", ruleIds: [], action: "direct",
  criterion: { targets: [], dnsMode: "default", dns: [], dnsMembers: {} },
}
const linked = { ...start, name: "example.com", action: "out", outbound: "vpn" }

test("a name and outbound do not supply a selected destination", () => {
  assert.equal(targetIssue(linked, start, false, false), "routing.targetNeeded")
  const draft = { ...linked, criterion: { ...linked.criterion, targets: ["example.com"] } }
  assert.equal(targetIssue(draft, start, false, false), null)
  assert.equal(targetIssue(draft, start, false, true), "routing.scopeNeeded")
})

test("any address accepts each supported restriction", () => {
  assert.equal(targetIssue(linked, start, false, true), "routing.scopeNeeded")
  for (const filter of [{ clients: ["pc"] }, { inbounds: ["awg1"] }, { ports: ["443"] }, { sourcePorts: ["123"] }, { protocol: "udp" }]) {
    assert.equal(targetIssue({ ...linked, ...filter }, start, false, true), null)
  }
})

test("default, legacy wildcard and address sets preserve their save rules", () => {
  assert.equal(targetIssue(linked, start, true, true), null)
  assert.equal(targetIssue(linked, linked, false, true), null)
  assert.equal(targetIssue(linked, { ...linked, protocol: "tcp" }, false, true), "routing.scopeNeeded")
  const grouped = { ...start, criterion: undefined }
  assert.equal(targetIssue(grouped, grouped, false, false), "routing.setNeeded")
  assert.equal(targetIssue({ ...grouped, ruleIds: [1] }, grouped, false, false), null)
})

test("only custom DNS without addresses blocks a non-blocking route", () => {
  const custom = { ...linked.criterion, dnsMode: "custom" }
  assert.equal(missingDns({ ...linked, criterion: custom }), true)
  assert.equal(missingDns({ ...linked, criterion: { ...custom, dns: ["192.0.2.1"] } }), false)
  assert.equal(missingDns({ ...linked, criterion: { ...custom, dnsMembers: { vpn: ["192.0.2.2"] } } }), false)
  assert.equal(missingDns({ ...linked, action: "block", criterion: custom }), false)
  assert.equal(missingDns({ ...linked, criterion: { ...custom, dnsMode: "system" } }), false)
  assert.equal(missingDns(linked), false)
})
