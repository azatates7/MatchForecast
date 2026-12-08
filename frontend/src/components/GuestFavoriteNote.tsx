import { useI18n } from '../i18n/useI18n'

/*
 * Misafir favori yıldızına dokununca maç listesinin üstünde çıkan not: favoriler ve bildirimler üyelere açık; "Ücretsiz kayıt ol"
 * misafir oturumunu kapatıp kayıt formunu açar. Görünüm bildirim notuyla aynı (push-note).
 * Angular karşılığı: frontend-angular/src/app/components/guest-favorite-note.ts
 */
export default function GuestFavoriteNote({ onSignUp, onClose }: { onSignUp: () => void; onClose: () => void }) {
  const { t } = useI18n()
  return (
    <div className="push-note" role="status">
      <p>
        {t('guestFav.text')}
        <button type="button" className="push-note-action" onClick={onSignUp}>{t('guestFav.signUp')}</button>
      </p>
      <button type="button" onClick={onClose} aria-label={t('push.close')} title={t('push.close')}>✕</button>
    </div>
  )
}