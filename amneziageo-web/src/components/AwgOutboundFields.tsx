import { useState } from "react"
import { complaint } from "@/api/auth"
import type { Obfuscation } from "@/api/configs"
import { useOutboundKeys } from "@/api/awgOutbounds"
import { useQuicProfile } from "@/api/configs"
import { useOutboundProxies } from "@/api/outbounds"
import { headerProtectionMtu } from "@/components/headerProtection"
import type { AwgOutboundDraft } from "@/api/awgOutbounds"
import { ObfuscationFields } from "@/components/Obfuscation"
import { Count, Flag, Line, ListLine, Part, Pick } from "@/components/fields"
import { field, label, secondary } from "@/components/styles"
import { useText } from "@/i18n"
import type { TextKey } from "@/i18n"

export function AwgOutboundFields({ draft, setDraft, publicKey, setPublicKey, keptProxyId, revision }: {
  draft: AwgOutboundDraft
  setDraft: (draft: AwgOutboundDraft) => void
  publicKey: string
  keptProxyId?: number | null
  revision: number
  setPublicKey: (publicKey: string) => void
}) {
  const t = useText()
  const keys = useOutboundKeys()
  const profile = useQuicProfile("outbounds")
  const [catalog, setCatalog] = useState(draft.proxyId != null)
  const proxies = useOutboundProxies(draft.host, draft.port, catalog && draft.kind === "ws")
  const proxy = proxies.data?.find((one) => one.id === draft.proxyId)
  const tokenKept = keptProxyId != null && keptProxyId === draft.proxyId && draft.proxyToken === undefined

  function put(change: Partial<AwgOutboundDraft>) {
    setDraft({ ...draft, ...change })
  }
  function twist(change: Partial<Obfuscation>, generated = false) {
    put({
      mtu: generated ? headerProtectionMtu(draft.mtu, draft.obfuscation.headerProtectionKey) : draft.mtu,
      obfuscation: { ...draft.obfuscation, ...change },
    })
  }

  async function pair() {
    const made = await keys.mutateAsync()
    setDraft({ ...draft, privateKey: made.privateKey })
    setPublicKey(made.publicKey)
  }

  return <>
    <Part title={t("outbounds.server")}>
      <Line
        id="outbound-host"
        caption={t("outbounds.host")}
        value={draft.host}
        onChange={(value) => put({ host: value })}
      />
      <Count
        id="outbound-port"
        caption={t("outbounds.port")}
        value={draft.port}
        onChange={(value) => put({ port: value })}
      />
      {draft.kind === "ws" && <>
        <Pick id="outbound-proxy-source" caption={t("outbounds.proxySource")} value={catalog ? "catalog" : "url"}
          onChange={(value) => {
            setCatalog(value === "catalog")
            put({ proxyId: null, proxy: "", proxyToken: undefined })
          }}>
          <option value="url">{t("outbounds.proxyUrl")}</option>
          <option value="catalog">{t("outbounds.proxyCatalog")}</option>
        </Pick>
        {catalog ? <>
          <Pick id="outbound-proxy-id" caption={t("outbounds.proxyCatalog")} value={String(draft.proxyId ?? "")}
            onChange={(value) => put({ proxyId: value === "" ? null : Number(value), proxyToken: undefined })}>
            <option value="">{t("rules.pick")}</option>
            {draft.proxyId != null && proxy === undefined && <option value={draft.proxyId} disabled>#{draft.proxyId}</option>}
            {(proxies.data ?? []).map((one) => <option key={one.id} value={one.id}>{one.name} · {one.host}:{one.port}</option>)}
          </Pick>
          {draft.proxyId != null && <div className="sm:col-span-2">
            <label className={label} htmlFor="outbound-proxy-token">{t("outbounds.proxyToken")}</label>
            <input id="outbound-proxy-token" type="password" autoComplete="new-password"
              value={draft.proxyToken ?? ""} placeholder={tokenKept ? t("outbounds.proxyTokenKept") : undefined}
              onChange={(event) => put({ proxyToken: event.target.value })} className={field} />
          </div>}
        </> : <Line id="outbound-proxy" caption={t("outbounds.proxyUrl")} value={draft.proxy}
          onChange={(value) => put({ proxy: value })} />}
      </>}
      <ListLine
        id="outbound-address"
        caption={t("outbounds.address")}
        value={draft.address}
        onChange={(address) => put({ address })}
        wide
      />
      <ListLine
        id="outbound-dns"
        caption={t("outbounds.dns")}
        value={draft.dns}
        onChange={(dns) => put({ dns })}
      />
      <Count
        id="outbound-mtu"
        caption={t("outbounds.mtu")}
        value={draft.mtu}
        onChange={(value) => put({ mtu: value })}
      />
      <Count
        id="outbound-keepalive"
        caption={t("outbounds.keepalive")}
        value={draft.keepalive}
        onChange={(value) => put({ keepalive: value })}
      />
      <Flag
        id="outbound-close-private"
        caption={t("outbounds.closePrivate")}
        value={draft.closePrivate}
        onChange={(value) => put({ closePrivate: value })}
      />
    </Part>

    <Part title={t("outbounds.keys")}>
      <Line
        id="outbound-private"
        caption={t("outbounds.private")}
        value={draft.privateKey}
        onChange={(value) => put({ privateKey: value.trim() })}
        wide
      />
      <div className="sm:col-span-2 flex items-end gap-3">
        <div className="min-w-0 flex-1">
          <span className={label}>{t("outbounds.public")}</span>
          <div className={`mt-1 truncate ${field}`}>{publicKey}</div>
        </div>
        <button type="button" onClick={() => void pair().catch(() => undefined)} disabled={keys.isPending} className={secondary}>
          {t("outbounds.newKeys")}
        </button>
      </div>
      {keys.error && <div role="alert" className="text-sm text-alarm">{t(complaint(keys.error) as TextKey)}</div>}
      <Line
        id="outbound-peer"
        caption={t("outbounds.peerKey")}
        value={draft.peerKey}
        onChange={(value) => put({ peerKey: value.trim() })}
        wide
      />
      <Line
        id="outbound-preshared"
        caption={t("outbounds.preshared")}
        value={draft.presharedKey}
        onChange={(value) => put({ presharedKey: value.trim() })}
        wide
      />
    </Part>

    <Part title={t("outbounds.obfuscation")}>
      <ObfuscationFields key={revision} id="outbound" cover={draft.obfuscation} onChange={twist} profile={profile} />
    </Part>

  </>
}
