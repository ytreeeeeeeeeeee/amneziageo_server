export function shellWord(value: string) {
  return /^[a-zA-Z0-9._:/-]+$/.test(value) ? value : "'" + value.replaceAll("'", "'\\''") + "'"
}
