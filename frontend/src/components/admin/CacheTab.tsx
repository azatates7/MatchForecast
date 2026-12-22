import { useState } from 'react'
import { useI18n } from '../../i18n/useI18n'
import { clearCache } from '../../api'
import { ActionStatus, type ActionState } from './AdminUI'

/*
 * Önbellek sekmesi (cache.clear; Admin örtük olarak sahip): uygulamanın Redis'teki tüm kayıtlarını siler. Tüm kullanıcıları etkiler ve ortak sınırı var (60 dk'da 2 kez), bu yüzden üst bar yerine burada ve onayla. Asıl kontrol API'dedir (DELETE /api/cache).
 * Angular karşılığı: admin-cache-tab.ts
 */
export default function CacheTab() {
  const { t } = useI18n()
  const [state, setState] = useState<ActionState>({ busy: false })

  const clear = async () => {
    if (!window.confirm(t('cache.confirm')))
      return

    setState({ busy: true })
    try {
      const { deletedKeys } = await clearCache()
      setState({ busy: false, info: t('cache.cleared', { n: deletedKeys }) })
    } catch (e) {
      setState({ busy: false, error: (e as Error).message })
    }
  }

  return (
    <>
      <p className="admin-hint admin-note admin-intro">{t('cache.intro')}</p>
      <div className="admin-toolbar">
        <button type="button" className="cache-btn danger-btn" onClick={() => void clear()} disabled={state.busy}>
          {t(state.busy ? 'cache.clearing' : 'cache.clear')}
        </button>
      </div>
      <ActionStatus state={state} />
    </>
  )
}