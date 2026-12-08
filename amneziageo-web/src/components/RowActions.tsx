import { useRef, useState } from "react"
import type { MouseEvent, ReactNode } from "react"
import { menu, menuItem, primary, quiet } from "@/components/styles"

export interface RowAction {
  label: string
  onPick: () => void
  alarming?: boolean
}

const width = 176

export function RowActions({ title, actions, trigger, disabled = false }: {
  title: string; actions: RowAction[]; trigger?: ReactNode; disabled?: boolean
}) {
  const [spot, setSpot] = useState<{ top: number; left: number } | null>(null)
  const button = useRef<HTMLButtonElement>(null)

  function toggle(event: MouseEvent<HTMLButtonElement>) {
    if (spot) {
      setSpot(null)

      return
    }

    const box = event.currentTarget.getBoundingClientRect()
    setSpot({ top: box.bottom + 4, left: Math.max(8, box.right - width) })
  }

  function pick(action: RowAction) {
    setSpot(null)
    action.onPick()
  }

  return (
    <div className="flex justify-end" onKeyDown={(event) => {
      if (event.key === "Escape" && spot) {
        event.stopPropagation()
        setSpot(null)
        button.current?.focus()
      }
    }}>
      {trigger === undefined ? (
        <button ref={button} type="button" title={title} aria-label={title} aria-expanded={spot !== null} disabled={disabled} onClick={toggle} className={quiet}>
          <Kebab />
        </button>
      ) : (
        <button ref={button} type="button" aria-expanded={spot !== null} disabled={disabled} onClick={toggle} className={primary}>
          {trigger}
        </button>
      )}

      {spot && (
        <>
          <div className="fixed inset-0 z-30" onMouseDown={() => setSpot(null)} />
          <div style={{ top: spot.top, left: spot.left, width }} className={`fixed z-40 flex flex-col ${menu}`}>
            {actions.map((action) => (
              <button
                key={action.label}
                type="button"
                onClick={() => pick(action)}
                className={`${menuItem} ${action.alarming ? "text-alarm hover:text-alarm" : ""}`}
              >
                {action.label}
              </button>
            ))}
          </div>
        </>
      )}
    </div>
  )
}

function Kebab() {
  return (
    <svg viewBox="0 0 24 24" className="size-4" fill="currentColor">
      <circle cx="12" cy="5" r="1.6" />
      <circle cx="12" cy="12" r="1.6" />
      <circle cx="12" cy="19" r="1.6" />
    </svg>
  )
}
