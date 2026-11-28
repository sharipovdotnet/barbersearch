import { render, screen } from '@testing-library/react'
import { describe, expect, it, vi } from 'vitest'

import { BarberSlotOptions } from '@/components/barber/barber-slot-options'
import type { BarberSlots } from '@/lib/barber-slots'

/**
 * Чип слота показывает интервал визита.
 *
 * Конец берётся из `endAt` в поясе салона, а старт остаётся отдельным `<time>`:
 * на его точном тексте держатся существующие текстовые запросы в других тестах.
 */

const TIME_ZONE = 'Asia/Yekaterinburg'

// 10:45–11:30 по Екатеринбургу (UTC+5).
const SLOT = {
  startAt: '2026-11-05T05:45:00Z',
  endAt: '2026-11-05T06:30:00Z',
}

function makeSlots(overrides: Partial<BarberSlots> = {}): BarberSlots {
  return {
    barberProfileId: '11111111-1111-4111-8111-111111111111',
    salonId: '33333333-3333-4333-8333-333333333333',
    barberServiceId: '44444444-4444-4444-8444-444444444444',
    hairServiceId: '55555555-5555-4555-8555-555555555555',
    date: '2026-11-05',
    timeZoneId: TIME_ZONE,
    dayStart: '2026-11-04T19:00:00Z',
    dayEnd: '2026-11-05T19:00:00Z',
    durationMinutes: 45,
    isWorkingDay: true,
    slots: [SLOT],
    ...overrides,
  }
}

describe('BarberSlotOptions: интервал визита', () => {
  it('показывает 10:45–11:30 в поясе салона, оба времени в доступном имени', () => {
    render(
      <BarberSlotOptions
        slots={makeSlots()}
        selectable
        selectedStartAt={null}
        onSelect={vi.fn()}
      />
    )

    const radio = screen.getByRole('radio', { name: /10:45.*11:30/ })

    expect(radio).toBeInTheDocument()
    expect(radio).toHaveAccessibleName('10:45–11:30')
    expect(screen.getByText('10:45')).toHaveAttribute(
      'dateTime',
      SLOT.startAt
    )
    expect(screen.getByText('11:30')).toHaveAttribute(
      'dateTime',
      SLOT.endAt
    )
  })

  it('без выбранной услуги оставляет только старт', () => {
    render(
      <BarberSlotOptions
        slots={makeSlots({ barberServiceId: null, hairServiceId: null })}
        selectable
        selectedStartAt={null}
        onSelect={vi.fn()}
      />
    )

    expect(
      screen.getByRole('radio', { name: '10:45' })
    ).toBeInTheDocument()
    expect(screen.queryByText('11:30')).not.toBeInTheDocument()
  })

  it('на выбранном чипе интервал сохраняется', () => {
    render(
      <BarberSlotOptions
        slots={makeSlots()}
        selectable
        selectedStartAt={SLOT.startAt}
        onSelect={vi.fn()}
      />
    )

    const radio = screen.getByRole('radio', { name: /10:45.*11:30/ })

    expect(radio).toBeChecked()
    expect(screen.getByText('11:30')).toBeInTheDocument()
  })

  it('в информационных чипах без выбора интервал тоже виден', () => {
    render(
      <BarberSlotOptions
        slots={makeSlots()}
        selectable={false}
        selectedStartAt={null}
        onSelect={vi.fn()}
      />
    )

    expect(screen.getByText('10:45')).toBeInTheDocument()
    expect(screen.getByText('11:30')).toBeInTheDocument()
    expect(screen.queryByRole('radio')).not.toBeInTheDocument()
  })
})
