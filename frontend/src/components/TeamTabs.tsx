/*
 * Telefonda iki takımdan birini seçen sekmeler (eksik oyuncular, son 5 maç, ilk 11). Genişte CSS gizler; iki takım yan yana görünür.
 * badge: sekmedeki küçük etiket (eksik sayısı, diziliş); yoksa gösterilmez.
 * Seçilmeyen takımın kartı "is-inactive" sınıfıyla telefonda gizlenir (styles.css: .absences-grid > .absences-team.is-inactive).
 * Angular karşılığı: frontend-angular/src/app/components/team-tabs.ts
 */
export default function TeamTabs({ teams, active, onChange, label }: {
  teams: { name: string; badge?: string | number | null }[]
  active: number
  onChange: (index: number) => void
  label: string
}) {
  return (
    <div className="team-tabs" role="tablist" aria-label={label}>
      {teams.map((team, i) => (
        <button key={team.name} type="button" role="tab" aria-selected={i === active} className={i === active ? 'is-active' : undefined} onClick={() => onChange(i)}>
          <span>{team.name}</span>
          {team.badge != null && team.badge !== '' && <small>{team.badge}</small>}
        </button>
      ))}
    </div>
  )
}