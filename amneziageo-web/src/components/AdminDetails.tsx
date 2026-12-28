import { useId, useRef, useState } from "react"
import type { ReactNode } from "react"
import { useText } from "@/i18n"
import { copyText } from "@/qr"
import { selectText } from "@/select"

const action = "py-1 text-xs text-brand-ink hover:underline focus-visible:outline-2 focus-visible:outline-brand"

export function AdminDetails({ text, actionLink, afterCopy, children }: { text: string; actionLink?: ReactNode; afterCopy?: ReactNode; children?: ReactNode }) {
  const t = useText()
  const id = useId()
  const content = useRef<HTMLSpanElement>(null)
  const [expanded, setExpanded] = useState(false)
  const [result, setResult] = useState<{ text: string; copied: boolean } | null>(null)
  const current = result?.text === text ? result : null

  async function copy() {
    const copied = await copyText(text)
    setResult({ text, copied })
    if (!copied) {
      setExpanded(true)
      requestAnimationFrame(() => {
        if (content.current) {
          selectText(content.current)
        }
      })
    }
  }

  return (
    <span className="block min-w-0 text-left text-xs font-normal text-ink-soft">
      <span className="flex flex-wrap items-center gap-x-4">
        {actionLink}
        <button type="button" className={action} aria-expanded={expanded} aria-controls={id}
          onClick={() => { setExpanded(!expanded); setResult(null) }}>
          {t(expanded ? "admin.hide" : "admin.show")}
        </button>
        <span className="inline-flex flex-wrap items-center gap-x-4">
          <button type="button" className={action} onClick={() => void copy()}>{t("admin.copy")}</button>
          {afterCopy}
        </span>
        <span role="status">{current && t(current.copied ? "apiTokens.copied" : "admin.manual")}</span>
      </span>
      <span id={id} hidden={!expanded}>
        <span ref={content} className="block whitespace-pre-wrap wrap-anywhere select-text">{text}</span>
        {children}
      </span>
    </span>
  )
}
