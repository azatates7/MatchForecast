import type { MessageKey } from './i18n/messages'

/*
 * Maça kalan süre ve resmi 11 aşaması. Saf mantık; React ve Angular aynı dosyayı kullanır (frontend/src/Countdown.ts = frontend-angular/src/app/core/countdown.ts).
 * Süre başlama saatine göre istemcide hesaplanır (ek API isteği yok); ekranlar zaten her dakika yenilenen "now" değerini verir.
 */
type Translate = (key: MessageKey, params?: Record<string, string | number>) => string

// Resmi 11'in sorulmaya başladığı süre (backend Forecast:PreMatchMinutes ile aynı varsayılan).
export const LINEUP_MINUTES = 45
// Bundan uzaktaki maçta geri sayım gösterilmez ("Bugün 22:00" yeter).
export const COUNTDOWN_MAX_HOURS = 12

export type LineupStage = 'waiting' | 'due' | 'official'

/** Kalan dakika; başlamış / geçmiş maçta null, COUNTDOWN_MAX_HOURS'tan uzakta null. */
export function minutesToKickoff(kickoff: string, now: number): number | null {
  const left = Math.ceil((Date.parse(kickoff) - now) / 60_000)

  return Number.isNaN(left) || left <= 0 || left > COUNTDOWN_MAX_HOURS * 60 ? null : left
}

/** "1 sa 12 dk", "5 sa", "38 dk" ya da son dakikada "Birazdan". */
export function durationText(minutes: number, t: Translate): string {
  if (minutes <= 1)
    return t('countdown.soon')

  const h = Math.floor(minutes / 60)
  const m = minutes % 60

  if (h === 0)
    return t('countdown.m', { m })

  return m === 0 ? t('countdown.h', { h }) : t('countdown.hm', { h, m })
}

/** "Başlamasına 38 dk" (telefondaki küçük sabit başlık); gösterilmeyecekse null. */
export function countdownText(kickoff: string, now: number, t: Translate): string | null {
  const left = minutesToKickoff(kickoff, now)
  if (left === null)
    return null

  if (left <= 1)
    return t('countdown.soon')

  return t('countdown.in', { time: durationText(left, t) })
}

/** Resmi 11 aşaması: 45 dk'dan uzakta "waiting", pencerede ama açıklanmadıysa "due", açıklandıysa "official". */
export function lineupStage(kickoff: string, now: number, hasOfficial: boolean): LineupStage {
  if (hasOfficial)
    return 'official'

  return Date.parse(kickoff) - now <= LINEUP_MINUTES * 60_000 ? 'due' : 'waiting'
}

export const LINEUP_STAGE_HINT: Record<LineupStage, MessageKey> = {
  waiting: 'countdown.stage.waiting',
  due: 'countdown.stage.due',
  official: 'countdown.stage.official'
}

// Çubukta resmi 11 işaretinin yeri (%): 12 saat ile 45 dk arası çubuğun bu kadarını, son 45 dk kalanını doldurur. Gerçek ölçekte son 45 dk görünmeyecek kadar dar kalırdı.
export const LINEUP_MARK = 75

export interface CountdownView {
  /** waiting: 45 dk'dan uzak; due: resmi 11 bekleniyor; published: 11'ler açıklandı, tahmin henüz yenilenmedi; official: tahmin 11'lerle yenilendi. */
  stage: LineupStage | 'published'
  /** Köşe rozeti: "38 dk" */
  left: string
  /** Rozetin ekran okuyucu metni ve ipucu: "Başlamasına 38 dk" */
  label: string
  /** Çubuğun içindeki açıklama */
  text: string
  hint: MessageKey
  /** Doluluk (%) */
  percent: number
  /** Resmi 11'in beklendiği an (ISO) */
  lineupsAt: string
}

/**
 * Maça kalan süre görünümü (köşe rozeti + ilerleme çubuğu); başlamış ya da 12 saatten uzak maçta null.
 * updatedAt: tahmin resmi 11'lerle yenilendiyse yenilenme anı (metinde saat yazar); saat bilinmiyorsa (ana sayfa kartı) true.
 */
export function countdownView(
  kickoff: string, now: number, t: Translate, time: (iso: string) => string, lineups: { published?: boolean; updatedAt?: string | boolean | null }
): CountdownView | null {
  const left = minutesToKickoff(kickoff, now)
  if (left === null)
    return null

  const lineupsAt = new Date(Date.parse(kickoff) - LINEUP_MINUTES * 60_000).toISOString()
  const base = lineupStage(kickoff, now, !!lineups.updatedAt)
  const stage = base !== 'official' && lineups.published ? 'published' : base
  const early = COUNTDOWN_MAX_HOURS * 60 - LINEUP_MINUTES
  const percent = stage === 'official' ? 100
    : left > LINEUP_MINUTES ? (LINEUP_MARK * (COUNTDOWN_MAX_HOURS * 60 - left)) / early
      : LINEUP_MARK + ((100 - LINEUP_MARK) * (LINEUP_MINUTES - left)) / LINEUP_MINUTES
  const text = stage === 'waiting' ? t('countdown.bar.waiting', { time: time(lineupsAt) })
    : stage === 'official' && typeof lineups.updatedAt === 'string' ? `${t('countdown.bar.official')} ${time(lineups.updatedAt)}`
      : t(`countdown.bar.${stage}`)

  return {
    stage, left: durationText(left, t), label: countdownText(kickoff, now, t)!, text, percent: Math.round(percent), lineupsAt,
    hint: stage === 'published' ? 'countdown.stage.published' : LINEUP_STAGE_HINT[stage]
  }
}
