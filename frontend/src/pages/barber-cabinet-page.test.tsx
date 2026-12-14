import { render, screen, waitFor, within } from '@testing-library/react'
import userEvent, { type UserEvent } from '@testing-library/user-event'
import { http, HttpResponse } from 'msw'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'

import { SessionContext, type SessionContextValue } from '@/hooks/use-session'
import type {
  BarberBooking,
  BarberBookingSalon,
} from '@/lib/barber-bookings'
import {
  WEEK_ORDER,
  type BarberSchedule,
  type BarberScheduleDay,
} from '@/lib/barber-schedule'
import { salonDayKey } from '@/lib/barber-upcoming'
import { BarberCabinetPage } from '@/pages/barber-cabinet-page'
import { server } from '@/test/msw/server'

/**
 * Кабинет барбера: окна «Ближайших» открывают ручную запись с датой, временем и
 * салоном записи-якоря. Проверяется связка страницы: клик по окну → диалог.
 */

const BARBER = {
  id: '33333333-3333-4333-8333-333333333333',
  email: 'barber@barbersearch.test',
  role: 'Barber',
  barberProfileId: '44444444-4444-4444-8444-444444444444',
  isEmailVerified: true,
} as const

const SCHEDULE_PATH = `/api/v1/barber-profiles/${BARBER.barberProfileId}/schedule`

const sessionValue: SessionContextValue = {
  status: 'authenticated',
  user: BARBER,
  signIn: async () => BARBER,
  signOut: async () => {},
  retrySession: () => {},
}

const PRIMARY_OPTION = {
  id: '55555555-5555-4555-8555-555555555555',
  salonId: '66666666-6666-4666-8666-666666666666',
  name: 'Салон на Тверской',
  address: 'Тверская, 1',
  city: 'Москва',
  country: 'Россия',
  timeZoneId: 'Europe/Moscow',
  kind: 'Salon' as const,
  isPrimary: true,
  workingSchedules: [],
}

const FOLLOWING_OPTION = {
  ...PRIMARY_OPTION,
  id: '55555555-5555-4555-8555-555555555556',
  salonId: '66666666-6666-4666-8666-666666666667',
  name: 'Салон на Ленина',
  address: 'ул. Ленина, 1',
  city: 'Екатеринбург',
  timeZoneId: 'Asia/Yekaterinburg',
  isPrimary: false,
}

const PRIMARY_SALON = {
  name: PRIMARY_OPTION.name,
  address: PRIMARY_OPTION.address,
  city: PRIMARY_OPTION.city,
  timeZoneId: PRIMARY_OPTION.timeZoneId,
} satisfies BarberBookingSalon

const FOLLOWING_SALON = {
  name: FOLLOWING_OPTION.name,
  address: FOLLOWING_OPTION.address,
  city: FOLLOWING_OPTION.city,
  timeZoneId: FOLLOWING_OPTION.timeZoneId,
} satisfies BarberBookingSalon

const SERVICE = {
  barberServiceId: '77777777-7777-4777-8777-777777777777',
  hairServiceId: '88888888-8888-4888-8888-888888888888',
  name: 'Стрижка',
  category: 'Haircut' as const,
  specializationId: '99999999-9999-4999-8999-999999999999',
  specializationName: 'Барберинг',
  defaultDurationMinutes: 30,
  price: 2400,
  durationMinutes: 30,
  isActive: true,
}

function scheduleDay(
  dayOfWeek: BarberScheduleDay['dayOfWeek']
): BarberScheduleDay {
  return {
    dayOfWeek,
    isDayOff: false,
    startTime: '00:00:00',
    endTime: '23:00:00',
  }
}

/** Расписание обоих салонов записи: все дни 00:00–23:00, без исключений. */
const SCHEDULE: BarberSchedule = {
  barberProfileId: BARBER.barberProfileId,
  salons: [
    {
      salonId: PRIMARY_OPTION.salonId,
      name: PRIMARY_OPTION.name,
      city: PRIMARY_OPTION.city,
      timeZoneId: PRIMARY_OPTION.timeZoneId,
      isPrimary: true,
      kind: 'Salon',
      workingHours: [],
      weekly: WEEK_ORDER.map(scheduleDay),
      exceptions: [],
    },
    {
      salonId: FOLLOWING_OPTION.salonId,
      name: FOLLOWING_OPTION.name,
      city: FOLLOWING_OPTION.city,
      timeZoneId: FOLLOWING_OPTION.timeZoneId,
      isPrimary: false,
      kind: 'Salon',
      workingHours: [],
      weekly: WEEK_ORDER.map(scheduleDay),
      exceptions: [],
    },
  ],
  timeOffs: [],
}

