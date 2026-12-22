import { useCallback, useEffect, useState, type FormEvent } from 'react'
import { useI18n } from '../../i18n/useI18n'
import { getMatchInfo, getMatchInfos, removeMatchInfo, saveMatchInfo } from '../../api'
import { parseFixtureId } from '../../AdminView'
import type { MatchInfo } from '../../types'
import { ActionStatus, useAction } from './AdminUI'

/*
 * Yönetim => Maç bilgileri (matches.manage). Maç numarası ya da bağlantısıyla maç getirilir; yayıncı kanalı elle düzeltilir.
 * Kayıt hemen geçerlidir (tahmin yeniden üretilmez). Boş kaydetmek ya da "Kaldır" düzeltmeyi siler; araştırmanın bulduğu geri gelir. Altta düzeltilen maçların listesi; "Düzenle" maçı forma yükler. Yeni düzeltme alanları formdaki ızgaraya (match-info-fields) satır olarak eklenir. Asıl yetki kontrolü API'dedir. Angular karşılığı: admin-match-info-tab.ts
 */
export default function MatchInfoTab() {
  const { t, locale, leagueName } = useI18n()
  const [list, setList] = useState<MatchInfo[] | null>(null)
  const [loadError, setLoadError] = useState<string>()
  const [query, setQuery] = useState('')
  const [current, setCurrent] = useState<MatchInfo | null>(null)
  const [broadcast, setBroadcast] = useState('')
  const action = useAction()

  const time = (iso: string | null) =>
    iso ? new Date(iso).toLocaleString(locale, { day: '2-digit', month: '2-digit', year: 'numeric', hour: '2-digit', minute: '2-digit' }) : '—'

  const reload = useCallback(async () => {
    try {
      setList(await getMatchInfos())
      setLoadError(undefined)
    } catch (e) {
      setLoadError((e as Error).message)
    }
  }, [])

  useEffect(() => { reload() }, [reload])

  const show = (info: MatchInfo) => {
    setCurrent(info)
    setBroadcast(info.broadcast ?? '')
  }

  const load = (fixtureId: number) =>
    action.run(async () => {
      show(await getMatchInfo(fixtureId))
      setQuery(String(fixtureId))
    })

  const find = (e: FormEvent) => {
    e.preventDefault()
    const id = parseFixtureId(query)
    if (id === null) {
      action.run(async () => { throw new Error(t('matchInfo.invalidId')) })

      return
    }

    load(id)
  }

  const save = (e: FormEvent) => {
    e.preventDefault()
    if (!current)
      return

    const cleared = broadcast.trim() === ''
    action.run(async () => {
      show(await saveMatchInfo(current.fixtureId, broadcast))
      await reload()
    }, t(cleared ? 'matchInfo.removed' : 'matchInfo.saved', { match: current.matchLabel }))
  }

  const remove = (info: MatchInfo) =>
    action.run(async () => {
      await removeMatchInfo(info.fixtureId)
      if (current?.fixtureId === info.fixtureId)
        show({ ...current, broadcast: null, updatedAt: null, updatedBy: null })

      await reload()
    }, t('matchInfo.removed', { match: info.matchLabel }))

  return (
    <>
      <section className="jobs-section">
        <h3 className="section-title">{t('matchInfo.findTitle')}</h3>
        <p className="admin-hint">{t('matchInfo.findHint')}</p>
        <form className="jobs-add match-info-find" onSubmit={find}>
          <input className="search" inputMode="url" placeholder={t('matchInfo.fixture')} aria-label={t('matchInfo.fixture')}
            value={query} onChange={e => setQuery(e.target.value)} />
          <button type="submit" className="cache-btn" disabled={action.busy}>{t('matchInfo.find')}</button>
        </form>

        {current && (
          <form className="match-info-card" onSubmit={save}>
            <div className="match-info-head">
              <h4 className="match-info-title">{current.matchLabel} <span className="team-id">#{current.fixtureId}</span></h4>
              <span className="match-info-sub">{[current.league && leagueName(current.league), time(current.kickoff)].filter(Boolean).join(' · ')}</span>
            </div>
            <div className="match-info-fields">
              <label htmlFor="match-info-broadcast">{t('matchInfo.broadcast')}</label>
              <input id="match-info-broadcast" className="search" maxLength={100} placeholder={t('matchInfo.broadcastPlaceholder')}
                value={broadcast} onChange={e => setBroadcast(e.target.value)} />
              <p className="match-info-detected">
                {current.detectedBroadcast ? t('matchInfo.detected', { value: current.detectedBroadcast }) : t('matchInfo.detectedNone')}
              </p>
            </div>
            <p className="admin-hint">{t('matchInfo.editHint')}</p>
            <div className="match-info-actions">
              <button type="submit" className="cache-btn" disabled={action.busy}>{t('matchInfo.save')}</button>
              {current.broadcast && (
                <button type="button" className="link-btn" disabled={action.busy} onClick={() => remove(current)}>{t('matchInfo.remove')}</button>
              )}
            </div>
          </form>
        )}
        <ActionStatus state={action} />
      </section>

      <section className="jobs-section">
        <h3 className="section-title">{t('matchInfo.listTitle')}</h3>
        {loadError ? <p className="note-error" role="alert">{loadError}</p>
          : !list ? <p className="jobs-meta pulse">{t('admin.loading')}</p>
          : list.length === 0 ? <p className="jobs-meta">{t('matchInfo.empty')}</p>
          : (
            <div className="admin-table-wrap">
              <table className="admin-table">
                <thead>
                  <tr>
                    <th>{t('matchInfo.colMatch')}</th>
                    <th>{t('matchInfo.colKickoff')}</th>
                    <th>{t('matchInfo.colBroadcast')}</th>
                    <th>{t('matchInfo.colUpdated')}</th>
                    <th />
                  </tr>
                </thead>
                <tbody>
                  {list.map(x => (
                    <tr key={x.fixtureId}>
                      <td>{x.matchLabel} <span className="team-id">#{x.fixtureId}</span>{x.league && <div className="match-info-sub">{leagueName(x.league)}</div>}</td>
                      <td>{time(x.kickoff)}</td>
                      <td>{x.broadcast}</td>
                      <td>{x.updatedBy ?? '—'}<div className="match-info-sub">{time(x.updatedAt)}</div></td>
                      <td className="match-info-row-actions">
                        <button type="button" className="link-btn" disabled={action.busy} onClick={() => load(x.fixtureId)}>{t('matchInfo.edit')}</button>
                        {' · '}
                        <button type="button" className="link-btn" disabled={action.busy} onClick={() => remove(x)}>{t('matchInfo.remove')}</button>
                      </td>
                    </tr>
                  ))}
                </tbody>
              </table>
            </div>
          )}
      </section>
    </>
  )
}