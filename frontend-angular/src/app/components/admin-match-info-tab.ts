import { Component, inject, signal, type OnInit } from '@angular/core';
import { I18nService } from '../core/i18n/i18n.service';
import { getMatchInfo, getMatchInfos, removeMatchInfo, saveMatchInfo } from '../core/api';
import { parseFixtureId } from '../core/admin-view';
import type { MatchInfo } from '../core/types';
import { idle, runAction, type ActionState } from './admin-action';

/*
 * Yönetim => Maç bilgileri (matches.manage). Maç numarası ya da bağlantısıyla maç getirilir; yayıncı kanalı elle düzeltilir.
 * Kayıt hemen geçerlidir (tahmin yeniden üretilmez). Boş kaydetmek ya da "Kaldır" düzeltmeyi siler; araştırmanın bulduğu geri gelir. Altta düzeltilen maçların listesi; "Düzenle" maçı forma yükler. Yeni düzeltme alanları formdaki ızgaraya (match-info-fields) satır olarak eklenir. Asıl yetki kontrolü API'dedir.
 * React karşılığı: frontend/src/components/admin/MatchInfoTab.tsx
 */
@Component({
  selector: 'app-match-info-tab',
  templateUrl: './admin-match-info-tab.html',
})
export class MatchInfoTab implements OnInit {
  protected readonly i18n = inject(I18nService);

  protected readonly list = signal<MatchInfo[] | null>(null);
  protected readonly loadError = signal<string | undefined>(undefined);
  protected readonly query = signal('');
  protected readonly current = signal<MatchInfo | null>(null);
  protected readonly broadcast = signal('');
  protected readonly action = signal<ActionState>(idle());

  ngOnInit() {
    void this.reload();
  }

  protected time(iso: string | null) {
    return iso
      ? new Date(iso).toLocaleString(this.i18n.locale(), { day: '2-digit', month: '2-digit', year: 'numeric', hour: '2-digit', minute: '2-digit' })
      : '—';
  }

  protected subtitle(info: MatchInfo) {
    return [info.league && this.i18n.leagueName(info.league), this.time(info.kickoff)].filter(Boolean).join(' · ');
  }

  private async reload() {
    try {
      this.list.set(await getMatchInfos());
      this.loadError.set(undefined);
    } catch (e) {
      this.loadError.set((e as Error).message);
    }
  }

  private show(info: MatchInfo) {
    this.current.set(info);
    this.broadcast.set(info.broadcast ?? '');
  }

  protected load(fixtureId: number) {
    void runAction(this.action, async () => {
      this.show(await getMatchInfo(fixtureId));
      this.query.set(String(fixtureId));
    });
  }

  protected find(event: Event) {
    event.preventDefault();
    const id = parseFixtureId(this.query());
    if (id === null) {
      void runAction(this.action, async () => { throw new Error(this.i18n.t('matchInfo.invalidId')); });

      return;
    }

    this.load(id);
  }

  protected save(event: Event) {
    event.preventDefault();
    const current = this.current();
    if (!current)
      return;

    const cleared = this.broadcast().trim() === '';
    void runAction(this.action, async () => {
      this.show(await saveMatchInfo(current.fixtureId, this.broadcast()));
      await this.reload();
    }, this.i18n.t(cleared ? 'matchInfo.removed' : 'matchInfo.saved', { match: current.matchLabel }));
  }

  protected remove(info: MatchInfo) {
    void runAction(this.action, async () => {
      await removeMatchInfo(info.fixtureId);
      const current = this.current();
      if (current?.fixtureId === info.fixtureId)
        this.show({ ...current, broadcast: null, updatedAt: null, updatedBy: null });

      await this.reload();
    }, this.i18n.t('matchInfo.removed', { match: info.matchLabel }));
  }
}