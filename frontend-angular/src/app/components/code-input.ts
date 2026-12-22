import { Component, afterNextRender, computed, inject, input, model, signal, viewChild, type ElementRef } from '@angular/core';
import { I18nService } from '../core/i18n/i18n.service';
import { codeCaretStep, codeComplete, codeRest, editCode, isLongCode } from '../core/home';

/*
 * Doğrulama kodu alanı: boş haneler ve tireler baştan görünür (" – – – – – "), karakterler geldikçe yerlerine oturur ("2– – – – – ").
 * Tek bir gerçek input'tur: yapıştırma, SMS / authenticator otomatik doldurma, Enter ve ekran okuyucu olağan çalışır; tireler üstteki maskededir (aria-hidden).
 * İmleç yazılan hanenin değil sıradaki boş hanenin başındadır (editCode). Kod dolunca gizlenir, sola çekilince yine görünür.
 * digitsOnly: yalnızca 6 haneli kod; değilse 8 karakterlik kurtarma kodu da yazılabilir. React karşılığı: CodeInput.tsx
 */
@Component({
  selector: 'app-code-input',
  host: { style: 'display: contents', '(document:selectionchange)': 'track()' },
  template: `
    <span class="code-box" [class.is-long]="isLongCode(value())" [class.is-complete]="complete()">
      <input #field type="text" class="code-input" [class.search]="!login()" autocomplete="one-time-code" [attr.inputmode]="digitsOnly() ? 'numeric' : null"
        [attr.pattern]="digitsOnly() ? digitPattern : null" autocapitalize="characters" spellcheck="false"
        [required]="login()" [attr.aria-label]="i18n.t('auth.code')" [value]="value()" (input)="write($event)" (keydown)="step($event)" />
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
  private readonly atEnd = signal(true);
  protected readonly complete = computed(() => codeComplete(this.value()) && this.atEnd());

  constructor() {
    // Sonradan eklenen alanda autofocus özniteliği çalışmaz; giriş ekranında kod alanı doğrudan odaklanır.
    afterNextRender(() => {
      if (this.login())
        this.field().nativeElement.focus();
    });
  }

  // Biçimli değer önceki değerle aynıysa sinyal değişmez ve [value] alanı güncellemez; bu yüzden alan da doğrudan yazılır.
  protected write(event: Event) {
    const field = event.target as HTMLInputElement;
    const next = editCode(field.value, field.selectionStart ?? field.value.length, this.value(), this.digitsOnly(),
      (event as InputEvent).inputType === 'deleteContentForward');
    field.value = next.code;
    field.setSelectionRange(next.caret, next.caret);
    this.atEnd.set(next.caret === next.code.length);
    this.value.set(next.code);
  }

  protected step(event: KeyboardEvent) {
    const field = event.target as HTMLInputElement;
    if ((event.key !== 'ArrowLeft' && event.key !== 'ArrowRight') || event.shiftKey || event.ctrlKey || event.metaKey || event.altKey
      || field.selectionStart !== field.selectionEnd) return;

    event.preventDefault();
    const caret = codeCaretStep(field.selectionStart ?? 0, field.value.length, event.key === 'ArrowLeft' ? -1 : 1);
    field.setSelectionRange(caret, caret);
    this.track();
  }

  protected track() {
    const field = this.field().nativeElement;
    if (document.activeElement === field)
      this.atEnd.set(field.selectionStart === field.value.length);
  }
}
