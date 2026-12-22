import { NgTemplateOutlet } from '@angular/common';
import { Component, inject, input, output, signal, type OnInit } from '@angular/core';
import { I18nService } from '../core/i18n/i18n.service';
import { disableTwoFactor, enableTwoFactor, getTwoFactor, regenerateRecoveryCodes, setupTwoFactor } from '../core/api';
import { codeValue } from '../core/home';
import type { TwoFactorSetup, TwoFactorStatus } from '../core/types';
import { idle, runAction, type ActionState } from './admin-action';
import { CodeInput } from './code-input';
import { PhoneSection } from './admin-phone-section';

/*
 * Güvenlik sekmesi: oturum açmış kullanıcının kendi iki adımlı doğrulaması (TOTP). Yetki istemez; yönetim panelini açabilen herkese görünür (admin-view: permission null).
 * Akış: Kurulumu başlat => QR'ı okut => kodu gir => kurtarma kodları bir kez gösterilir. Kapatmak ve kurtarma kodlarını yenilemek geçerli bir kod ister. React karşılığı: frontend/src/components/admin/SecurityTab.tsx
 * Zorunlu 2FA kutusunda (app.html, me.twoFactorRequired) da kullanılır: done, kurtarma kodları "Kaydettim" ile kapatılınca yayılır.
 * Altında yöneticinin kurtarma telefonu (PhoneSection; yönetici değilse görünmez, zorunlu 2FA kutusunda showPhone=false).
 */
@Component({
  selector: 'app-security-tab',
  imports: [CodeInput, NgTemplateOutlet, PhoneSection],
  templateUrl: './admin-security-tab.html',
})
export class SecurityTab implements OnInit {
  protected readonly i18n = inject(I18nService);

  protected readonly status = signal<TwoFactorStatus | null>(null);
  protected readonly state = signal<{ loading: boolean; error?: string }>({ loading: true });
  protected readonly setup = signal<TwoFactorSetup | null>(null);
  protected readonly recoveryCodes = signal<string[] | null>(null);
  protected readonly code = signal('');
  protected readonly copied = signal(false);
  protected readonly action = signal<ActionState>(idle());
  readonly done = output<void>();
  readonly showPhone = input(true);

  ngOnInit() {
    void this.reload();
  }

  private async reload() {
    try {
      this.status.set(await getTwoFactor());
      this.state.set({ loading: false });
    } catch (e) {
      this.state.set({ loading: false, error: (e as Error).message });
    }
  }

  private requireCode(): string {
    const code = codeValue(this.code());
    if (!code)
      throw new Error(this.i18n.t('security.codeRequired'));

    return code;
  }

  protected start() {
    runAction(this.action, async () => {
      this.setup.set(await setupTwoFactor());
      this.code.set('');
    });
  }

  protected closeCodes() {
    this.recoveryCodes.set(null);
    this.done.emit();
  }

  protected cancel() {
    this.setup.set(null);
    this.code.set('');
  }

  protected enable() {
    runAction(this.action, async () => {
      const result = await enableTwoFactor(this.requireCode());
      this.setup.set(null);
      this.code.set('');
      this.recoveryCodes.set(result.recoveryCodes);
      await this.reload();
    }, this.i18n.t('security.enabled'));
  }

  protected regenerate() {
    runAction(this.action, async () => {
      const result = await regenerateRecoveryCodes(this.requireCode());
      this.code.set('');
      this.recoveryCodes.set(result.recoveryCodes);
      await this.reload();
    });
  }

  protected disable() {
    if (!window.confirm(this.i18n.t('security.confirmDisable')))
      return;

    runAction(this.action, async () => {
      await disableTwoFactor(this.requireCode());
      this.code.set('');
      this.recoveryCodes.set(null);
      await this.reload();
    }, this.i18n.t('security.disabled'));
  }

  protected async copyCodes() {
    try {
      await navigator.clipboard.writeText((this.recoveryCodes() ?? []).join('\n'));
      this.copied.set(true);
      setTimeout(() => this.copied.set(false), 2000);
    } catch { /* HTTPS dışında pano yok; kodlar ekranda görünüyor */ }
  }
}