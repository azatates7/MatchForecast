import { Component, computed, effect, inject, input, signal, untracked } from '@angular/core';
import { I18nService } from '../core/i18n/i18n.service';
import { getRefereeRecord } from '../core/api';
import { REFEREE_CATEGORY_KEYS, refereeRecordRows } from '../core/absences';
import type { RefereeRecord as Record } from '../core/types';

/*
 * Hakemin bu sezon bu ligdeki maçları, iki takımın gücüne göre (tümü, büyük maç, güçlü – orta, güçlü – zayıf, orta – orta,
 * orta – zayıf, zayıf – zayıf): üst takımın sonuçları, maç başı sarı kart ve penaltı ile üst / alt takıma dağılımı.
 * Bu maçın türü vurgulanır.
 * Veri API-Football'dan (GET /api/matches/{id}/referee-record); hakem yoksa ya da istek başarısızsa tablo gösterilmez.
 * React karşılığı: frontend/src/components/RefereeRecord.tsx
 */
@Component({
  selector: 'app-referee-record',
  template: `
    @if (rows(); as rows) {
      <div class="referee-record">
        <p class="referee-record-title">{{ i18n.t('refereeRecord.title', { league: record()!.league, n: rows[0].matches }) }}</p>
        <div class="referee-record-scroll">
          <table class="standings-table referee-record-table">
            <thead>
              <tr>
                <th class="standings-team">{{ i18n.t('refereeRecord.col.category') }}</th>
                <th>{{ i18n.t('refereeRecord.col.matches') }}</th>
                <th>{{ i18n.t('refereeRecord.col.results') }}</th>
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
        <p class="referee-matches">{{ i18n.t('refereeRecord.hint') }}</p>
      </div>
    }
  `,
})
export class RefereeRecordView {
  protected readonly i18n = inject(I18nService);
  readonly matchId = input.required<number>();
  protected readonly categoryKeys = REFEREE_CATEGORY_KEYS;
  protected readonly record = signal<Record | null>(null);
  protected readonly rows = computed(() => {
    const r = this.record();
    const locale = this.i18n.locale();

    return r ? refereeRecordRows(r, n => n.toLocaleString(locale, { maximumFractionDigits: 2 })) : null;
  });

  constructor() {
    effect(onCleanup => {
      const id = this.matchId();
      untracked(() => this.record.set(null));
      let cancelled = false;
      getRefereeRecord(id).then(r => { if (!cancelled) this.record.set(r ?? null); }).catch(() => { /* tablo gizli kalır */ });
      onCleanup(() => { cancelled = true; });
    });
  }
}