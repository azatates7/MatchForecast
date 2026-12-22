import { Component, ElementRef, effect, inject, input, output, signal } from '@angular/core';
import { I18nService } from '../core/i18n/i18n.service';
import { getNotificationSettings, getPendingFavorites, saveNotificationSettings } from '../core/api';
import type { NotificationSettings, NotifyStatus, PendingFavorite } from '../core/types';
import { kickoffDay } from '../core/absences';

/*
 * Üst bardaki zil: favori maç bildirim tercihleri ve bildirimi bekleyen favoriler.
 * - Rozet: en az bir bildirimi bekleyen maç sayısı (yoksa gizli). Girişte ve favoriler değişince yeniden okunur.
 * - Tercihler (kadrolar açıklanınca / maç başlayınca): hesaba bağlı; her değişiklik hemen kaydedilir, başarısızsa geri alınır.
 * - Bekleyen liste: saat, takımlar, kadro / başlama durumu (gönderildi / bekliyor / kapalı). Satır maçı açar, × favoriden çıkarır.
 *   Panel her açılışta listeyi yeniden okur. Dışına tıklayınca veya Esc ile kapanır. Misafirde görünmez.
 * React karşılığı: frontend/src/components/NotifySettings.tsx
 */
type Status = 'idle' | 'saved' | 'failed';

@Component({
  selector: 'app-notify-settings',
  host: { class: 'notify', '(document:mousedown)': 'onDocumentClick($event)', '(document:keydown.escape)': 'open.set(false)' },
  template: `
    @let count = pending()?.length ?? 0;
    <button type="button" class="cache-btn notify-btn" [attr.aria-expanded]="open()" aria-haspopup="dialog"
      [title]="count > 0 ? i18n.t('notify.open') + ' · ' + i18n.t('notify.badge', { n: count }) : i18n.t('notify.open')"
      [attr.aria-label]="count > 0 ? i18n.t('notify.open') + ' · ' + i18n.t('notify.badge', { n: count }) : i18n.t('notify.open')"
      (click)="toggle()">
      <svg viewBox="0 0 24 24" aria-hidden="true" fill="none" stroke="currentColor" stroke-width="1.8" stroke-linecap="round" stroke-linejoin="round">
        <path d="M6 16V11a6 6 0 1 1 12 0v5l1.5 2h-15z" /><path d="M10 20.5a2 2 0 0 0 4 0" />
      </svg>
      @if (count > 0) {
        <span class="notify-badge" aria-hidden="true">{{ count }}</span>
      }
    </button>
    @if (open()) {
      @let s = settings();
      <div class="notify-panel" role="dialog" [attr.aria-label]="i18n.t('notify.title')">
        <h2>{{ i18n.t('notify.title') }}</h2>
        <p>{{ i18n.t('notify.intro') }}</p>
        <label>
          <input type="checkbox" [checked]="s?.lineups ?? true" [disabled]="!s" (change)="change('lineups', $any($event.target).checked)" />
          {{ i18n.t('notify.lineups') }}
        </label>
        <label>
          <input type="checkbox" [checked]="s?.kickoff ?? true" [disabled]="!s" (change)="change('kickoff', $any($event.target).checked)" />
          {{ i18n.t('notify.kickoff') }}
        </label>
        <p class="notify-status" [class.is-error]="status() === 'failed'" role="status">
          {{ status() === 'saved' ? i18n.t('notify.saved') : status() === 'failed' ? i18n.t('notify.failed') : '' }}
        </p>

        <section class="notify-pending">
          <div class="notify-pending-head">
            <h3>{{ i18n.t('notify.pendingTitle') }}</h3>
            @if (count > 0) {
              <span>{{ i18n.t('notify.pendingCount', { n: count }) }}</span>
            }
          </div>
          @if (pending() && count === 0) {
            <p class="notify-empty">{{ i18n.t('notify.empty') }}</p>
          }
          @if (count > 0) {
            <ul class="notify-list">
              @for (f of pending(); track f.fixtureId) {
                <li class="notify-item">
                  <span class="notify-time">{{ time(f.kickoff) }}</span>
                  <button type="button" class="notify-match" [title]="i18n.t('notify.openMatch')" (click)="openMatch(f.fixtureId)">
                    <span class="notify-teams">{{ f.homeTeam }} – {{ f.awayTeam }}</span>
                    <span class="notify-tags">
                      <span [class]="'notify-tag is-' + f.lineupsStatus" [title]="tagTitle('notify.lineupsShort', f.lineupsStatus)">{{ i18n.t('notify.lineupsShort') }}</span>
                      <span [class]="'notify-tag is-' + f.kickoffStatus" [title]="tagTitle('notify.kickoffShort', f.kickoffStatus)">{{ i18n.t('notify.kickoffShort') }}</span>
                    </span>
                  </button>
                  <button type="button" class="notify-remove" [title]="i18n.t('notify.remove')" [attr.aria-label]="i18n.t('notify.remove')"
                    (click)="remove(f.fixtureId)">✕</button>
                </li>
              }
            </ul>
          }
        </section>
        <p>{{ i18n.t('notify.deviceNote') }}</p>
      </div>
    }
  `,
})
export class NotifySettings {
  protected readonly i18n = inject(I18nService);
  private readonly host = inject<ElementRef<HTMLElement>>(ElementRef);

