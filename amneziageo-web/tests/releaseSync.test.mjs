import assert from "node:assert/strict"
import test from "node:test"
import { ru } from "../src/i18n/ru.ts"
import { issueDetails } from "../src/components/releaseSourceIssue.ts"
import { sourceTitle, sourcePreference, canAddDefault, defaultRepository, editSourceUrl, presetChanged, sourceChange, sourceUrl, switchSource, validToken, releaseSyncState, repositoryUrl, syncAdvice } from "../src/components/releaseSyncState.ts"

const last = {
  downloaded: 2, skipped: 3, conflicts: 1, failed: 1,
  conflictIds: ["windows.exe"], failedIds: ["linux.deb"],
}
const initial = { available: true, github: [], canRestore: false, automatic: false, sources: ["alpha", "beta", "alpha"], running: false, last }

const peer = {
  id: "alpha", kind: "linked", url: "https://updates.example.org:9000/private/?token=hidden",
  receive: true, send: false, enabled: true, running: false, canCancel: false, error: "http-503", last,
}

test("only enabled receiving sources allow manual and scheduled downloads", () => {
  for (const [receive, send] of [[true, true], [true, false], [false, true], [false, false]]) {
    for (const enabled of [true, false]) {
      const row = { ...peer, enabled, receive, send }
      const view = releaseSyncState(initial, row, undefined, false)
      assert.equal(view.mayRun, receive && enabled)
      assert.equal(view.mayConfigure, true)
      assert.equal(view.last, last)
      assert.equal(view.error, "http-503")
    }
  }
  assert.equal(releaseSyncState({ ...initial, available: false }, peer, undefined, false).mayRun, false)
  assert.equal(releaseSyncState(initial, peer, undefined, true).mayRun, false)
  assert.equal(releaseSyncState(initial, peer, { automatic: true }, false).mayConfigure, false)
})

test("manual and scheduled sync only clear the running row and allow targeted cancellation", () => {
  const running = { ...initial, running: true }
  for (const [status, row, pending] of [
    [initial, peer, { run: peer.id }],
    [running, { ...peer, running: true, canCancel: true }, undefined],
  ]) {
    const view = releaseSyncState(status, row, pending, false)
    assert.equal(view.running, true)
    assert.equal(view.mayCancel, true)
    assert.equal(view.mayRun, false)
    assert.equal(view.mayConfigure, false)
    assert.equal(view.last, null)
    assert.equal(view.error, null)
    const other = releaseSyncState(status, { ...peer, id: "beta" }, pending, false)
    assert.equal(other.running, false)
    assert.equal(other.mayRun, false)
    assert.equal(other.mayCancel, false)
    assert.equal(other.last, last)
    assert.equal(other.error, "http-503")
    assert.equal(releaseSyncState(status, row, pending, false, row.id).mayCancel, false)
  }
  const done = releaseSyncState(initial, { ...peer, cancelled: true }, undefined, false)
  assert.equal(done.last, null)
  assert.equal(done.error, null)
  assert.equal(done.mayRun, true)
})

test("source diagnostics allow only known codes and channels and never include a linked panel path", () => {
  const t = key => ru[key]
  const item = { ...peer, channel: "stable", stage: "download", lastAttempt: "2026-01-01T10:00:00Z" }
  const title = sourceTitle(peer)
  assert.equal(title, "updates.example.org:9000")
  const report = issueDetails(t, "ru", item, title, peer.error)
  assert.ok(report.details.includes("HTTP 503"))
  assert.ok(report.details.includes("Stable"))
  assert.ok(report.details.includes(ru["sync.downloading"]))
  assert.ok(report.details.includes(ru["sync.unavailableAdmin"]))
  assert.doesNotMatch(report.details, /hidden|private|token=/)
  const unsafe = issueDetails(t, "ru", { ...item, channel: "private" }, title, "http-500?token=hidden")
  assert.doesNotMatch(unsafe.details, /hidden|private|token=/)
})

test("catalog failures explain the cause and next step without raw codes", () => {
  for (const code of ["no-installers","manifest","version","channel","no-releases","metadata","integrity","invalid"]) {
    const report = issueDetails(key => ru[key], "ru", peer, "github.com/example/client", code)
    assert.equal(report.text, ru["sync." + code])
    assert.ok(report.details.includes(ru["sync." + code + "Admin"]))
    assert.doesNotMatch(report.details, / · invalid|undefined/)
  }
})

const official = { url: defaultRepository, stable: true, beta: false }
const custom = { url: "https://github.com/acme/releases", stable: false, beta: true }
const standalone = { ...initial, sources: [], github: [official], automatic: true }

