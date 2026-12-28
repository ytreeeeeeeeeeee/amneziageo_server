import { FieldError } from "@/components/FormValidation"
import { useState } from "react"
import type { KeyboardEvent, ReactNode, Ref } from "react"
import { Link } from "react-router-dom"
import { card, field, label, note as noteText } from "@/components/styles"
import { parts } from "@/format"
import { useText } from "@/i18n"

export function Part({ title, children }: { title: ReactNode; children: ReactNode }) {
  return (
    <div className={`flex flex-col gap-3.5 p-4.5 ${card}`}>
      <div className="text-sm font-semibold text-ink-soft">{title}</div>
      <div className="grid grid-cols-1 gap-3.5 sm:grid-cols-2">{children}</div>
    </div>
  )
}

// A value shown the way a field is, not to be changed.
export function Shown({ id, caption, value, wide = false, disabled = false }: {
  id: string
  caption: string
  value: string
  wide?: boolean
  disabled?: boolean
}) {
  return (
    <div className={wide ? "sm:col-span-2" : ""}>
      <label className={label} htmlFor={id}>
        {caption}
      </label>
      <input id={id} value={value} readOnly disabled={disabled} className={`mt-1 ${field}`} />
    </div>
  )
}

export function Box({ caption, children }: { caption: string; children: ReactNode }) {
  return (
    <div className={`p-4 ${card}`}>
      <div className="text-xs text-faint">{caption}</div>
      <div className="mt-2">{children}</div>
    </div>
  )
}

export function Line({
  id,
  caption,
  captionAction,
  password = false,
  value,
  onChange,
  wide = false,
  placeholder = "",
  preview = "",
  fault = "",
  after,
  onBlur,
  disabled = false,
}: {
  id: string
  caption: ReactNode
  captionAction?: ReactNode
  password?: boolean
  value: string
  onChange: (value: string) => void
  wide?: boolean
  placeholder?: string
  preview?: string
  fault?: string
  after?: ReactNode
  onBlur?: () => void
  disabled?: boolean
}) {
  const input = (
    <input
      type={password ? "password" : "text"}
      autoComplete={password ? "new-password" : undefined}
      aria-invalid={fault.length > 0 || undefined}
      aria-describedby={fault.length > 0 ? `${id}-error` : undefined}
      id={id}
      value={value}
      placeholder={placeholder}
      disabled={disabled}
      onChange={(e) => onChange(e.target.value)}
      onBlur={onBlur}
      className={after === undefined ? `mt-1 ${field}` : `min-w-0 flex-1 ${field}`}
    />
  )

  return (
    <div className={wide ? "sm:col-span-2" : ""}>
      {captionAction ? (
        <div className="flex flex-wrap items-baseline justify-between gap-x-2 gap-y-1">
          <label className={label} htmlFor={id}>{caption}</label>
          {captionAction}
        </div>
      ) : <label className={label} htmlFor={id}>{caption}</label>}
      {after === undefined ? (
        input
      ) : (
        <div className="mt-1 flex gap-2">
          {input}
          {after}
        </div>
      )}
      {preview.length > 0 && <div className={noteText}>{preview}</div>}
      {fault.length > 0 && <FieldError id={`${id}-error`}>{fault}</FieldError>}
    </div>
  )
}

// A line that holds a list: what is typed stays as it is, a comma or a space included, and the list it reads goes out.
// Leaving the field tidies the text to "a, b".
export function ListLine({
  id,
  caption,
  value,
  onChange,
  wide = false,
  placeholder = "",
  fault = "",
  after,
}: {
  id: string
  caption: ReactNode
  value: string[]
  onChange: (value: string[]) => void
  wide?: boolean
  placeholder?: string
  fault?: string
  after?: ReactNode
}) {
  const [text, setText] = useListed(value, ", ")

  return (
    <Line
      id={id}
      caption={caption}
      value={text}
      onChange={(typed) => {
        setText(typed)
        onChange(parts(typed))
      }}
      onBlur={() => setText(parts(text).join(", "))}
      wide={wide}
      placeholder={placeholder}
      fault={fault}
      after={after}
    />
  )
}

