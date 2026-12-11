import { render, screen, waitFor } from '@testing-library/react'
import { http, HttpResponse } from 'msw'
import { afterEach, describe, expect, it } from 'vitest'

import { SessionProvider } from '@/components/session-provider'
import { SessionContext, type SessionContextValue } from '@/hooks/use-session'
import { buildBarberPrefillQuery } from '@/lib/barber-booking-prefill'
import { barberPath } from '@/lib/barber-path'
import { addDays, todayInTimeZone, type BarberSlot } from '@/lib/barber-slots'
import type { BarberProfile } from '@/lib/catalog'
import { BarberPage } from '@/pages/barber-page'
import { testBarberProfile, testUser } from '@/test/msw/handlers'
import { server } from '@/test/msw/server'

/**
 * Порядок секций публичной карточки. Отзывов у профиля в этом тесте нет,
 * поэтому страница не делает лишних запросов и проверяется на общих
 * MSW-обработчиках — без отдельной сети и тяжёлой обвязки.
 */
describe('BarberPage: порядок секций', () => {
  it('ставит «Специализации» между «О мастере» и «Услугами»', async () => {
    server.use(
      http.get('/api/v1/barbers/:id', () =>
        HttpResponse.json({ ...testBarberProfile, reviewsCount: 0 })
      )
    )

    render(
      <SessionProvider>
        <BarberPage id={testBarberProfile.id} />
      </SessionProvider>
    )

    // Ждём готовый профиль: до ответа секций ещё нет.
    expect(
      await screen.findByRole('region', { name: 'Специализации' })
    ).toBeInTheDocument()

    const names = screen
      .getAllByRole('region')
      .map((region) => region.querySelector('h2')?.textContent)

    expect(names).toStrictEqual([
      'Свободное время',
      'О мастере',
      'Специализации',
      'Услуги',
      'Отзывы',
      'Салоны',
    ])
  })
})

/**
 * Подстановка поиска в карточке: дата, время и услуга приходят в query,
 * читаются до загрузки профиля и сразу вырезаются из адреса.
 */
const SALON = {
  id: '55555555-5555-4555-8555-555555555555',
  salonId: '33333333-3333-4333-8333-333333333333',
  name: 'Барбершоп на Ленина',
  address: 'ул. Ленина, 1',
  city: 'Екатеринбург',
  country: 'Россия',
  timeZoneId: 'Asia/Yekaterinburg',
  kind: 'Salon' as const,
  isPrimary: true,
  workingSchedules: [],
}

const SERVICE = testBarberProfile.services[0]

/** Свой id: кэш публичного профиля общий, и первый тест уже запомнил профиль без мест. */
const PROFILE_ID = '9f000000-0000-4000-8000-000000000001'

const PROFILE: BarberProfile = {
  ...testBarberProfile,
  id: PROFILE_ID,
  reviewsCount: 0,
  salons: [SALON],
}

const PREFILL_DATE = addDays(todayInTimeZone(SALON.timeZoneId), 1)
const PREFILL_QUERY = buildBarberPrefillQuery({
  date: PREFILL_DATE,
  time: '14:30',
  hairServiceId: SERVICE.hairServiceId,
})

const SESSION: SessionContextValue = {
  status: 'authenticated',
  user: testUser,
  signIn: async () => testUser,
  signOut: async () => {},
  retrySession: () => {},
}

/** Слот на локальную дату салона: Екатеринбург — постоянный UTC+5. */
function slotOn(date: string, hours: number, minutes = 0): BarberSlot {
  const [year, month, day] = date.split('-').map(Number)
  const start = Date.UTC(year, month - 1, day, hours - 5, minutes, 0)

  return {
    startAt: new Date(start).toISOString(),
    endAt: new Date(start + 30 * 60_000).toISOString(),
  }
}

/** Слоты отдают только для выбранной услуги: без неё сетка пуста. */
function usePageHandlers() {
  server.use(
    http.get('/api/v1/barbers/:id', () => HttpResponse.json(PROFILE)),
    http.get('/api/v1/barbers/:id/slots', ({ request }) => {
      const url = new URL(request.url)
      const date = url.searchParams.get('date')
      const hairServiceId = url.searchParams.get('hairServiceId')
      const isService = hairServiceId === SERVICE.hairServiceId

      return HttpResponse.json({
        barberProfileId: PROFILE.id,
        salonId: SALON.salonId,
        barberServiceId: isService ? SERVICE.barberServiceId : null,
        hairServiceId: isService ? SERVICE.hairServiceId : null,
        date: date ?? PREFILL_DATE,
        timeZoneId: SALON.timeZoneId,
        dayStart: `${date ?? PREFILL_DATE}T00:00:00Z`,
        dayEnd: `${date ?? PREFILL_DATE}T23:59:59Z`,
        durationMinutes: 45,
        isWorkingDay: true,
        slots: isService ? [slotOn(date ?? PREFILL_DATE, 14, 30)] : [],
      })
    })
  )
}

function setLocation(search: string) {
  window.history.replaceState(null, '', `${barberPath(PROFILE.id)}${search}`)
}

function renderPage() {
  return render(
    <SessionContext.Provider value={SESSION}>
      <BarberPage id={PROFILE.id} />
    </SessionContext.Provider>
  )
}

describe('BarberPage: подстановка из поиска', () => {
  afterEach(() => {
    window.history.replaceState(null, '', '/')
  })

  it('выбирает слот из query и вырезает параметры из адреса', async () => {
    usePageHandlers()
    setLocation(PREFILL_QUERY)

    renderPage()

    expect(
      await screen.findByRole('heading', { name: 'Запись на приём' })
    ).toBeInTheDocument()
    expect(screen.getByRole('radio', { name: /^14:30/ })).toBeChecked()
    expect(screen.getByRole('combobox', { name: 'Услуга' })).toHaveValue(
      SERVICE.hairServiceId
    )
    expect(screen.getByLabelText('Дата')).toHaveValue(PREFILL_DATE)
    expect(
      screen.getByRole('button', { name: 'Записаться' })
    ).toBeInTheDocument()

    // Параметры одноразовые: обновление страницы не применит подстановку снова.
    await waitFor(() => expect(window.location.search).toBe(''))
  })

  it('прямая ссылка без query оставляет карточку без подстановки', async () => {
    usePageHandlers()
    setLocation('')

    renderPage()

    expect(
      await screen.findByText('Выберите услугу, чтобы записаться.')
    ).toBeInTheDocument()
    expect(screen.getByLabelText('Дата')).toHaveValue(
      todayInTimeZone(SALON.timeZoneId)
    )
    expect(screen.getByRole('combobox', { name: 'Услуга' })).toHaveValue('')
    expect(
      screen.queryByRole('heading', { name: 'Запись на приём' })
    ).not.toBeInTheDocument()
  })
})