test("source actions preserve unrelated channels, credentials and schedules", () => {
  const extra = { ...custom, hasToken: true, automatic: true }
  const status = { ...standalone, github: [official, extra] }
  const item = { ...peer, kind: "github", url: official.url }
  for (const action of [{ automatic: false }, { enabled: false }, { remove: true }]) {
    const result = sourcePreference(status, item, action)
    assert.equal(result.automatic, status.automatic)
    assert.equal(result.target, item.id)
    assert.deepEqual(result.github, action.remove ? [extra] : [{ ...official, ...action }, extra])
    assert.deepEqual(sourcePreference(status, peer, action), { linked: { id: peer.id, ...action } })
  }
})

test("repository links must not include credentials, redirects or arbitrary URL components", () => {
  assert.equal(repositoryUrl("  HTTPS://GitHub.com/Ytreeeeeeeeeeee/AmneziaGeo.git/  "), defaultRepository)
  for (const url of [
    "http://github.com/org/client", "https://evil.github.com/org/client", "https://github.com@evil.com/org/client",
    "https://secret@github.com/org/client", "https://github.com:443/org/client", "https://github.com/o--rg/client",
    "https://github.com/-org/client", "https://github.com/org/..", "https://github.com/org/%2E",
    "https://github.com/org/repo.git.git", defaultRepository + "/releases", defaultRepository + "?token=secret",
    defaultRepository + "#secret", defaultRepository + "//", "javascript:alert(1)",
    "https://github.com/" + "a".repeat(40) + "/repo", "https://github.com/a/" + "b".repeat(101),
  ]) assert.equal(repositoryUrl(url), null)
})

test("sources are unique and have at least one channel", () => {
  const duplicate = { ...official, url: defaultRepository.toUpperCase() + ".git/" }
  assert.equal(sourceChange(standalone, undefined, duplicate).error, "clientUpdates.repositoryDuplicate")
  assert.equal(sourceChange(standalone, undefined, { ...custom, beta: false }).error, "clientUpdates.channelRequired")
  assert.equal(sourceChange(initial, undefined, { ...custom, url: " " }).error, "clientUpdates.repositoryInvalid")
  const full = { ...standalone, github: Array.from({ length: 8 }, (_, i) => ({ ...custom, url: custom.url + i })) }
  assert.equal(sourceChange(full, undefined, official).error, "clientUpdates.sourceLimit")
})

test("add, edit and remove preserve other sources and leave the global schedule unchanged", () => {
  const added = sourceChange(standalone, undefined, { ...custom, url: custom.url + ".git" }).action
  assert.deepEqual(added, { github: [official, custom], automatic: true })
  const both = { ...standalone, ...added }
  const edited = { ...official, beta: true }
  assert.deepEqual(sourceChange(both, official.url, edited).action, { github: [edited, custom], automatic: true })
  assert.equal(sourceChange(both, official.url, custom).error, "clientUpdates.repositoryDuplicate")
  assert.deepEqual(sourceChange(both, official.url).action, { github: [custom], automatic: true })
  assert.equal(sourceChange(standalone, custom.url).error, "clientUpdates.sourceChanged")
  assert.deepEqual(sourceChange(standalone, official.url).action, { github: [], automatic: true })
  assert.deepEqual(sourceChange({ ...standalone, sources: ["alpha"] }, official.url).action, { github: [], automatic: true })
})

test("support details include configured repositories only, without credentials or URL parameters", () => {
  const name = "github.com/ytreeeeeeeeeeee/amneziageo"
  const unsafe = "github.com/acme/releases?token=secret"
  const ids = [name, name, name + ":beta", name + ":unknown", unsafe, "github.com/other/project", "github.com/../something"]
  assert.equal(syncAdvice("check", ids, [], [official, { ...custom, url: "https://" + unsafe }]), "check\n" + name + "\n" + name + ":beta")
})

test("only an absent preset may be added after a status refresh", () => {
  const preset = { source: official, automatic: true }
  assert.equal(canAddDefault({ ...initial, preset }), true)
  assert.equal(canAddDefault({ ...initial, preset, available: false }), true)
  assert.equal(canAddDefault({ ...standalone, preset }), false)
  assert.equal(canAddDefault({ ...initial, preset, github: [{ ...custom, isDefault: true }] }), false)
  assert.equal(canAddDefault({ ...standalone, preset: { source: custom, automatic: false } }), true)
  assert.equal(canAddDefault({ ...initial, preset, github: Array(8).fill(custom) }), false)
  assert.equal(canAddDefault(initial), false)
})

const mirror = { kind: "server", url: "https://updates.example.org:9090/Geo/", stable: true, beta: false }

