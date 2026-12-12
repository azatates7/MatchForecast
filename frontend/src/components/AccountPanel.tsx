import { useState } from 'react'
import type { MeResponse } from '../types'
import { deleteAccount } from '../api'
import { showFirstSignUp } from '../AdminView'
import { useI18n } from '../i18n/useI18n'

/*
 * "Hesabım" (#account): menüdeki kullanıcı adına basınca açılır; misafire kapalı. Kullanıcı adı, görünen ad, e-posta, hesap
 * açılış tarihi (yeniden açılmış hesapta ilk kayıt tarihi de) ve hesabı silme.
 * Silme iki adımlı: "Hesabımı sil" onay kutusunu açar, "Evet, hesabımı sil" API'yi çağırır (yumuşak silme; aynı e-postayla
 * kayıt hesabı geri açar). Başarıda onDeleted oturumu kapatır.
 * Angular karşılığı: frontend-angular/src/app/components/account-panel.ts
 */
export default function AccountPanel({ me, onDeleted }: { me: MeResponse; onDeleted: () => void }) {
  const { t, locale } = useI18n()
  const [confirming, setConfirming] = useState(false)
  const [state, setState] = useState<{ busy: boolean; error?: string }>({ busy: false })
  const date = (value: string | null | undefined) =>
    value ? new Date(value).toLocaleDateString(locale, { day: 'numeric', month: 'long', year: 'numeric' }) : '–'

  const remove = async () => {
    setState({ busy: true })
    try {
      await deleteAccount()
      onDeleted()
    } catch (e) {
      setState({ busy: false, error: (e as Error).message })
    }
  }

  return (
    <main className="admin account">
      <h2 className="admin-title">{t('account.title')}</h2>
      <dl className="account-info">
        <dt>{t('account.userName')}</dt>
        <dd>{me.userName}</dd>
        {me.displayName && (<><dt>{t('account.displayName')}</dt><dd>{me.displayName}</dd></>)}
        {me.email && (<><dt>{t('account.email')}</dt><dd>{me.email}</dd></>)}
        <dt>{t('account.createdAt')}</dt>
        <dd>{date(me.createdAt)}</dd>
        {showFirstSignUp(me) && (<><dt>{t('account.firstCreatedAt')}</dt><dd>{date(me.firstCreatedAt)}</dd></>)}
      </dl>

      <section className="account-danger" aria-labelledby="account-delete-title">
        <h3 id="account-delete-title">{t('account.delete.title')}</h3>
        <p className="admin-hint">{t('account.delete.text')}</p>
        {!confirming ? (
          <button type="button" className="cache-btn danger-btn" onClick={() => { setConfirming(true); setState({ busy: false }) }}>
            {t('account.delete.button')}
          </button>
        ) : (
          <div className="account-confirm" role="alertdialog" aria-labelledby="account-confirm-text">
            <p id="account-confirm-text"><b>{t('account.delete.confirm')}</b></p>
            <div className="admin-toolbar">
              <button type="button" className="cache-btn danger-btn" onClick={() => void remove()} disabled={state.busy}>
                {t(state.busy ? 'account.delete.busy' : 'account.delete.yes')}
              </button>
              <button type="button" className="cache-btn" onClick={() => setConfirming(false)} disabled={state.busy}>
                {t('account.delete.cancel')}
              </button>
            </div>
          </div>
        )}
        {state.error && <p className="note-error" role="alert">{state.error}</p>}
      </section>
    </main>
  )
}