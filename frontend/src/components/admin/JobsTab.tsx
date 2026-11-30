import { useCallback, useEffect, useState } from 'react'
import { useI18n } from '../../i18n/useI18n'
import { getDailyForecastJob, runDailyForecastJob, updateDailyForecastSchedule } from '../../api'
import type { DailyForecastJobStatus } from '../../types'
import { ActionStatus, useAction } from './AdminUI'

// İş sürerken ilerleme bu aralıkla yeniden okunur.
const POLL_MS = 5000

/*
 * Zamanlanmış işler sekmesi (jobs.manage; Admin örtük olarak sahip): gece maç analizi (DailyForecastJob, Hangfire).
 * Zamanlama, sonraki çalışma, süren çalışmanın ilerlemesi ve son çalışmanın özeti gösterilir.
 * "Şimdi çalıştır": günün Süper Lig + popüler maçlarının ✓'ini kaldırır ve tahminlerini yeniden üretir.
 * Çalışma saati buradan değiştirilir (Hangfire'da hemen, app_settings'te kalıcı).
 * Asıl yetki kontrolü API'dedir (GET/POST /api/admin/jobs/daily-forecasts).
 * Angular karşılığı: frontend-angular/src/app/components/admin-jobs-tab.ts
 */
export default function JobsTab() {
  const { t, locale } = useI18n()
  const [status, setStatus] = useState<DailyForecastJobStatus | null>(null)
  const [state, setState] = useState<{ loading: boolean; error?: string }>({ loading: true })
  const action = useAction()
  const scheduleAction = useAction()
  const [timeInput, setTimeInput] = useState('')

  const reload = useCallback(async (silent = false) => {
    if (!silent) setState({ loading: true })
    try {
      const s = await getDailyForecastJob()
      setStatus(s)
      if (!silent) setTimeInput(s.time ?? '')
      setState({ loading: false })
    } catch (e) {
      setState({ loading: false, error: (e as Error).message })
    }
  }, [])

  useEffect(() => { reload() }, [reload])

  // Çalışırken (veya yeni başlatıldıysa) birkaç saniyede bir sessizce yenile; bitince durur.
  const running = status?.running != null
  useEffect(() => {
    if (!running) return
    const id = setInterval(() => reload(true), POLL_MS)
    return () => clearInterval(id)
  }, [running, reload])

  const num = (n: number) => n.toLocaleString(locale)
  const time = (iso: string) => new Date(iso).toLocaleString(locale, { day: '2-digit', month: '2-digit', hour: '2-digit', minute: '2-digit' })
  const minutes = (from: string, to: string) => Math.max(1, Math.round((Date.parse(to) - Date.parse(from)) / 60000))

  const run = () => {
    if (!window.confirm(t('jobs.confirmRun'))) return
    action.run(async () => {
      await runDailyForecastJob()
      // Hangfire işi bir iki saniye içinde alır; ilerleme görünsün diye kısa bir bekleme sonrası yenilenir.
      await new Promise(r => setTimeout(r, 1500))
      await reload(true)
    }, t('jobs.started'))
  }

  const saveTime = () => {
    if (!timeInput) {
      scheduleAction.run(async () => { throw new Error(t('jobs.timeRequired')) })
      return
    }
    scheduleAction.run(async () => {
      await updateDailyForecastSchedule(timeInput)
      await reload(true)
    }, t('jobs.timeSaved', { time: timeInput }))
  }

  const r = status?.running
  const last = status?.lastRun

  return (
    <>
      <p className="admin-hint admin-note admin-intro">{t('jobs.intro')}</p>
      <div className="admin-toolbar">
        <button type="button" className="cache-btn" onClick={() => reload()} disabled={state.loading || action.busy}>{t('admin.usage.refresh')}</button>
        {status?.enabled && (
          <button type="button" className="cache-btn" onClick={run} disabled={state.loading || action.busy || running}>{t('jobs.run')}</button>
        )}
      </div>
      <ActionStatus state={action} />

      {state.loading ? <p className="admin-placeholder pulse">{t('admin.loading')}</p>
        : state.error ? <p className="note-error" role="alert">{state.error}</p>
        : status && !status.enabled ? <p className="admin-placeholder">{t('jobs.disabled')}</p>
        : status && (
          <>
            <dl className="usage-stats">
              <div><dt>{t('jobs.schedule')}</dt><dd>{status.time ?? status.cron}</dd><dd className="acc-sub">{status.timeZone}</dd></div>
              <div><dt>{t('jobs.nextRun')}</dt><dd>{status.nextRun ? time(status.nextRun) : t('jobs.unknown')}</dd></div>
              <div>
                <dt>{t('jobs.status')}</dt>
                <dd>
                  {!r ? t('jobs.idle')
                    : r.total === 0 ? t('jobs.preparing')
                    : t('jobs.progress', { done: num(r.done), total: num(r.total) })}
                </dd>
              </div>
            </dl>
            {r?.current && <p className="jobs-current">{t('jobs.current', { match: r.current })}</p>}

            <div className="jobs-schedule">
              <div className="admin-toolbar admin-toolbar-tight">
                <label htmlFor="jobs-time">{t('jobs.time')}</label>
                <input id="jobs-time" type="time" className="search jobs-time" value={timeInput} onChange={e => setTimeInput(e.target.value)} />
                <button type="button" className="cache-btn" onClick={saveTime} disabled={scheduleAction.busy}>{t('jobs.saveTime')}</button>
              </div>
              {status.time == null && <p className="admin-hint">{t('jobs.cronNonDaily', { cron: status.cron })}</p>}
              <ActionStatus state={scheduleAction} />
            </div>

            <h3 className="section-title">{t('jobs.lastRun')}</h3>
            {!last ? <p className="admin-placeholder">{t('jobs.never')}</p> : (
              <>
                <dl className="usage-stats">
                  <div><dt>{t('jobs.started.at')}</dt><dd>{time(last.startedAt)}</dd><dd className="acc-sub">{t('jobs.minutes', { n: num(minutes(last.startedAt, last.finishedAt)) })}</dd></div>
                  <div><dt>{t('jobs.kind')}</dt><dd>{t(last.force ? 'jobs.kind.manual' : 'jobs.kind.nightly')}</dd></div>
                  <div><dt>{t('jobs.total')}</dt><dd>{num(last.total)}</dd></div>
                  <div><dt>{t('jobs.generated')}</dt><dd>{num(last.generated)}</dd></div>
                  <div><dt>{t('jobs.cached')}</dt><dd>{num(last.alreadyCached)}</dd></div>
                  <div><dt>{t('jobs.failed')}</dt><dd>{num(last.failed.length)}</dd></div>
                </dl>
                {last.failed.length > 0 && <p className="jobs-failed">{t('jobs.failedList', { list: last.failed.join(', ') })}</p>}
              </>
            )}
          </>
        )}
    </>
  )
}