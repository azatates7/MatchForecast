import type { NotificationSettings } from './types'

/** Zil panelindeki bildirim türleri, maçtaki sırasıyla. React ve Angular aynı dosyayı kullanır. */
export const NOTIFY_KINDS: readonly (keyof NotificationSettings)[] = ['lineups', 'kickoff', 'goals', 'redCards', 'halfTime', 'fullTime']
