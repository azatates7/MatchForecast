import { Component, input, output } from '@angular/core';

/*
 * Telefonda iki takımdan birini seçen sekmeler (eksik oyuncular, son 5 maç, ilk 11). Genişte CSS gizler; iki takım yan yana görünür.
 * badge: sekmedeki küçük etiket (eksik sayısı, diziliş); yoksa gösterilmez.
 * Seçilmeyen takımın kartı "is-inactive" sınıfıyla telefonda gizlenir (styles.css: .absences-grid > .absences-team.is-inactive).
 * React karşılığı: frontend/src/components/TeamTabs.tsx
 */
@Component({
  selector: 'app-team-tabs',
  template: `
    <div class="team-tabs" role="tablist" [attr.aria-label]="label()">
      @for (team of teams(); track team.name; let i = $index) {
        <button type="button" role="tab" [attr.aria-selected]="i === active()" [class.is-active]="i === active()" (click)="activeChange.emit(i)">
          <span>{{ team.name }}</span>
          @if (team.badge != null && team.badge !== '') {
            <small>{{ team.badge }}</small>
          }
        </button>
      }
    </div>
  `,
})
export class TeamTabs {
  readonly teams = input.required<{ name: string; badge?: string | number | null }[]>();
  readonly active = input(0);
  readonly label = input('');
  readonly activeChange = output<number>();
}