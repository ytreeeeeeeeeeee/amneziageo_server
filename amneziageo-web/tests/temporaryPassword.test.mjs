import test from "node:test"
import assert from "node:assert/strict"
import { registerHooks } from "node:module"

const hooks = registerHooks({
  resolve(id, context, next) {
    return next(id === "./tokens" || id === "./client" ? id + ".ts" : id, context)
  },
})
globalThis.document = { baseURI: "https://panel.example/" }
const { changePassword, complaint, signIn } = await import("../src/api/auth.ts")
const { bare, client, whenSessionLost } = await import("../src/api/client.ts")
const { access, passwordDeadline, refresh } = await import("../src/api/tokens.ts")
delete globalThis.document
hooks.deregister()

const limited = { access: "confirmation", refresh: null, mustChangePassword: true, expiresIn: 300 }
const full = { access: "session", refresh: "refresh", mustChangePassword: false, expiresIn: 600 }
const storage = new Map()
Object.defineProperty(globalThis, "localStorage", { value: {
  getItem: key => storage.get(key) ?? null,
  setItem: (key, value) => storage.set(key, value),
  removeItem: key => storage.delete(key),
} })

async function login() {
  bare.defaults.adapter = async config => {
    assert.equal(config.url, "/auth/login")
    return { data: limited }
  }
  await signIn("user", "temporary")
}

test("a temporary login only sends the new password with the in-memory confirmation", async () => {
  const started = Date.now()
  await login()
  assert.equal(storage.size, 0)
  assert.ok(passwordDeadline() >= started + 300000)
  assert.ok(passwordDeadline() <= Date.now() + 300000)
  client.defaults.adapter = async config => {
    assert.equal(config.url, "/auth/password")
    assert.equal(config.headers.Authorization, "Bearer confirmation")
    assert.deepEqual(JSON.parse(config.data), { next: "replacement" })
    return { data: full }
  }
  await changePassword(null, "replacement")
  assert.equal(passwordDeadline(), null)
  assert.equal(access(), full.access)
  assert.equal(refresh(), full.refresh)
})

test("correctable errors keep the confirmation", async () => {
  await login()
  for (const [error, key] of [["weak", "error.weak"], ["password-reused", "error.passwordReused"]]) {
    client.defaults.adapter = async config => {
      throw Object.assign(new Error(error), { config, isAxiosError: true, response: { status: 400, data: { error } } })
    }
    await assert.rejects(changePassword(null, "temporary"), failure => complaint(failure) === key)
    assert.equal(access(), limited.access)
    assert.equal(refresh(), null)
  }
})

test("a rejected confirmation cannot retry with a refresh token from another tab", async () => {
  await login()
  storage.set("amneziageo.refresh", "other-tab")
  let lost = 0
  let renewals = 0
  whenSessionLost(() => { lost++ })
  bare.defaults.adapter = async () => {
    renewals++
    return { data: full }
  }
  client.defaults.adapter = async config => {
    throw Object.assign(new Error("unauthorized"), { config, response: { status: 401 } })
  }
  await assert.rejects(changePassword(null, "replacement"))
  assert.equal(renewals, 0)
  assert.equal(lost, 1)
  assert.equal(passwordDeadline(), null)
  assert.equal(access(), null)
  assert.equal(refresh(), "other-tab")
})

test("a regular change still sends the current password", async () => {
  bare.defaults.adapter = async () => ({ data: full })
  await signIn("user", "current")
  client.defaults.adapter = async config => {
    assert.equal(config.headers.Authorization, "Bearer session")
    assert.deepEqual(JSON.parse(config.data), { current: "current", next: "replacement" })
    return { data: full }
  }
  await changePassword("current", "replacement")
})
