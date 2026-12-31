import { StrictMode } from 'react'

import {
  fireEvent,
  render,
  screen,
  waitFor,
  within,
} from '@testing-library/react'
import userEvent, { type UserEvent } from '@testing-library/user-event'
import { http, HttpResponse } from 'msw'
import { describe, expect, it } from 'vitest'

import { BarberSlots } from '@/components/barber/barber-slots'
import { SessionContext, type SessionContextValue } from '@/hooks/use-session'
import type { BarberBookingPrefill } from '@/lib/barber-booking-prefill'
import {
  addDays,
  todayInTimeZone,
  type BarberSlot,
} from '@/lib/barber-slots'
import type { BarberProfile, BarberProfileService } from '@/lib/catalog'
import { testUser } from '@/test/msw/handlers'
import { countRequests, recordRequests } from '@/test/msw/requests'
import { server } from '@/test/msw/server'

const PROFILE_ID = '11111111-1111-4111-8111-111111111111'
const USER_ID = '22222222-2222-4222-8222-222222222222'
const SALON_ID = '33333333-3333-4333-8333-333333333333'
const STUDIO_ID = '44444444-4444-4444-8444-444444444444'

const PROFILE: BarberProfile = {
  id: PROFILE_ID,
  userId: USER_ID,
  avatarUrl: null,
  displayName: 'Тимур Барберов',
  phoneNumber: '+79991234567',
  telegramUsername: null,
  isTelegramUsernameVerified: false,
  maxUsername: null,
  grade: 'SeniorBarber',
  bio: null,
  yearsOfExperience: 8,
  languages: ['Ru'],
  certificatesAndTraining: [],
  rating: null,
  reviewsCount: 0,
  achievements: [],
  paymentMethods: [],
  communicationFormat: [],
  goodies: [],
  additionalServices: [],
  latePolicy: '',
  bufferMinutes: 0,
  isActive: true,
  isVerified: true,
  services: [],
  salons: [],
  specializations: [],
  photos: [],
}

const SALON = {
  id: '55555555-5555-4555-8555-555555555555',
  salonId: SALON_ID,
  name: 'Барбершоп на Ленина',
  address: 'ул. Ленина, 1',
  city: 'Екатеринбург',
  country: 'Россия',
  timeZoneId: 'Asia/Yekaterinburg',
  kind: 'Salon' as const,
  isPrimary: true,
  workingSchedules: [],
}

const STUDIO = {
  ...SALON,
  id: '66666666-6666-4666-8666-666666666666',
  salonId: STUDIO_ID,
  name: 'Кабинет на Мира',
  kind: 'SoloStudio' as const,
  isPrimary: false,
}

const SLOTS = {
  barberProfileId: PROFILE_ID,
  salonId: SALON_ID,
  barberServiceId: null,
  hairServiceId: null,
  date: '2026-11-05',
  timeZoneId: 'Asia/Yekaterinburg',
  dayStart: '2026-11-05T00:00:00Z',
  dayEnd: '2026-11-05T23:59:59Z',
  durationMinutes: 30,
  isWorkingDay: true,
  slots: [],
}

/**
 * Прайс для группировки: две активные услуги «Барберинга», одна активная
 * «Бороды» и одна выключенная «Афро». Выключенная специализация сортировалась бы
 * первой, поэтому её отсутствие видно и по группам, и по строкам.
 */
const SERVICES: BarberProfileService[] = [
  {
    barberServiceId: 'barber-service-fade',
    hairServiceId: 'hair-service-fade',
    name: 'Фейд',
    category: 'Haircut',
    specializationId: 'specialization-barbering',
    specializationName: 'Барберинг',
    defaultDurationMinutes: 45,
    price: 1500,
    durationMinutes: 45,
    isActive: true,
  },
  {
    barberServiceId: 'barber-service-beard',
    hairServiceId: 'hair-service-beard',
    name: 'Оформление бороды',
    category: 'Beard',
    specializationId: 'specialization-beard',
    specializationName: 'Борода',
    defaultDurationMinutes: 30,
    price: 800,
    durationMinutes: 30,
    isActive: true,
  },
  {
    barberServiceId: 'barber-service-classic',
    hairServiceId: 'hair-service-classic',
    name: 'Стрижка',
    category: 'Haircut',
    specializationId: 'specialization-barbering',
    specializationName: 'Барберинг',
    defaultDurationMinutes: 45,
    price: 1200,
    durationMinutes: 45,
    isActive: true,
  },
  {
    barberServiceId: 'barber-service-afro',
    hairServiceId: 'hair-service-afro',
    name: 'Афрокудри',
    category: 'Other',
    specializationId: 'specialization-afro',
    specializationName: 'Афро',
    defaultDurationMinutes: 60,
    price: 2000,
    durationMinutes: 60,
    isActive: false,
  },
]

