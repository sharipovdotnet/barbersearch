import { describe, expect, it } from 'vitest'

import type { BarberBookingSalon } from '@/lib/barber-bookings'
import type { DayOfWeek } from '@/lib/barber-profile-labels'
import {
  WEEK_ORDER,
  type BarberSchedule,
  type BarberScheduleDay,
  type BarberScheduleSalon,
  type BarberScheduleTimeOff,
} from '@/lib/barber-schedule'
import {
  effectiveWorkingBlocks,
  matchScheduleSalon,
  weekdayOfSalonDate,
} from '@/lib/barber-upcoming-hours'

/**
 * Рабочие блоки краевых окон «Ближайших».
 *
 * Неделя, исключения и часы салона заданы локальным временем салона, а результат —
 * UTC-интервалами. Пояс в фикстурах — Екатеринбург (UTC+5), поэтому 09:00–18:00
 * салона — это 04:00–13:00 UTC; пояс машины, на которой идёт тест, не участвует.
 */

const SALON: BarberBookingSalon = {
  name: 'Барбершоп на Ленина',
  address: 'ул. Ленина, 1',
  city: 'Екатеринбург',
  timeZoneId: 'Asia/Yekaterinburg',
}

const MONDAY = '2026-11-09'
const TUESDAY = '2026-11-10'
const SUNDAY = '2026-11-15'

function day(
  dayOfWeek: DayOfWeek,
  overrides: Partial<Omit<BarberScheduleDay, 'dayOfWeek'>> = {}
): BarberScheduleDay {
  return {
    dayOfWeek,
    isDayOff: false,
    startTime: '09:00:00',
    endTime: '18:00:00',
    ...overrides,
  }
}

function week(
  build: (dayOfWeek: DayOfWeek) => Partial<Omit<BarberScheduleDay, 'dayOfWeek'>> = () => ({})
): BarberScheduleDay[] {
  return WEEK_ORDER.map((dayOfWeek) => day(dayOfWeek, build(dayOfWeek)))
}

function scheduleSalon(
  overrides: Partial<BarberScheduleSalon> = {}
): BarberScheduleSalon {
  return {
    salonId: 'salon-1',
    name: SALON.name,
    city: SALON.city,
    timeZoneId: SALON.timeZoneId,
    isPrimary: true,
    kind: 'Salon',
    workingHours: [],
    weekly: week(),
    exceptions: [],
    ...overrides,
  }
}

function schedule(
  options: {
    salon?: Partial<BarberScheduleSalon>
    salons?: BarberScheduleSalon[]
    timeOffs?: BarberScheduleTimeOff[]
  } = {}
): BarberSchedule {
  return {
    barberProfileId: 'barber-1',
    salons: options.salons ?? [scheduleSalon(options.salon)],
    timeOffs: options.timeOffs ?? [],
  }
}

const BLOCK_0900_1800 = [
  {
    startAt: '2026-11-09T04:00:00.000Z',
    endAt: '2026-11-09T13:00:00.000Z',
  },
]

describe('weekdayOfSalonDate', () => {
  it('считает день недели по календарной дате, не по поясу машины', () => {
    expect(weekdayOfSalonDate(MONDAY)).toBe('Monday')
    expect(weekdayOfSalonDate('2026-11-08')).toBe('Sunday')
    expect(weekdayOfSalonDate('2026-11-14')).toBe('Saturday')
  })

  it('невалидная дата даёт null', () => {
    expect(weekdayOfSalonDate('2026-02-30')).toBeNull()
    expect(weekdayOfSalonDate('2026-11-9')).toBeNull()
    expect(weekdayOfSalonDate('not-a-date')).toBeNull()
  })
})

describe('matchScheduleSalon', () => {
  it('находит салон по точному совпадению имени, города и пояса', () => {
    const value = schedule()

    expect(matchScheduleSalon(value, SALON)).toBe(value.salons[0])
  })

  it('без расписания или при любом несовпадении отдаёт null', () => {
    expect(matchScheduleSalon(null, SALON)).toBeNull()
    expect(matchScheduleSalon(undefined, SALON)).toBeNull()
    expect(
      matchScheduleSalon(schedule({ salon: { name: 'Другой салон' } }), SALON)
    ).toBeNull()
    expect(
      matchScheduleSalon(schedule({ salon: { city: 'Москва' } }), SALON)
    ).toBeNull()
    expect(
      matchScheduleSalon(schedule({ salon: { timeZoneId: 'UTC' } }), SALON)
    ).toBeNull()
  })

  it('при двух одинаковых совпадениях не угадывает салон', () => {
    const value = schedule({
      salons: [
        scheduleSalon({ salonId: 'salon-1' }),
        scheduleSalon({ salonId: 'salon-2', isPrimary: false }),
      ],
    })

    expect(matchScheduleSalon(value, SALON)).toBeNull()
  })
})

