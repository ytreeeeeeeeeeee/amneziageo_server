import { RequestProblem } from "@/components/RequestProblem"
import { cpsPresets, type Obfuscation, type useCpsProfile } from "@/api/configs"
import { useRef } from "react"
import { Count, Flag, Hinted, Line, Pick, Regenerate } from "@/components/fields"
import { headerProtectionChange } from "@/components/headerProtection"
import { useText } from "@/i18n"

export function ObfuscationFields({
  id,
  cover,
  onChange,
  profile,
}: {
  id: string
  cover: Obfuscation
  onChange: (change: Partial<Obfuscation>, generated?: boolean) => void
  profile: ReturnType<typeof useCpsProfile>
}) {
  const t = useText()

  return (
    <>
      <Count
        id={`${id}-jc`}
        caption={t("configs.jc")}
        value={cover.jc}
        onChange={(value) => onChange({ jc: value })}
      />
      <Count
        id={`${id}-jmin`}
        caption={t("configs.jmin")}
        value={cover.jmin}
        onChange={(value) => onChange({ jmin: value })}
      />
      <Count
        id={`${id}-jmax`}
        caption={t("configs.jmax")}
        value={cover.jmax}
        onChange={(value) => onChange({ jmax: value })}
      />
      <Count
        id={`${id}-s1`}
        caption={t("configs.s1")}
        value={cover.s1}
        onChange={(value) => onChange({ s1: value })}
      />
      <Count
        id={`${id}-s2`}
        caption={t("configs.s2")}
        value={cover.s2}
        onChange={(value) => onChange({ s2: value })}
      />
      <Line
        id={`${id}-h1`}
        caption={<Hinted caption={t("configs.h1")} text={t("configs.h1Hint")} />}
        value={cover.h1}
        onChange={(value) => onChange({ h1: value })}
      />
      <Line
        id={`${id}-h2`}
        caption={t("configs.h2")}
        value={cover.h2}
        onChange={(value) => onChange({ h2: value })}
      />
      <Line
        id={`${id}-h3`}
        caption={t("configs.h3")}
        value={cover.h3}
        onChange={(value) => onChange({ h3: value })}
      />
      <Line
        id={`${id}-h4`}
        caption={t("configs.h4")}
        value={cover.h4}
        onChange={(value) => onChange({ h4: value })}
      />
      <Count
        id={`${id}-s3`}
        caption={t("configs.s3")}
        value={cover.s3}
        onChange={(value) => onChange({ s3: value })}
      />
      <Count
        id={`${id}-s4`}
        caption={t("configs.s4")}
        value={cover.s4}
        onChange={(value) => onChange({ s4: value })}
      />
      <Line
        id={`${id}-padding`}
        caption={<Hinted caption={t("configs.padding")} text={t("configs.paddingHint")} />}
        value={cover.contentPaddingAddition}
        onChange={(value) => onChange({ contentPaddingAddition: value })}
      />
      <Line
        id={`${id}-rekey-after`}
        caption={<Hinted caption={t("configs.rekeyAfter")} text={t("configs.rekeyAfterHint")} />}
        value={cover.rekeyAfterTime}
        onChange={(value) => onChange({ rekeyAfterTime: value })}
      />
      <Line
        id={`${id}-rekey-timeout`}
        caption={t("configs.rekeyTimeout")}
        value={cover.rekeyTimeout}
        onChange={(value) => onChange({ rekeyTimeout: value })}
      />
      <Line
        id={`${id}-reject-after`}
        caption={t("configs.rejectAfter")}
        value={cover.rejectAfterTime}
        onChange={(value) => onChange({ rejectAfterTime: value })}
      />
      <Line
        id={`${id}-keepalive-timeout`}
        caption={t("configs.keepaliveTimeout")}
        value={cover.keepaliveTimeout}
        onChange={(value) => onChange({ keepaliveTimeout: value })}
      />
      <Line
        id={`${id}-attempts`}
        caption={<Hinted caption={t("configs.attempts")} text={t("configs.attemptsHint")} />}
        value={cover.maxHandshakeAttempts}
        onChange={(value) => onChange({ maxHandshakeAttempts: value })}
      />
      <CpsFields id={id} cover={cover} profile={profile} onChange={onChange} />
      <Line
        id={`${id}-header-key`}
        caption={<Hinted caption={t("configs.headerKey")} text={t("configs.headerKeyHint")} />}
        value={cover.headerProtectionKey}
        onChange={(value) => onChange({ headerProtectionKey: value.trim() })}
        after={
          <Regenerate
            title={t("configs.generate")}
            onClick={() => onChange(headerProtectionChange(cover), true)}
          />
        }
        wide
      />
      <Flag
        id={`${id}-trailers`}
        caption={<Hinted caption={t("configs.trailers")} text={t("configs.trailersHint")} />}
        value={cover.randomTrailers}
        onChange={(value) => onChange({ randomTrailers: value })}
      />
      <Flag
        id={`${id}-cookies`}
        caption={<Hinted caption={t("configs.cookies")} text={t("configs.cookiesHint")} />}
        value={cover.disableCookies}
        onChange={(value) => onChange({ disableCookies: value })}
      />
    </>
  )
}

