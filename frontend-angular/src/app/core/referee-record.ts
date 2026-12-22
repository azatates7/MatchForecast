import { Component, computed, effect, inject, input, signal, untracked } from '@angular/core';
import { I18nService } from '../core/i18n/i18n.service';
import { getRefereeRecord } from '../core/api';
import {
  FORM_LABEL, REFEREE_CATEGORY_KEYS, STRICTNESS_CLASS, STRICTNESS_LABEL, hasHomeSplit, refereeGlance, refereeRecordRows, refereeRecordSummary, strictnessFromRecord,
  type RefereeSplit,
} from '../core/absences';
import type { RefereeRecord as Record } from '../core/types';

/*
 * Hakemin bu sezon bu ligdeki maçları, iki takımın gücüne göre (tümü, büyük maç, güçlü – orta, güçlü – zayıf, orta – orta, orta – zayıf, zayıf – zayıf): sonuçlar, maç başı sarı kart ve penaltı ile dağılımı.
 * Sonuç ve dağılım iki görünümde: ev sahibi – deplasman (varsayılan) ya da güçlü taraf – rakip; eski önbellek kaydında ev sahibi verisi yoksa güçlü taraf görünümü açılır ve seçici gizlenir.
 * Bu maçın türü vurgulanır.
 * Veri API-Football'dan (GET /api/matches/{id}/referee-record); hakem yoksa ya da istek başarısızsa tablo gösterilmez.
 * summary: web aramasından istatistik ve tarz gelmediyse tablonun üstünde bu verilerden kısa yorum (refereeRecordSummary) ve kartçılık etiketi (strictnessFromRecord) gösterilir.
 * Telefonda tablonun yerine 3 kutuluk özet (refereeGlance) görünür; tablo "Maç türlerine göre tablo" ile açılır. Genişte tablo hep açıktır.
 * Tablonun açıklaması uzun olduğundan "Tablo nasıl okunur ?" altında katlanır.
 * React karşılığı: frontend/src/components/RefereeRecord.tsx
 */