describe('effectiveWorkingBlocks', () => {
  it('переводит недельный рабочий день салона в UTC-блок', () => {
    expect(effectiveWorkingBlocks(schedule(), SALON, MONDAY)).toStrictEqual(
      BLOCK_0900_1800
    )
  })

  it('недельный выходной — разрешённый закрытый день', () => {
    const value = schedule({
      salon: {
        weekly: week((dayOfWeek) =>
          dayOfWeek === 'Monday'
            ? { isDayOff: true, startTime: '00:00:00', endTime: '00:00:00' }
            : {}
        ),
      },
    })

    expect(effectiveWorkingBlocks(value, SALON, MONDAY)).toStrictEqual([])
  })

  it('отсутствующий день недели считается выходным', () => {
    const value = schedule({
      salon: {
        weekly: scheduleSalon().weekly.filter(
          (entry) => entry.dayOfWeek !== 'Monday'
        ),
      },
    })

    expect(effectiveWorkingBlocks(value, SALON, MONDAY)).toStrictEqual([])
  })

  it('исключение-выходной закрывает день', () => {
    const value = schedule({
      salon: {
        exceptions: [
          {
            date: MONDAY,
            isDayOff: true,
            startTime: '00:00:00',
            endTime: '00:00:00',
            reason: 'Личные дела',
          },
        ],
      },
    })

    expect(effectiveWorkingBlocks(value, SALON, MONDAY)).toStrictEqual([])
  })

  it('исключение со своими часами заменяет недельный шаблон', () => {
    const value = schedule({
      salon: {
        exceptions: [
          {
            date: MONDAY,
            isDayOff: false,
            startTime: '10:00:00',
            endTime: '14:00:00',
            reason: null,
          },
        ],
      },
    })

    expect(effectiveWorkingBlocks(value, SALON, MONDAY)).toStrictEqual([
      {
        startAt: '2026-11-09T05:00:00.000Z',
        endAt: '2026-11-09T09:00:00.000Z',
      },
    ])
  })

  it('исключение может открыть день недельного выходного', () => {
    const value = schedule({
      salon: {
        weekly: week((dayOfWeek) =>
          dayOfWeek === 'Sunday'
            ? { isDayOff: true, startTime: '00:00:00', endTime: '00:00:00' }
            : {}
        ),
        exceptions: [
          {
            date: SUNDAY,
            isDayOff: false,
            startTime: '10:00:00',
            endTime: '14:00:00',
            reason: null,
          },
        ],
      },
    })

    expect(effectiveWorkingBlocks(value, SALON, SUNDAY)).toStrictEqual([
      {
        startAt: '2026-11-15T05:00:00.000Z',
        endAt: '2026-11-15T09:00:00.000Z',
      },
    ])
  })

  it('полная неделя часов салона сужает недельный блок с обеих сторон', () => {
    const value = schedule({
      salon: {
        weekly: week(() => ({
          startTime: '08:00:00',
          endTime: '20:00:00',
        })),
        workingHours: week(() => ({
          startTime: '09:00:00',
          endTime: '18:00:00',
        })),
      },
    })

    expect(effectiveWorkingBlocks(value, SALON, MONDAY)).toStrictEqual(
      BLOCK_0900_1800
    )
  })

  it('выходной в часах салона закрывает день', () => {
    const value = schedule({
      salon: {
        workingHours: week((dayOfWeek) =>
          dayOfWeek === 'Monday'
            ? { isDayOff: true, startTime: '00:00:00', endTime: '00:00:00' }
            : {}
        ),
      },
    })

    expect(effectiveWorkingBlocks(value, SALON, MONDAY)).toStrictEqual([])
  })

  it('неполная неделя часов салона не строит рамку и игнорируется', () => {
    const value = schedule({
      salon: {
        weekly: week(() => ({
          startTime: '08:00:00',
          endTime: '20:00:00',
        })),
        workingHours: week().slice(0, 6),
      },
    })

    expect(effectiveWorkingBlocks(value, SALON, MONDAY)).toStrictEqual([
      {
        startAt: '2026-11-09T03:00:00.000Z',
        endAt: '2026-11-09T15:00:00.000Z',
      },
    ])
  })

  it('отпуск вычитается из блока и делит его на части', () => {
    const value = schedule({
      timeOffs: [
        {
          id: 'time-off-1',
          startAt: '2026-11-09T06:00:00.000Z',
          endAt: '2026-11-09T08:00:00.000Z',
          reason: null,
        },
      ],
    })

    expect(effectiveWorkingBlocks(value, SALON, MONDAY)).toStrictEqual([
      {
        startAt: '2026-11-09T04:00:00.000Z',
        endAt: '2026-11-09T06:00:00.000Z',
      },
      {
        startAt: '2026-11-09T08:00:00.000Z',
        endAt: '2026-11-09T13:00:00.000Z',
      },
    ])
  })

  it('отпуск на весь день закрывает рабочий день', () => {
    const value = schedule({
      timeOffs: [
        {
          id: 'time-off-1',
          startAt: '2026-11-08T19:00:00.000Z',
          endAt: '2026-11-09T19:00:00.000Z',
          reason: 'Отпуск',
        },
      ],
    })

    expect(effectiveWorkingBlocks(value, SALON, MONDAY)).toStrictEqual([])
  })

  it('пересекающиеся отпуска не создают перекрывающихся блоков', () => {
    const value = schedule({
      timeOffs: [
        {
          id: 'time-off-1',
          startAt: '2026-11-09T05:00:00.000Z',
          endAt: '2026-11-09T07:00:00.000Z',
          reason: null,
        },
        {
          id: 'time-off-2',
          startAt: '2026-11-09T06:00:00.000Z',
          endAt: '2026-11-09T09:00:00.000Z',
          reason: null,
        },
      ],
    })

    expect(effectiveWorkingBlocks(value, SALON, MONDAY)).toStrictEqual([
      {
        startAt: '2026-11-09T04:00:00.000Z',
        endAt: '2026-11-09T05:00:00.000Z',
      },
      {
        startAt: '2026-11-09T09:00:00.000Z',
        endAt: '2026-11-09T13:00:00.000Z',
      },
    ])
  })

  it('диапазон дат включает свои границы и за его пределами даёт null', () => {
    const value = schedule()
    const range = { from: MONDAY, to: TUESDAY }

    expect(effectiveWorkingBlocks(value, SALON, MONDAY, range)).toStrictEqual(
      BLOCK_0900_1800
    )
    expect(effectiveWorkingBlocks(value, SALON, TUESDAY, range)).toStrictEqual([
      {
        startAt: '2026-11-10T04:00:00.000Z',
        endAt: '2026-11-10T13:00:00.000Z',
      },
    ])
    expect(
      effectiveWorkingBlocks(value, SALON, '2026-11-11', range)
    ).toBeNull()
  })

  it('без расписания, салона или при битых данных отдаёт null', () => {
    expect(effectiveWorkingBlocks(null, SALON, MONDAY)).toBeNull()
    expect(effectiveWorkingBlocks(undefined, SALON, MONDAY)).toBeNull()
    expect(
      effectiveWorkingBlocks(schedule({ salon: { city: 'Москва' } }), SALON, MONDAY)
    ).toBeNull()
    expect(
      effectiveWorkingBlocks(
        schedule({
          salons: [
            scheduleSalon({ salonId: 'salon-1' }),
            scheduleSalon({ salonId: 'salon-2', isPrimary: false }),
          ],
        }),
        SALON,
        MONDAY
      )
    ).toBeNull()
    expect(effectiveWorkingBlocks(schedule(), SALON, '2026-02-30')).toBeNull()

    const brokenWeek = schedule({
      salon: {
        weekly: week((dayOfWeek) =>
          dayOfWeek === 'Monday' ? { startTime: '25:00:00' } : {}
        ),
      },
    })

    expect(effectiveWorkingBlocks(brokenWeek, SALON, MONDAY)).toBeNull()

    const brokenException = schedule({
      salon: {
        exceptions: [
          {
            date: MONDAY,
            isDayOff: false,
            startTime: '25:00:00',
            endTime: '18:00:00',
            reason: null,
          },
        ],
      },
    })

    expect(effectiveWorkingBlocks(brokenException, SALON, MONDAY)).toBeNull()
  })

  it('не мутирует переданное расписание', () => {
    const value = schedule({
      timeOffs: [
        {
          id: 'time-off-1',
          startAt: '2026-11-09T06:00:00.000Z',
          endAt: '2026-11-09T08:00:00.000Z',
          reason: null,
        },
      ],
    })
    const before = JSON.parse(JSON.stringify(value)) as BarberSchedule

    effectiveWorkingBlocks(value, SALON, MONDAY)

    expect(value).toStrictEqual(before)
  })
})
