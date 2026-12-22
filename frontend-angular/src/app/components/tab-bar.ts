import { Component, inject, input, output } from '@angular/core';
import { I18nService } from '../core/i18n/i18n.service';
import { TABS, TAB_ICONS, type Tab } from '../core/home';
import type { MessageKey } from '../core/i18n/messages';

/*
 * Telefonda (≤ 760 px) ekranın altındaki sabit menü; geniş ekranda CSS ile gizlidir.
 * React karşılığı: frontend/src/components/TabBar.tsx
 */
@Component({
  selector: 'app-tab-bar',
  host: { style: 'display: contents' },
  template: `
    <nav class="tab-bar" [attr.aria-label]="i18n.t('tabs.aria')">
      @for (tab of tabs; track tab) {
        <button type="button" [id]="'tab-' + tab" [attr.aria-current]="active() === tab ? 'true' : null" (click)="select.emit(tab)">
          <svg viewBox="0 0 24 24" aria-hidden="true" fill="none" stroke="currentColor" stroke-width="1.8" stroke-linecap="round" stroke-linejoin="round"><path [attr.d]="icons[tab]" /></svg>
          <span>{{ i18n.t(labels[tab]) }}</span>
          @if (tab === 'favorites' && favorites() > 0) {
            <b>{{ favorites() }}</b>
          }
        </button>
      }
    </nav>
  `,
})
export class TabBar {
  protected readonly i18n = inject(I18nService);
  readonly active = input<Tab | null>(null);
  readonly favorites = input(0);
  readonly select = output<Tab>();

  protected readonly tabs = TABS;
  protected readonly icons = TAB_ICONS;
  protected readonly labels: Record<Tab, MessageKey> = {
    home: 'tabs.home',
    matches: 'matches.openList',
    ask: 'ask.open',
    favorites: 'matches.favoritesShort',
    account: 'account.open',
  };
}