const booking = (
  id: string,
  startAt: string,
  endAt: string,
  salon: BarberBookingSalon = FOLLOWING_SALON
): BarberBooking => ({
  id,
  status: 'Confirmed',
  startAt,
  endAt,
  price: 2400,
  customerNote: null,
  barberNote: null,
  cancellationReason: null,
  customer: {
    displayName: 'Анна Петрова',
    phoneNumber: null,
    avatarUrl: null,
  },
  service: { name: 'Стрижка' },
  salon,
})

// a — 9 ноября 23:00–23:30 в Москве; b — 10 ноября 02:00–02:30 в Екатеринбурге.
const ITEMS = [
  booking(
    'a',
    '2026-11-09T20:00:00.000Z',
    '2026-11-09T20:30:00.000Z',
    PRIMARY_SALON
  ),
  booking(
    'b',
    '2026-11-09T21:00:00.000Z',
    '2026-11-09T21:30:00.000Z'
  ),
]

function slotsResponse(input: {
  date: string
  salonId: string
  timeZoneId: string
  slots: { startAt: string; endAt: string }[]
}) {
  return {
    barberProfileId: BARBER.barberProfileId,
    salonId: input.salonId,
    barberServiceId: SERVICE.barberServiceId,
    hairServiceId: SERVICE.hairServiceId,
    date: input.date,
    timeZoneId: input.timeZoneId,
    dayStart: `${input.date}T00:00:00.000Z`,
    dayEnd: `${input.date}T23:59:59.000Z`,
    durationMinutes: 30,
    isWorkingDay: true,
    slots: input.slots,
  }
}

const PRIMARY_SLOTS = slotsResponse({
  date: '2026-11-09',
  salonId: PRIMARY_OPTION.salonId,
  timeZoneId: PRIMARY_OPTION.timeZoneId,
  slots: [
    {
      startAt: '2026-11-08T21:00:00.000Z',
      endAt: '2026-11-08T21:30:00.000Z',
    },
  ],
})

const FOLLOWING_SLOTS = slotsResponse({
  date: '2026-11-10',
  salonId: FOLLOWING_OPTION.salonId,
  timeZoneId: FOLLOWING_OPTION.timeZoneId,
  slots: [
    {
      startAt: '2026-11-09T20:30:00.000Z',
      endAt: '2026-11-09T21:00:00.000Z',
    },
    {
      startAt: '2026-11-09T21:30:00.000Z',
      endAt: '2026-11-09T22:00:00.000Z',
    },
  ],
})

function renderPage() {
  return render(
    <SessionContext.Provider value={sessionValue}>
      <BarberCabinetPage />
    </SessionContext.Provider>
  )
}

async function openUpcoming(user: UserEvent): Promise<void> {
  await user.click(await screen.findByRole('tab', { name: 'Ближайшие' }))
}

async function expectPreferredSlot(
  user: UserEvent,
  label: RegExp,
  startAt: string
): Promise<void> {
  await user.selectOptions(
    await screen.findByRole('combobox', { name: 'Услуга' }),
    SERVICE.barberServiceId
  )

  const slot = await screen.findByRole('radio', { name: label })

  expect(slot).toBeChecked()
  expect(slot).toHaveAttribute('value', startAt)
}

