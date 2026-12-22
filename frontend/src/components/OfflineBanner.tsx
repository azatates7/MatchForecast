import { useSyncExternalStore } from 'react'
import { useI18n } from '../i18n/useI18n'

const subscribe = (notify: () => void) => {
  window.addEventListener('online', notify)
  window.addEventListener('offline', notify)

  return () => {
    window.removeEventListener('online', notify)
    window.removeEventListener('offline', notify)
  }
}

/*
 * Ağ koptuğunda sayfanın en üstünde görünen şerit; bağlantı gelince kendiliğinden kalkar. Angular karşılığı: frontend-angular/src/app/components/offline-banner.ts
 */
export default function OfflineBanner() {
  const { t } = useI18n()
  const online = useSyncExternalStore(subscribe, () => navigator.onLine, () => true)
  if (online)
    return null

  return <div className="offline-banner" role="status">{t('net.offline')}</div>
}