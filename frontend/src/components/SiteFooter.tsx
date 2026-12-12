import { useI18n } from '../i18n/useI18n'
import { appVersionShort } from '../Home'

/*
 * Sitenin ortak alt bilgisi: her ekranda aynı (giriş, maç seçilmemiş, maç yok, tahmin, yönetim). Tek satır; dar ekranda
 * iki satıra iner. Ortada gizlilik politikası (public/privacy.html; İngilizce bölüm #en). Maça özel bilgi (tahminin neye
 * dayandığı) tahmin panelinin kendi dipnotunda kalır.
 * Angular karşılığı: frontend-angular/src/app/components/site-footer.ts
 */
export default function SiteFooter() {
  const { t, lang } = useI18n()
  return (
    <footer className="site-foot">
      <p>
        <span className="age-badge" title={t('footer.age')}>18+</span>
        <span>{t('footer.notice')}</span>
      </p>
      <p><a className="site-foot-link" href={lang === 'en' ? '/privacy.html#en' : '/privacy.html'} target="_blank" rel="noopener">{t('footer.privacy')}</a></p>
      <p>{t('footer.copyright', { year: new Date().getFullYear(), version: appVersionShort })}</p>
    </footer>
  )
}