@Component({
  selector: 'app-referee-record',
  template: `
    @if (rows(); as rows) {
      <div class="referee-record">
        @if (summaryLines().length > 0 || strictness()) {
          <div class="referee-summary">
            @if (strictness(); as s) {
              <span [class]="'absence-tag ' + strictnessClass[s]" [title]="i18n.t('referee.strictnessHint')">{{ i18n.t(strictnessLabel[s]) }}</span>
            }
            @for (l of summaryLines(); track l) {
              <p>{{ l }}</p>
            }
          </div>
        }
        @let g = glance();
        @if (g && (g.current || g.season || g.home)) {
          <div class="referee-glance">
            @if (g.current; as c) {
              <div class="is-current">
                <span>{{ i18n.t('refereeGlance.current') }}</span>
                <strong>{{ num(c.yellow) }}</strong>
                <small>{{ i18n.t('refereeGlance.yellow') }} · {{ i18n.t('refereeGlance.matches', { n: c.matches }) }}</small>
              </div>
            }
            @if (g.season; as s) {
              <div>
                <span>{{ i18n.t('refereeGlance.season') }}</span>
                <strong>{{ num(s.yellow) }}</strong>
                <small>{{ i18n.t('refereeGlance.yellow') }} · {{ i18n.t('refereeGlance.matches', { n: s.matches }) }}</small>
              </div>
            }
            @if (g.home; as h) {
              <div>
                <span>{{ i18n.t('refereeGlance.home') }}</span>
                <strong class="referee-wdl">
                  <span class="is-W">{{ h.w }}{{ i18n.t(formLabel.W) }}</span>
                  <span class="is-D">{{ h.d }}{{ i18n.t(formLabel.D) }}</span>
                  <span class="is-L">{{ h.l }}{{ i18n.t(formLabel.L) }}</span>
                </strong>
                <small>{{ i18n.t('refereeGlance.matches', { n: h.w + h.d + h.l }) }}</small>
              </div>
            }
          </div>
        }
        <button type="button" class="link-btn referee-record-toggle" [attr.aria-expanded]="tableOpen()" (click)="tableOpen.set(!tableOpen())">
          {{ tableOpen() ? i18n.t('refereeGlance.hideAll') : i18n.t('refereeGlance.showAll') }}
        </button>
        <div class="referee-record-body" [class.is-open]="tableOpen()">
          <div class="referee-record-bar">
            <p class="referee-record-title">{{ i18n.t('refereeRecord.title', { league: i18n.leagueName(record()!.league), n: rows[0].matches }) }}</p>
            @if (homeSplit()) {
              <div class="segmented" role="group" [attr.aria-label]="i18n.t('refereeRecord.splitAria')">
                <button type="button" [attr.aria-pressed]="view() === 'home'" (click)="split.set('home')">{{ i18n.t('refereeRecord.split.home') }}</button>
                <button type="button" [attr.aria-pressed]="view() === 'stronger'" (click)="split.set('stronger')">{{ i18n.t('refereeRecord.split.stronger') }}</button>
              </div>
            }
          </div>
          <div class="referee-record-scroll">
            <table class="standings-table referee-record-table">
              <thead>
                <tr>
                  <th class="standings-team">{{ i18n.t('refereeRecord.col.category') }}</th>
                  <th>{{ i18n.t('refereeRecord.col.matches') }}</th>
                  <th>
                    <abbr [title]="i18n.t(view() === 'home' ? 'refereeRecord.col.resultsHomeHint' : 'refereeRecord.col.resultsHint')">
                      {{ i18n.t(view() === 'home' ? 'refereeRecord.col.resultsHome' : 'refereeRecord.col.results') }}
                    </abbr>
                  </th>
                  <th>{{ i18n.t('refereeRecord.col.yellow') }}</th>
                  <th>{{ i18n.t('refereeRecord.col.penalties') }}</th>
                </tr>
              </thead>
              <tbody>
                @for (r of rows; track r.category) {
                  <tr [class.is-match]="r.current">
                    <td class="standings-team">
                      {{ i18n.t(categoryKeys[r.category]) }}
                      @if (r.current) { <span class="referee-record-tag">{{ i18n.t('refereeRecord.thisMatch') }}</span> }
                    </td>
                    <td>{{ r.matches }}</td>
                    <td>{{ r.results }}</td>
                    <td>{{ r.yellow }}@if (r.yellowSplit) { <small class="referee-record-split">{{ r.yellowSplit }}</small> }</td>
                    <td>{{ r.penalties }}@if (r.penaltySplit) { <small class="referee-record-split">{{ r.penaltySplit }}</small> }</td>
                  </tr>
                }
              </tbody>
            </table>
          </div>
          <details class="referee-record-help">
            <summary>{{ i18n.t('refereeRecord.hintToggle') }}</summary>
            <p class="referee-matches">{{ i18n.t('refereeRecord.hint') }}</p>
          </details>
        </div>
      </div>
    }
  `,
})
export class RefereeRecordView {
  protected readonly i18n = inject(I18nService);
  readonly matchId = input.required<number>();
  /**
   * Web aramasından hakem istatistiği ve tarzı gelmediyse true: tablonun üstünde kısa yorum ve kartçılık etiketi gösterilir.
   */
  readonly summary = input(false);
  protected readonly strictnessClass = STRICTNESS_CLASS;
  protected readonly strictnessLabel = STRICTNESS_LABEL;
  protected readonly categoryKeys = REFEREE_CATEGORY_KEYS;
  protected readonly formLabel = FORM_LABEL;
  protected readonly record = signal<Record | null>(null);
  // Seçilen görünüm (ev sahibi – deplasman varsayılan) ve telefonda tablonun açık olup olmadığı.
  protected readonly split = signal<RefereeSplit>('home');
  protected readonly tableOpen = signal(false);
  protected readonly homeSplit = computed(() => {
    const r = this.record();

    return !!r && hasHomeSplit(r);
  });
  // Ev sahibi verisi olmayan (eski önbellek) kayıtta güçlü taraf görünümü.
  protected readonly view = computed<RefereeSplit>(() => (this.homeSplit() ? this.split() : 'stronger'));
  protected readonly rows = computed(() => {
    const r = this.record();

    return r ? refereeRecordRows(r, n => this.num(n), this.view()) : null;
  });
  protected readonly glance = computed(() => {
    const r = this.record();

    return r ? refereeGlance(r) : null;
  });
  protected readonly summaryLines = computed(() => {
    const r = this.record();

    return r && this.summary() ? refereeRecordSummary(r, (k, p) => this.i18n.t(k, p), n => this.num(n)) : [];
  });
  protected readonly strictness = computed(() => {
    const r = this.record();

    return r && this.summary() ? strictnessFromRecord(r) : null;
  });

  constructor() {
    effect(onCleanup => {
      const id = this.matchId();
      untracked(() => {
        this.record.set(null);
        this.tableOpen.set(false);
      });
      let cancelled = false;
      getRefereeRecord(id).then(r => { if (!cancelled) this.record.set(r ?? null); }).catch(() => { /* tablo gizli kalır */ });
      onCleanup(() => { cancelled = true; });
    });
  }

  protected num(n: number): string {
    return n.toLocaleString(this.i18n.locale(), { maximumFractionDigits: 2 });
  }
}