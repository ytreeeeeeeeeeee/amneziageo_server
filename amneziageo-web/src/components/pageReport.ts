import type { Text } from "@/i18n"
import { isAxiosError } from "axios"

export class InvalidPanelPath extends TypeError {
  readonly received: string

  constructor(value: unknown) {
    super("Expected a string in panel.path")
    this.received = value === null ? "null" : Array.isArray(value) ? "array" : typeof value
  }
}

function version(value: unknown, t: Text) {
  return typeof value === "string" && /^(?:dev|\d{1,5}(?:\.\d{1,5}){2,3}(?:-(?:test|beta)\.\d{1,6})?)$/.test(value)
    ? value : t("page.unknown")
}

// Keep bundled source locations without the host, panel path or function arguments.
export function pageFrames(error: unknown) {
  if (!(error instanceof Error) || typeof error.stack !== "string") {
    return []
  }
  const lines = error.stack.slice(0, 12_000).split("\n")
  const result: string[] = []
  for (const line of lines) {
    const location = /\/assets\/((?:index|updates|browser)-[\w-]{8}\.js:\d{1,7}:\d{1,7})\)?$/.exec(line.trim())
    if (location) {
      result.push(location[1])
    }
    if (result.length === 8) {
      break
    }
  }
  return result
}

function request(error: unknown) {
  if (!isAxiosError(error)) {
    return undefined
  }

  const config = error.config
  const method = typeof config?.method === "string" ? config.method.toUpperCase() : undefined
  const path = typeof config?.url === "string" ? config.url.split(/[?#]/, 1)[0] : undefined
  if (!method || !/^(?:GET|PUT|POST|DELETE|PATCH)$/.test(method)
    || !path || !/^\/(?:panel|configs|overview|health|dns|clients|components|diagnostics|firewall|overview\/services)$/.test(path)) {
    return undefined
  }
  return method + " /api" + path
}

// Unrecognized exception messages can contain credentials or server responses.
function reason(error: unknown, t: Text) {
  if (error instanceof InvalidPanelPath) {
    const message = error.received === "undefined" ? t("page.missingPath") : t("page.invalidPath", { type: error.received })
    return { type: "TypeError", message, api: "GET /api/panel", advice: t("page.checkPath") }
  }
  if (error instanceof Error && isAxiosError(error)) {
    const code = error.response?.status
    const status = typeof code === "number" && Number.isInteger(code) && code >= 400 && code <= 599
      ? "HTTP " + code : t("page.requestFailed")
    return { type: "AxiosError", message: status, api: request(error), advice: t("page.checkRequest") }
  }

  const type = error instanceof TypeError ? "TypeError" : error instanceof RangeError ? "RangeError"
    : error instanceof ReferenceError ? "ReferenceError" : error instanceof SyntaxError ? "SyntaxError" : "Error"
  const message = error instanceof Error && typeof error.message === "string" ? error.message : ""
  const property = /^Cannot read properties of (undefined|null) \(reading '(map|filter|replace|length|split|trim|find|includes|some|join|path|tag)'\)$/.exec(message)
  const detail = property ? t("page.missingProperty", { field: property[2], value: property[1] }) : t("page.hiddenError")
  return { type, message: detail, api: undefined, advice: t("page.renderAdmin") }
}

export function pageReport(t: Text, context: {
  time: string
  route: string
  panel: unknown
  server: unknown
  error: unknown
}) {
  const { time, route, panel, server, error } = context
  const cause = reason(error, t)
  const details = [
    time,
    t("page.route", { route }),
    t("page.versions", { panel: version(panel, t), server: version(server, t) }),
    cause.type + ": " + cause.message,
    t("page.request", { request: cause.api ?? t("page.unknown") }),
  ]
  if (error instanceof InvalidPanelPath) {
    const proxy = route.startsWith("/proxies/")
    const form = proxy ? t("proxies.title") : t("nav.interfaces")
    const source = proxy ? "ProxyForm (ProxyPage.tsx)" : "ConfigForm (ConfigForm.tsx)"
    details.push(t("page.pathContext", { form }), cause.advice, t("page.pathSource", { source }))
  } else {
    details.push(cause.advice)
  }
  return details.join("\n")
}
