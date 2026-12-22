import { useEffect, useState } from 'react'
import { useI18n } from '../i18n/useI18n'
import { INSTALL_DELAY_MS, type InstallPromptEvent, installSnoozed, iosBrowser, isStandalone, snoozeInstall } from '../Home'

/*
 * "Ana ekrana ekle" önerisi (Home.ts kuralları): Android / masaüstünde "Ekle" tarayıcının kurulum penceresini açar; iPhone ve iPad'de tarayıcıya göre (Safari, Chrome, diğerleri) Paylaş => Ana Ekrana Ekle adımı yazılır (iosBrowser). "Şimdi değil" 30 gün gizler. Angular karşılığı: install-prompt.ts
 */
export default function InstallPrompt() {
  const { t } = useI18n()
  const [event, setEvent] = useState<InstallPromptEvent | null>(null)
  const [ready, setReady] = useState(false)
  const [hidden, setHidden] = useState(() => isStandalone() || installSnoozed())

  useEffect(() => {
    if (hidden)
      return

    const onPrompt = (e: Event) => { e.preventDefault(); setEvent(e as InstallPromptEvent) }
    const onInstalled = () => { snoozeInstall(); setHidden(true) }
    window.addEventListener('beforeinstallprompt', onPrompt)
    window.addEventListener('appinstalled', onInstalled)
    const timer = setTimeout(() => setReady(true), INSTALL_DELAY_MS)

    return () => {
      window.removeEventListener('beforeinstallprompt', onPrompt)
      window.removeEventListener('appinstalled', onInstalled)
      clearTimeout(timer)
    }
  }, [hidden])

  const ios = iosBrowser()
  if (hidden || !ready || (!event && !ios))
    return null

  const close = () => { snoozeInstall(); setHidden(true) }
  const install = async () => {
    if (!event)
      return

    await event.prompt()
    const { outcome } = await event.userChoice
    if (outcome === 'accepted')
      close()
    else
      setEvent(null)
  }

  return (
    <aside className="install-prompt" role="dialog" aria-labelledby="install-title">
      <img src="/icons/icon-192.png" alt="" width="44" height="44" />
      <div>
        <p id="install-title" className="install-title">{t('install.title')}</p>
        <p className="install-text">{ios && !event ? t(`install.ios.${ios}`) : t('install.text')}</p>
      </div>
      <div className="install-actions">
        {event && <button type="button" className="install-add" onClick={() => void install()}>{t('install.add')}</button>}
        <button type="button" className="link-btn" onClick={close}>{t('install.later')}</button>
      </div>
    </aside>
  )
}