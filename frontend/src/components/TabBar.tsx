import { TABS, TAB_ICONS, type Tab } from '../Home'
import { useI18n } from '../i18n/useI18n'
import type { MessageKey } from '../i18n/messages'

const LABELS: Record<Tab, MessageKey> = {
  home: 'tabs.home',
  matches: 'matches.openList',
  ask: 'ask.open',
  favorites: 'matches.favoritesShort',
  account: 'account.open',
}

/*
 * Telefonda (≤ 760 px) ekranın altındaki sabit menü; geniş ekranda CSS ile gizlidir.
 * Angular karşılığı: frontend-angular/src/app/components/tab-bar.ts
 */
export default function TabBar({ active, favorites, onSelect }: { active: Tab | null; favorites: number; onSelect: (tab: Tab) => void }) {
  const { t } = useI18n()

  return (
    <nav className="tab-bar" aria-label={t('tabs.aria')}>
      {TABS.map(tab => (
        <button key={tab} type="button" id={`tab-${tab}`} aria-current={active === tab ? 'true' : undefined} onClick={() => onSelect(tab)}>
          <svg viewBox="0 0 24 24" aria-hidden="true" fill="none" stroke="currentColor" strokeWidth="1.8" strokeLinecap="round" strokeLinejoin="round"><path d={TAB_ICONS[tab]} /></svg>
          <span>{t(LABELS[tab])}</span>
          {tab === 'favorites' && favorites > 0 && <b>{favorites}</b>}
        </button>
      ))}
    </nav>
  )
}