describe('BarberCabinetPage: окно «Ближайших»', () => {
  let scheduleRequests: string[] = []

  beforeEach(() => {
    vi.useFakeTimers({ toFake: ['Date'] })
    vi.setSystemTime(new Date('2026-11-08T19:00:00.000Z'))
    scheduleRequests = []

    server.use(
      http.get('/api/v1/barber/bookings', ({ request }) => {
        const scope = new URL(request.url).searchParams.get('scope')

        return HttpResponse.json({
          items: scope === 'upcoming' ? ITEMS : [],
          nextCursor: null,
        })
      }),
      http.get('/api/v1/barber/booking-options', () =>
        HttpResponse.json({
          services: [SERVICE],
          salons: [PRIMARY_OPTION, FOLLOWING_OPTION],
        })
      ),
      http.get('/api/v1/barber/clients', () => HttpResponse.json([])),
      http.get('/api/v1/barber/slots', ({ request }) => {
        const date = new URL(request.url).searchParams.get('date')

        return HttpResponse.json(
          date === '2026-11-09' ? PRIMARY_SLOTS : FOLLOWING_SLOTS
        )
      }),
      http.get(SCHEDULE_PATH, ({ request }) => {
        scheduleRequests.push(request.url)

        return HttpResponse.json(SCHEDULE)
      })
    )
  })

  afterEach(() => {
    vi.useRealTimers()
  })

  it('запрашивает расписание на «Сегодня» и «Ближайших» одним окном вокруг горизонта', async () => {
    const user = userEvent.setup()

    renderPage()

    await screen.findByRole('tab', { name: 'Ближайшие' })
    await waitFor(() => expect(scheduleRequests).toHaveLength(1))

    const url = new URL(scheduleRequests[0])

    expect(url.pathname).toBe(SCHEDULE_PATH)
    expect(url.searchParams.get('from')).toBe('2026-11-07')
    expect(url.searchParams.get('to')).toBe('2027-02-08')

    await user.click(screen.getByRole('tab', { name: 'Ближайшие' }))
    await screen.findByRole('button', {
      name: 'Занять время с 00:00 до 23:00',
    })

    // Расписание уже загружено для «Сегодня»: переключение вкладки не повторяет запрос.
    expect(scheduleRequests).toHaveLength(1)
  })

  it('ведущее окно открывает запись с датой, временем и салоном записи-якоря', async () => {
    const user = userEvent.setup()

    renderPage()
    await openUpcoming(user)

    // Окно до a — с начала рабочего дня Москвы до 23:00 местного времени.
    await user.click(
      await screen.findByRole('button', {
        name: 'Занять время с 00:00 до 23:00',
      })
    )

    await screen.findByRole('dialog')

    expect(await screen.findByLabelText('Дата')).toHaveValue('2026-11-09')
    expect(
      await screen.findByRole('combobox', { name: 'Салон' })
    ).toHaveValue(PRIMARY_OPTION.salonId)
    expect(
      screen.getByText('Время — местное для салона «Салон на Тверской».')
    ).toBeVisible()

    await expectPreferredSlot(
      user,
      /^00:00/,
      '2026-11-08T21:00:00.000Z'
    )
  })

  it('внутреннее окно открывает запись с датой, временем и салоном следующей записи', async () => {
    const user = userEvent.setup()

    renderPage()
    await openUpcoming(user)

    // Окно между a и b: 10 ноября, 01:30–02:00 в поясе салона.
    await user.click(
      await screen.findByRole('button', {
        name: 'Занять время с 01:30 до 02:00',
      })
    )

    await screen.findByRole('dialog')

    // Дата — не сегодняшняя (9 ноября), а день салона следующей записи.
    expect(await screen.findByLabelText('Дата')).toHaveValue('2026-11-10')
    // И не основной салон «Салон на Тверской».
    expect(
      await screen.findByRole('combobox', { name: 'Салон' })
    ).toHaveValue(FOLLOWING_OPTION.salonId)
    expect(
      screen.getByText('Время — местное для салона «Салон на Ленина».')
    ).toBeVisible()

    await expectPreferredSlot(
      user,
      /^01:30/,
      '2026-11-09T20:30:00.000Z'
    )
  })

  it('хвостовое окно открывает запись с датой, временем и салоном последней записи дня', async () => {
    const user = userEvent.setup()

    renderPage()
    await openUpcoming(user)

    // Хвост после b: 10 ноября, 02:30–23:00 в поясе салона.
    await user.click(
      await screen.findByRole('button', {
        name: 'Занять время с 02:30 до 23:00',
      })
    )

    await screen.findByRole('dialog')

    expect(await screen.findByLabelText('Дата')).toHaveValue('2026-11-10')
    expect(
      await screen.findByRole('combobox', { name: 'Салон' })
    ).toHaveValue(FOLLOWING_OPTION.salonId)
    expect(
      screen.getByText('Время — местное для салона «Салон на Ленина».')
    ).toBeVisible()

    await expectPreferredSlot(
      user,
      /^02:30/,
      '2026-11-09T21:30:00.000Z'
    )
  })

  it('ручное «Обновить» на «Ближайших» перечитывает расписание', async () => {
    const user = userEvent.setup()

    renderPage()
    await openUpcoming(user)
    await screen.findByRole('button', {
      name: 'Занять время с 00:00 до 23:00',
    })

    expect(scheduleRequests).toHaveLength(1)

    await user.click(screen.getByRole('button', { name: 'Обновить' }))

    await waitFor(() => expect(scheduleRequests).toHaveLength(2))

    const url = new URL(scheduleRequests[1])

    expect(url.searchParams.get('from')).toBe('2026-11-07')
    expect(url.searchParams.get('to')).toBe('2027-02-08')
  })
})