// A box that holds a list, an item on a line: Enter starts the next one.
export function ListArea({
  id,
  caption,
  value,
  onChange,
  rows = 6,
}: {
  id: string
  caption: ReactNode
  value: string[]
  onChange: (value: string[]) => void
  rows?: number
}) {
  const [text, setText] = useListed(value, "\n")

  return (
    <div>
      <label className={label} htmlFor={id}>
        {caption}
      </label>
      <textarea
        id={id}
        rows={rows}
        value={text}
        onChange={(e) => {
          setText(e.target.value)
          onChange(parts(e.target.value))
        }}
        onBlur={() => setText(parts(text).join("\n"))}
        className={`mt-1 font-mono text-xs ${field}`}
      />
    </div>
  )
}

// The text of a list field. A list that comes from outside, an import or a reset, replaces the text only when the text
// reads otherwise, so a separator just typed is not lost.
function useListed(value: string[], glue: string): [string, (text: string) => void] {
  const [text, setText] = useState(() => value.join(glue))
  const [held, setHeld] = useState(value)

  if (!alike(held, value)) {
    setHeld(value)
    if (!alike(parts(text), value)) {
      setText(value.join(glue))
    }
  }

  return [text, setText]
}

function alike(one: string[], other: string[]): boolean {
  return one.length === other.length && one.every((item, at) => item === other[at])
}

export function Regenerate({
  title,
  onClick,
  disabled = false,
}: {
  title: string
  onClick: () => void
  disabled?: boolean
}) {
  return (
    <button
      type="button"
      title={title}
      aria-label={title}
      onClick={onClick}
      disabled={disabled}
      className="flex shrink-0 items-center rounded border border-line px-2.5 text-muted hover:bg-hover hover:text-ink disabled:opacity-50"
    >
      <svg viewBox="0 0 24 24" className="size-4" fill="none" stroke="currentColor" strokeWidth="1.6" aria-hidden>
        <rect x="4" y="4" width="16" height="16" rx="3.5" />
        <circle cx="8.75" cy="8.75" r="1.25" fill="currentColor" stroke="none" />
        <circle cx="15.25" cy="8.75" r="1.25" fill="currentColor" stroke="none" />
        <circle cx="12" cy="12" r="1.25" fill="currentColor" stroke="none" />
        <circle cx="8.75" cy="15.25" r="1.25" fill="currentColor" stroke="none" />
        <circle cx="15.25" cy="15.25" r="1.25" fill="currentColor" stroke="none" />
      </svg>
    </button>
  )
}

export function Help({ text }: { text?: string }) {
  return (
    <span className="inline-flex items-center" title={text}>
      <svg viewBox="0 0 24 24" className="size-3.5 shrink-0 text-muted" fill="none" stroke="currentColor" strokeWidth="1.6">
        <circle cx="12" cy="12" r="9" />
        <path d="M9.09 9a3 3 0 0 1 5.83 1c0 2-3 3-3 3" strokeLinecap="round" />
        <path d="M12 17h.01" strokeLinecap="round" />
      </svg>
    </span>
  )
}

// A caption with its short note behind a question mark, shown as the pointer rests on it.
export function Hinted({ caption, text }: { caption: string; text: string }) {
  return (
    <span className="flex items-center gap-1">
      {caption}
      <Help text={text} />
    </span>
  )
}

export function Pick({
  id,
  caption,
  action,
  value,
  onChange,
  children,
  wide = false,
  disabled = false,
  note,
}: {
  id: string
  caption: ReactNode
  action?: ReactNode
  value: string
  onChange: (value: string) => void
  children: ReactNode
  wide?: boolean
  disabled?: boolean
  note?: ReactNode
}) {
  return (
    <div className={wide ? "sm:col-span-2" : ""}>
      {action ? (
        <div className="flex flex-wrap items-center justify-between gap-x-2">
          <label className={label} htmlFor={id}>
            {caption}
          </label>
          {action}
        </div>
      ) : (
        <label className={label} htmlFor={id}>
          {caption}
        </label>
      )}
      <select
        id={id}
        value={value}
        disabled={disabled}
        onChange={(e) => onChange(e.target.value)}
        className={`mt-1 ${field}`}
      >
        {children}
      </select>
      {note}
    </div>
  )
}

