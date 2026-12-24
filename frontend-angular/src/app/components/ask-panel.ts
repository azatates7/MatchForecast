import { Component, computed, effect, inject, input, model, signal, viewChild, type ElementRef } from '@angular/core';
import { I18nService } from '../core/i18n/i18n.service';
import { askAi } from '../core/api';
import { isPlainClick, matchPath, navigate } from '../core/match-route';
import type { AskSource, MatchSummary } from '../core/types';

interface Message { from: 'user' | 'ai'; text: string; sources?: AskSource[]; error?: boolean }

/*
 * "Bana Sor": üst bardaki düğme ("Canlı"nın solunda; telefonda alt menüdeki sekme) ve sağ altta açılan sohbet penceresi.
 * - Cevaplar kayıtlı analizlerden gelir (backend AskService); altında dayandığı maçlar bağlantı olarak yazılır.
 * - matchId: ekranda açık maç ("Bu maç ne olur ?"). Açık maç yoksa son cevabın maçı gönderilir; "peki kim eksik ?" gibi devam soruları onu kasteder.
 * - match: açık maçın adı üstte yalnızca okunur ("Sporting CP – Estoril"). Soruda başka bir takım yazılırsa backend o takımın maçına bakar.
 * - Konuşma yalnızca bu sayfada tutulur; pencere kapanınca silinmez. "Yeni sohbet" ile, başka bir maç açılınca ya da sayfa yenilenince silinir. Esc ile kapanır.
 * React karşılığı: frontend/src/components/AskPanel.tsx
 */
@Component({
  selector: 'app-ask-panel',
  host: { style: 'display: contents' },
  template: `
    <button type="button" #chip class="top-chip ask-chip" [class.is-active]="open()" [attr.aria-expanded]="open()" aria-controls="ask-panel"
      (click)="open() ? close() : open.set(true)">
      <svg viewBox="0 0 24 24" aria-hidden="true" fill="none" stroke="currentColor" stroke-width="1.8" stroke-linecap="round" stroke-linejoin="round">
        <path d="M20 11.5a7.5 7.5 0 0 1-11 6.6L4 19.5l1.4-4.6A7.5 7.5 0 1 1 20 11.5Z" />
      </svg>
      {{ i18n.t('ask.open') }}
    </button>
    @if (open()) {
      <section id="ask-panel" class="ask-panel" role="dialog" aria-labelledby="ask-title" (keydown.escape)="close()">
        <header class="ask-head">
          <h2 id="ask-title">{{ i18n.t('ask.title') }}</h2>
          @if (messages().length > 0) {
            <button type="button" class="cache-btn ask-new" (click)="startNew()">+ {{ i18n.t('ask.new') }}</button>
          }
          <button type="button" class="cache-btn" (click)="close()" [attr.aria-label]="i18n.t('ask.close')">✕</button>
        </header>
        @if (matchName(); as name) {
          <div class="ask-match">
            <strong>{{ name }}</strong>
            <p>{{ i18n.t('ask.about') }}</p>
          </div>
        }
        <div class="ask-log" #log role="log" aria-live="polite" [attr.aria-busy]="busy()">
          @if (messages().length === 0) {
            @if (!matchName()) {
              <p class="ask-intro">{{ i18n.t('ask.intro') }}</p>
            }
            <div class="ask-suggest">
              @for (s of suggestions(); track s) {
                <button type="button" (click)="ask(s)">{{ s }}</button>
              }
            </div>
          }
          @for (m of messages(); track $index) {
            <div class="ask-msg" [class.is-user]="m.from === 'user'" [class.is-ai]="m.from === 'ai'" [class.is-error]="m.error">
              <p>{{ m.text }}</p>
              @if (m.sources?.length) {
                <ul class="ask-sources" [attr.aria-label]="i18n.t('ask.sources')">
                  @for (s of m.sources; track s.fixtureId) {
                    <li><a [href]="matchPath(s.fixtureId)" (click)="openMatch($event, s.fixtureId)">{{ s.match }}</a> · {{ sourceLabel(s) }}</li>
                  }
                </ul>
              }
            </div>
          }
          @if (busy()) {
            <p class="ask-intro pulse">{{ i18n.t('ask.thinking') }}</p>
          }
        </div>
        <form class="ask-form" (submit)="submit($event)">
          <input #field type="text" maxlength="300" autocomplete="off" [placeholder]="i18n.t('ask.placeholder')" [attr.aria-label]="i18n.t('ask.placeholder')"
            [value]="question()" (input)="question.set($any($event.target).value)" />
          <button type="submit" class="ask-send" [disabled]="busy() || question().trim().length < 2">{{ i18n.t('ask.send') }}</button>
        </form>
        <p class="ask-note">{{ i18n.t('ask.note') }}</p>
      </section>
    }
  `,
})
export class AskPanel {
  protected readonly i18n = inject(I18nService);
  readonly matchId = input<number | null>(null);
  /** Açık maçın bilgisi; henüz yüklenmediyse ya da maç açık değilse null */
  readonly match = input<MatchSummary | null>(null);