/**
 * «Свободное время» без места приёма.
 *
 * Раньше секция молча исчезала (`return null`); теперь клиент видит объяснение,
 * а `/slots` не запрашивается вовсе — записываться некуда.
 */describe('BarberSlots без места приёма', () => {
  it('показывает объяснение и не запрашивает /slots', () => {
    const requests = recordRequests()

    render(<BarberSlots profile={PROFILE} />)

    expect(
      screen.getByRole('heading', { level: 2, name: 'Свободное время' })
    ).toBeInTheDocument()
    expect(
      screen.getByText(/Мастер пока не указал место приёма/)
    ).toBeInTheDocument()
    expect(
      screen.getByText(/Онлайн-запись появится, когда место будет добавлено/)
    ).toBeInTheDocument()
    expect(
      screen.queryByRole('button', { name: /Записаться/ })
    ).not.toBeInTheDocument()
    expect(requests).toStrictEqual([])
  })
})

describe('BarberSlots, подпись места в селекте', () => {
  it('показывает «Название · Тип» при нескольких местах', async () => {
    server.use(
      http.get(`/api/v1/barbers/${PROFILE_ID}/slots`, () =>
        HttpResponse.json(SLOTS)
      )
    )

    render(
      <BarberSlots profile={{ ...PROFILE, salons: [SALON, STUDIO] }} />
    )

    const select = screen.getByRole('combobox', { name: 'Салон' })

    expect(select).toBeInTheDocument()
    expect(
      screen.getByRole('option', { name: 'Барбершоп на Ленина · Салон' })
    ).toBeInTheDocument()
    expect(
      screen.getByRole('option', { name: 'Кабинет на Мира · Кабинет' })
    ).toBeInTheDocument()
  })
})

/**
 * «Услуга» сгруппирована по специализациям: нативный `<optgroup>` легче
 * просмотреть, чем плоский прайс. Выбранное значение — по-прежнему
 * `hairServiceId`, а «Любая услуга» стоит вне групп.
 */
describe('BarberSlots, группировка услуг', () => {
  it('раскладывает активные услуги по <optgroup>: группы по алфавиту, строки в порядке API', async () => {
    server.use(
      http.get(`/api/v1/barbers/${PROFILE_ID}/slots`, () =>
        HttpResponse.json(SLOTS)
      )
    )

    render(
      <BarberSlots
        profile={{ ...PROFILE, salons: [SALON], services: SERVICES }}
      />
    )

    // Ответ /slots обновляет состояние: дожидаемся его внутри act(), иначе
    // получили бы предупреждение о состоянии вне act().
    expect(
      await screen.findByText('Выберите услугу, чтобы записаться.')
    ).toBeInTheDocument()

    const select = screen.getByRole('combobox', { name: 'Услуга' })
    const groups = within(select).getAllByRole('group')

    // «Афро» — выключенная услуга: её группы в селекте нет, хотя по алфавиту
    // она стояла бы первой.
    expect(groups.map((group) => group.getAttribute('label'))).toStrictEqual([
      'Барберинг',
      'Борода',
    ])

    const labelsIn = (label: string): (string | null)[] =>
      within(within(select).getByRole('group', { name: label }))
        .getAllByRole('option')
        .map((option) => option.textContent)

    // «Фейд» идёт раньше «Стрижки» в ответе API, хотя по алфавиту наоборот.
    expect(labelsIn('Барберинг')).toStrictEqual(['Фейд', 'Стрижка'])
    expect(labelsIn('Борода')).toStrictEqual(['Оформление бороды'])

    expect(
      within(select).queryByRole('option', { name: 'Афрокудри' })
    ).not.toBeInTheDocument()
    expect(
      within(select).queryByRole('group', { name: 'Афро' })
    ).not.toBeInTheDocument()

    const options = within(select).getAllByRole('option')

    // Первый пункт — «Любая услуга», и он не входит ни в одну группу.
    expect(options[0]).toHaveTextContent('Любая услуга')
    expect(options[0]).toHaveAttribute('value', '')
    expect(options[0].closest('optgroup')).toBeNull()
    expect(options.map((option) => option.getAttribute('value'))).toStrictEqual(
      ['', 'hair-service-fade', 'hair-service-classic', 'hair-service-beard']
    )
  })
})

