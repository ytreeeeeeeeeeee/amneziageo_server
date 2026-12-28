import { existsSync, readFileSync } from 'node:fs'

const props = new URL('../Directory.Build.props', import.meta.url)
const version = process.env.VERSION || (existsSync(props)
  ? readFileSync(props, 'utf8').match(/<Version>([\d.]+)<\/Version>/)?.[1]
  : undefined)

export const webVersion = { 'import.meta.env.VITE_PANEL_VERSION': JSON.stringify(version ?? '') }
