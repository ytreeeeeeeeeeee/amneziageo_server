import test from "node:test"
import assert from "node:assert/strict"
import { registerHooks } from "node:module"
import { en } from "../src/i18n/en.ts"
import { ru } from "../src/i18n/ru.ts"

const hooks = registerHooks({
  resolve(id, context, next) {
    return next(id === "./tokens" || id === "./client" ? id + ".ts" : id, context)
  },
})
globalThis.document = { baseURI: "https://panel.example/" }
const { complaint, complaintCode, reason } = await import("../src/api/auth.ts")
delete globalThis.document
hooks.deregister()

const response = (error, status = 400) => ({ isAxiosError: true, response: { status, data: { error, message: "private details" } } })

test("API errors use localized advice even when the status is generic", () => {
  for (const [code, key] of [
    ["raise-failed", "error.raiseFailed"], ["websocket-down", "error.webSocketDown"],
    ["no-dns-outbound", "error.noDnsOutbound"], ["proxy-path-taken", "error.proxyPathTaken"],
    ["update-channel-save-failed", "error.channelSaveFailed"], ["no-rights", "error.noRights"],
    ["updates-github-source", "error.githubSource"], ["updates-sync-busy", "error.syncBusy"],
    ["updates-sync-inactive", "error.syncInactive"], ["updates-preset-changed", "error.presetChanged"],
    ["updates-download-token", "error.downloadToken"],
    ["updates-no-restore", "error.noRestore"],
    ["test-channel-unavailable", "error.testUnavailable"], ["client-limits-not-applied", "error.trafficNotApplied"],
  ]) {
    const error = response(code, 500)
    assert.equal(complaintCode(error), code)
    assert.equal(complaint(error), key)
    assert.equal(reason(code), key)
    for (const words of [en, ru]) {
      assert.ok(words[key].length > 15)
      assert.doesNotMatch(words[key], /\{\w+\}|private details/)
    }
  }
})

test("unknown and malformed server errors cannot become diagnostic codes or message keys", () => {
  for (const code of ["private details", "constructor", "toString", "__proto__", ["bad-port"], {}, null]) {
    const error = response(code)
    assert.equal(complaintCode(error), null)
    assert.equal(complaint(error), "error.failed")
    assert.equal(reason(code), "error.failed")
  }
  for (const [status, key] of [[401, "error.sessionEnded"], [403, "error.forbidden"], [429, "error.tooManyRequests"], [502, "error.serverFailure"]]) {
    assert.equal(complaint(response("unknown", status)), key)
  }
  assert.equal(complaint({ isAxiosError: true }), "error.silent")
  assert.equal(complaint(new Error("private details")), "error.failed")
})