const SESSION: SessionContextValue = {
  status: 'authenticated',
  user: testUser,
  signIn: async () => testUser,
  signOut: async () => {},
  retrySession: () => {},
}

const SERVICE_A = SERVICES[0]
const SERVICE_B = SERVICES[2]

/** Слот 5 ноября по Екатеринбургу (UTC+5): `14` → 14:00 местного. */
function localSlot(hours: number, minutes = 0, duration = 30): BarberSlot {
  const start = Date.UTC(2026, 10, 5, hours - 5, minutes, 0)

  return {
    startAt: new Date(start).toISOString(),
    endAt: new Date(start + duration * 60_000).toISOString(),
  }
}

/**
 * Сетка зависит от услуги: у «Стрижки» свои слоты и длительность, у «Фейда» —
 * всегда 14:00 и 14:30. Остальные запросы (без услуги) отдают пустой день.
 */
function useSlotsForServices(secondSlots: BarberSlot[]) {
  server.use(
    http.get(`/api/v1/barbers/${PROFILE_ID}/slots`, ({ request }) => {
      const hairServiceId = new URL(request.url).searchParams.get(
        'hairServiceId'
      )
      const service =
        hairServiceId === SERVICE_B.hairServiceId
          ? SERVICE_B
          : hairServiceId === SERVICE_A.hairServiceId
            ? SERVICE_A
            : null

      if (service === null) {
        return HttpResponse.json({ ...SLOTS, slots: [] })
      }

      const isSecond = service === SERVICE_B

      return HttpResponse.json({
        ...SLOTS,
        barberServiceId: service.barberServiceId,
        hairServiceId: service.hairServiceId,
        durationMinutes: isSecond ? 60 : 45,
        slots: isSecond
          ? secondSlots
          : [localSlot(14), localSlot(14, 30)],
      })
    })
  )
}

function renderSection() {
  return render(
    <SessionContext.Provider value={SESSION}>
      <BarberSlots
        profile={{
          ...PROFILE,
          salons: [SALON],
          services: [SERVICE_A, SERVICE_B],
        }}
      />
    </SessionContext.Provider>
  )
}

async function openFirstSlot(): Promise<UserEvent> {
  const user = userEvent.setup()

  renderSection()

  await user.selectOptions(
    screen.getByRole('combobox', { name: 'Услуга' }),
    SERVICE_A.hairServiceId
  )
  await user.click(await screen.findByRole('radio', { name: /^14:00/ }))
  await screen.findByRole('heading', { name: 'Запись на приём' })

  return user
}

describe('BarberSlots: смена услуги сохраняет выбранное время', () => {
  it('восстанавливает 14:00 и отправляет POST с новой услугой', async () => {
    useSlotsForServices([localSlot(14), localSlot(14, 30)])

    const slotsRequests = countRequests(
      `/api/v1/barbers/${PROFILE_ID}/slots`
    )
    let body: Record<string, unknown> | null = null

    server.use(
      http.post('/api/v1/bookings', async ({ request }) => {
        body = (await request.json()) as Record<string, unknown>

        return HttpResponse.json(
          { id: '77777777-7777-4777-8777-777777777777' },
          { status: 201 }
        )
      })
    )

    const user = await openFirstSlot()

    await user.selectOptions(
      screen.getByRole('combobox', { name: 'Услуга' }),
      SERVICE_B.hairServiceId
    )

    expect(await screen.findByRole('radio', { name: /^14:00/ })).toBeChecked()
    expect(
      screen.getByRole('heading', { name: 'Запись на приём' })
    ).toBeInTheDocument()

    await user.click(screen.getByRole('button', { name: 'Записаться' }))

    await waitFor(() => expect(body).not.toBeNull())
    expect(body).toMatchObject({
      barberServiceId: SERVICE_B.barberServiceId,
      startAt: localSlot(14).startAt,
    })

    // Ответ `201` запускает перечитывание слотов: дожидаемся его, иначе запрос
    // переживёт тест и после `resetHandlers` попадёт в следующий.
    await waitFor(() => expect(slotsRequests()).toBeGreaterThanOrEqual(4))
  })

  it('если 14:00 пропало — подсказка и кнопка открывают ближайший слот', async () => {
    useSlotsForServices([localSlot(14, 30), localSlot(15)])

    const user = await openFirstSlot()

    await user.selectOptions(
      screen.getByRole('combobox', { name: 'Услуга' }),
      SERVICE_B.hairServiceId
    )

    expect(
      await screen.findByText(
        'Время 14:00 не подходит для услуги „Стрижка“ (60 мин). Ближайшее свободное — 14:30.'
      )
    ).toBeInTheDocument()
    expect(
      screen.queryByRole('heading', { name: 'Запись на приём' })
    ).not.toBeInTheDocument()

    await user.click(screen.getByRole('button', { name: 'Выбрать 14:30' }))

    expect(
      await screen.findByRole('heading', { name: 'Запись на приём' })
    ).toBeInTheDocument()
    expect(screen.getByRole('radio', { name: /^14:30/ })).toBeChecked()
  })

  it('смена даты по-прежнему сбрасывает выбор без подсказки', async () => {
    useSlotsForServices([localSlot(14), localSlot(14, 30)])

    await openFirstSlot()
    const tomorrow = addDays(todayInTimeZone(SALON.timeZoneId), 1)

    fireEvent.change(screen.getByLabelText('Дата'), {
      target: { value: tomorrow },
    })

    expect(
      screen.queryByRole('heading', { name: 'Запись на приём' })
    ).not.toBeInTheDocument()
    expect(screen.queryByText(/не подходит/)).not.toBeInTheDocument()

    expect(await screen.findByRole('radio', { name: /^14:00/ })).not.toBeChecked()
  })
})

