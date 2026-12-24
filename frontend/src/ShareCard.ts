import { shareCardText, shareText, teamLogo } from './Absences'

/*
 * Paylaşım görseli: takımların logosu, saat, 1 / X / 2 ihtimalleri, muhtemel skor ve en güçlü tahmin (1080x1080 PNG, cihazda çizilir; sunucuya istek gitmez).
 * React ve Angular aynı dosyayı kullanır (frontend/src/ShareCard.ts = frontend-angular/src/app/core/share-card.ts, ilk satır import).
 */
import type { ForecastResult, LocalizedText } from './types'
import type { MessageKey } from './i18n/messages'

export interface ShareTools {
  t: (key: MessageKey, params?: Record<string, string | number>) => string
  pct: (n: number) => string
  loc: (text: LocalizedText | null | undefined) => string
  leagueName: (name: string, country?: string | null) => string
  locale: string
}

export type ShareResult = 'shared' | 'saved' | 'copied'

const SIZE = 1080
const PAD = 72
const LOGO_TIMEOUT_MS = 2500
const DISPLAY = '"Barlow Condensed", "Arial Narrow", sans-serif'
const BODY = 'Barlow, "Segoe UI", sans-serif'
// Görsel, sitenin temasından bağımsız olarak hep koyu renklidir (styles.css koyu tema renkleri).
const COLOR = { paper: '#0f1a22', surface: '#16242f', ink: '#e6edf2', muted: '#a3b3c0', pitch: '#4fb384', soft: '#1b3b2e', draw: '#6b7a86', away: '#f2c23a' }

/*
 * Logo CORS ile istenir: yoksa tuval dışa aktarılamaz. Adrese parametre eklenmez, logo sunucusu reddeder (403).
 * Gelmezse null: takımın baş harfleri çizilir.
 */
function loadLogo(teamId?: number | null): Promise<HTMLImageElement | null> {
  const url = teamLogo(teamId)
  if (!url)
    return Promise.resolve(null)

  return new Promise(resolve => {
    const image = new Image()
    const timer = setTimeout(() => resolve(null), LOGO_TIMEOUT_MS)
    const done = (result: HTMLImageElement | null) => {
      clearTimeout(timer)
      resolve(result)
    }
    image.crossOrigin = 'anonymous'
    image.referrerPolicy = 'no-referrer'
    image.onload = () => done(image)
    image.onerror = () => done(null)
    image.src = url
  })
}

// Metin sığmazsa yazı küçülür, en küçük boyda da sığmazsa sonu "…" ile kısalır.
function fitText(ctx: CanvasRenderingContext2D, text: string, x: number, y: number, width: number, size: number, weight: number, family: string) {
  let font = size
  const set = () => { ctx.font = `${weight} ${font}px ${family}` }
  set()
  while (ctx.measureText(text).width > width && font > size * 0.6) {
    font -= 2
    set()
  }

  let shown = text
  while (ctx.measureText(shown).width > width && shown.length > 1)
    shown = `${shown.replace(/…$/, '').slice(0, -1).trimEnd()}…`

  ctx.fillText(shown, x, y)
}

function box(ctx: CanvasRenderingContext2D, x: number, y: number, width: number, height: number, radius: number, color: string) {
  ctx.fillStyle = color
  ctx.beginPath()
  ctx.roundRect(x, y, width, height, radius)
  ctx.fill()
}

function drawTeam(ctx: CanvasRenderingContext2D, name: string, logo: HTMLImageElement | null, center: number) {
  if (logo) {
    const scale = Math.min(190 / logo.width, 190 / logo.height)
    ctx.drawImage(logo, center - logo.width * scale / 2, 345 - logo.height * scale / 2, logo.width * scale, logo.height * scale)
  } else {
    ctx.fillStyle = COLOR.soft
    ctx.beginPath()
    ctx.arc(center, 345, 90, 0, Math.PI * 2)
    ctx.fill()
    ctx.fillStyle = COLOR.pitch
    fitText(ctx, name.split(/\s+/).map(w => w[0]).join('').slice(0, 3).toLocaleUpperCase(), center, 367, 150, 64, 700, DISPLAY)
  }

  ctx.fillStyle = COLOR.ink
  fitText(ctx, name, center, 505, 340, 50, 700, DISPLAY)
}

