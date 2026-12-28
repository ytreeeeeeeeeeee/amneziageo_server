import assert from "node:assert/strict"
import test from "node:test"
import {
  addsAccess, changePermission, policyChanged, remainingLimit, selectionDelta, staleSelection, updateSelections,
} from "../src/components/peerDraft.ts"

const original = {
  role: "subscriptions", view: "public", clientIds: [1], groups: [],
  expectedClientIds: [1], expectedGroupIds: [], expectedLinkVersion: "v1",
}
const full = { ...original, view: "full" }
const group = { anchorClientId: 2, grantId: null, version: "members" }

test("changing another section preserves the previous selection and undo removes just that edit", () => {
  const grant = { ...original, groups: [group] }
  const revoke = { ...full, clientIds: [] }
  const both = updateSelections(updateSelections([], grant), revoke)
  assert.deepEqual(both, [grant, revoke])
  assert.deepEqual(updateSelections(both, original), [revoke])
  assert.equal(addsAccess(grant), true)
  assert.equal(addsAccess(revoke), false)
  assert.equal(addsAccess({ ...original, clientIds: [2] }), true)
})

test("public and full selections share the role limit including groups", () => {
  const grant = { ...original, groups: [group] }
  const revoke = { ...full, clientIds: [] }
  assert.equal(remainingLimit(full, 2, [grant]), 1)
  assert.equal(remainingLimit(original, 1, [grant, revoke]), 2)
  assert.equal(remainingLimit({ ...full, role: "amnezia" }, 4, [grant]), 4)
  assert.equal(selectionDelta(revoke), -1)
  assert.equal(selectionDelta(grant), 1)
})

test("stale policy, client and group grants cannot replace another edit", () => {
  const stored = { linkVersion: "v1", clientIds: [1], groups: [group] }
  assert.equal(staleSelection(original, stored), false)
  assert.equal(staleSelection(original, { ...stored, linkVersion: "v2" }), true)
  assert.equal(staleSelection(original, { ...stored, clientIds: [5] }), true)
  assert.equal(staleSelection(original, { ...stored, groups: [{ ...group, grantId: "added" }] }), true)
  assert.equal(staleSelection(original, undefined), true)
})

test("publication is an independent change and restoring true defaults clears edits", () => {
  const settings = { role: "proxy", receiveCatalog: true, sendCatalog: true, publishToClients: false }
  const saved = { roles: [settings] }
  const changed = (values) => policyChanged({ roles: [{ ...settings, ...values }] }, saved)
  assert.equal(changed({ receiveEnabled: true }), false)
  assert.equal(changed({ receiveEnabled: false }), true)
  assert.equal(changed({ publishToClients: true }), true)
  assert.equal(changed({ sendCatalog: false }), true)
})

test("pausing and resuming a sender preserves each role's publication choice", () => {
  for (const publishToClients of [true, false]) {
    const sender = { role: "subscriptions", sendCatalog: true, publishToClients, receiveCatalog: false }
    const proxy = { role: "proxy", sendCatalog: true, publishToClients: !publishToClients }
    const saved = { roles: [sender, proxy] }
    const paused = changePermission(saved, "subscriptions", "sendCatalog", false)
    assert.deepEqual(paused.roles, [{ ...sender, sendCatalog: false }, proxy])
    assert.equal(policyChanged(paused, saved), true)
    const resumed = changePermission(structuredClone(paused), "subscriptions", "sendCatalog", true)
    assert.deepEqual(resumed, saved)
    assert.equal(policyChanged(resumed, saved), false)
  }
})
