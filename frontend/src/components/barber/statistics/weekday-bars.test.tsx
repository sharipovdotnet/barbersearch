import { render, screen, within } from '@testing-library/react'
import { describe, expect, it } from 'vitest'

import { WeekdayBars } from '@/components/barber/statistics/weekday-bars'
import { weekdayLabel } from '@/lib/barber-statistics'
import { formatNumber } from '@/lib/format'
import { barberStatisticsFixture } from '@/test/barber-statistics'

/**
 * Бар декоративный: значение дня недели всегда читается текстом, поэтому цвет
 * и длина полосы не могут быть единственным носителем смысла. Сводка блока
 * повторяет итоги словами, чтобы диктор не перечислял семь строк без контекста.
 */
describe('WeekdayBars: дни недели', () => {
  it('показывает все семь дней и средние значения текстом', () => {
    const weekdays = barberStatisticsFixture().weekdays
    render(<WeekdayBars weekdays={weekdays} />)

    const rows = screen.getAllByRole('listitem')
    expect(rows).toHaveLength(7)

    weekdays.forEach((day, index) => {
      const row = rows[index]

      expect(within(row).getByText(weekdayLabel(day.weekday))).toBeInTheDocument()

      const value = day.average === null ? '—' : formatNumber(day.average, 1)
      expect(within(row).getByText(value)).toBeInTheDocument()
    })
  })

  it('выбирает лучший день по среднему, при равенстве — более ранний', () => {
    // В фикстуре понедельник и пятница делят максимум 2,25: побеждает понедельник.
    render(<WeekdayBars weekdays={barberStatisticsFixture().weekdays} />)

    expect(screen.getByText('Лучший день — Пн')).toBeInTheDocument()
  })

  it('показывает «—» для дня без вхождений и не выбирает его лучшим', () => {
    const weekdays = barberStatisticsFixture().weekdays.map((day) =>
      day.weekday === 7
        ? { ...day, visits: 0, occurrences: 0, average: null }
        : day
    )
    render(<WeekdayBars weekdays={weekdays} />)

    const sunday = screen.getAllByRole('listitem')[6]

    expect(within(sunday).getByText('—')).toBeInTheDocument()
    expect(screen.getByText('Лучший день — Пн')).toBeInTheDocument()
  })

  it('передаёт значение текстом, а бар оставляет декоративным', () => {
    const weekdays = barberStatisticsFixture().weekdays
    render(<WeekdayBars weekdays={weekdays} />)

    for (const row of screen.getAllByRole('listitem')) {
      const bar = row.querySelector('[aria-hidden="true"]')

      expect(bar).not.toBeNull()
      expect(bar).toHaveTextContent('')
      // Значение всегда стоит в строке текстом рядом с баром.
      expect(row.textContent).toMatch(/\d|—/)
    }

    expect(screen.getByText('В среднем за день')).toBeInTheDocument()
  })

  it('даёт блоку текстовую сводку для диктора', () => {
    render(<WeekdayBars weekdays={barberStatisticsFixture().weekdays} />)

    const group = screen.getByRole('group', {
      name: /Визиты по дням недели: 47 визитов\./,
    })

    expect(group).toHaveAccessibleName(/В среднем за день — 1,6\./)
    expect(group).toHaveAccessibleName(/Лучший день — Пн\./)
  })
})