  /** Favori maçlar: değişince rozet yeniden okunur. */
  readonly favoriteIds = input<ReadonlySet<number>>(new Set());
  readonly openMatchId = output<number>();
  readonly removeFavorite = output<number>();

  protected readonly open = signal(false);
  protected readonly settings = signal<NotificationSettings | null>(null);
  protected readonly pending = signal<PendingFavorite[] | null>(null);
  protected readonly status = signal<Status>('idle');

  constructor() {
    // Rozet ve liste: girişte, favoriler değişince ve panel her açıldığında.
    effect(onCleanup => {
      this.favoriteIds();
      this.open();
      let cancelled = false;
      getPendingFavorites().then(list => { if (!cancelled) this.pending.set(list); }).catch(() => undefined);
      onCleanup(() => { cancelled = true; });
    });
  }

  // Tercihler ilk açılışta okunur; sonra bellekteki değer kullanılır.
  protected toggle() {
    this.open.update(v => !v);
    this.status.set('idle');
    if (this.open() && !this.settings())
      getNotificationSettings().then(s => this.settings.set(s)).catch(() => this.status.set('failed'));
  }

  protected onDocumentClick(e: MouseEvent) {
    if (this.open() && !this.host.nativeElement.contains(e.target as Node))
      this.open.set(false);
  }

  protected change(key: keyof NotificationSettings, value: boolean) {
    const previous = this.settings();
    if (!previous)
      return;

    const next = { ...previous, [key]: value };
    this.settings.set(next);
    saveNotificationSettings(next)
      .then(saved => {
        this.settings.set(saved);
        this.status.set('saved');

        return getPendingFavorites().then(list => this.pending.set(list)); // Kapatılan tür listede "kapalı" görünsün
      })
      .catch(() => { this.settings.set(previous); this.status.set('failed'); });
  }

  // Bugün: yalnızca saat; değilse "Yarın 19:00" / "10 Ara 19:00".
  protected time(iso: string): string {
    const locale = this.i18n.locale();
    const clock = new Date(iso).toLocaleTimeString(locale, { hour: '2-digit', minute: '2-digit' });
    const day = kickoffDay(iso, Date.now(), locale);

    return 'key' in day && day.key === 'fixture.today' ? clock : `${'key' in day ? this.i18n.t(day.key) : day.text} ${clock}`;
  }

  protected tagTitle(label: 'notify.lineupsShort' | 'notify.kickoffShort', s: NotifyStatus): string {
    return `${this.i18n.t(label)}: ${this.i18n.t(`notify.status.${s}`)}`;
  }

  protected openMatch(id: number) {
    this.open.set(false);
    this.openMatchId.emit(id);
  }

  protected remove(id: number) {
    this.pending.update(list => list?.filter(x => x.fixtureId !== id) ?? null);
    this.removeFavorite.emit(id);
  }
}