import { render, screen } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import { http, HttpResponse } from 'msw'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'

import { SessionContext, type SessionContextValue } from '@/hooks/use-session'
import type { BarberBooking } from '@/lib/barber-bookings'
import { BarberCabinetPage } from '@/pages/barber-cabinet-page'
import { server } from '@/test/msw/server'

/**
 * Кабинет барбера: окно «Ближайших» открывает ручную запись с датой и салоном
 * следующей записи. Проверяется связка страницы: клик по окну → диалог.
 */

const BARBER = {
  id: '33333333-3333-4333-8333-333333333333',
  email: 'barber@barbersearch.test',
  role: 'Barber',
  barberProfileId: '44444444-4444-4444-8444-444444444444',
  isEmailVerified: true,
} as const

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

const FOLLOWING_SALON = {
  name: FOLLOWING_OPTION.name,
  address: FOLLOWING_OPTION.address,
  city: FOLLOWING_OPTION.city,
  timeZoneId: FOLLOWING_OPTION.timeZoneId,
}

const booking = (
  id: string,
  startAt: string,
  endAt: string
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
  salon: FOLLOWING_SALON,
})

// 10 ноября 01:00–02:30 в Екатеринбурге, «сейчас» — 9 ноября 00:00 там же.
const ITEMS = [
  booking(
    'a',
    '2026-11-09T20:00:00.000Z',
    '2026-11-09T20:30:00.000Z'
  ),
  booking(
    'b',
    '2026-11-09T21:00:00.000Z',
    '2026-11-09T21:30:00.000Z'
  ),
]

describe('BarberCabinetPage: окно «Ближайших»', () => {
  beforeEach(() => {
    vi.useFakeTimers({ toFake: ['Date'] })
    vi.setSystemTime(new Date('2026-11-08T19:00:00.000Z'))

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
          services: [],
          salons: [PRIMARY_OPTION, FOLLOWING_OPTION],
        })
      ),
      http.get('/api/v1/barber/clients', () => HttpResponse.json([]))
    )
  })

  afterEach(() => {
    vi.useRealTimers()
  })

  it('клик по окну открывает запись с датой и салоном следующей записи', async () => {
    const user = userEvent.setup()

    render(
      <SessionContext.Provider value={sessionValue}>
        <BarberCabinetPage />
      </SessionContext.Provider>
    )

    await user.click(
      await screen.findByRole('tab', { name: 'Ближайшие' })
    )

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
  })
})
