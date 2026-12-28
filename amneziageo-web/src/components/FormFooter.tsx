import { useEffect, useId, useRef, useState } from "react"
import type { ReactNode } from "react"
import type { UseMutationResult } from "@tanstack/react-query"
import { useNavigate } from "react-router-dom"
import { complaint } from "@/api/auth"
import type { EditorNavigation } from "@/components/EditorExit"
import { InlineValidation, ValidationSummary } from "@/components/FormValidation"
import { RequestDetails, RequestProblem } from "@/components/RequestProblem"
import { danger, footer, secondary } from "@/components/styles"
import { useText } from "@/i18n"
import type { TextKey } from "@/i18n"

export interface RemovalControls {
  cancel: () => void
  removed: (back: string) => void
}

export type Removal = (controls: RemovalControls) => ReactNode

export function FormFooter({ children, error, word, message, details, removal, leave, busy, removeLabel }: {
  children: ReactNode
  error?: unknown
  word?: TextKey | null
  message?: string
  details?: ReactNode
  removal?: Removal
  leave?: EditorNavigation
  busy?: boolean
  removeLabel?: TextKey
}) {
  const t = useText()
  const navigate = useNavigate()
  const key = word ?? (error == null ? undefined : complaint(error))
  const [confirming, setConfirming] = useState(false)
  const restoreFocus = useRef(false)

  function removed(back: string) {
    const exit = () => navigate(back, { replace: true })
    if (leave) {
      leave(exit)
    } else {
      exit()
    }
  }

  return <div className={footer}>
    <ValidationSummary hidden={confirming && !!removal} message={message ?? (key && t(key))} details={details ?? (key && <RequestDetails error={error} word={key} />)} />
    {confirming && removal ? (
      <InlineValidation>{removal({ cancel: () => setConfirming(false), removed })}</InlineValidation>
    ) : <>
      {removal && <button type="button" className={`mr-auto ${danger}`} disabled={busy}
        ref={(button) => {
          if (button && restoreFocus.current) {
            button.focus({ preventScroll: true })
            restoreFocus.current = false
          }
        }}
        onClick={() => { restoreFocus.current = true; setConfirming(true) }}>{t(removeLabel ?? "action.delete")}</button>}
      {children}
    </>}
  </div>
}

export function ConfirmRemoval<T, Result>({ title, children, mutation, target, disabled, onSuccess, onError, onCancel }: {
  title: string
  children?: ReactNode
  mutation: Pick<UseMutationResult<Result, Error, T>, "isPending" | "error" | "mutate">
  target: NoInfer<T>
  disabled?: boolean
  onSuccess?: () => void
  onError?: () => void
  onCancel: () => void
}) {
  const t = useText()
  const id = useId()
  const cancel = useRef<HTMLButtonElement>(null)
  const submitted = useRef(false)
  const { isPending, error } = mutation
  useEffect(() => { cancel.current?.focus({ preventScroll: true }) }, [])

  function confirm() {
    if (submitted.current || isPending || disabled) {
      return
    }

    submitted.current = true
    mutation.mutate(target, {
      onSuccess,
      onError: () => {
        submitted.current = false
        onError?.()
      },
    })
  }

  return <>
    <div className="px-0! max-h-[35dvh] min-w-0 basis-full space-y-1 overflow-y-auto text-[13px] wrap-anywhere text-muted">
      <div id={id} className="font-medium text-alarm">{title} {t("action.forever")}</div>
      {error != null && <div role="alert" className="text-alarm"><RequestProblem error={error} /></div>}
      {children}
    </div>
    <div className="grid w-full grid-cols-2 gap-2 px-0! max-[390px]:*:px-2 sm:contents">
      <button type="button" className={danger} aria-describedby={id} disabled={disabled || isPending}
        onClick={(event) => {
          if (event.detail <= 1) {
            confirm()
          }
        }}>{t(isPending ? "action.deleting" : "action.confirm")}</button>
      <button type="button" className={`sm:mr-auto ${secondary}`} disabled={isPending}
        ref={cancel}
        onClick={() => { if (!submitted.current) onCancel() }}>{t("action.cancel")}</button>
    </div>
  </>
}
