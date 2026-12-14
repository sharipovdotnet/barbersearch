import { render, screen, within } from '@testing-library/react'
import { describe, expect, it, vi } from 'vitest'

import { CabinetBookingList } from '@/components/barber/cabinet-booking-list'
import type { PagedListStatus } from '@/hooks/use-paged-list'
import type {
  BarberBooking,
  BarberBookingScope,
} from '@/lib/barber-bookings'

/**
 * Список записей кабинета: «Ближайшие» по дням салона, «История» — плоская.
 *
 * Строка записи — ровно один `li` (E2E считает их через `panel.locator('li')`),
 * поэтому шапки дней не должны быть элементами списка.
 */

const NOW = Date.UTC(2026, 10, 8, 19, 0, 0)

function booking(
  id: string,
  startAt: string,
  endAt: string,
  timeZoneId = 'Asia/Yekaterinburg'
): BarberBooking {
  return {
    id,
    status: 'Confirmed',
    startAt,
    endAt,
    price: 2400,
    customerNote: null,
    barberNote: null,
    cancellationReason: null,
    customer: {
      displayName: `Клиент ${id}`,
      phoneNumber: '+79990000000',
      avatarUrl: null,
    },
    service: { name: 'Стрижка' },
    salon: {
      name: 'Барбершоп на Ленина',
      address: 'ул. Ленина, 1',
      city: 'Екатеринбург',
      timeZoneId,
    },
  }
}

function draw(
  items: BarberBooking[],
  view: BarberBookingScope,
  overrides: {
    status?: PagedListStatus
    error?: string | null
    hasPastItems?: boolean
  } = {}
) {
  return render(
    <CabinetBookingList
      view={view}
      items={items}
      status={overrides.status ?? 'ready'}
      error={overrides.error ?? null}
      pageIndex={0}
      offset={0}
      hasPrev={false}
      hasNext={false}
      isLoadingPage={false}
      pageError={null}
      now={NOW}
      hasPastItems={overrides.hasPastItems ?? false}
      headingRef={{ current: null }}
      onRetry={vi.fn()}
      onPrev={vi.fn()}
      onNext={vi.fn()}
      onReload={vi.fn()}
      onOpenPast={vi.fn()}
      onConfirm={vi.fn(async () => undefined)}
      onComplete={vi.fn(async () => undefined)}
      onOpenCancel={vi.fn()}
      onOpenNoShow={vi.fn()}
      onOpenNote={vi.fn()}
      onOpenReschedule={vi.fn()}
      onOpenPrice={vi.fn()}
      registerRow={vi.fn()}
    />
  )
}

const ITEMS = [
  // 9 ноября 01:00 в Екатеринбурге.
  booking(
    'a',
    '2026-11-08T20:00:00.000Z',
    '2026-11-08T20:30:00.000Z'
  ),
  booking(
    'b',
    '2026-11-09T02:00:00.000Z',
    '2026-11-09T02:30:00.000Z'
  ),
  // 10 ноября 00:30 в Екатеринбурге.
  booking(
    'c',
    '2026-11-09T19:30:00.000Z',
    '2026-11-09T20:00:00.000Z'
  ),
]

describe('CabinetBookingList: ближайшие по дням', () => {
  it('группирует по дням салона и оставляет по одному li на запись', () => {
    const { container } = draw(ITEMS, 'upcoming')

    expect(
      screen.getByRole('heading', { level: 2, name: 'Ближайшие записи' })
    ).toHaveAttribute('id', 'barber-bookings-heading')

    const dayHeadings = screen.getAllByRole('heading', { level: 3 })

    expect(dayHeadings).toHaveLength(2)
    expect(dayHeadings[0]).toHaveTextContent('Сегодня')
    expect(dayHeadings[0]).toHaveTextContent(/9 ноября/)
    expect(dayHeadings[1]).toHaveTextContent('Завтра')
    expect(dayHeadings[1]).toHaveTextContent(/10 ноября/)

    // Шапки дней — не li: строк ровно столько, сколько записей.
    expect(container.querySelectorAll('li')).toHaveLength(3)
    expect(screen.getAllByRole('listitem')).toHaveLength(3)

    const today = screen.getByRole('list', { name: /Сегодня/ })

    expect(within(today).getAllByRole('listitem')).toHaveLength(2)
    expect(within(today).getByText('01:00')).toBeVisible()
    expect(screen.getByText('2 записи')).toBeVisible()
    expect(screen.getByText('1 запись')).toBeVisible()
  })

  it('«История» остаётся плоским списком', () => {
    const { container } = draw(ITEMS, 'past')

    expect(
      screen.getByRole('heading', { level: 2, name: 'История записей' })
    ).toBeVisible()
    expect(screen.queryByRole('heading', { level: 3 })).toBeNull()
    expect(container.querySelectorAll('li')).toHaveLength(3)
  })
})

describe('CabinetBookingList: состояния', () => {
  it('во время загрузки объявляет загрузку и не рисует строк записи', () => {
    const { container } = draw([], 'upcoming', { status: 'loading' })

    expect(container.querySelector('[aria-live="polite"]')).toHaveTextContent(
      'Загружаем записи…'
    )
    expect(container.querySelectorAll('li')).toHaveLength(0)
  })

  it('ошибка показывает текст сервера и кнопку повтора', () => {
    const { container } = draw([], 'upcoming', {
      status: 'error',
      error: 'Сервер временно недоступен',
    })

    expect(screen.getByRole('alert')).toHaveTextContent(
      'Сервер временно недоступен'
    )
    expect(screen.getByRole('button', { name: 'Повторить' })).toBeVisible()
    expect(container.querySelectorAll('li')).toHaveLength(0)
  })

  it('пустые «Ближайшие» объявляют пустоту и предлагают историю, если она есть', () => {
    const { container, unmount } = draw([], 'upcoming')

    expect(container.querySelector('[aria-live="polite"]')).toHaveTextContent(
      'Ближайших записей нет.'
    )
    expect(
      screen.getByText(
        'Новые заявки появятся здесь, как только клиент запишется.'
      )
    ).toBeVisible()
    expect(
      screen.queryByRole('button', { name: 'Открыть историю' })
    ).not.toBeInTheDocument()

    unmount()
    draw([], 'upcoming', { hasPastItems: true })

    expect(
      screen.getByRole('button', { name: 'Открыть историю' })
    ).toBeVisible()
  })
})
