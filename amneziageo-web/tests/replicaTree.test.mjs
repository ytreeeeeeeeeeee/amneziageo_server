import assert from "node:assert/strict"
import test from "node:test"
import { alignSubscriptions, changeAccess, selection, subscriptionTree } from "../src/components/replicaTree.ts"

const members = ["Office", "Tablet", "Mobile"].map((name, i) => ({
  clientId: i + 1, name, interfaceName: i === 1 ? "awg1" : "awg0", available: true,
}))
const laptop = { ...members[2], clientId: 4, name: "Mobile", interfaceName: "awg2" }
const group = { anchorClientId: 1, grantId: null, version: "members-1", members, available: true }
const current = { choices: [...members, laptop], groups: [group] }
const empty = { clientIds: [], groups: [], expectedClientIds: [], expectedGroupIds: [], expectedLinkVersion: "v1" }
const tree = (edit, q = "", iface = "", saved = current) => subscriptionTree(saved, edit, q, iface)
const apply = (edit, view, checked, limit = 8, row) =>
  changeAccess(edit, row ? [view.branches[0]] : view.branches, view.filtered, checked, limit, row)

test("grouped profiles appear once, unrelated profiles remain selectable by id", () => {
  const view = tree(empty)
  assert.deepEqual(view.branches.map((b) => b.members.map((one) => one.clientId)), [[1, 2, 3], [4]])
  assert.deepEqual(view.interfaces, ["awg0", "awg1", "awg2"])
  assert.equal(view.checked, false)
  const all = apply(empty, view, true, 2).next
  assert.deepEqual(all.groups, [selection(group)])
  assert.deepEqual(all.clientIds, [4])
  assert.equal(tree(all).checked, true)
  assert.deepEqual(apply(all, tree(all), false).next, empty)
})

test("manual selection of every member never shares future members implicitly", () => {
  let edit = empty
  for (const member of members) {
    edit = apply(edit, tree(edit), true, 3, member).next
  }
  assert.deepEqual(edit.groups, [])
  assert.deepEqual(edit.clientIds, [1, 2, 3])
  const branch = tree(edit).branches[0]
  assert.equal(branch.partial, true)
  assert.equal(branch.checked, false)
  const next = changeAccess(edit, [branch], false, true, 3).next
  assert.deepEqual(next.groups, [selection(group)])
  assert.deepEqual(next.clientIds, [])
})

test("search intersects with interface and only changes matches including when all members match", () => {
  const edit = { ...empty, clientIds: [2, 4] }
  const view = tree(edit, "  MOBILE ", "awg0")
  assert.equal(view.found, 1)
  assert.equal(view.hidden.size, 2)
  assert.equal(view.branches[0].matches[0].clientId, 3)
  const picked = apply(edit, view, true).next
  assert.deepEqual(picked.clientIds, [2, 4, 3])
  assert.deepEqual(apply(picked, tree(picked, "mobile", "awg0"), false).next, edit)
  const byGroup = tree(empty, tree(empty).branches[0].name)
  assert.deepEqual(apply(empty, byGroup, true).next.clientIds, [1, 2, 3])
  assert.deepEqual(apply(empty, byGroup, true).next.groups, [])
  assert.equal(tree(picked, "missing").disabled, true)
  assert.equal(tree(picked, "missing").hidden.size, 3)
})

test("unchecking a filtered row splits the saved subscription without changing hidden profiles", () => {
  const granted = { ...group, grantId: "grant" }
  const saved = { ...current, groups: [granted] }
  const edit = { ...empty, groups: [selection(granted)], expectedGroupIds: ["grant"], clientIds: [4] }
  const view = tree(edit, "", "awg1", saved)
  assert.equal(view.checked, true)
  assert.equal(view.hidden.size, 3)
  assert.equal(apply(edit, view, false, 2).error, "federation.treeLimit")
  const { next, split } = apply(edit, view, false, 3)
  assert.equal(split, true)
  assert.deepEqual(next.clientIds, [4, 1, 3])
  assert.deepEqual(next.groups, [])
  assert.deepEqual(next.expectedGroupIds, ["grant"])
  assert.deepEqual(edit.groups, [selection(granted)])
})