export function Count({
  id,
  caption,
  value,
  onChange,
  unset = "",
  fault = "",
  note,
}: {
  id: string
  caption: ReactNode
  value: number
  onChange: (value: number) => void
  unset?: string
  fault?: string
  note?: ReactNode
}) {
  return (
    <div>
      <label className={label} htmlFor={id}>
        {caption}
      </label>
      <input
        aria-invalid={fault.length > 0 || undefined}
        aria-describedby={fault.length > 0 ? `${id}-error` : undefined}
        id={id}
        type="number"
        value={unset.length > 0 && value === 0 ? "" : value}
        placeholder={unset}
        onChange={(e) => onChange(Number(e.target.value))}
        className={`mt-1 ${field}`}
      />
      {fault.length > 0 && <FieldError id={`${id}-error`}>{fault}</FieldError>}
      {fault.length === 0 && note}
    </div>
  )
}

export function Flag({
  id,
  caption,
  value,
  disabled = false,
  onChange,
}: {
  id: string
  caption: ReactNode
  value: boolean
  disabled?: boolean
  onChange: (value: boolean) => void
}) {
  return (
    <label className="flex items-center gap-2 text-sm text-muted has-disabled:opacity-50" htmlFor={id}>
      <input
        id={id}
        type="checkbox"
        disabled={disabled}
        checked={value}
        onChange={(e) => onChange(e.target.checked)}
        className="size-4 accent-brand"
      />
      {caption}
    </label>
  )
}

export function Switch({
  id,
  caption,
  value,
  onChange,
  disabled = false,
  title,
}: {
  id: string
  caption: ReactNode
  value: boolean
  onChange: (value: boolean) => void
  disabled?: boolean
  title?: string
}) {
  return (
    <div className="flex items-center gap-2" title={title}>
      <label className="text-sm text-ink" htmlFor={id}>
        {caption}
      </label>
      <button
        id={id}
        type="button"
        role="switch"
        aria-checked={value}
        disabled={disabled}
        onClick={() => onChange(!value)}
        className={`relative h-5 w-9 shrink-0 rounded-full disabled:opacity-60 ${value ? "bg-brand" : "bg-line"}`}
      >
        <span
          className={`absolute top-[2px] size-4 rounded-full bg-surface ${value ? "left-[18px]" : "left-[2px]"}`}
        />
      </button>
    </div>
  )
}

export function Knob({
  id,
  value,
  onChange,
  title,
  disabled = false,
}: {
  id?: string
  value: boolean
  onChange: (value: boolean) => void
  title: string
  disabled?: boolean
}) {
  return (
    <button
      id={id}
      type="button"
      role="switch"
      aria-checked={value}
      aria-label={title}
      title={title}
      disabled={disabled}
      onClick={() => onChange(!value)}
      className={`relative block h-5 w-9 shrink-0 rounded-full disabled:opacity-60 ${value ? "bg-brand" : "bg-line"}`}
    >
      <span
        className={`absolute top-[2px] size-4 rounded-full bg-surface ${value ? "left-[18px]" : "left-[2px]"}`}
      />
    </button>
  )
}

