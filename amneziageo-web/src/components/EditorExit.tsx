import { useEffect, useReducer, useRef } from "react"
import { useBlocker } from "react-router-dom"
import { Dialog } from "@/components/Dialog"
import { HeadActions } from "@/components/Section"
import { danger, secondary } from "@/components/styles"
import { useText } from "@/i18n"

export type EditorNavigation = (action: () => void) => void

export function useEditorRevision() {
  return useReducer((revision: number) => revision + 1, 0)
}

export function EditorClose({ onClose, pending }: { onClose: () => void; pending: boolean }) {
  const t = useText()
  return <HeadActions>
    <button type="button" className={`h-10 ${secondary}`} onClick={onClose} disabled={pending}>{t("action.close")}</button>
  </HeadActions>
}

export function useEditorExit(dirty: boolean, pending: boolean, onDiscard?: () => void) {
  const t = useText()
  const committed = useRef(false)
  const blocker = useBlocker(({ currentLocation, nextLocation }) =>
    !committed.current && (dirty || pending) && currentLocation.pathname !== nextLocation.pathname)

  useEffect(() => {
    if (!dirty && !pending) {
      return
    }

    const unload = (event: BeforeUnloadEvent) => {
      if (!committed.current) {
        event.preventDefault()
        event.returnValue = ""
      }
    }

    window.addEventListener("beforeunload", unload)
    return () => window.removeEventListener("beforeunload", unload)
  }, [dirty, pending])

  function leave(action: () => void) {
    committed.current = true
    if (blocker.state === "blocked") {
      blocker.reset()
    }
    try {
      action()
    } finally {
      committed.current = false
    }
  }

  const prompt = blocker.state === "blocked" && (
    <Dialog
      title={t("editor.unsaved")}
      onClose={() => blocker.reset()}
      actions={<div className="grid w-full auto-rows-fr gap-2 min-[480px]:grid-cols-2">
        <button type="button" className={secondary} onClick={() => blocker.reset()}>{t("editor.stay")}</button>
        <button type="button" className={danger} disabled={pending} onClick={() => {
          onDiscard?.()
          blocker.proceed()
        }}>{t("editor.discard")}</button>
      </div>}
    />
  )

  return { leave, prompt }
}
