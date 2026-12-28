const storageKey = "amneziageo.refresh"

let accessToken: string | null = null
let changeUntil: number | null = null

export interface Tokens {
  access: string
  refresh: string | null
  mustChangePassword: boolean
  expiresIn: number
}

export function access(): string | null {
  return accessToken
}

export function passwordDeadline(): number | null {
  return changeUntil
}

export function refresh(): string | null {
  if (changeUntil !== null) {
    return null
  }
  try {
    return localStorage.getItem(storageKey)
  } catch {
    return null
  }
}

export function keep(tokens: Tokens): void {
  accessToken = tokens.access
  changeUntil = tokens.mustChangePassword ? Date.now() + tokens.expiresIn * 1000 : null
  try {
    if (!tokens.mustChangePassword && tokens.refresh) {
      localStorage.setItem(storageKey, tokens.refresh)
    } else {
      localStorage.removeItem(storageKey)
    }
  } catch {
    return
  }
}

export function drop(): void {
  accessToken = null
  if (changeUntil !== null) {
    changeUntil = null
    return
  }
  try {
    localStorage.removeItem(storageKey)
  } catch {
    return
  }
}
