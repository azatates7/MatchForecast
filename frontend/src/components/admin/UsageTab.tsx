import { useCallback, useEffect, useState } from 'react'
import { useI18n } from '../../i18n/useI18n'
import { getAiUsage } from '../../api'
import { costByPurpose } from '../../AiUsage'
import type { AiUsageDaily, AiUsagePurpose, AiUsageReport, AiUsageRun, AiUsageSearchMonth, ApiFootballQuota, ApiFootballRequests } from '../../types'
import type { MessageKey } from '../../i18n/messages'

const RANGES = [7, 30, 90] as const
// Çalışmalar tablosunun sayfa boyu ("Son değerlendirilen maçlar" gibi 10'ar satır; liste istemcide sayfalanır).
const RUNS_PAGE_SIZE = 10

const PURPOSE_LABEL: Record<AiUsagePurpose, MessageKey> = {
  Forecast: 'admin.usage.purpose.Forecast',
  Absences: 'admin.usage.purpose.Absences',
  SecondHalf: 'admin.usage.purpose.SecondHalf',
  Ask: 'admin.usage.purpose.Ask'
}

/*
 * AI kullanımı sekmesi (ai-usage.view; Admin örtük olarak sahip). Seçilen dönemin toplamları ve gün/tür/sağlayıcı/model kırılımı salt okunurdur. Tür: tahmin üretimi veya eksik oyuncu araması (Google araması sayısıyla). Asıl yetki kontrolü API'dedir (GET /api/ai-usage).
 */
/*
 * Bu ayın Google araması sayacı (seçilen dönemden bağımsız). Sınırın %90'ına gelince uyarı, dolunca eksik oyuncu aramasının durduğu söylenir (backend: Absences:MonthlySearchLimit).
 */
function SearchMonth({ month }: { month: AiUsageSearchMonth }) {
  const { t, locale } = useI18n()
  const num = (n: number) => n.toLocaleString(locale)
  const level = month.limit <= 0 ? 'ok' : month.used >= month.limit ? 'full' : month.used >= month.limit * 0.9 ? 'near' : 'ok'
  const percent = month.limit > 0 ? Math.min(100, Math.round((month.used / month.limit) * 100)) : 0

  return (
    <div className={`usage-quota${level === 'ok' ? '' : ` is-${level}`}`} role={level === 'ok' ? undefined : 'status'}>
      <div className="usage-quota-head"><span>{t('admin.usage.quota.google')}</span><b>{month.limit > 0 ? `${num(month.used)} / ${num(month.limit)}` : num(month.used)}</b></div>
      {month.limit > 0 && <div className="usage-quota-bar" role="img" aria-label={`${num(month.used)} / ${num(month.limit)}`}><i style={{ width: `${percent}%` }} /></div>}
      <p>{t('admin.usage.quota.free', { free: num(month.freeQuota) })}{month.limit <= 0 && ` · ${t('admin.usage.quota.unlimited')}`}</p>
      {level !== 'ok' && <p>{t(level === 'full' ? 'admin.usage.monthFull' : 'admin.usage.monthNear')}</p>}
    </div>
  )
}

/*
 * API-Football günlük istek kotası (son API-Football cevabının başlıklarından): kalan / limit çubuğu. Kalan istek %20'ye inince uyarı, bitince "doldu" uyarısı gösterilir (backend aynı eşikle yöneticiye günde bir kez mail atar: OddsProvider:QuotaWarnPercent).
 */
