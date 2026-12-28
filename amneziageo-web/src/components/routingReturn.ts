import { useLocation, useNavigate } from "react-router-dom"
import type { EntryDraft } from "@/api/routingEntries"
import { useSpot } from "@/store/spots"

export interface EntryReturn {
  to: string
  draft: EntryDraft
}

export interface RoutingPageState {
  fromServerSettings?: boolean
  entryResume?: EntryDraft
  entryReturn?: EntryReturn
}


export function useRelatedReturn(back: string) {
  const navigate = useNavigate()
  const state = useLocation().state as RoutingPageState | null
  const returning = state?.entryReturn
  const servers = useSpot("/settings/servers")
  return (change: Partial<EntryDraft> = {}) => {
    if (returning) {
      const entryResume = { ...returning.draft, ...change }
      if (entryResume.outbound !== returning.draft.outbound) { entryResume.proxyChoice = undefined }
      navigate(returning.to, { state: { entryResume } satisfies RoutingPageState })
    } else {
      navigate(state?.fromServerSettings ? servers : back)
    }
  }
}
