import { Component, afterNextRender, inject, input, model, viewChild, type ElementRef } from '@angular/core';
import { I18nService } from '../core/i18n/i18n.service';
import { codeRest, formatCode, isLongCode } from '../core/home';

/*
 * Doğrulama kodu alanı: boş haneler ve tireler baştan görünür (" – – – – – "), karakterler geldikçe yerlerine oturur ("2– – – – – ").
 * Tek bir gerçek input'tur: yapıştırma, SMS / authenticator otomatik doldurma ve ekran okuyucu olağan çalışır; tireler üstteki maskededir (aria-hidden).
 * digitsOnly: yalnızca 6 haneli kod; değilse 8 karakterlik kurtarma kodu da yazılabilir. React karşılığı: CodeInput.tsx
 */
@Component({
  selector: 'app-code-input',
  host: { style: 'display: contents' },
  template: `
    <span class="code-box" [class.is-long]="isLongCode(value())">
      <input #field type="text" class="code-input" [class.search]="!login()" autocomplete="one-time-code" [attr.inputmode]="digitsOnly() ? 'numeric' : null"
        [attr.pattern]="digitsOnly() ? digitPattern : null" autocapitalize="characters" spellcheck="false" [attr.maxlength]="digitsOnly() ? 11 : 15"
        [required]="login()" [attr.aria-label]="i18n.t('auth.code')" [value]="value()" (input)="write($any($event.target))" />
      <span class="code-mask" aria-hidden="true"><span>{{ value() }}</span>{{ codeRest(value()) }}</span>
    </span>
  `,
})
export class CodeInput {
  protected readonly i18n = inject(I18nService);
  readonly value = model('');
  readonly digitsOnly = input(false);
  readonly login = input(false);

  private readonly field = viewChild.required<ElementRef<HTMLInputElement>>('field');

  protected readonly digitPattern = '\\d(–\\d){5}';
  protected readonly isLongCode = isLongCode;
  protected readonly codeRest = codeRest;

  constructor() {
    // Sonradan eklenen alanda autofocus özniteliği çalışmaz; giriş ekranında kod alanı doğrudan odaklanır.
    afterNextRender(() => {
      if (this.login()) this.field().nativeElement.focus();
    });
  }

  // Biçimli değer önceki değerle aynıysa (ör. ayraç silindi) sinyal değişmez ve [value] alanı güncellemez; bu yüzden alan da doğrudan yazılır.
  protected write(field: HTMLInputElement) {
    const code = formatCode(field.value, this.digitsOnly());
    field.value = code;
    this.value.set(code);
  }
}