function ApiFootballQuotaLine({ quota }: { quota: ApiFootballQuota | null }) {
  const { t, locale } = useI18n()
  if (!quota)
    return <div className="usage-quota"><p>{t('admin.usage.apiFootballNone')}</p></div>

  const num = (n: number) => n.toLocaleString(locale)
  const time = new Date(quota.updatedAt).toLocaleString(locale, { day: '2-digit', month: '2-digit', hour: '2-digit', minute: '2-digit' })
  const level = quota.remaining <= 0 ? 'full' : quota.remaining * 100 <= quota.limit * 20 ? 'near' : 'ok'
  const used = Math.max(0, quota.limit - quota.remaining)
  const percent = quota.limit > 0 ? Math.min(100, Math.round((used / quota.limit) * 100)) : 0

  return (
    <div className={`usage-quota${level === 'ok' ? '' : ` is-${level}`}`} role={level === 'ok' ? undefined : 'status'}>
      <div className="usage-quota-head"><span>{t('admin.usage.quota.apiFootball')}</span><b>{num(used)} / {num(quota.limit)}</b></div>
      <div className="usage-quota-bar" role="img" aria-label={`${num(used)} / ${num(quota.limit)}`}><i style={{ width: `${percent}%` }} /></div>
      <p>{t('admin.usage.quota.updated', { time })}</p>
      {level !== 'ok' && <p>{t(level === 'full' ? 'admin.usage.apiFootballEmpty' : 'admin.usage.apiFootballLow')}</p>}
    </div>
  )
}

/*
 * API-Football istek kaydı (seçilen dönem; kayıtlar 30 gün tutulur): toplamlar, uç noktaya ve güne göre sayılar, son istekler (hatalılar kırmızı, API'nin "errors" metniyle). Kota bilgisinin (yukarıda) ayrıntısıdır.
 */