export function Multi({
  id,
  value,
  offers,
  placeholder,
  linkOf,
  onChange,
}: {
  id: string
  value: string[]
  offers: string[]
  placeholder: string
  linkOf?: (item: string) => string | undefined
  onChange: (value: string[]) => void
}) {
  const [text, setText] = useState("")
  const [open, setOpen] = useState(false)
  const left = offers.filter(
    (offer) => !value.includes(offer) && offer.toLowerCase().includes(text.trim().toLowerCase()),
  )

  function add(line: string) {
    const found = line
      .split(";")
      .map((item) => item.trim())
      .filter((item) => item.length > 0 && !value.includes(item))

    setText("")
    if (found.length > 0) {
      onChange([...value, ...found])
    }
  }

  function press(event: KeyboardEvent<HTMLInputElement>) {
    if (event.key === "Enter" || event.key === ";") {
      event.preventDefault()
      add(text)

      return
    }

    if (event.key === "Backspace" && text.length === 0 && value.length > 0) {
      onChange(value.slice(0, -1))
    }
  }

  return (
    <div className="relative">
      <div className={`flex flex-wrap items-center gap-1 ${field}`}>
        {value.map((item) => {
          const to = linkOf?.(item)

          return (
            <span key={item} className="flex items-center gap-1 rounded bg-hover px-2 py-0.5 text-sm text-ink">
              {to === undefined ? (
                item
              ) : (
                <Link to={to} className="text-brand-ink hover:text-brand-lit">
                  {item}
                </Link>
              )}
              <button
                type="button"
                className="text-muted hover:text-alarm"
                onMouseDown={(e) => e.preventDefault()}
                onClick={() => onChange(value.filter((one) => one !== item))}
              >
                &times;
              </button>
            </span>
          )
        })}
        <input
          id={id}
          className="min-w-32 flex-1 bg-transparent text-sm text-ink outline-none"
          value={text}
          placeholder={value.length === 0 ? placeholder : ""}
          onChange={(e) => setText(e.target.value)}
          onKeyDown={press}
          onFocus={() => setOpen(true)}
          onBlur={() => add(text)}
        />
      </div>

      {open && left.length > 0 && (
        <>
          <div className="fixed inset-0 z-30" onMouseDown={(e) => { e.preventDefault(); setOpen(false) }} />
          <div className={`absolute z-40 mt-1 flex w-full flex-col py-1 shadow-lg ${card}`}>
            {left.map((offer) => (
              <button
                key={offer}
                type="button"
                className="px-3 py-2 text-left text-sm text-muted hover:bg-hover hover:text-brand-ink"
                onMouseDown={(e) => e.preventDefault()}
                onClick={() => add(offer)}
              >
                {offer}
              </button>
            ))}
          </div>
        </>
      )}
    </div>
  )
}

// One entity a list of links names.
export interface LinkItem {
  key: string
  name: string
  note?: string
  mark?: string
  to?: string
  disabled?: boolean
}

