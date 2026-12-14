import { render, screen, within } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import { describe, expect, it, vi } from 'vitest'

import { CabinetBookingList } from '@/components/barber/cabinet-booking-list'
import type { PagedListStatus } from '@/hooks/use-paged-list'
import type { DayGap } from '@/lib/barber-day'
import type {
  BarberBooking,
  BarberBookingSalon,
  BarberBookingScope,
} from '@/lib/barber-bookings'
import {
  WEEK_ORDER,
  type BarberSchedule,
  type BarberScheduleDay,
} from '@/lib/barber-schedule'

/**
 * Список записей кабинета: «Ближайшие» по дням салона, «История» — плоская.
 *
 * Строка записи — ровно один `li[data-booking-id]`, окно — отдельный
 * `li[data-gap-row]`; E2E считает записи по data-атрибуту. Поэтому шапки дней
 * не должны быть элементами списка.
 */

const NOW = Date.UTC(2026, 10, 8, 19, 0, 0)

function bookingSalon(
  timeZoneId = 'Asia/Yekaterinburg'
): BarberBookingSalon {
  return {
    name: 'Барбершоп на Ленина',
    address: 'ул. Ленина, 1',
    city: 'Екатеринбург',
    timeZoneId,
  }
}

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
    salon: bookingSalon(timeZoneId),
  }
}

function scheduleDay(
  dayOfWeek: BarberScheduleDay['dayOfWeek']
): BarberScheduleDay {
  return {
    dayOfWeek,
    isDayOff: false,
    startTime: '09:00:00',
    endTime: '18:00:00',
  }
}

/** Расписание барбера: все дни 09:00–18:00 по Екатеринбургу. */
const SCHEDULE: BarberSchedule = {
  barberProfileId: 'barber-1',
  salons: [
    {
      salonId: 'salon-1',
      name: 'Барбершоп на Ленина',
      city: 'Екатеринбург',
      timeZoneId: 'Asia/Yekaterinburg',
      isPrimary: true,
      kind: 'Salon',
      workingHours: [],
      weekly: WEEK_ORDER.map(scheduleDay),
      exceptions: [],
    },
  ],
  timeOffs: [],
}