test("update server links use HTTPS, keep path case and reject credentials and parameters", () => {
  assert.equal(sourceUrl(mirror), "https://updates.example.org:9090/Geo")
  assert.equal(sourceUrl({ ...mirror, url: "https://UPDATES.example.org:443/Geo/" }), "https://updates.example.org/Geo")
  for (const url of ["https://", "http://updates.example/", "https://user:password@updates.example/",
    mirror.url + "?token=private", mirror.url + "#private", mirror.url + "in valid", "javascript:alert(1)"]) {
    assert.equal(sourceUrl({ ...mirror, url }), null)
  }
  const action = sourceChange(standalone, undefined, mirror).action
  assert.equal(action.github[1].kind, "server")
  assert.equal(sourceChange({ ...initial, ...action }, undefined, mirror).error, "clientUpdates.repositoryDuplicate")
  const details = syncAdvice("check", ["updates.example.org:9090", "updates.example.org:9090/Geo/"], [], [mirror])
  assert.equal(details, "check\nupdates.example.org:9090")
})

test("access tokens can be set, kept or explicitly removed per source", () => {
  for (const source of [official, mirror]) {
    const added = sourceChange(initial, undefined, { ...source, token: "test_token" }).action.github[0]
    assert.equal(added.token, "test_token")
    const held = { ...source, hasToken: true }
    const current = { ...initial, github: [held] }
    const updated = sourceChange(current, held.url, { ...held, beta: true }).action.github[0]
    assert.equal(updated.token, undefined)
    const removed = sourceChange(current, held.url, { ...held, token: "" }).action.github[0]
    assert.equal(removed.token, "")
    assert.equal(sourceChange(initial, undefined, { ...source, token: "bad token" }).error, "clientUpdates.invalidAccessToken")
  }
  assert.equal(validToken(), true)
  assert.equal(validToken("x".repeat(4096)), true)
  for (const invalid of ["x".repeat(4097), "token\n", "token\r\nheader", "токен", " "]) {
    assert.equal(validToken(invalid), false)
  }
})

test("mirror host and path checks reject local, invalid and GitHub endpoints", () => {
  for (const host of [
    "localhost", "a.localhost", "127.0.0.1", "127.1", "0.0.0.0", "224.1.1.1", "169.254.169.254",
    "[::]", "[::1]", "[::ffff:127.0.0.1]", "[::ffff:169.254.5.8]", "[fe80::4]", "[febf::1]", "[ff02::1]",
    "github.com", "api.github.com", "github.com.", "updates.example:0", "-x.invalid", "a_.invalid", "a..invalid",
  ]) {
    assert.equal(sourceUrl({ ...mirror, url: "https://" + host + "/releases" }), null, host)
  }
  for (const path of ["./update", "another/../releases", "geo%2F", "a:b", "a;b", "a".repeat(256)]) {
    assert.equal(sourceUrl({ ...mirror, url: mirror.url + path }), null, path)
  }
  for (const host of ["192.168.10.5:17995", "[fd5f::2]:17850", "releases.example", "srvapp", "[2001:db8::1]"]) {
    assert.equal(sourceUrl({ ...mirror, url: "https://" + host }), "https://" + host)
  }
})

test("changing type or destination never transfers a token or a default marker", () => {
  const local = { ...official, isDefault: true, hasToken: true, automatic: true }
  const editing = { ...local, token: "fixture" }
  const switched = switchSource(editing, "server")
  assert.deepEqual(switched, { kind: "server", url: "", stable: true, beta: false })
  const switchedBack = switchSource({ ...mirror, token: "other" }, "github")
  assert.deepEqual(switchedBack, { kind: "github", url: "", stable: true, beta: false })
  const current = { ...initial, preset: { source: official, automatic: true }, github: [local] }
  const renamed = editSourceUrl(editing, custom.url)
  assert.equal(renamed.token, undefined)
  const saved = sourceChange(current, local.url, renamed).action
  assert.deepEqual(saved.github[0], { ...official, url: custom.url, automatic: true })
  assert.equal(canAddDefault({ ...current, ...saved }), true)
  const unchanged = editSourceUrl(editing, local.url.toUpperCase() + ".git/")
  assert.equal(unchanged.token, "fixture")
})

test("a default confirmation becomes stale when any terminal setting changes", () => {
  const preset = { source: official, automatic: true }
  assert.equal(presetChanged({ ...initial, preset }, preset), false)
  assert.equal(presetChanged(initial, preset), true)
  for (const next of [
    { ...preset, automatic: false },
    { ...preset, source: { ...official, beta: true } },
    { ...preset, source: { ...official, stable: false } },
    { ...preset, source: { ...official, url: custom.url } },
  ]) assert.equal(presetChanged({ ...initial, preset: next }, preset), true)
})