/**
 * Подстановка из поиска: дата, услуга и слот приходят в карточку из выдачи.
 *
 * Время слотов считается в поясе салона, поэтому даты теста динамические:
 * подстановка не должна отвергнуть «завтра» как прошлое.
 */
const PREFILL_DATE = addDays(todayInTimeZone(SALON.timeZoneId), 1)

/** Слот на конкретную локальную дату салона: Екатеринбург — постоянный UTC+5. */
function slotOn(date: string, hours: number, minutes = 0): BarberSlot {
  const [year, month, day] = date.split('-').map(Number)
  const start = Date.UTC(year, month - 1, day, hours - 5, minutes, 0)

  return {
    startAt: new Date(start).toISOString(),
    endAt: new Date(start + 30 * 60_000).toISOString(),
  }
}

/**
 * Ответ `/slots` для подстановки: мастер оказывает только `SERVICE_A`, слоты
 * строятся на запрошенную дату. Без услуги сетка пуста — как у сервера.
 */
function useSlotsForPrefill(slotsForDate: (date: string) => BarberSlot[]) {
  server.use(
    http.get(`/api/v1/barbers/${PROFILE_ID}/slots`, ({ request }) => {
      const url = new URL(request.url)
      const date = url.searchParams.get('date') ?? PREFILL_DATE
      const hairServiceId = url.searchParams.get('hairServiceId')
      const service =
        hairServiceId === SERVICE_A.hairServiceId ? SERVICE_A : null

      return HttpResponse.json({
        ...SLOTS,
        date,
        barberServiceId: service?.barberServiceId ?? null,
        hairServiceId: service?.hairServiceId ?? null,
        slots: service === null ? [] : slotsForDate(date),
      })
    })
  )
}

function renderWithPrefill(
  prefill: BarberBookingPrefill,
  options: { strict?: boolean } = {}
) {
  const tree = (
    <SessionContext.Provider value={SESSION}>
      <BarberSlots
        profile={{
          ...PROFILE,
          salons: [SALON],
          services: [SERVICE_A, SERVICE_B],
        }}
        prefill={prefill}
      />
    </SessionContext.Provider>
  )

  return render(options.strict ? <StrictMode>{tree}</StrictMode> : tree)
}

