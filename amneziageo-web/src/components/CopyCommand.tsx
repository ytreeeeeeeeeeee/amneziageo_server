import { useRef, useState } from "react"
import { useText } from "@/i18n"
import { copyText } from "@/qr"
import { selectText } from "@/select"

export function CopyCommand({ command }: { command: string }) {
  const t = useText()
  const line = useRef<HTMLElement>(null)
  const [copied, setCopied] = useState<string | null>(null)
  const done = copied === command

  async function copy() {
    const ok = await copyText(command)
    setCopied(ok ? command : null)

    if (!ok && line.current !== null) {
      selectText(line.current)
    }
  }

  return (
    <button
      type="button"
      onClick={() => void copy()}
      title={t(done ? "apiTokens.copied" : "action.copyCommand")}
      aria-label={t("action.copyCommandLabel", { command })}
      className="mt-1 flex w-full min-w-0 cursor-pointer items-center justify-between gap-2 rounded-md border border-line bg-surface px-2 py-1 text-left text-xs text-ink hover:bg-hover focus-visible:outline-2 focus-visible:outline-brand"
    >
      <code ref={line} className="min-w-0 whitespace-pre-wrap wrap-anywhere">{command}</code>
      <svg viewBox="0 0 24 24" className={`size-3.5 shrink-0 ${done ? "text-good" : "text-muted"}`} fill="none" stroke="currentColor" strokeWidth="1.8" aria-hidden>
        {done ? <path d="m5 12 4 4L19 6" /> : (
          <>
            <rect x="8.5" y="8.5" width="11" height="11" rx="2" />
            <path d="M15.5 8.5V6.5a2 2 0 0 0-2-2h-7a2 2 0 0 0-2 2v7a2 2 0 0 0 2 2h2" />
          </>
        )}
      </svg>
      <span className="sr-only" role="status">{done ? t("apiTokens.copied") : ""}</span>
    </button>
  )
}
