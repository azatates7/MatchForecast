import { useCallback, useEffect, useState, type FormEvent } from 'react'
import { useI18n } from '../../i18n/useI18n'
import { addPopularTeam, getPopularTeams, removePopularTeam } from '../../api'
import type { PopularTeam } from '../../types'
import { ActionStatus, useAction } from './AdminUI'

/*
 * Zamanlanmış işler => Popüler takımlar (popular_teams). Bu takımların maçları gece analizine her zaman alınır.
 * Takım API-Football numarası + adla eklenir; numara admin maç listesinde takım adının yanında görünür (#541).
 * × ile listeden çıkarılır. Asıl yetki kontrolü API'dedir (jobs.manage). Angular karşılığı: admin-popular-teams.ts
 */
export default function PopularTeamsSection() {
  const { t } = useI18n()
  const [teams, setTeams] = useState<PopularTeam[] | null>(null)
  const [loadError, setLoadError] = useState<string>()
  const [teamId, setTeamId] = useState('')
  const [name, setName] = useState('')
  const action = useAction()

  const reload = useCallback(async () => {
    try {
      setTeams(await getPopularTeams())
      setLoadError(undefined)
    } catch (e) {
      setLoadError((e as Error).message)
    }
  }, [])

  useEffect(() => { reload() }, [reload])

  const add = (e: FormEvent) => {
    e.preventDefault()
    const id = Number(teamId)
    const trimmed = name.trim()
    action.run(async () => {
      if (!Number.isInteger(id) || id <= 0 || !trimmed)
        throw new Error(t('jobs.teamInvalid'))

      await addPopularTeam(id, trimmed)
      setTeamId('')
      setName('')
      await reload()
    }, t('jobs.teamAdded', { name: trimmed }))
  }

  const remove = (team: PopularTeam) =>
    action.run(async () => {
      await removePopularTeam(team.teamId)
      await reload()
    }, t('jobs.teamRemoved', { name: team.name }))

  return (
    <section className="jobs-section">
      <h3 className="section-title">{t('jobs.popularTeams')}</h3>
      <p className="admin-hint">{t('jobs.popularTeamsHint')}</p>
      {loadError ? <p className="note-error" role="alert">{loadError}</p>
        : !teams ? <p className="jobs-meta pulse">{t('admin.loading')}</p>
        : teams.length === 0 ? <p className="jobs-meta">{t('jobs.noTeams')}</p>
        : (
          <div className="jobs-times">
            {teams.map(x => (
              <span key={x.teamId} className="jobs-time-chip" title={x.createdBy ? t('jobs.byUser', { user: x.createdBy }) : undefined}>
                {x.name} <span className="team-id">#{x.teamId}</span>
                <button type="button" aria-label={t('jobs.removeTeam', { name: x.name })} title={t('jobs.removeTeam', { name: x.name })}
                  onClick={() => remove(x)} disabled={action.busy}>×</button>
              </span>
            ))}
          </div>
        )}
      <form className="jobs-add" onSubmit={add}>
        <input className="search jobs-team-id" type="number" min={1} inputMode="numeric" placeholder={t('jobs.teamId')}
          aria-label={t('jobs.teamId')} value={teamId} onChange={e => setTeamId(e.target.value)} />
        <input className="search" maxLength={100} placeholder={t('jobs.teamName')} aria-label={t('jobs.teamName')}
          value={name} onChange={e => setName(e.target.value)} />
        <button type="submit" className="cache-btn" disabled={action.busy}>{t('jobs.addTeam')}</button>
      </form>
      <ActionStatus state={action} />
    </section>
  )
}