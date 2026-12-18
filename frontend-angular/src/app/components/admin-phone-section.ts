import { Component, inject, signal, type OnInit } from '@angular/core';
import { I18nService } from '../core/i18n/i18n.service';
import { ApiError, getPhone, startPhoneChange, verifyPhoneChange } from '../core/api';
import { codeValue, DEFAULT_PHONE_REGION, formatCode, PHONE_COUNTRIES, phoneCountryLabel, phoneWithCountry } from '../core/home';
import type { PhoneCodeSent, PhoneStatus } from '../core/types';
import { idle, runAction, type ActionState } from './admin-action';

/*
 * Güvenlik sekmesi → Kurtarma telefonu: yönetici kendi numarasını ekler / değiştirir (SMS koduyla doğrulanınca kaydedilir; silme yok).
 * Ülke kodu listeden seçilir (varsayılan Türkiye) ya da numara "+" ile ülke koduyla yazılır. Numara sunucuda yalnızca hash olarak tutulur; ekranda maskeli hali görünür. Yönetici değilse (API 403) bölüm hiç gösterilmez.
 * React karşılığı: frontend/src/components/admin/PhoneSection.tsx
 */
@Component({
  selector: 'app-phone-section',
  templateUrl: './admin-phone-section.html',
})
export class PhoneSection implements OnInit {
  protected readonly i18n = inject(I18nService);

  protected readonly status = signal<PhoneStatus | null>(null);
  protected readonly hidden = signal(false);
  protected readonly phone = signal('');
  protected readonly region = signal(DEFAULT_PHONE_REGION);
  protected readonly countries = PHONE_COUNTRIES;
  protected readonly countryLabel = (region: string) => phoneCountryLabel(region, this.i18n.locale());
  protected readonly sent = signal<PhoneCodeSent | null>(null);
  protected readonly code = signal('');
  protected readonly action = signal<ActionState>(idle());

  ngOnInit() {
    void this.reload();
  }

  private async reload() {
    try {
      this.status.set(await getPhone());
    } catch (e) {
      // Yönetici değil (ya da 2FA tamamlanmadı): bölüm görünmez. Diğer hatalarda da sekmenin geri kalanı çalışsın diye gizlenir.
      if (!(e instanceof ApiError) || e.status === 403) this.hidden.set(true);
    }
  }

  // Ayraç kendiliğinden eklenir ("1–2–3–4–5–6"); alan da doğrudan yazılır (biçimli değer aynıysa sinyal değişmez).
  protected setCode(input: HTMLInputElement) {
    const value = formatCode(input.value, true);
    input.value = value;
    this.code.set(value);
  }

  protected send() {
    runAction(this.action, async () => {
      if (!this.phone().trim()) throw new Error(this.i18n.t('phone.numberRequired'));
      this.sent.set(await startPhoneChange(phoneWithCountry(this.region(), this.phone())));
      this.code.set('');
    });
  }

  protected verify() {
    runAction(this.action, async () => {
      if (!codeValue(this.code())) throw new Error(this.i18n.t('security.codeRequired'));
      this.status.set(await verifyPhoneChange(codeValue(this.code())));
      this.sent.set(null);
      this.phone.set('');
      this.code.set('');
    }, this.i18n.t('phone.verified'));
  }

  protected cancel() {
    this.sent.set(null);
    this.code.set('');
  }
}