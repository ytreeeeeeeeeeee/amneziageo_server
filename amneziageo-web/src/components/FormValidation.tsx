import { createContext, useCallback, useContext, useLayoutEffect, useState } from "react"
import type { ReactNode } from "react"
import { footer, footerAlert } from "@/components/styles"

type Issue = { text: string; field: boolean }
type Register = (issue: Issue) => () => void

const Report = createContext<Register | null>(null)
const FirstIssue = createContext<Issue | undefined>(undefined)
const FooterPresent = createContext<(visible: boolean) => void>(() => undefined)

export function InlineValidation({ children }: { children: ReactNode }) {
  return <Report.Provider value={null}>{children}</Report.Provider>
}

export function FormValidation({ children }: { children: ReactNode }) {
  const [hasFooter, setHasFooter] = useState(false)
  const [issues, setIssues] = useState<Issue[]>([])
  const register = useCallback<Register>((issue) => {
    setIssues((current) => [...current, issue])
    return () => setIssues((current) => current.filter((entry) => entry !== issue))
  }, [])
  const first = issues.find((issue) => issue.field) ?? issues[0]

  return <Report.Provider value={register}>
    <FirstIssue.Provider value={first}>
      <FooterPresent.Provider value={setHasFooter}>{children}</FooterPresent.Provider>
      {!hasFooter && first && <div className={footer}><Alert text={first.text} /></div>}
    </FirstIssue.Provider>
  </Report.Provider>
}

export function ValidationMessage({ children, active = true, field = false }: { children: string; active?: boolean; field?: boolean }) {
  const register = useContext(Report)
  useLayoutEffect(() => {
    if (register && active && children) {
      return register({ text: children, field })
    }
  }, [register, active, children, field])

  return children
}

export function FieldError({ children, id }: { children: string; id?: string }) {
  return <div id={id} className="mt-1 text-xs wrap-anywhere text-alarm"><ValidationMessage field>{children}</ValidationMessage></div>
}

export function ValidationSummary({ message, details, hidden }: { message?: string; details?: ReactNode; hidden?: boolean }) {
  const first = useContext(FirstIssue)
  const present = useContext(FooterPresent)
  useLayoutEffect(() => {
    present(true)
    return () => present(false)
  }, [present])

  const text = first?.field ? first.text : message || first?.text
  return text && !hidden ? <Alert text={text} details={text === message ? details : undefined} /> : null
}

function Alert({ text, details }: { text: string; details?: ReactNode }) {
  return <div role="alert" className={footerAlert}>{text}{details}</div>
}
