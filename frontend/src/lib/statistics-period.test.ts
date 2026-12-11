import { describe, expect, it } from 'vitest'

import {
  addUtcDays,
  formatStatisticsDay,
  formatStatisticsRange,
  isStatisticsDay,
  STATISTICS_MAX_DAYS,
  statisticsDays,
} from '@/lib/statistics-period'

const PERIOD = { from: '2026-10-10', to: '2026-11-08' }

describe('statistics-period', () => {
  it('считает дни включительно и проверяет ISO-дату', () => {
    expect(statisticsDays('2026-10-10', '2026-11-08')).toBe(30)
    expect(statisticsDays('2026-11-08', '2026-10-10')).toBeNull()
    expect(isStatisticsDay('2026-02-30')).toBe(false)
    expect(isStatisticsDay('2026-11-08')).toBe(true)
    expect(STATISTICS_MAX_DAYS).toBe(366)
  })

  it('сдвигает дату по UTC-календарю', () => {
    expect(addUtcDays('2026-11-08', -29)).toBe('2026-10-10')
    expect(addUtcDays('2026-12-31', 1)).toBe('2027-01-01')
    expect(addUtcDays('2024-02-28', 1)).toBe('2024-02-29')
  })

  it('подписывает период без лишнего года и со сравнением', () => {
    expect(formatStatisticsRange(PERIOD)).toBe('10 окт. — 8 нояб. 2026')
    expect(
      formatStatisticsRange({
        from: '2025-12-20',
        to: '2026-01-05',
      })
    ).toBe('20 дек. 2025 — 5 янв. 2026')
  })

  it('подписывает день оси времени', () => {
    expect(formatStatisticsDay('2026-10-10')).toBe('10 окт.')
  })
})