/** Paylaşım görselini çizer; tarayıcı desteklemiyorsa null. */
export async function shareCard(f: ForecastResult, tools: ShareTools): Promise<Blob | null> {
  const canvas = document.createElement('canvas')
  canvas.width = canvas.height = SIZE
  const ctx = canvas.getContext('2d')
  if (!ctx || typeof ctx.roundRect !== 'function')
    return null

  const [home, away] = await Promise.all([
    loadLogo(f.match.homeTeamId), loadLogo(f.match.awayTeamId),
    document.fonts.load(`700 50px ${DISPLAY}`), document.fonts.load(`600 34px ${BODY}`)
  ])
  const { t, pct, loc, leagueName, locale } = tools
  const text = shareCardText(f, t, locale)
  const top = f.predictions[0]

  const background = ctx.createLinearGradient(0, 0, SIZE * 0.6, SIZE)
  background.addColorStop(0, COLOR.soft)
  background.addColorStop(0.6, COLOR.surface)
  ctx.fillStyle = background
  ctx.fillRect(0, 0, SIZE, SIZE)
  ctx.fillStyle = COLOR.pitch
  ctx.fillRect(0, 0, SIZE, 10)

  ctx.textAlign = 'left'
  ctx.fillStyle = COLOR.ink
  fitText(ctx, `⚽ ${t('brand')}`, PAD, 118, 380, 52, 700, DISPLAY)
  ctx.textAlign = 'right'
  ctx.fillStyle = COLOR.muted
  fitText(ctx, [leagueName(f.match.league, f.match.country), text.broadcast].filter(Boolean).join(' · '), SIZE - PAD, 115, 520, 34, 600, BODY)

  ctx.textAlign = 'center'
  drawTeam(ctx, f.match.homeTeam, home, 245)
  drawTeam(ctx, f.match.awayTeam, away, SIZE - 245)
  ctx.fillStyle = COLOR.ink
  fitText(ctx, text.time, SIZE / 2, 355, 220, 84, 700, DISPLAY)
  ctx.fillStyle = COLOR.muted
  fitText(ctx, text.day, SIZE / 2, 405, 220, 36, 600, BODY)

  const width = SIZE - 2 * PAD
  const parts = [
    { label: '1', value: f.outcomes.home, color: COLOR.pitch }, { label: 'X', value: f.outcomes.draw, color: COLOR.draw }, { label: '2', value: f.outcomes.away, color: COLOR.away }
  ]
  const total = parts.reduce((sum, p) => sum + p.value, 0) || 1
  const best = Math.max(...parts.map(p => p.value))
  ctx.save()
  ctx.beginPath()
  ctx.roundRect(PAD, 570, width, 30, 15)
  ctx.clip()
  let x = PAD
  for (const part of parts) {
    ctx.fillStyle = part.color
    ctx.fillRect(x, 570, width * part.value / total, 30)
    x += width * part.value / total
  }

  ctx.restore()
  parts.forEach((part, i) => {
    ctx.textAlign = i === 0 ? 'left' : i === 1 ? 'center' : 'right'
    ctx.fillStyle = part.value === best ? COLOR.pitch : COLOR.ink
    fitText(ctx, `${part.label} ${pct(part.value)}`, i === 0 ? PAD : i === 1 ? SIZE / 2 : SIZE - PAD, 660, 280, 46, part.value === best ? 700 : 600, BODY)
  })

  const rows = [
    text.score ? { label: t('share.card.likely'), value: text.score, color: COLOR.ink } : null,
    top ? { label: `★ ${loc(top.label)}`, value: pct(top.confidence), color: COLOR.pitch } : null
  ].filter(row => row !== null)
  rows.forEach((row, i) => {
    const y = 710 + i * 124
    box(ctx, PAD, y, width, 104, 20, COLOR.paper)
    ctx.textAlign = 'left'
    ctx.fillStyle = COLOR.ink
    fitText(ctx, row.label, PAD + 34, y + 66, 640, 42, 600, BODY)
    ctx.textAlign = 'right'
    ctx.fillStyle = row.color
    fitText(ctx, row.value, SIZE - PAD - 34, y + 70, 200, 56, 700, DISPLAY)
  })

  ctx.textAlign = 'center'
  ctx.fillStyle = COLOR.muted
  fitText(ctx, t('share.card.note'), SIZE / 2, 1020, width, 30, 600, BODY)

  return new Promise(resolve => canvas.toBlob(resolve, 'image/png'))
}

function save(blob: Blob, name: string) {
  const link = document.createElement('a')
  link.href = URL.createObjectURL(blob)
  link.download = name
  link.click()
  setTimeout(() => URL.revokeObjectURL(link.href), 10_000)
}

/**
 * Tahmini paylaşır: telefonda görsel + metin + bağlantı sistemin paylaşım menüsüne verilir; dosya paylaşılamıyorsa yalnızca metin ve bağlantı.
 * Paylaşım menüsü yoksa görsel indirilir, metin ve bağlantı panoya kopyalanır.
 */
export async function shareForecast(f: ForecastResult, url: string, tools: ShareTools): Promise<ShareResult> {
  const text = shareText(f, tools.t, tools.locale)
  const title = `${f.match.homeTeam} – ${f.match.awayTeam}`
  const name = `${title.replace(/[^\p{L}\p{N}]+/gu, '-')}.png`
  const blob = await shareCard(f, tools).catch(() => null)
  if (typeof navigator.share === 'function') {
    const file = blob && new File([blob], name, { type: 'image/png' })
    // Bazı uygulamalar dosyayla gelen "url" alanını atar; bağlantı metnin içinde gider.
    const data = file && navigator.canShare?.({ files: [file] }) ? { files: [file], text: `${text}\n${url}` } : { title, text, url }
    await navigator.share(data).catch(() => undefined) // Kullanıcı kapattıysa sessiz

    return 'shared'
  }

  await navigator.clipboard?.writeText(`${text}\n${url}`).catch(() => undefined)
  if (!blob)
    return 'copied'

  save(blob, name)

  return 'saved'
}