// Names of entities as links: the field adds one, the cross takes off one not in fixed; without onChange it only reads.
export function Links({
  id,
  value,
  items,
  placeholder,
  fixed = [],
  orderLabels,
  onChange,
}: {
  id: string
  value: string[]
  items: LinkItem[]
  placeholder: string
  fixed?: string[]
  orderLabels?: readonly [string, string]
  onChange?: (value: string[]) => void
}) {
  const [text, setText] = useState("")
  const [open, setOpen] = useState(false)
  const known = new Map(items.map((item): [string, LinkItem] => [item.key, item]))
  const query = text.trim().toLowerCase()
  const left = items.filter((item) => !item.disabled && !value.includes(item.key) && item.name.toLowerCase().includes(query))
  const last = value.at(-1)

  function add(key: string) {
    setText("")
    if (onChange !== undefined && !value.includes(key) && !known.get(key)?.disabled) {
      onChange([...value, key])
    }
  }

  function press(event: KeyboardEvent<HTMLInputElement>) {
    if (event.key === "Enter") {
      event.preventDefault()
      const exact = left.find((item) => item.name.toLowerCase() === query) ?? (left.length === 1 ? left[0] : undefined)
      if (exact !== undefined) {
        add(exact.key)
      }

      return
    }

    if (event.key === "Backspace" && text.length === 0 && last !== undefined && !fixed.includes(last)) {
      onChange?.(value.slice(0, -1))
    }
  }

  return (
    <div className="relative">
      <div className={`flex min-h-10 flex-wrap items-center gap-1 ${field} ${onChange === undefined ? "bg-hover/40" : ""}`}>
        {value.map((key, index) => {
          const item = known.get(key)

          return (
            <span key={key} className="flex items-center gap-1 rounded bg-hover px-2 py-0.5 text-sm text-ink">
              {item?.to === undefined ? (
                (item?.name ?? key)
              ) : (
                <Link to={item.to} className="text-brand-ink hover:text-brand-lit">
                  {item.name}
                </Link>
              )}
              {item?.mark !== undefined && <span className="text-xs text-muted">{item.mark}</span>}
              {onChange !== undefined && orderLabels?.map((name, direction) => {
                const next = index + (direction === 0 ? -1 : 1)
                return (
                  <button key={name} type="button" aria-label={name} title={name}
                    className="text-muted hover:text-brand-ink disabled:opacity-30"
                    disabled={next < 0 || next >= value.length}
                    onClick={() => {
                      const ordered = [...value]
                      ordered[index] = ordered[next]
                      ordered[next] = key
                      onChange(ordered)
                    }}>
                    {direction === 0 ? "↑" : "↓"}
                  </button>
                )
              })}
              {onChange !== undefined && !fixed.includes(key) && (
                <button
                  type="button"
                  className="text-muted hover:text-alarm"
                  onMouseDown={(e) => e.preventDefault()}
                  onClick={() => onChange(value.filter((one) => one !== key))}
                >
                  &times;
                </button>
              )}
            </span>
          )
        })}
        {onChange === undefined ? (
          value.length === 0 && (
            <span id={id} className="text-sm text-muted">
              {placeholder}
            </span>
          )
        ) : (
          <input
            id={id}
            className="min-w-32 flex-1 bg-transparent text-sm text-ink outline-none"
            value={text}
            placeholder={value.length === 0 ? placeholder : ""}
            onChange={(e) => {
              setText(e.target.value)
              setOpen(true)
            }}
            onKeyDown={press}
            onFocus={() => setOpen(true)}
            onBlur={() => setText("")}
          />
        )}
      </div>

      {onChange !== undefined && open && left.length > 0 && (
        <>
          <div
            className="fixed inset-0 z-30"
            onMouseDown={(e) => {
              e.preventDefault()
              setOpen(false)
            }}
          />
          <div className={`absolute z-40 mt-1 flex max-h-64 w-full flex-col overflow-y-auto py-1 shadow-lg ${card}`}>
            {left.map((item) => (
              <button
                key={item.key}
                type="button"
                className="flex items-center justify-between gap-3 px-3 py-2 text-left text-sm text-ink hover:bg-hover hover:text-brand-ink"
                onMouseDown={(e) => e.preventDefault()}
                onClick={() => add(item.key)}
              >
                <span className="truncate">{item.name}</span>
                {item.note !== undefined && <span className="shrink-0 text-xs text-muted">{item.note}</span>}
              </button>
            ))}
          </div>
        </>
      )}
    </div>
  )
}

// Names of entities as links in one line.
export function LinkLine({ items }: { items: LinkItem[] }) {
  return (
    <>
      {items.map((item, at) => (
        <span key={item.key}>
          {at > 0 && ", "}
          {item.to === undefined ? (
            item.name
          ) : (
            <Link to={item.to} className="text-brand-ink hover:text-brand-lit">
              {item.name}
            </Link>
          )}
        </span>
      ))}
    </>
  )
}

// The search field over a list.
export function Find({
  placeholder,
  inputRef,
  value,
  onChange,
  className = "",
}: {
  placeholder?: string
  inputRef?: Ref<HTMLInputElement>
  value: string
  onChange: (value: string) => void
  className?: string
}) {
  const t = useText()

  return (
    <label className={`relative block ${className}`}>
      <svg
        viewBox="0 0 24 24"
        className="pointer-events-none absolute top-1/2 left-3 size-4 -translate-y-1/2 text-faint"
        fill="none"
        stroke="currentColor"
        strokeWidth="1.8"
        strokeLinecap="round"
        aria-hidden
      >
        <circle cx="11" cy="11" r="6.5" />
        <path d="m16 16 4 4" />
      </svg>
      <input
        type="search"
        value={value}
        ref={inputRef}
        placeholder={placeholder ?? t("action.search")}
        aria-label={placeholder ?? t("action.search")}
        onChange={(e) => onChange(e.target.value)}
        className="w-full rounded-lg border border-line-input bg-input py-2.25 pr-3 pl-9 text-sm text-ink outline-none focus:border-brand"
      />
    </label>
  )
}