test("bulk selection is atomic at the server limit and never grants unavailable individuals", () => {
  assert.equal(apply(empty, tree(empty), true, 1).error, "federation.treeLimit")
  assert.deepEqual(empty.clientIds, [])
  const inactive = { ...members[0], available: false }
  const saved = { choices: members.slice(1), groups: [{ ...group, members: [inactive, ...members.slice(1)] }] }
  assert.equal(tree(empty, "Office", "", saved).disabled, true)
  const picked = apply(empty, tree(empty, "", "awg0", saved), true).next
  assert.deepEqual(picked.clientIds, [3])
  const whole = apply(empty, tree(empty, "", "", saved), true).next
  assert.equal(apply(whole, tree(whole, "Tablet", "", saved), false).error, "federation.treeHiddenUnavailable")
  assert.deepEqual(apply(whole, tree(whole, "", "", saved), false, 8, members[1]).next.clientIds, [3])
})

test("existing unavailable permissions can be removed and overlapping grants survive unrelated changes", () => {
  const single = { ...group, grantId: "kept", available: false, members: [{ ...members[0], available: false }] }
  const saved = { choices: [...single.members, laptop], groups: [single] }
  const edit = { ...empty, clientIds: [1], groups: [selection(single)] }
  const view = tree(edit, "", "", saved)
  assert.equal(view.branches[0].checked, true)
  assert.equal(view.branches[0].individual, 1)
  const updated = apply(edit, tree(edit, "", "awg2", saved), true).next
  assert.deepEqual(updated.groups, edit.groups)
  assert.deepEqual(updated.clientIds, [1, 4])
  assert.deepEqual(changeAccess(edit, [view.branches[0]], false, false, 2).next, empty)
})

test("server type is a read-only filter combined with interface and query", () => {
  const edit = { ...empty, clientIds: [1, 3] }
  const own = subscriptionTree(current, edit, "mobile", "awg0", "own", true)
  assert.equal(own.found, 1)
  assert.equal(own.hidden.size, 1)
  const trusted = subscriptionTree(current, edit, "", "", "trusted", true)
  assert.equal(trusted.branches.length, 0)
  assert.equal(trusted.hidden.size, 2)
  assert.equal(trusted.disabled, true)
  assert.equal(subscriptionTree(current, edit, "", "", "trusted", false).found, 4)
  assert.deepEqual(edit.clientIds, [1, 3])
})

test("one tree preserves different grant IDs, membership order and available copies", () => {
  const first = { ...current, groups: [{ ...group, grantId: "public" }] }
  const fullMembers = [{ ...members[2], available: false }, members[0], members[1]]
  const full = { ...current, groups: [{ ...group, grantId: "full", members: fullMembers }], choices: [] }
  const [a, b] = alignSubscriptions([first, full])
  assert.equal(a.groups[0].grantId, "public")
  assert.equal(b.groups[0].grantId, "full")
  assert.equal(b.choices.find((one) => one.clientId === 4).available, false)
  assert.deepEqual(a.groups[0].members.map((one) => one.clientId), b.groups[0].members.map((one) => one.clientId))
  assert.equal(a.groups[0].members.find((one) => one.clientId === 3).available, true)
  assert.equal(b.groups[0].members.find((one) => one.clientId === 3).available, false)
  assert.equal(alignSubscriptions([first, { ...current, groups: [{ ...group, version: "changed" }] }]), null)
})

test("a saved single-member group remains one branch for both views", () => {
  const existing = { ...group, grantId: "legacy", members: [members[0]] }
  const [a, b] = alignSubscriptions([{ ...current, groups: [existing] }, { ...current, groups: [] }])
  const original = tree({ ...empty, groups: [selection(existing)] }, "", "", a)
  const other = tree(empty, "", "", b)
  assert.equal(original.found, 4)
  assert.equal(other.found, 4)
  assert.equal(original.branches[0].checked, true)
  const next = changeAccess(empty, [other.branches[0]], false, true, 1).next
  assert.deepEqual(next.groups, [])
  assert.deepEqual(next.clientIds, [1])
})