  /** App ile ortak: telefonda alt menüdeki sekme de açar */
  readonly open = model(false);
  protected readonly question = signal('');
  protected readonly messages = signal<Message[]>([]);
  protected readonly busy = signal(false);
  protected readonly matchPath = matchPath;

  // Kaynak maça düz tık: sayfa yenilenmeden açılır, sohbet penceresi kalır.
  protected openMatch(event: MouseEvent, id: number) {
    if (isPlainClick(event))
      navigate(matchPath(id));
  }

  // Yeni sohbet açılınca artar: önceki sohbetin geç gelen cevabı yeni sohbete yazılmaz.
  private chat = 0;
  // Sohbetin ait olduğu maç: en son açılan. Maç kapatılıp aynısı yeniden açılırsa sohbet kalır.
  private chatMatch: number | null = null;

  protected readonly matchName = computed(() => {
    const m = this.match();

    return m && m.id === this.matchId() ? `${m.homeTeam} – ${m.awayTeam}` : null;
  });

  private readonly chip = viewChild.required<ElementRef<HTMLButtonElement>>('chip');
  private readonly field = viewChild<ElementRef<HTMLInputElement>>('field');
  private readonly log = viewChild<ElementRef<HTMLElement>>('log');

  protected readonly suggestions = computed(() => this.matchId() === null
    ? [this.i18n.t('ask.suggest.today'), this.i18n.t('ask.suggest.best')]
    : [this.i18n.t('ask.suggest.match'), this.i18n.t('ask.suggest.missing')]);

  constructor() {
    effect(() => {
      const matchId = this.matchId();
      if (matchId === null || matchId === this.chatMatch)
        return;

      this.chatMatch = matchId;
      this.reset();
    });
    // Pencere açılınca yazı alanına odaklanılır.
    effect(() => this.field()?.nativeElement.focus());
    // Yeni mesajda en alta kaydırılır (mesaj çizildikten sonra).
    effect(() => {
      this.messages();
      this.busy();
      const element = this.log()?.nativeElement;
      if (element)
        requestAnimationFrame(() => element.scrollTo({ top: element.scrollHeight }));
    });
  }

  protected sourceLabel(source: AskSource): string {
    return this.i18n.t(`ask.source.${source.kind}`);
  }

  protected close() {
    this.open.set(false);
    // Üst bardaki düğme telefonda gizlidir; odak alt menüdeki sekmeye döner.
    requestAnimationFrame(() => {
      const chip = this.chip().nativeElement;
      (chip.offsetParent ? chip : document.getElementById('tab-ask'))?.focus();
    });
  }

  private reset() {
    this.chat += 1;
    this.messages.set([]);
    this.question.set('');
    this.busy.set(false);
  }

  protected startNew() {
    this.reset();
    this.field()?.nativeElement.focus();
  }

  protected submit(event: Event) {
    event.preventDefault();
    void this.ask(this.question());
  }

  protected async ask(text: string) {
    const trimmed = text.trim();
    if (trimmed.length < 2 || this.busy())
      return;

    const id = this.chat;
    const last = [...this.messages()].reverse().find((m) => m.sources?.length)?.sources?.[0].fixtureId ?? null;
    this.messages.update((list) => [...list, { from: 'user', text: trimmed }]);
    this.question.set('');
    this.busy.set(true);
    try {
      const { answer, sources } = await askAi(trimmed, this.matchId() ?? last);
      if (id === this.chat)
        this.messages.update((list) => [...list, { from: 'ai', text: answer, sources }]);
    } catch (e) {
      if (id === this.chat)
        this.messages.update((list) => [...list, { from: 'ai', text: (e as Error).message || this.i18n.t('ask.failed'), error: true }]);
    } finally {
      if (id === this.chat)
        this.busy.set(false);
    }
  }
}