describe('BarberSlots: подстановка из поиска', () => {
  it('заполняет дату, услугу и выбирает слот, как ручной клик', async () => {
    useSlotsForPrefill((date) => [
      slotOn(date, 14),
      slotOn(date, 14, 30),
      slotOn(date, 15),
    ])

    renderWithPrefill(
      {
        date: PREFILL_DATE,
        time: '14:30',
        serviceId: SERVICE_A.hairServiceId,
      },
      { strict: true }
    )

    expect(
      await screen.findByRole('heading', { name: 'Запись на приём' })
    ).toBeInTheDocument()
    expect(screen.getByLabelText('Дата')).toHaveValue(PREFILL_DATE)
    expect(screen.getByRole('combobox', { name: 'Услуга' })).toHaveValue(
      SERVICE_A.hairServiceId
    )
    expect(screen.getByRole('radio', { name: /^14:30/ })).toBeChecked()
    // Тот же результат, что у ручного выбора: панель и кнопка записи на месте.
    expect(
      screen.getByRole('button', { name: 'Записаться' })
    ).toBeInTheDocument()
  })

  it('без точного времени выбирает первый слот позже', async () => {
    useSlotsForPrefill((date) => [
      slotOn(date, 14),
      slotOn(date, 14, 30),
      slotOn(date, 15),
    ])

    renderWithPrefill({
      date: PREFILL_DATE,
      time: '14:15',
      serviceId: SERVICE_A.hairServiceId,
    })

    expect(
      await screen.findByRole('heading', { name: 'Запись на приём' })
    ).toBeInTheDocument()
    expect(screen.getByRole('radio', { name: /^14:30/ })).toBeChecked()
  })

  it('если позже времени слотов нет — первый слот дня', async () => {
    useSlotsForPrefill((date) => [slotOn(date, 14), slotOn(date, 14, 30)])

    renderWithPrefill({
      date: PREFILL_DATE,
      time: '18:00',
      serviceId: SERVICE_A.hairServiceId,
    })

    expect(
      await screen.findByRole('heading', { name: 'Запись на приём' })
    ).toBeInTheDocument()
    expect(screen.getByRole('radio', { name: /^14:00/ })).toBeChecked()
  })

  it('пустой день не выбирает слот и оставляет пустое состояние', async () => {
    useSlotsForPrefill(() => [])

    renderWithPrefill({
      date: PREFILL_DATE,
      time: '14:30',
      serviceId: SERVICE_A.hairServiceId,
    })

    expect(
      (await screen.findAllByText('Свободного времени на этот день нет.'))
        .length
    ).toBeGreaterThan(0)
    expect(
      screen.queryByRole('heading', { name: 'Запись на приём' })
    ).not.toBeInTheDocument()
  })

  it('несуществующую услугу мастера не выбирает и слот не подставляет', async () => {
    useSlotsForPrefill((date) => [slotOn(date, 14, 30)])

    renderWithPrefill({
      date: PREFILL_DATE,
      time: '14:30',
      serviceId: 'eeeeeeee-eeee-4eee-8eee-eeeeeeeeeeee',
    })

    expect(
      await screen.findByText('Выберите услугу, чтобы записаться.')
    ).toBeInTheDocument()
    expect(screen.getByRole('combobox', { name: 'Услуга' })).toHaveValue('')
    expect(
      screen.queryByRole('heading', { name: 'Запись на приём' })
    ).not.toBeInTheDocument()
  })

  it('прошлую дату заменяет сегодняшней и выбирает слот по времени', async () => {
    useSlotsForPrefill((date) => [slotOn(date, 14, 30)])

    renderWithPrefill({
      date: '2020-01-01',
      time: '14:30',
      serviceId: SERVICE_A.hairServiceId,
    })

    expect(
      await screen.findByRole('heading', { name: 'Запись на приём' })
    ).toBeInTheDocument()
    expect(screen.getByLabelText('Дата')).toHaveValue(
      todayInTimeZone(SALON.timeZoneId)
    )
    expect(screen.getByRole('radio', { name: /^14:30/ })).toBeChecked()
  })

  it('после сброса выбора подстановка не возвращается', async () => {
    useSlotsForPrefill((date) => [slotOn(date, 14), slotOn(date, 14, 30)])

    renderWithPrefill({
      date: PREFILL_DATE,
      time: '14:30',
      serviceId: SERVICE_A.hairServiceId,
    })

    expect(
      await screen.findByRole('heading', { name: 'Запись на приём' })
    ).toBeInTheDocument()

    const user = userEvent.setup()
    await user.click(
      screen.getByRole('button', { name: 'Выбрать другое время' })
    )

    // Перезапрос слотов прошёл, но подстановка уже израсходована.
    expect(
      await screen.findByRole('radio', { name: /^14:30/ })
    ).not.toBeChecked()
    expect(
      screen.queryByRole('heading', { name: 'Запись на приём' })
    ).not.toBeInTheDocument()
  })

  it('без подстановки оставляет сегодня и «Любую услугу»', async () => {
    useSlotsForPrefill((date) => [slotOn(date, 14)])

    renderWithPrefill({ date: '', time: '', serviceId: '' })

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
