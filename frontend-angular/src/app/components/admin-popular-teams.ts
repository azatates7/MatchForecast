import { Component, inject, signal, type OnInit } from '@angular/core';
import { I18nService } from '../core/i18n/i18n.service';
import { addPopularTeam, getPopularTeams, removePopularTeam } from '../core/api';
import type { PopularTeam } from '../core/types';
import { idle, runAction, type ActionState } from './admin-action';

/*
 * Zamanlanmış işler => Popüler takımlar (popular_teams). Bu takımların maçları gece analizine her zaman alınır.
 * Takım API-Football numarası + adla eklenir; numara admin maç listesinde takım adının yanında görünür (#541).
 * × ile listeden çıkarılır. Asıl yetki kontrolü API'dedir (jobs.manage).
 * React karşılığı: frontend/src/components/admin/PopularTeamsSection.tsx
 */
@Component({
  selector: 'app-popular-teams',
  templateUrl: './admin-popular-teams.html',
})
export class PopularTeamsSection implements OnInit {
  protected readonly i18n = inject(I18nService);

  protected readonly teams = signal<PopularTeam[] | null>(null);
  protected readonly loadError = signal<string | undefined>(undefined);
  protected readonly teamId = signal('');
  protected readonly name = signal('');
  protected readonly action = signal<ActionState>(idle());

  ngOnInit() {
    this.reload();
  }

  private async reload() {
    try {
      this.teams.set(await getPopularTeams());
      this.loadError.set(undefined);
    } catch (e) {
      this.loadError.set((e as Error).message);
    }
  }

  protected add(event: Event) {
    event.preventDefault();
    const id = Number(this.teamId());
    const name = this.name().trim();
    runAction(this.action, async () => {
      if (!Number.isInteger(id) || id <= 0 || !name)
        throw new Error(this.i18n.t('jobs.teamInvalid'));

      await addPopularTeam(id, name);
      this.teamId.set('');
      this.name.set('');
      await this.reload();
    }, this.i18n.t('jobs.teamAdded', { name }));
  }

  protected remove(team: PopularTeam) {
    runAction(this.action, async () => {
      await removePopularTeam(team.teamId);
      await this.reload();
    }, this.i18n.t('jobs.teamRemoved', { name: team.name }));
  }
}