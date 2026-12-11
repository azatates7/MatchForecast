import { Component, DestroyRef, inject, signal } from '@angular/core';
import { I18nService } from '../core/i18n/i18n.service';
import { INSTALL_DELAY_MS, type InstallPromptEvent, installSnoozed, isIosSafari, isStandalone, snoozeInstall } from '../core/home';

/*
 * "Ana ekrana ekle" önerisi (core/home kuralları): Android / masaüstünde "Ekle" tarayıcının kurulum penceresini açar; iOS
 * Safari'de Paylaş → Ana Ekrana Ekle adımı yazılır. "Şimdi değil" 30 gün gizler. React karşılığı: InstallPrompt.tsx
 */
@Component({
  selector: 'app-install-prompt',
  host: { style: 'display: contents' },
  template: `
    @if (!hidden() && ready() && (event() || ios)) {
      <aside class="install-prompt" role="dialog" aria-labelledby="install-title">
        <img src="/icons/icon-192.png" alt="" width="44" height="44" />
        <div>
          <p id="install-title" class="install-title">{{ i18n.t('install.title') }}</p>
          <p class="install-text">{{ ios && !event() ? i18n.t('install.ios') : i18n.t('install.text') }}</p>
        </div>
        <div class="install-actions">
          @if (event()) {
            <button type="button" class="install-add" (click)="install()">{{ i18n.t('install.add') }}</button>
          }
          <button type="button" class="link-btn" (click)="close()">{{ i18n.t('install.later') }}</button>
        </div>
      </aside>
    }
  `,
})
export class InstallPrompt {
  protected readonly i18n = inject(I18nService);
  protected readonly ios = isIosSafari();
  protected readonly event = signal<InstallPromptEvent | null>(null);
  protected readonly ready = signal(false);
  protected readonly hidden = signal(isStandalone() || installSnoozed());

  constructor() {
    if (this.hidden())
      return;

    const onPrompt = (e: Event) => {
      e.preventDefault();
      this.event.set(e as InstallPromptEvent);
    };
    const onInstalled = () => this.close();
    window.addEventListener('beforeinstallprompt', onPrompt);
    window.addEventListener('appinstalled', onInstalled);
    const timer = setTimeout(() => this.ready.set(true), INSTALL_DELAY_MS);
    inject(DestroyRef).onDestroy(() => {
      window.removeEventListener('beforeinstallprompt', onPrompt);
      window.removeEventListener('appinstalled', onInstalled);
      clearTimeout(timer);
    });
  }

  protected close() {
    snoozeInstall();
    this.hidden.set(true);
  }

  protected async install() {
    const event = this.event();
    if (!event)
      return;

    await event.prompt();
    const { outcome } = await event.userChoice;
    if (outcome === 'accepted')
      this.close();
    else
      this.event.set(null);
  }
}