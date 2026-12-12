import { Component, inject } from '@angular/core';
import { I18nService } from '../core/i18n/i18n.service';
import { appVersionShort } from '../core/home';

/*
 * Sitenin ortak alt bilgisi: her ekranda aynı (giriş, maç seçilmemiş, maç yok, tahmin, yönetim). Tek satır; dar ekranda
 * iki satıra iner. Ortada gizlilik politikası (public/privacy.html; İngilizce bölüm #en). Maça özel bilgi (tahminin neye
 * dayandığı) tahmin panelinin kendi dipnotunda kalır.
 * React karşılığı: frontend/src/components/SiteFooter.tsx
 */
@Component({
  selector: 'app-site-footer',
  host: { style: 'display: contents' },
  template: `
    <footer class="site-foot">
      <p>
        <span class="age-badge" [attr.title]="i18n.t('footer.age')">18+</span>
        <span>{{ i18n.t('footer.notice') }}</span>
      </p>
      <p><a class="site-foot-link" [href]="i18n.lang() === 'en' ? '/privacy.html#en' : '/privacy.html'" target="_blank" rel="noopener">{{ i18n.t('footer.privacy') }}</a></p>
      <p>{{ i18n.t('footer.copyright', { year, version }) }}</p>
    </footer>
  `,
})
export class SiteFooter {
  protected readonly i18n = inject(I18nService);
  protected readonly year = new Date().getFullYear();
  protected readonly version = appVersionShort;
}