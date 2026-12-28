import axios from "axios"
import type { Text } from "@/i18n"
import { complaint } from "./auth"

export interface TunnelAddressConflict {
  name: string
  range: string
  otherName: string
  otherRange: string
}

export function tunnelAddressConflictText(t: Text, conflict: TunnelAddressConflict): string {
  return t("error.tunnelAddressConflict", {
    name: conflict.name, range: conflict.range, other: conflict.otherName, otherRange: conflict.otherRange,
  })
}

export function tunnelFault(t: Text, error: unknown): string {
  if (axios.isAxiosError(error) && error.response?.data?.error === "tunnel-address-conflict") {
    const conflict = error.response.data.conflict as TunnelAddressConflict | undefined
    if (conflict) return tunnelAddressConflictText(t, conflict)
  }
  return t(complaint(error))
}
