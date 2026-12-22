import type { PushSetup } from '../Push'
import { useI18n } from '../i18n/useI18n'
import type { MessageKey } from '../i18n/messages'

/*
 * Yıldıza dokununca maç listesinin üstünde çıkan bildirim notu: açıldı, iPhone / iPad'de ana ekrana ekleme yönergesi, izin kapalı / verilmedi (favori geri alındı), desteklenmiyor, başarısız. Kapatılınca oturum boyunca aynı not tekrar çıkmaz (App).
 * Angular karşılığı: frontend-angular/src/app/components/push-note.ts
 */
const TEXT: Partial<Record<PushSetup, MessageKey>> = {
  enabled: 'push.enabled',
  ios: 'push.ios',
  unsupported: 'push.unsupported',
  denied: 'push.denied',
  dismissed: 'push.dismissed',
  failed: 'push.failed',
}

export default function PushNote({ result, onClose }: { result: PushSetup; onClose: () => void }) {
  const { t } = useI18n()
  const key = TEXT[result]
  if (!key)
    return null

  return (
    <div className={`push-note${result === 'enabled' ? ' is-ok' : ''}`} role="status">
      <p>
        {result === 'ios' && <IosShareIcon />}
        {t(key)}
      </p>
      <button type="button" onClick={onClose} aria-label={t('push.close')} title={t('push.close')}>✕</button>
    </div>
  )
}

// Safari'nin "Paylaş" simgesi (kutudan çıkan ok): yönergedeki düğmeyi tanımayı kolaylaştırır.
function IosShareIcon() {
  return (
    <svg className="push-note-icon" viewBox="0 0 24 24" aria-hidden="true" fill="none" stroke="currentColor" strokeWidth="1.8" strokeLinecap="round" strokeLinejoin="round">
      <path d="M12 3v12M8 7l4-4 4 4M6 11H5v10h14V11h-1" />
    </svg>
  )
}