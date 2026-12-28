import test from "node:test"
import assert from "node:assert/strict"
import { diagnosticTab, diagnosticTabs, diagnosticLink } from "../src/components/diagnosticTabs.ts"
import { serviceInstalled } from "../src/components/serviceWords.ts"

const all = diagnosticTabs(true, true, true)

test("diagnostics separate state readers from journal managers", () => {
  assert.deepEqual(all, ["services", "events", "connections", "boot"])
  assert.deepEqual(diagnosticTabs(true, false, true), ["services"])
  assert.deepEqual(diagnosticTabs(false, true, true), ["events", "connections", "boot"])
  assert.deepEqual(diagnosticTabs(false, true, false), ["events", "boot"])
  assert.deepEqual(diagnosticTabs(false, false, true), [])
  assert.equal(diagnosticTab(new URLSearchParams(), all), "services")
  assert.equal(diagnosticTab(new URLSearchParams("entry=abc"), diagnosticTabs(true, false, true)), "services")
  assert.equal(diagnosticTab(new URLSearchParams("tab=services"), diagnosticTabs(false, true, true)), "events")
  assert.equal(diagnosticTab(new URLSearchParams("log=connections"), diagnosticTabs(true, true, false)), "services")
})

test("legacy journal links open the matching tab and keep the selected entry and filters", () => {
  for (const search of ["entry=abc", "log=events", "level=Warning", "sort=time&dir=asc"]) {
    assert.equal(diagnosticTab(new URLSearchParams(search), all), "events")
  }

  const original = new URLSearchParams("log=connections&client=Alice&shown=records&level=Warning")
  assert.equal(diagnosticTab(original, all), "connections")
  const services = new URLSearchParams(diagnosticLink(original, "services"))
  assert.equal(diagnosticTab(services, all), "services")
  assert.equal(services.has("log"), false)
  assert.equal(services.get("client"), "Alice")
  assert.equal(services.get("shown"), "records")
  assert.equal(services.get("level"), "Warning")
  assert.equal(original.get("log"), "connections")

  const reference = new URLSearchParams("entry=abc&level=Critical")
  const other = new URLSearchParams(diagnosticLink(reference, "services"))
  assert.equal(diagnosticTab(other, all), "services")
  const back = new URLSearchParams(diagnosticLink(other, "events"))
  assert.equal(diagnosticTab(back, all), "events")
  assert.equal(back.get("entry"), "abc")
  assert.equal(back.get("level"), "Critical")
})

test("a stale service report cannot reactivate removed role failures", () => {
  const visible = (...roles) => ["panel", "endpoint", "dns", "subscription", "updates", "proxy", "certificate"]
    .filter((kind) => serviceInstalled(kind, (role) => roles.includes(role)))
  assert.deepEqual(visible(), ["panel", "certificate"])
  assert.deepEqual(visible("amnezia"), ["panel", "endpoint", "dns", "certificate"])
  assert.deepEqual(visible("proxy"), ["panel", "proxy", "certificate"])
  assert.deepEqual(visible("subscriptions", "updates"), ["panel", "subscription", "updates", "certificate"])
})

test("host boot link is restricted to users with access management", () => {
  const boot = new URLSearchParams("tab=boot")
  assert.equal(diagnosticTab(boot, all), "boot")
  assert.equal(diagnosticTab(boot, diagnosticTabs(false, true, false)), "boot")
  assert.equal(diagnosticTab(boot, diagnosticTabs(true, false, true)), "services")
})
