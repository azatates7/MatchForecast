@let m = match();
@let f = forecast();

@if (!m && (loading() || error())) {
  <!-- Bağlantıyla açılan maç: bilgisi tahminle gelir; o ana kadar yükleniyor/hata mesajı gösterilir. -->
  <div class="empty">
    @if (loading()) {
      <p class="note pulse">{{ i18n.t('forecast.loading') }}</p>
    }
    @if (error()) {
      <p class="note note-error">{{ error() }}</p>
    }
  </div>
} @else if (!m && pending()) {
  <!-- Bağlantıyla açılış / sayfa yenileme: maç bilgisi gelene kadar "Bir maç seçin" yerine bu görünür -->
  <div class="empty">
    <p class="note pulse">{{ i18n.t('forecast.matchLoading') }}</p>
  </div>
} @else if (!m) {
  <div class="empty">
    <p class="empty-title">{{ i18n.t('forecast.emptyTitle') }}</p>
    <p>{{ i18n.t('forecast.emptyText') }}</p>
  </div>
} @else {
  <article class="forecast">
    <header class="fixture-head">
      <!-- Başlıkta yalnızca lig adı; bağlantı kopyalama alttaki işlemlerde, fikstür ID'si (Admin) maç listesinde. -->
      <p class="fixture-league">{{ m.league }}</p>
      <!-- Başlık (Maçkolik tarzı): logo + sıra, takım adı, teknik direktör, son 5 maç; ortada saat ve gün (canlıda skor). -->
      @let teams = sides(m, f);
      <h2 class="fixture-board" [attr.aria-label]="m.homeTeam + ' – ' + m.awayTeam">
        @for (t of teams; track $index; let first = $first) {
          <span class="fixture-side">
            <!-- Logo tıklanınca kulübün Transfermarkt sayfası (yeni sekme) -->
            <a class="fixture-logo tm-link" [href]="tmUrl('team', t.teamId, t.name)" target="_blank" rel="noopener noreferrer"
               [title]="i18n.t('links.transfermarkt', { name: t.name })" [attr.aria-label]="i18n.t('links.transfermarkt', { name: t.name })">
              <span class="fixture-logo-initials" aria-hidden="true">{{ t.initials }}</span>
              @if (t.logo) {
                <img [src]="t.logo" alt="" loading="lazy" referrerpolicy="no-referrer" (error)="$any($event.target).hidden = true" />
              }
              @if (t.rank) {
                <span class="fixture-rank" aria-hidden="true">{{ t.rank }}</span>
              }
            </a>
            <span class="fixture-team-name">{{ t.name }}</span>
            @if (f) {
              <span class="fixture-coach" [title]="i18n.t('fixture.coachTitle')">
                @if (t.coach) { {{ t.coach }} } @else { <span class="fixture-coach-unknown">{{ i18n.t('fixture.coachUnknown') }}</span> }
              </span>
            }
            @if (t.form.length) {
              <span class="form-results" [title]="i18n.t('fixture.formTitle')">
                @for (r of t.form; track $index) {
                  <span [class]="'form-result is-' + r" [title]="i18n.t(formName[r])">{{ i18n.t(formLabel[r]) }}</span>
                }
              </span>
            }
          </span>
          <!-- Ev sahibi sütunundan sonra orta sütun: saat ve gün (canlıda skor) -->
          @if (first) {
            <span class="fixture-center">
              @if (finalScore(m); as f) {
                <!-- Bitmiş maç: saat yerine skor, altında "MS" ve İY skoru -->
                <span class="fixture-score" [attr.aria-label]="i18n.t('matches.score', { home: f[0], away: f[1] })">{{ f[0] }} – {{ f[1] }}</span>
                <span class="fixture-day fixture-final">{{ finished(m) }}</span>
                @if (halftime(m); as ht) {
                  <span class="fixture-ht">{{ ht }}</span>
                }
              } @else if (score(m); as s) {
                <span class="fixture-score" [attr.aria-label]="i18n.t('matches.score', { home: s[0], away: s[1] })">{{ s[0] }} – {{ s[1] }}</span>
                <!-- Canlıda skorun altında dakika / İY (maç listesinden gelir, liste yenilendikçe güncellenir) -->
                <span class="fixture-day match-live" [title]="i18n.t('forecast.liveNote')">{{ minute(m) }}</span>
                @if (halftime(m); as ht) {
                  <span class="fixture-ht">{{ ht }}</span>
                }
              } @else {
                <span class="fixture-time">{{ checkedAt(m.kickoff) }}</span>
                <span class="fixture-day">{{ kickoffDayLabel(m) }}</span>
              }
            </span>
          }
        }
      </h2>
      <!-- Stat ve başlama saatindeki hava (başlığın dışında: başlık kopyalanınca karışmasın) -->
      @if (m.venueName || forecast()?.weather) {
        <p class="fixture-meta">
          @if (m.venueName) {
            <span class="fixture-venue" [title]="i18n.t('fixture.venueTitle')">🏟️ {{ m.venueName }}{{ m.venueCity ? ', ' + m.venueCity : '' }}</span>
          }
          @if (forecast()?.weather; as w) {
            <span class="fixture-weather" [title]="i18n.t('weather.title')">{{ weatherLine(w) }}</span>
            @if (w.severe) {
              <span class="weather-severe" [title]="i18n.t('weather.severeNote', { conditions: severe(w) })">⚠️ {{ i18n.t('weather.severe') }}: {{ severe(w) }}</span>
            }
          }
        </p>
      }
    </header>

    <!-- Canlı / bitmiş maçta olaylar (gol, kart, değişiklik, penaltı, VAR); kendi verisini dakikada bir yeniler. -->
    <app-match-events [match]="m" />

    <!-- Bitmiş / ertelenmiş / 60. dakikayı geçmiş maç: analiz yok, yalnızca olaylar ve bu not -->
    @if (closed(); as c) {
      <p class="note">{{ closedNote(c) }}</p>
    }

    @if (closed() ? null : forecast(); as fc) {
      <app-second-half-panel [match]="m" [forecast]="fc" (updated)="forecastUpdate.emit($event)" />
    }

    @if (loading() && !closed()) {
      <p class="note pulse">{{ i18n.t('forecast.loading') }}</p>
    }

    @if (error() && !closed()) {
      <div class="note note-error">
        <p>{{ error() }}</p>
        @if (retryable()) {
          <button type="button" class="link-btn" (click)="retry.emit()">{{ i18n.t('forecast.retry') }}</button>
        }
      </div>
    }

    @if (f && !closed()) {
      @if (f.preMatchRefreshAt) {
        <p class="prematch-note">{{ i18n.t('forecast.preMatchPlanned', { time: checkedAt(f.preMatchRefreshAt) }) }}</p>
      } @else if (updatedBeforeMatch(f)) {
        <p class="prematch-note">{{ i18n.t('forecast.preMatchUpdated', { time: checkedAt(f.generatedAt) }) }}</p>
      }
      @if (i18n.loc(f.summary); as summary) {
        <p class="summary">{{ summary }}</p>
      }
      <!-- Dönem özetleri: en olası sonuç ve skor -->
      <p class="summary-periods">
        @for (p of periodSummaries(f); track p.period) {
          <span class="summary-period">
            <span class="summary-period-key">{{ i18n.t(p.period === 'firstHalf' ? 'outcome.firstHalf' : 'outcome.fullTime') }}</span>
            <strong>{{ p.outcome === 'home' ? f.match.homeTeam : p.outcome === 'away' ? f.match.awayTeam : i18n.t('outcome.draw') }} {{ i18n.pct(p.percent) }}</strong>
            @if (p.score) {
              <span class="summary-period-score"> · {{ i18n.t('summary.likely', { score: p.score }) }}</span>
            }
          </span>
        }
      </p>

      @let ctx = context(f);
      @if (ctx.any) {
        <section class="match-context">
          <h3 class="section-title">{{ i18n.t('context.title') }}</h3>
          <div class="context-card">
            @if (ctx.form.length > 0) {
              <div class="context-row">
                <span class="context-key">{{ i18n.t('context.form') }}</span>
                <div>
                  @for (c of ctx.form; track c.team) {
                    <p class="context-team">
                      <span class="context-team-name">{{ c.team }}</span>
                      @if (c.form.length > 0) {
                        <span class="form-results" [title]="i18n.t('context.formHint')">
                          @for (r of c.form; track $index) {
                            <span [class]="'form-result is-' + r" [title]="i18n.t(formName[r])" [attr.aria-label]="i18n.t(formName[r])">{{ i18n.t(formLabel[r]) }}</span>
                          }
                        </span>
                      }
                      @if (contextDetails(c); as details) {
                        <span class="context-muted" [attr.title]="contextHint(c)">{{ details }}</span>
                      }
                    </p>
                  }
                </div>
              </div>
            }
            @if (ctx.rest.length > 0) {
              <div class="context-row">
                <span class="context-key">{{ i18n.t('context.rest') }}</span>
                <div>
                  @for (c of ctx.rest; track c.team; let i = $index) {
                    @if (i > 0) {
                      <span class="context-muted"> · </span>
                    }
                    {{ c.team }} <strong>{{ i18n.t('context.days', { n: c.restDays ?? 0 }) }}</strong>
                    @if (c.previousCompetition) {
                      <span class="context-muted"> {{ i18n.t('context.previous', { name: c.previousCompetition }) }}</span>
                    }
                    @if (c.congested) {
                      <span class="absence-tag referee-strict" [title]="i18n.t('context.congestedHint')">{{ i18n.t('context.congested') }}</span>
                    }
                  }
                </div>
              </div>
            }
          </div>
        </section>
      }

      @if (f.absences?.referee; as referee) {
        <section class="referee">
          <h3 class="section-title">{{ i18n.t('referee.title') }}</h3>
          <div class="referee-card">
            <div class="referee-head">
              <span class="referee-name">{{ referee.name }}</span>
              @if (referee.strictness) {
                <span class="absence-tag" [class]="'absence-tag ' + strictnessClass[referee.strictness]" [title]="i18n.t('referee.strictnessHint')">
                  {{ i18n.t(strictnessLabel[referee.strictness]) }}
                </span>
              }
            </div>
            @let stats = refereeStats(referee);
            @if (stats.length > 0) {
              <p class="referee-stats">
                {{ i18n.t('referee.perMatch') }}:
                @for (s of stats; track s.label; let i = $index) {
                  @if (i > 0) {
                    <span class="referee-sep" aria-hidden="true">·</span>
                  }
                  {{ i18n.t(s.label, { n: refereeNum(s.value) }) }}
                }
                @if (referee.matches !== null) {
                  <span class="referee-matches">{{ i18n.t('referee.matches', { n: referee.matches }) }}</span>
                }
              </p>
            }
            @if (referee.style && i18n.loc(referee.style)) {
              <p class="referee-style">{{ i18n.loc(referee.style) }}</p>
            }
            @if (referee.var || referee.avar) {
              <p class="referee-var">
                @if (referee.var) {
                  <span class="referee-var-key">{{ i18n.t('referee.var') }}</span><strong>{{ referee.var }}</strong>
                }
                @if (referee.var && referee.avar) {
                  <span class="referee-sep" aria-hidden="true"> · </span>
                }
                @if (referee.avar) {
                  <span class="referee-matches"><span class="referee-var-key">{{ i18n.t('referee.avar') }}</span>{{ referee.avar }}</span>
                }
              </p>
            }
          </div>
        </section>
      }
      @if (f.absences; as report) {
        <section class="absences">
          <h3 class="section-title">{{ i18n.t('absences.title') }}</h3>
          @if (report.state === 'Preliminary') {
            <p class="absences-note">{{ i18n.t('absences.preliminary') }}</p>
          }
          @if (report.state === 'Pending') {
            <p class="absences-none">{{ i18n.t('absences.pending') }}</p>
          } @else if (!hasAbsenceList(report)) {
            <p class="absences-none">{{ i18n.t('absences.unavailable') }}</p>
          } @else if (report.players.length === 0) {
            <p class="absences-none">{{ i18n.t('absences.none') }}</p>
          } @else {
            <div class="absences-grid">
              @for (g of absences(f); track g.team) {
                <div class="absences-team">
                  <h4>{{ g.team }}</h4>
                  @if (g.absences.length === 0) {
                    <p class="absences-none">{{ i18n.t('absences.teamNone') }}</p>
                  } @else {
                    <ul>
                      @for (a of g.absences; track a.player) {
                        <li>
                          <a class="tm-link" [href]="tmUrl('player', a.playerId, a.player)" target="_blank" rel="noopener noreferrer"
                             [title]="i18n.t('links.transfermarkt', { name: a.player })" [attr.aria-label]="i18n.t('links.transfermarkt', { name: a.player })">
                            <span class="absence-photo" aria-hidden="true">
                              {{ a.initials }}
                              @if (a.photo) {
                                <img [src]="a.photo" alt="" loading="lazy" referrerpolicy="no-referrer" (error)="$any($event.target).hidden = true" />
                              }
                            </span>
                          </a>
                          <span>{{ a.player }}</span>
                          @if (a.position) {
                            <span class="absence-pos" [title]="positionTitle(a)">{{ i18n.t(positionLabel[a.position]) }}</span>
                          }
                          <span [class]="'absence-tag absence-' + a.kind">{{ i18n.t(absenceLabel[a.kind]) }}</span>
                          @if (i18n.loc(a.reason); as reason) {
                            <span class="absence-reason">{{ reason }}</span>
                          }
                        </li>
                      }
                    </ul>
                  }
                </div>
              }
            </div>
          }
          @if (hasAbsenceList(report)) {
            <p class="absences-meta">
              @if (report.checkedAt) {
                {{ i18n.t('absences.checkedAt', { time: checkedAt(report.checkedAt) }) }}
              }
              @if (report.sources.length > 0) {
                @if (report.checkedAt) {
                  ·
                }
                {{ i18n.t('absences.sources') }}:
                @for (src of report.sources; track src.url; let i = $index) {
                  @if (i > 0) {
                    ,
                  }
                  <a [href]="src.url" target="_blank" rel="noopener noreferrer">{{ sourceLabel(src) }}</a>
                }
              }
            </p>
          }
        </section>
      }

      @let lineups = matchLineups(f);
      @if (lineups.length > 0) {
        <!-- İlk 11: takım başına resmi 11, yoksa basının muhtemel 11'i; ikisi de yoksa "bulunamadı". -->
        <section class="absences lineups">
          <h3 class="section-title">{{ i18n.t('lineups.title') }}</h3>
          @if (noLineups(lineups)) {
            <p class="absences-note">{{ i18n.t('lineups.none') }}</p>
          } @else if (hasProbable(lineups)) {
            <p class="absences-note">{{ i18n.t('lineups.probableNote') }}</p>
          }
          <div class="absences-grid">
            @for (l of lineups; track l.team) {
              <div class="absences-team">
                <div class="lineup-head">
                  <h4>{{ l.team }}</h4>
                  @if (l.formation) {
                    <span class="lineup-formation">{{ l.formation }}</span>
                  }
                  @if (l.kind) {
                    <span [class]="'absence-tag ' + (l.kind === 'Official' ? 'lineup-official' : 'absence-doubtful')">
                      {{ i18n.t(l.kind === 'Official' ? 'lineups.official' : 'lineups.probable') }}
                    </span>
                  }
                </div>
                @if (l.kind === null) {
                  <p class="absences-none">{{ i18n.t('lineups.teamNone') }}</p>
                }
                @if (pitchRows(l.formation, l.players); as rows) {
                  <!-- Saha görünümü: kaleci üstte, hatlar dizilişe göre (Maçkolik tarzı) -->
                  <div class="pitch">
                    @for (row of rows; track $index) {
                      <div class="pitch-row">
                        @for (p of row; track p.name) {
                          <div class="pitch-player" [title]="p.position ? p.name + ' · ' + i18n.t(positionName[p.position]) : p.name">
                            <a class="tm-link" [href]="tmUrl('player', p.playerId, p.name)" target="_blank" rel="noopener noreferrer"
                               [title]="i18n.t('links.transfermarkt', { name: p.name })" [attr.aria-label]="i18n.t('links.transfermarkt', { name: p.name })">
                              <span class="absence-photo" aria-hidden="true">
                                {{ p.initials }}
                                @if (p.photo) {
                                  <img [src]="p.photo" alt="" loading="lazy" referrerpolicy="no-referrer" (error)="$any($event.target).hidden = true" />
                                }
                              </span>
                            </a>
                            <span class="pitch-label">
                              @if (p.number !== null) {
                                <span class="pitch-number">{{ p.number }}</span>
                              }
                              <span>{{ shortName(p.name) }}</span>
                            </span>
                          </div>
                        }
                      </div>
                    }
                  </div>
                } @else if (l.players.length > 0) {
                <ol class="lineup-list">
                  @for (p of l.players; track p.name) {
                    <li>
                      <span class="lineup-number">{{ p.number ?? '' }}</span>
                      <a class="tm-link" [href]="tmUrl('player', p.playerId, p.name)" target="_blank" rel="noopener noreferrer"
                         [title]="i18n.t('links.transfermarkt', { name: p.name })" [attr.aria-label]="i18n.t('links.transfermarkt', { name: p.name })">
                        <span class="absence-photo" aria-hidden="true">
                          {{ p.initials }}
                          @if (p.photo) {
                            <img [src]="p.photo" alt="" loading="lazy" referrerpolicy="no-referrer" (error)="$any($event.target).hidden = true" />
                          }
                        </span>
                      </a>
                      <span>{{ p.name }}</span>
                      @if (p.position) {
                        <span class="absence-pos" [title]="i18n.t(positionName[p.position])">{{ i18n.t(positionLabel[p.position]) }}</span>
                      }
                    </li>
                  }
                </ol>
                }
              </div>
            }
          </div>
        </section>
      }

      <section class="outcomes">
        @for (b of resultBars(f); track b.title) {
          <div class="result">
            <p class="result-title">{{ b.title }}</p>
            <div class="result-bar" role="img" [attr.aria-label]="b.label">
              @for (p of b.parts; track p.key) {
                <span class="result-seg" [class]="p.className" [style.flex-grow]="p.value">
                  @if (p.value >= 12) {
                    {{ b.prefix }} {{ p.key }} {{ i18n.pct(p.value) }}
                  }
                </span>
              }
            </div>
            <p class="result-legend" aria-hidden="true">
              @for (p of b.parts; track p.key) {
                <span class="legend-item">
                  <i class="legend-dot" [class]="p.className"></i>
                  {{ p.name }} <strong>{{ i18n.pct(p.value) }}</strong>
                </span>
              }
            </p>
          </div>
        }
        <!-- Muhtemel skor: zaman sırasıyla önce ilk yarı, sonra maç sonu; altında maçın xG'si -->
        @let xg = expectedGoals(f.stats);
        @if (f.outcomes.likelyScores?.length || xg) {
          <div class="likely-block">
            <p class="result-title">{{ i18n.t('outcome.likely') }}</p>
            @for (row of likelyRows(f); track row.title) {
              <p class="likely" [title]="i18n.t('outcome.likelyHint')">
                <span class="likely-key">{{ row.title }}</span>
                @for (s of row.scores; track s.home + '-' + s.away) {
                  <span class="likely-score"><strong>{{ s.home }}-{{ s.away }}</strong>{{ i18n.pct(s.percent) }}</span>
                }
              </p>
            }
            @if (xg) {
              <p class="likely" [title]="i18n.t('outcome.xgHint')">
                <span class="likely-key">{{ i18n.t('outcome.xg') }}</span>
                <span>{{ f.match.homeTeam }} <strong>{{ xgNum(xg.home) }}</strong> – <strong>{{ xgNum(xg.away) }}</strong> {{ f.match.awayTeam }}</span>
              </p>
            }
          </div>
        }
        <p class="btts">
          {{ i18n.t('outcome.btts') }} <strong>{{ i18n.t('outcome.yes') }} {{ i18n.pct(f.outcomes.bttsYes) }}</strong>
          · {{ i18n.t('outcome.no') }} {{ i18n.pct(100 - f.outcomes.bttsYes) }}
        </p>
        @if (f.outcomes.penaltyYes != null) {
          <p class="btts">
            {{ i18n.t('outcome.penalty') }} <strong>{{ i18n.t('outcome.penaltyYes') }} {{ i18n.pct(f.outcomes.penaltyYes) }}</strong>
            · {{ i18n.t('outcome.penaltyNo') }} {{ i18n.pct(100 - f.outcomes.penaltyYes) }}
          </p>
        }
      </section>

      <!-- Piyasa karşılaştırması (deneme): API yalnızca forecast.market yetkisi olanlara (Admin) gönderir. -->
      @if (f.market; as m) {
        <section class="market">
          <h3 class="section-title">
            {{ i18n.t('market.title') }}
            <span class="absence-tag market-admin-tag">{{ i18n.t('market.adminOnly') }}</span>
          </h3>
          <p class="absences-note">{{ i18n.t('market.adminNote') }}</p>
          <div class="stats-scroll">
            <table class="stats-table">
              <thead>
                <tr>
                  <th scope="col">{{ i18n.t('market.option') }}</th>
                  <th scope="col" class="num">{{ i18n.t('market.model') }}</th>
                  <th scope="col" class="num">{{ i18n.t('market.market') }}</th>
                  <th scope="col" class="num">{{ i18n.t('market.odd') }}</th>
                  <th scope="col" class="num">{{ i18n.t('market.blended') }}</th>
                </tr>
              </thead>
              <tbody>
                @for (l of m.lines; track l.key) {
                  <tr>
                    <th scope="row">
                      {{ i18n.t(marketLabel[l.key]) }}
                      @if (isDivergent(l)) {
                        <span class="absence-tag market-divergent" [title]="i18n.t('market.divergentHint', { n: marketDivergence })">
                          {{ i18n.t('market.divergent') }}
                        </span>
                      }
                    </th>
                    <td class="num">{{ i18n.pct(l.model) }}</td>
                    <td class="num">{{ i18n.pct(l.market) }}</td>
                    <td class="num">{{ odd(l.averageOdd) }}</td>
                    <td class="num"><strong>{{ i18n.pct(l.blended) }}</strong></td>
                  </tr>
                }
              </tbody>
            </table>
          </div>
          <p class="stats-note">{{ i18n.t('market.source', { n: m.bookmakers, w: m.marketWeightPercent }) }}</p>
        </section>
      }

      <h3 class="section-title">{{ i18n.t('forecast.top', { n: f.predictions.length }) }}</h3>
      <ol class="picks">
        @for (p of f.predictions; track p.market + '-' + p.selection) {
          <li class="pick">
            <span class="pick-rank">{{ p.rank }}</span>
            <div class="pick-body">
              <div class="pick-line">
                <h3 class="pick-label">{{ i18n.loc(p.label) }}</h3>
              </div>
              <p class="pick-market">{{ p.market }}: {{ p.selection }}</p>

              <div class="meter" role="img" [attr.aria-label]="i18n.t('forecast.probabilityAria', { p: i18n.pct(p.confidence) })">
                <span class="meter-fill" [style.width.%]="p.confidence"></span>
              </div>
              <p class="meter-legend">
                <span>{{ i18n.t('forecast.probability', { p: i18n.pct(p.confidence) }) }}</span>
              </p>

              @if (i18n.loc(p.reasoning); as reason) {
                <p class="pick-reason">{{ reason }}</p>
              }
            </div>
          </li>
        }
      </ol>

      <app-stats-table [stats]="f.stats" />

      <footer class="forecast-foot">
        <span>{{ i18n.t(absenceFootnote(f.absences)) }}</span>
        <span class="forecast-actions">
          <button type="button" class="link-btn share-link" (click)="copyLink(f.match.id)" [title]="i18n.t('share.title')">
            {{ i18n.t(linkCopied() ? 'share.copied' : 'share.copy') }}
          </button>
          @if (retryable()) {
            <button type="button" class="link-btn" (click)="retry.emit()">{{ i18n.t('forecast.reanalyze') }}</button>
          }
        </span>
      </footer>
    }
  </article>
}