function draw(
  items: BarberBooking[],
  view: BarberBookingScope,
  overrides: {
    status?: PagedListStatus
    error?: string | null
    hasPastItems?: boolean
    pageIndex?: number
    hasNext?: boolean
    schedule?: BarberSchedule | null
    scheduleRange?: { from: string; to: string } | null
    onFillGap?: (
      gap: DayGap,
      date: string,
      salon: BarberBookingSalon
    ) => void
  } = {}
) {
  return render(
    <CabinetBookingList
      view={view}
      items={items}
      status={overrides.status ?? 'ready'}
      error={overrides.error ?? null}
      pageIndex={overrides.pageIndex ?? 0}
      offset={0}
      hasPrev={false}
      hasNext={overrides.hasNext ?? false}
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
      onFillGap={overrides.onFillGap ?? vi.fn()}
      registerRow={vi.fn()}
      schedule={overrides.schedule}
      scheduleRange={overrides.scheduleRange}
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

// 12:00–12:30 по салону 9 ноября: окна до и после него — в рабочих часах 09:00–18:00.
const NOON_BOOKING = booking(
  'noon',
  '2026-11-09T07:00:00.000Z',
  '2026-11-09T07:30:00.000Z'
)

describe('CabinetBookingList: ближайшие по дням', () => {
  it('группирует по дням салона: по одному li[data-booking-id] на запись', () => {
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

    // Шапки дней — не li. У окна свой li[data-gap-row], поэтому записей
    // ровно столько, сколько li[data-booking-id].
    const bookingRows = container.querySelectorAll('li[data-booking-id]')

    expect(bookingRows).toHaveLength(3)
    expect(
      [...bookingRows].map((row) => row.getAttribute('data-booking-id'))
    ).toStrictEqual(['a', 'b', 'c'])
    expect(container.querySelectorAll('li[data-gap-row]')).toHaveLength(1)
    expect(screen.getAllByRole('listitem')).toHaveLength(4)

    const today = screen.getByRole('list', { name: /Сегодня/ })
    const todayRows = within(today).getAllByRole('listitem')

    expect(todayRows).toHaveLength(3)
    expect(
      todayRows.map((row) =>
        row.hasAttribute('data-gap-row')
          ? 'gap'
          : row.getAttribute('data-booking-id')
      )
    ).toStrictEqual(['a', 'gap', 'b'])
    expect(within(today).getByText('01:00')).toBeVisible()
    expect(screen.getByText('2 записи · 1 окно')).toBeVisible()
    expect(screen.getByText('1 запись')).toBeVisible()
  })

  it('«История» остаётся плоским списком', () => {
    const { container } = draw(ITEMS, 'past')

    expect(
      screen.getByRole('heading', { level: 2, name: 'История записей' })
    ).toBeVisible()
    expect(screen.queryByRole('heading', { level: 3 })).toBeNull()
    expect(container.querySelectorAll('li')).toHaveLength(3)
    expect(container.querySelectorAll('li[data-booking-id]')).toHaveLength(3)
    expect(container.querySelectorAll('li[data-gap-row]')).toHaveLength(0)
    expect(
      screen.queryByRole('button', { name: /^Занять время с / })
    ).toBeNull()
  })
})

describe('CabinetBookingList: краевые окна с расписанием', () => {
  it('рисует окно до и после записи и считает оба в шапке дня', () => {
    const { container } = draw([NOON_BOOKING], 'upcoming', {
      schedule: SCHEDULE,
    })
    const today = screen.getByRole('list', { name: /Сегодня/ })
    const rows = within(today).getAllByRole('listitem')

    expect(
      rows.map((row) =>
        row.hasAttribute('data-gap-row')
          ? 'gap'
          : row.getAttribute('data-booking-id')
      )
    ).toStrictEqual(['gap', 'noon', 'gap'])
    expect(rows[1]).toHaveAttribute('data-booking-id', 'noon')
    expect(rows[0].nextElementSibling).toHaveAttribute('data-booking-id', 'noon')
    expect(rows[1].nextElementSibling).toHaveAttribute('data-gap-row')
    expect(screen.getByText('1 запись · 2 окна')).toBeVisible()
    expect(container.querySelectorAll('li[data-gap-row]')).toHaveLength(2)
  })

  it('«Занять» у ведущего и хвостового окна отдаёт дату и салон записи-якоря', async () => {
    const user = userEvent.setup()
    const onFillGap = vi.fn()

    draw([NOON_BOOKING], 'upcoming', {
      schedule: SCHEDULE,
      onFillGap,
    })

    await user.click(
      screen.getByRole('button', { name: 'Занять время с 09:00 до 12:00' })
    )
    await user.click(
      screen.getByRole('button', { name: 'Занять время с 12:30 до 18:00' })
    )

    expect(onFillGap).toHaveBeenCalledTimes(2)
    expect(onFillGap).toHaveBeenNthCalledWith(
      1,
      {
        startAt: '2026-11-09T04:00:00.000Z',
        endAt: '2026-11-09T07:00:00.000Z',
        minutes: 180,
      },
      '2026-11-09',
      bookingSalon()
    )
    expect(onFillGap).toHaveBeenNthCalledWith(
      2,
      {
        startAt: '2026-11-09T07:30:00.000Z',
        endAt: '2026-11-09T13:00:00.000Z',
        minutes: 330,
      },
      '2026-11-09',
      bookingSalon()
    )
  })

  it('без расписания оставляет только прежнее окно между записями', () => {
    const { container } = draw(ITEMS, 'upcoming', { schedule: null })

    expect(container.querySelectorAll('li[data-gap-row]')).toHaveLength(1)
    expect(screen.getByText('2 записи · 1 окно')).toBeVisible()
    expect(
      screen.getByRole('button', { name: 'Занять время с 01:30 до 07:00' })
    ).toBeVisible()
  })

  it('«История» не рисует окна даже с загруженным расписанием', () => {
    const { container } = draw(ITEMS, 'past', { schedule: SCHEDULE })

    expect(container.querySelectorAll('li[data-gap-row]')).toHaveLength(0)
    expect(
      screen.queryByRole('button', { name: /^Занять время с / })
    ).toBeNull()
    expect(
      screen.getByRole('heading', { level: 2, name: 'История записей' })
    ).toBeVisible()
  })
})

describe('CabinetBookingList: окна «Ближайших»', () => {
  it('рисует окно прямо перед следующей записью и не показывает его у последней', () => {
    const { container } = draw(ITEMS, 'upcoming')
    const today = screen.getByRole('list', { name: /Сегодня/ })
    const rows = within(today).getAllByRole('listitem')

    expect(rows[0]).toHaveAttribute('data-booking-id', 'a')
    expect(rows[1]).toHaveAttribute('data-gap-row')
    expect(rows[2]).toHaveAttribute('data-booking-id', 'b')
    expect(rows[1].nextElementSibling).toHaveAttribute('data-booking-id', 'b')

    const gapRow = rows[1]

    expect(within(gapRow).getByText('свободно 330 мин')).toBeVisible()
    // Время окна — на декоративном рельсе, скрытом от скринридера.
    expect(within(gapRow).getByText('01:30')).toBeVisible()
    expect(within(gapRow).getByText('– 07:00')).toBeVisible()
    expect(
      within(gapRow).getByText('01:30').closest('[aria-hidden="true"]')
    ).not.toBeNull()
    expect(
      within(gapRow).getByText('– 07:00').closest('[aria-hidden="true"]')
    ).not.toBeNull()
    // Время окна повторено в доступном имени кнопки.
    const fill = within(gapRow).getByRole('button', {
      name: 'Занять время с 01:30 до 07:00',
    })

    expect(fill).toBeVisible()
    expect(fill).toHaveTextContent('Занять')

    // Окно только между a и b: у одинокой записи c второго дня его нет.
    expect(container.querySelectorAll('li[data-gap-row]')).toHaveLength(1)
    const tomorrow = screen.getByRole('list', { name: /Завтра/ })

    expect(
      within(tomorrow).queryByRole('button', { name: /^Занять время с / })
    ).toBeNull()
  })

  it('«Занять» отдаёт окно, дату и салон следующей записи', async () => {
    const user = userEvent.setup()
    const onFillGap = vi.fn()

    draw(ITEMS, 'upcoming', { onFillGap })

    await user.click(
      screen.getByRole('button', { name: 'Занять время с 01:30 до 07:00' })
    )

    expect(onFillGap).toHaveBeenCalledTimes(1)
    expect(onFillGap).toHaveBeenCalledWith(
      {
        startAt: '2026-11-08T20:30:00.000Z',
        endAt: '2026-11-09T02:00:00.000Z',
        minutes: 330,
      },
      '2026-11-09',
      bookingSalon()
    )
  })

  it('рисует каждое окно перед своей записью и считает окна в шапке дня', () => {
    const items = [
      booking(
        'a',
        '2026-11-08T20:00:00.000Z',
        '2026-11-08T20:30:00.000Z'
      ),
      booking(
        'b',
        '2026-11-08T21:00:00.000Z',
        '2026-11-08T21:30:00.000Z'
      ),
      booking(
        'c',
        '2026-11-08T22:00:00.000Z',
        '2026-11-08T22:30:00.000Z'
      ),
    ]

    draw(items, 'upcoming')

    const today = screen.getByRole('list', { name: /Сегодня/ })
    const rows = within(today).getAllByRole('listitem')

    expect(
      rows.map((row) =>
        row.hasAttribute('data-gap-row')
          ? 'gap'
          : row.getAttribute('data-booking-id')
      )
    ).toStrictEqual(['a', 'gap', 'b', 'gap', 'c'])
    expect(rows[1].nextElementSibling).toHaveAttribute('data-booking-id', 'b')
    expect(rows[3].nextElementSibling).toHaveAttribute('data-booking-id', 'c')
    expect(screen.getByText('3 записи · 2 окна')).toBeVisible()
  })

  it('день без окон не получает счётчик окон', () => {
    const { container } = draw(
      [
        booking(
          'a',
          '2026-11-08T20:00:00.000Z',
          '2026-11-08T20:30:00.000Z'
        ),
        // Перерыв 10 минут — меньше минимального окна.
        booking(
          'b',
          '2026-11-08T20:40:00.000Z',
          '2026-11-08T21:10:00.000Z'
        ),
      ],
      'upcoming'
    )

    expect(screen.getByText('2 записи')).toBeVisible()
    expect(screen.queryByText(/\d+ записи ·/)).toBeNull()
    expect(screen.queryByText(/\d+ окн/)).toBeNull()
    expect(container.querySelectorAll('li[data-gap-row]')).toHaveLength(0)
    expect(
      screen.queryByRole('button', { name: /^Занять время с / })
    ).toBeNull()
  })

  it('время окна и дата — в поясе салона следующей записи', async () => {
    const user = userEvent.setup()
    const onFillGap = vi.fn()
    const previous = booking(
      'utc',
      '2026-11-09T10:00:00.000Z',
      '2026-11-09T10:30:00.000Z',
      'UTC'
    )
    const followingSalon = {
      ...bookingSalon('Asia/Yekaterinburg'),
      name: 'Салон в центре',
      address: 'ул. Мира, 2',
    }
    const following = {
      ...booking(
        'ekb',
        '2026-11-09T13:00:00.000Z',
        '2026-11-09T13:30:00.000Z',
        'Asia/Yekaterinburg'
      ),
      salon: followingSalon,
    }

    draw(
      // 10:00–10:30 UTC, затем 18:00–18:30 в Екатеринбурге (13:00–13:30 UTC).
      [previous, following],
      'upcoming',
      { onFillGap }
    )

    const gapRow = screen
      .getByText('свободно 150 мин')
      .closest('li[data-gap-row]')

    expect(gapRow).not.toBeNull()

    const scope = gapRow as HTMLElement

    expect(within(scope).getByText('15:30')).toBeVisible()
    expect(within(scope).getByText('– 18:00')).toBeVisible()

    await user.click(
      within(scope).getByRole('button', {
        name: 'Занять время с 15:30 до 18:00',
      })
    )

    expect(onFillGap).toHaveBeenCalledWith(
      {
        startAt: '2026-11-09T10:30:00.000Z',
        endAt: '2026-11-09T13:00:00.000Z',
        minutes: 150,
      },
      '2026-11-09',
      followingSalon
    )
  })

  it('неизвестный пояс не роняет окно: дата берётся из ISO', async () => {
    const user = userEvent.setup()
    const onFillGap = vi.fn()

    draw(
      [
        booking(
          'a',
          '2026-11-09T10:00:00.000Z',
          '2026-11-09T10:30:00.000Z',
          'Not/AZone'
        ),
        booking(
          'b',
          '2026-11-09T11:00:00.000Z',
          '2026-11-09T11:30:00.000Z',
          'Not/AZone'
        ),
      ],
      'upcoming',
      { onFillGap }
    )

    expect(screen.getByText('свободно 30 мин')).toBeVisible()

    await user.click(screen.getByRole('button', { name: /^Занять время с / }))

    expect(onFillGap).toHaveBeenCalledWith(
      {
        startAt: '2026-11-09T10:30:00.000Z',
        endAt: '2026-11-09T11:00:00.000Z',
        minutes: 30,
      },
      '2026-11-09',
      bookingSalon('Not/AZone')
    )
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
