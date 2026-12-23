import type { AiUsageDaily, AiUsagePurpose } from './types'

/** Bir çağrı türünün seçilen dönemdeki toplamı (AI kullanımı sekmesi, "Türe göre maliyet"). */
export interface PurposeCost {
  purpose: AiUsagePurpose
  calls: number
  failures: number
  inputTokens: number
  outputTokens: number
  searchQueries: number
  estimatedCostUsd: number
  /** Başarılı çağrı başına maliyet; başarılı çağrı yoksa 0 */
  perCall: number
  /** Toplam maliyetteki payı (0-100) */
  share: number
}

/**
 * Günlük satırları türe göre toplar; pahalıdan ucuza. "Bana Sor" hiç soru yokken de listelenir.
 */
export function costByPurpose(daily: AiUsageDaily[]): PurposeCost[] {
  const total = daily.reduce((sum, row) => sum + row.estimatedCostUsd, 0)
  const purposes = [...new Set<AiUsagePurpose>([...daily.map(row => row.purpose), 'Ask'])]

  return purposes
    .map(purpose => {
      const rows = daily.filter(row => row.purpose === purpose)
      const sum = (value: (row: AiUsageDaily) => number) => rows.reduce((result, row) => result + value(row), 0)
      const calls = sum(row => row.calls)
      const failures = sum(row => row.failures)
      const cost = sum(row => row.estimatedCostUsd)

      return {
        purpose,
        calls,
        failures,
        inputTokens: sum(row => row.inputTokens),
        outputTokens: sum(row => row.outputTokens),
        searchQueries: sum(row => row.searchQueries),
        estimatedCostUsd: cost,
        perCall: calls > failures ? cost / (calls - failures) : 0,
        share: total > 0 ? Math.round((cost / total) * 100) : 0
      }
    })
    .sort((a, b) => b.estimatedCostUsd - a.estimatedCostUsd || b.calls - a.calls)
}