const signatureKeys = ["i1", "i2", "i3", "i4", "i5"] as const
const noSignatures = { i1: null, i2: null, i3: null, i4: null, i5: null }

function CpsFields({ id, cover, profile, onChange }: {
  id: string
  cover: Obfuscation
  profile: ReturnType<typeof useCpsProfile>
  onChange: (change: Partial<Obfuscation>) => void
}) {
  const t = useText()
  const custom = useRef<Pick<Obfuscation, typeof signatureKeys[number]> | null>(null)
  const selected = cpsPresets.find(({ id }) => id === cover.cpsProfile)
  const manual = cover.cpsProfile === "custom" || signatureKeys.some((key) => cover[key]?.trim())
  const mode = selected?.id ?? (manual ? "custom" : "off")

  async function select(value: string) {
    profile.reset()
    const { i1, i2, i3, i4, i5 } = cover
    const packets = { i1, i2, i3, i4, i5 }

    if (mode === "custom") {
      custom.current = packets
    }

    const preset = cpsPresets.find(({ id }) => id === value)
    if (preset) {
      const result = await profile.mutateAsync(preset.id).catch(() => null)
      if (result !== null) {
        onChange({ ...noSignatures, i1: result.i1, cpsProfile: preset.id })
      }
    } else if (value === "custom") {
      onChange({ ...(custom.current ?? packets), cpsProfile: "custom" })
    } else {
      onChange({ ...noSignatures, cpsProfile: null })
    }
  }

  return (
    <>
      <Pick
        id={`${id}-cps`}
        caption={t("configs.cpsProfile")}
        value={profile.isPending ? profile.variables : mode}
        disabled={profile.isPending}
        onChange={(value) => void select(value)}
        note={profile.isError
          ? <div role="alert" className="mt-1 text-xs text-alarm"><RequestProblem error={profile.error} /></div>
          : undefined}
        wide
      >
        <option value="off">{t("configs.cpsOff")}</option>
        {cpsPresets.map((preset) => (
          <option key={preset.id} value={preset.id}>
            {profile.isPending && profile.variables === preset.id ? t("configs.cpsGenerating", { profile: preset.label }) : preset.label}
          </option>
        ))}
        <option value="custom">{t("configs.cpsCustom")}</option>
      </Pick>
      {mode === "custom" && signatureKeys.map((key) => (
        <Line
          key={key}
          id={`${id}-${key}`}
          caption={key === "i1"
            ? <Hinted caption={t("configs.i1")} text={t("configs.i1Hint")} />
            : t(`configs.${key}`)}
          value={cover[key] ?? ""}
          onChange={(value) => onChange({ [key]: value })}
          disabled={profile.isPending}
        />
      ))}
    </>
  )
}