describe('BarberCabinetPage: окна «Сегодня»', () => {
  let scheduleRequests: string[] = []
  const todayBooking = booking(
    'today',
    new Date(2026, 10, 9, 13, 0, 0, 0).toISOString(),
    new Date(2026, 10, 9, 13, 30, 0, 0).toISOString()
  )

  beforeEach(() => {
    vi.useFakeTimers({ toFake: ['Date'] })
    vi.setSystemTime(new Date(2026, 10, 9, 12, 0, 0, 0))
    scheduleRequests = []

    server.use(
      http.get('/api/v1/barber/bookings', ({ request }) => {
        const scope = new URL(request.url).searchParams.get('scope')

        return HttpResponse.json({
          items: scope === 'upcoming' ? [todayBooking] : [],
          nextCursor: null,
        })
      }),
      http.get('/api/v1/barber/booking-options', () =>
        HttpResponse.json({
          services: [SERVICE],
          salons: [PRIMARY_OPTION, FOLLOWING_OPTION],
        })
      ),
      http.get('/api/v1/barber/clients', () => HttpResponse.json([])),
      http.get('/api/v1/barber/slots', ({ request }) => {
        const date = new URL(request.url).searchParams.get('date')

        return HttpResponse.json(
          date === '2026-11-09' ? PRIMARY_SLOTS : FOLLOWING_SLOTS
        )
      }),
      http.get(SCHEDULE_PATH, ({ request }) => {
        scheduleRequests.push(request.url)

        return HttpResponse.json(SCHEDULE)
      })
    )
  })

  afterEach(() => {
    vi.useRealTimers()
  })

  it('запрашивает расписание на «Сегодня» и рисует окна до и после записи', async () => {
    renderPage()

    const list = await screen.findByRole('list', {
      name: 'Расписание на сегодня',
    })

    await waitFor(() => expect(scheduleRequests).toHaveLength(1))
    await waitFor(() => {
      expect(
        within(list).getAllByRole('button', { name: /^Занять время с / })
      ).toHaveLength(2)
    })

    const rows = within(list).getAllByRole('listitem')

    expect(
      rows.map((row) =>
        row.hasAttribute('data-gap-row')
          ? 'gap'
          : row.getAttribute('data-booking-id')
      )
    ).toStrictEqual(['gap', 'today', 'gap'])
    expect(
      within(list).getAllByRole('button', { name: /^Занять время с / })
    ).toHaveLength(2)
  })

  it('окно «Сегодня» открывает запись с датой и салоном записи-якоря', async () => {
    const user = userEvent.setup()

    renderPage()

    const list = await screen.findByRole('list', {
      name: 'Расписание на сегодня',
    })
    await waitFor(() => {
      expect(
        within(list).getAllByRole('button', { name: /^Занять время с / })
      ).toHaveLength(2)
    })
    const gapButtons = within(list).getAllByRole('button', {
      name: /^Занять время с /,
    })

    await user.click(gapButtons[0])
    await screen.findByRole('dialog')

    expect(await screen.findByLabelText('Дата')).toHaveValue(
      salonDayKey(todayBooking.startAt, 'Asia/Yekaterinburg')
    )
    expect(
      await screen.findByRole('combobox', { name: 'Салон' })
    ).toHaveValue(FOLLOWING_OPTION.salonId)
  })

  it('ручное «Обновить» на «Сегодня» перечитывает расписание', async () => {
    const user = userEvent.setup()

    renderPage()
    await screen.findByRole('list', { name: 'Расписание на сегодня' })
    await waitFor(() => expect(scheduleRequests).toHaveLength(1))

    await user.click(screen.getByRole('button', { name: 'Обновить' }))

    await waitFor(() => expect(scheduleRequests).toHaveLength(2))
  })
})