function ApiFootballRequestsSection({ data }: { data: ApiFootballRequests }) {
  const { t, locale } = useI18n()
  const num = (n: number) => n.toLocaleString(locale)
  const ms = (n: number) => `${num(n)} ms`
  const date = (d: string) => new Date(`${d}T00:00:00`).toLocaleDateString(locale)
  const time = (iso: string) => new Date(iso).toLocaleString(locale, { day: '2-digit', month: '2-digit', hour: '2-digit', minute: '2-digit', second: '2-digit' })

  return (
    <section className="usage-af">
      <h3 className="section-title">{t('admin.usage.af.title')}</h3>
      <p className="admin-hint">{t('admin.usage.af.note')}</p>
      <dl className="usage-stats">
        <div><dt>{t('admin.usage.af.requests')}</dt><dd>{num(data.requests)}</dd></div>
        <div><dt>{t('admin.usage.af.failures')}</dt><dd>{num(data.failures)}</dd></div>
        <div><dt>{t('admin.usage.af.avg')}</dt><dd>{ms(data.averageDurationMs)}</dd></div>
      </dl>
      {data.requests === 0 ? <p className="admin-placeholder">{t('admin.usage.af.empty')}</p> : (
        <>
          <div className="usage-af-grid">
            <div className="admin-table-wrap">
              <table className="admin-table">
                <caption>{t('admin.usage.af.byEndpoint')}</caption>
                <thead><tr>
                  <th>{t('admin.usage.af.endpoint')}</th>
                  <th className="usage-num">{t('admin.usage.af.requests')}</th>
                  <th className="usage-num">{t('admin.usage.af.failures')}</th>
                  <th className="usage-num">{t('admin.usage.af.avg')}</th>
                </tr></thead>
                <tbody>
                  {data.endpoints.map(e => (
                    <tr key={e.endpoint}>
                      <td className="admin-nowrap">{e.endpoint}</td>
                      <td className="usage-num">{num(e.requests)}</td>
                      <td className="usage-num">{num(e.failures)}</td>
                      <td className="usage-num">{ms(e.averageDurationMs)}</td>
                    </tr>
                  ))}
                </tbody>
              </table>
            </div>
            <div className="admin-table-wrap">
              <table className="admin-table">
                <caption>{t('admin.usage.af.byDay')}</caption>
                <thead><tr>
                  <th>{t('admin.usage.col.date')}</th>
                  <th className="usage-num">{t('admin.usage.af.requests')}</th>
                  <th className="usage-num">{t('admin.usage.af.failures')}</th>
                </tr></thead>
                <tbody>
                  {data.daily.map(d => (
                    <tr key={d.date}>
                      <td className="admin-nowrap">{date(d.date)}</td>
                      <td className="usage-num">{num(d.requests)}</td>
                      <td className="usage-num">{num(d.failures)}</td>
                    </tr>
                  ))}
                </tbody>
              </table>
            </div>
          </div>
          <div className="admin-table-wrap">
            <table className="admin-table">
              <caption>{t('admin.usage.af.recent')}</caption>
              <thead><tr>
                <th>{t('admin.usage.af.time')}</th>
                <th>{t('admin.usage.af.endpoint')}</th>
                <th>{t('admin.usage.af.query')}</th>
                <th className="usage-num">{t('admin.usage.af.status')}</th>
                <th className="usage-num">{t('admin.usage.af.duration')}</th>
                <th className="usage-num">{t('admin.usage.af.remaining')}</th>
              </tr></thead>
              <tbody>
                {data.recent.map((r, i) => (
                  <tr key={`${r.at}-${i}`} className={r.success ? undefined : 'usage-af-failed'}>
                    <td className="admin-nowrap">{time(r.at)}</td>
                    <td className="admin-nowrap">{r.endpoint}</td>
                    <td className="usage-af-query">{r.query}{r.error && <div className="admin-sub">{r.error}</div>}</td>
                    <td className="usage-num">{r.statusCode || '–'}</td>
                    <td className="usage-num">{ms(r.durationMs)}</td>
                    <td className="usage-num">{r.remaining === null ? '–' : num(r.remaining)}</td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
        </>
      )}
    </section>
  )
}

/*
 * Türe göre maliyet: tahmin, eksik oyuncu araması, ikinci yarı ve "Bana Sor" (AiUsage.ts costByPurpose).
 */
function PurposeCosts({ daily }: { daily: AiUsageDaily[] }) {
  const { t, locale } = useI18n()
  const num = (n: number) => n.toLocaleString(locale)
  const percent = (n: number) => (n / 100).toLocaleString(locale, { style: 'percent' })
  const usd = (n: number) => {
    const digits = n === 0 ? 2 : 4

    return n.toLocaleString(locale, { style: 'currency', currency: 'USD', minimumFractionDigits: digits, maximumFractionDigits: digits })
  }

  return (
    <section className="usage-purposes">
      <h3 className="section-title">{t('admin.usage.purposes.title')}</h3>
      <p className="admin-hint">{t('admin.usage.purposes.note')}</p>
      <div className="admin-table-wrap">
        <table className="admin-table">
          <thead>
            <tr>
              <th>{t('admin.usage.col.purpose')}</th>
              <th className="usage-num">{t('admin.usage.cost')}</th>
              <th className="usage-num">{t('admin.usage.purposes.share')}</th>
              <th className="usage-num">{t('admin.usage.perCall')}</th>
              <th className="usage-num">{t('admin.usage.calls')}</th>
              <th className="usage-num">{t('admin.usage.failures')}</th>
              <th className="usage-num">{t('admin.usage.inputTokens')}</th>
              <th className="usage-num">{t('admin.usage.outputTokens')}</th>
              <th className="usage-num">{t('admin.usage.searches')}</th>
            </tr>
          </thead>
          <tbody>
            {costByPurpose(daily).map(c => (
              <tr key={c.purpose}>
                <td className="admin-nowrap">{PURPOSE_LABEL[c.purpose] ? t(PURPOSE_LABEL[c.purpose]) : c.purpose}</td>
                <td className="usage-num">{usd(c.estimatedCostUsd)}</td>
                <td className="usage-num">{percent(c.share)}</td>
                <td className="usage-num">{usd(c.perCall)}</td>
                <td className="usage-num">{num(c.calls)}</td>
                <td className="usage-num">{num(c.failures)}</td>
                <td className="usage-num">{num(c.inputTokens)}</td>
                <td className="usage-num">{num(c.outputTokens)}</td>
                <td className="usage-num">{num(c.searchQueries)}</td>
              </tr>
            ))}
          </tbody>
        </table>
      </div>
    </section>
  )
}

/*
 * Çalışmalar: art arda AI çağrıları zaman aralığıyla tek satırda (backend AiUsageRuns). Birden çok çağrı "Toplu" (başlangıç – bitiş ve toplam süre), tek çağrı "Tekil" (istek zamanı ve çağrı süresi) görünür. Aynı iş araya giren uzun bir beklemeyle birkaç satıra bölünebilir.
 */
function RunsTable({ runs }: { runs: AiUsageRun[] }) {
  const { t, locale } = useI18n()
  const [page, setPage] = useState(0)
  // Dönem değişince / yenilenince ilk sayfaya dön.
  useEffect(() => { setPage(0) }, [runs])
  const pages = Math.max(1, Math.ceil(runs.length / RUNS_PAGE_SIZE))
  const visible = runs.slice(page * RUNS_PAGE_SIZE, (page + 1) * RUNS_PAGE_SIZE)
  const num = (n: number) => n.toLocaleString(locale)
  const usd = (n: number) => {
    const digits = n === 0 ? 2 : 4

    return n.toLocaleString(locale, { style: 'currency', currency: 'USD', minimumFractionDigits: digits, maximumFractionDigits: digits })
  }
  const day = (d: Date) => d.toLocaleDateString(locale)
  const clock = (d: Date) => d.toLocaleTimeString(locale, { hour: '2-digit', minute: '2-digit', second: '2-digit' })
  // Tekil: istek zamanı. Toplu: başlangıç – bitiş; farklı günlere sarkarsa bitişe de tarih eklenir.
  const range = (r: AiUsageRun) => {
    const start = new Date(r.start)
    const end = new Date(r.end)
    if (r.calls === 1)
      return `${day(start)} ${clock(start)}`

    return day(start) === day(end) ? `${day(start)} ${clock(start)} – ${clock(end)}` : `${day(start)} ${clock(start)} – ${day(end)} ${clock(end)}`
  }
  const duration = (ms: number) => {
    const total = Math.round(ms / 1000)
    if (total >= 3600)
      return t('admin.usage.dur.hm', { h: Math.floor(total / 3600), m: Math.floor((total % 3600) / 60) })

    if (total >= 60)
      return t('admin.usage.dur.ms', { m: Math.floor(total / 60), s: total % 60 })

    return t('admin.usage.dur.s', { s: total })
  }

  return (
    <section className="usage-runs">
      <h3 className="section-title">{t('admin.usage.runs.title')}</h3>
      <p className="admin-hint">{t('admin.usage.runs.note')}</p>
      <div className="admin-table-wrap">
        <table className="admin-table">
          <thead>
            <tr>
              <th>{t('admin.usage.col.time')}</th>
              <th className="usage-num">{t('admin.usage.col.elapsed')}</th>
              <th>{t('admin.usage.col.purpose')}</th>
              <th>{t('admin.usage.col.model')}</th>
              <th className="usage-num">{t('admin.usage.col.fixtures')}</th>
              <th className="usage-num">{t('admin.usage.calls')}</th>
              <th className="usage-num">{t('admin.usage.failures')}</th>
              <th className="usage-num">{t('admin.usage.inputTokens')}</th>
              <th className="usage-num">{t('admin.usage.outputTokens')}</th>
              <th className="usage-num">{t('admin.usage.searches')}</th>
              <th className="usage-num">{t('admin.usage.cost')}</th>
            </tr>
          </thead>
          <tbody>
            {visible.map(r => (
              <tr key={`${r.start}|${r.purpose}|${r.provider}|${r.model}`}>
                <td className="admin-nowrap">{range(r)}</td>
                <td className="usage-num">{duration(r.elapsedMs)}</td>
                <td className="admin-nowrap">
                  {PURPOSE_LABEL[r.purpose] ? t(PURPOSE_LABEL[r.purpose]) : r.purpose}
                  {/* Bana Sor'da her çağrı ayrı bir sorudur; toplu iş gibi görünmesin. */}
                  {r.purpose === 'Ask'
                    ? <span className="usage-kind">{t(r.calls > 1 ? 'admin.usage.kind.questions' : 'admin.usage.kind.question', { n: r.calls })}</span>
                    : <span className={`usage-kind${r.calls > 1 ? ' is-batch' : ''}`}>{t(r.calls > 1 ? 'admin.usage.kind.batch' : 'admin.usage.kind.single')}</span>}
                </td>
                <td className="admin-nowrap">{r.model}<div className="admin-sub">{r.provider}</div></td>
                <td className="usage-num">{num(r.fixtures)}</td>
                <td className="usage-num">{num(r.calls)}</td>
                <td className="usage-num">{num(r.failures)}</td>
                <td className="usage-num">{num(r.inputTokens)}</td>
                <td className="usage-num">{num(r.outputTokens)}</td>
                <td className="usage-num">{num(r.searchQueries)}</td>
                <td className="usage-num">{usd(r.estimatedCostUsd)}</td>
              </tr>
            ))}
          </tbody>
        </table>
      </div>
      {pages > 1 && (
        <nav className="pager" aria-label={t('accuracy.pagerAria')}>
          {page > 0
            ? <button type="button" className="pager-btn" onClick={() => setPage(page - 1)}>‹ {t('accuracy.prev')}</button>
            : <span />}
          <span className="pager-page">{t('accuracy.page', { n: page + 1 })} / {pages}</span>
          {page < pages - 1
            ? <button type="button" className="pager-btn" onClick={() => setPage(page + 1)}>{t('accuracy.next')} ›</button>
            : <span />}
        </nav>
      )}
    </section>
  )
}

export default function UsageTab() {
  const { t, locale } = useI18n()
  const [days, setDays] = useState<number>(30)
  const [report, setReport] = useState<AiUsageReport | null>(null)
  const [state, setState] = useState<{ loading: boolean; error?: string }>({ loading: true })

  const reload = useCallback(async () => {
    setState({ loading: true })
    try {
      setReport(await getAiUsage(days))
      setState({ loading: false })
    } catch (e) {
      setState({ loading: false, error: (e as Error).message })
    }
  }, [days])

  useEffect(() => { reload() }, [reload])

  const num = (n: number) => n.toLocaleString(locale)
  // Büyük token sayıları kartta kısaltılır (3,73 Mn); tam değer ipucunda.
  const compact = (n: number) => n.toLocaleString(locale, { notation: 'compact', maximumFractionDigits: 2 })
  // Küçük tutarlar ($0,0012 gibi) yuvarlanıp 0 görünmesin diye sabit 4 ondalık (kolon hizalı kalır); 0 ise $0,00.
  const usd = (n: number) => {
    const digits = n === 0 ? 2 : 4

    return n.toLocaleString(locale, { style: 'currency', currency: 'USD', minimumFractionDigits: digits, maximumFractionDigits: digits })
  }
  const date = (d: string) => new Date(`${d}T00:00:00`).toLocaleDateString(locale)

  return (
    <>
      <p className="admin-hint admin-note admin-intro">{t('admin.usage.intro')}</p>
      <div className="admin-toolbar">
        <label className="admin-muted usage-range">
          {t('admin.usage.range')}
          <select value={days} onChange={e => setDays(Number(e.target.value))}>
            {RANGES.map(n => <option key={n} value={n}>{t('admin.usage.days', { n })}</option>)}
          </select>
        </label>
        <button type="button" className="cache-btn" onClick={reload} disabled={state.loading}>{t('admin.usage.refresh')}</button>
      </div>

      {state.loading && <p className="admin-placeholder pulse">{t('admin.loading')}</p>}
      {state.error && <p className="note-error" role="alert">{state.error}</p>}

      {!state.loading && !state.error && report && (
        <>
          <div className="usage-quotas">
            <SearchMonth month={report.searchMonth} />
            <ApiFootballQuotaLine quota={report.apiFootball ?? null} />
          </div>
          <dl className="usage-stats is-grid4">
            <div><dt>{t('admin.usage.calls')}</dt><dd>{num(report.totals.calls)}<div className="admin-sub">{t('admin.usage.forecastFixtures', { n: num(report.totals.forecastFixtures) })}</div></dd></div>
            <div><dt>{t('admin.usage.failures')}</dt><dd className={report.totals.failures > 0 ? 'usage-danger' : undefined}>{num(report.totals.failures)}</dd></div>
            <div><dt>{t('admin.usage.cost')}</dt><dd>{usd(report.totals.estimatedCostUsd)}</dd></div>
            <div><dt>{t('admin.usage.perCall')}</dt><dd>{usd(report.totals.calls > 0 ? report.totals.estimatedCostUsd / report.totals.calls : 0)}</dd></div>
            <div><dt>{t('admin.usage.inputTokens')}</dt><dd title={num(report.totals.inputTokens)}>{compact(report.totals.inputTokens)}</dd></div>
            <div><dt>{t('admin.usage.outputTokens')}</dt><dd title={num(report.totals.outputTokens)}>{compact(report.totals.outputTokens)}</dd></div>
            <div><dt>{t('admin.usage.searches')}</dt><dd>{num(report.totals.searchQueries)}</dd></div>
            <div><dt>{t('admin.usage.avgDuration')}</dt><dd>{num(Math.round(report.totals.averageDurationMs / 100) / 10)} s</dd></div>
          </dl>

          {report.daily.length === 0 ? <p className="admin-placeholder">{t('admin.usage.empty')}</p> : (
            <>
              <PurposeCosts daily={report.daily} />
              <RunsTable runs={report.runs ?? []} />
              <details className="usage-daily">
                <summary>{t('admin.usage.daily.title')}</summary>
                <div className="admin-table-wrap">
                  <table className="admin-table">
                    <thead>
                      <tr>
                        <th>{t('admin.usage.col.date')}</th>
                        <th>{t('admin.usage.col.purpose')}</th>
                        <th>{t('admin.usage.col.provider')}</th>
                        <th>{t('admin.usage.col.model')}</th>
                        <th className="usage-num">{t('admin.usage.col.fixtures')}</th>
                        <th className="usage-num">{t('admin.usage.calls')}</th>
                        <th className="usage-num">{t('admin.usage.failures')}</th>
                        <th className="usage-num">{t('admin.usage.inputTokens')}</th>
                        <th className="usage-num">{t('admin.usage.outputTokens')}</th>
                        <th className="usage-num">{t('admin.usage.searches')}</th>
                        <th className="usage-num">{t('admin.usage.cost')}</th>
                      </tr>
                    </thead>
                    <tbody>
                      {report.daily.map(d => (
                        <tr key={`${d.date}|${d.purpose}|${d.provider}|${d.model}`}>
                          <td className="admin-nowrap">{date(d.date)}</td>
                          <td>{PURPOSE_LABEL[d.purpose] ? t(PURPOSE_LABEL[d.purpose]) : d.purpose}</td>
                          <td>{d.provider}</td>
                          <td className="admin-nowrap">{d.model}</td>
                          <td className="usage-num">{num(d.fixtures)}</td>
                          <td className="usage-num">{num(d.calls)}</td>
                          <td className="usage-num">{num(d.failures)}</td>
                          <td className="usage-num">{num(d.inputTokens)}</td>
                          <td className="usage-num">{num(d.outputTokens)}</td>
                          <td className="usage-num">{num(d.searchQueries)}</td>
                          <td className="usage-num">{usd(d.estimatedCostUsd)}</td>
                        </tr>
                      ))}
                    </tbody>
                  </table>
                </div>
              </details>
            </>
          )}

          {report.apiFootballRequests && <ApiFootballRequestsSection data={report.apiFootballRequests} />}
        </>
      )}
    </>
  )
}