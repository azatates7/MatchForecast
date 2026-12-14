import { Component, computed, effect, inject, input, signal, untracked } from '@angular/core';
import { I18nService } from './i18n/i18n.service';
import { getMatchSettlement } from './api';
import { pickState, ringDash, settledOutcomeRows } from './home';
import { isFinished } from './match-status';
import type { MatchSettlement, MatchSummary, SettledPick } from './types';

/*
 * Bitmiş maçta "Tahmin nasıl sonuçlandı ?": kayıtlı tahminin seçenekleri tek tek tuttu / tutmadı (isabet raporuyla aynı
 * kural), halkada tutan / değerlendirilen. Tahmin maç başladıktan sonra yenilenmişse not düşülür. Tahmini olmayan maçta,
 * skor henüz yokken ya da istek başarısızsa bölüm görünmez. Yükleme yalnızca maç ya da "bitmiş" değişince yeniden başlar.
 * React karşılığı: frontend/src/components/ForecastSettlement.tsx
 */
@Component({
  selector: 'app-forecast-settlement',
  templateUrl: './forecast-settlement.html',
})
export class ForecastSettlement {
  protected readonly i18n = inject(I18nService);
  readonly match = input.required<MatchSummary>();

  protected readonly ringR = 26;
  private readonly data = signal<MatchSettlement | null>(null);
  private readonly state = computed(
    () => ({ id: this.match().id, finished: isFinished(this.match()) }),
    { equal: (a, b) => a.id === b.id && a.finished === b.finished },
  );
  protected readonly s = computed(() => {
    const d = this.data();
    return d && this.state().finished && d.picks.length > 0 ? d : null;
  });
  protected readonly hasPending = computed(() => this.s()?.picks.some(p => p.hit == null) ?? false);

  protected readonly pickState = pickState;

  constructor() {
    effect(onCleanup => {
      const { id, finished } = this.state();
      untracked(() => this.data.set(null));
      if (!finished) return;
      let cancelled = false;
      getMatchSettlement(id).then(r => { if (!cancelled) this.data.set(r ?? null); }).catch(() => { /* bölüm gizli kalır */ });
      onCleanup(() => { cancelled = true; });
    });
  }

  protected dash(s: MatchSettlement): string {
    return ringDash(s.hits, s.settled, this.ringR);
  }

  protected time(iso: string): string {
    return new Date(iso).toLocaleTimeString(this.i18n.locale(), { hour: '2-digit', minute: '2-digit' });
  }

  protected halfTime(s: MatchSettlement): string | null {
    return s.halfTimeHomeGoals != null && s.halfTimeAwayGoals != null ? `${s.halfTimeHomeGoals}-${s.halfTimeAwayGoals}` : null;
  }

  protected num(v: number): string {
    return v.toLocaleString(this.i18n.locale(), { minimumFractionDigits: 2, maximumFractionDigits: 2 });
  }

  protected outcomes(s: MatchSettlement) {
    return settledOutcomeRows(s, this.match().homeTeam, this.match().awayTeam, this.i18n.t('outcome.draw'));
  }

  protected stateLabel(p: Pick<SettledPick, 'hit'>): string {
    const state = pickState(p);
    return this.i18n.t(state === 'hit' ? 'settlement.hit' : state === 'miss' ? 'settlement.miss' : 'settlement.pending');
  }

  protected badge(p: Pick<SettledPick, 'hit'>): string {
    const state = pickState(p);
    return `${state === 'hit' ? '✓' : state === 'miss' ? '✕' : '…'}`;
  }
}