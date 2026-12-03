import { describe, expect, it } from 'vitest'

import type { DayOfWeek } from '@/lib/barber-profile-labels'
import { WEEK_ORDER, type BarberScheduleDay } from '@/lib/barber-schedule'
import {
  findOutsideDays,
  formatSalonDayList,
  formatSalonHours,
  salonHoursFromApi,
  validateSalonHours,
} from '@/lib/salon-hours'

/** День по умолчанию — закрытый: тесту остаётся описать только отличия. */
const CLOSED = {
  isDayOff: true,
  startTime: '00:00:00',
  endTime: '00:00:00',
}

const WORKDAY = {
  isDayOff: false,
  startTime: '10:00:00',
  endTime: '20:00:00',
}

type DaySpec = Omit<BarberScheduleDay, 'dayOfWeek'>

function week(spec: Partial<Record<DayOfWeek, DaySpec>>): BarberScheduleDay[] {
  return WEEK_ORDER.map((dayOfWeek) => ({
    dayOfWeek,
    ...(spec[dayOfWeek] ?? CLOSED),
  }))
}

describe('formatSalonHours', () => {
  it('сворачивает одинаковые подряд идущие дни', () => {
    const hours = week({
      Monday: WORKDAY,
      Tuesday: WORKDAY,
      Wednesday: WORKDAY,
      Thursday: WORKDAY,
      Friday: WORKDAY,
      Saturday: { isDayOff: false, startTime: '11:00:00', endTime: '18:00:00' },
    })

    expect(formatSalonHours(hours)).toBe(
      'пн–пт 10:00–20:00, сб 11:00–18:00, вс — закрыт'
    )
  })

  it('оставляет одиночные дни без диапазона', () => {
    const hours = week({
      Monday: WORKDAY,
      Wednesday: { isDayOff: false, startTime: '09:00:00', endTime: '15:00:00' },
    })

    expect(formatSalonHours(hours)).toBe(
      'пн 10:00–20:00, вт — закрыт, ср 09:00–15:00, чт–вс — закрыт'
    )
  })

  it('разделяет группы с разными часами', () => {
    const hours = week({
      Monday: WORKDAY,
      Tuesday: WORKDAY,
      Wednesday: WORKDAY,
      Friday: WORKDAY,
      Saturday: { isDayOff: false, startTime: '11:00:00', endTime: '18:00:00' },
    })

    expect(formatSalonHours(hours)).toBe(
      'пн–ср 10:00–20:00, чт — закрыт, пт 10:00–20:00, '
        + 'сб 11:00–18:00, вс — закрыт'
    )
  })

  it('сворачивает неделю сплошных выходных', () => {
    expect(formatSalonHours(week({}))).toBe('пн–вс — закрыт')
  })

  it('на пустом и неполном списке отдаёт пустую строку', () => {
    expect(formatSalonHours([])).toBe('')
    expect(formatSalonHours(week({}).slice(0, 6))).toBe('')
    expect(formatSalonHours([...week({}), week({})[0]])).toBe('')
  })

  it('на повторе дня не строит рамку', () => {
    const duplicate = week({})
    duplicate[6] = { ...duplicate[0] }

    expect(formatSalonHours(duplicate)).toBe('')
  })
})

describe('formatSalonDayList', () => {
  it('перечисляет дни короткими подписями', () => {
    expect(formatSalonDayList(['Tuesday', 'Friday'])).toBe('вт, пт')
  })

  it('убирает дубликаты и сортирует по неделе', () => {
    expect(formatSalonDayList(['Friday', 'Tuesday', 'Tuesday'])).toBe('вт, пт')
    expect(
      formatSalonDayList([
        'Monday',
        'Tuesday',
        'Wednesday',
        'Thursday',
        'Friday',
      ])
    ).toBe('пн, вт, ср, чт, пт')
  })

  it('на пустом списке отдаёт пустую строку', () => {
    expect(formatSalonDayList([])).toBe('')
  })
})

/** Полная неделя салона: будни 10:00–20:00, суббота 11:00–18:00, воскресенье закрыто. */
const SALON_WEEK = week({
  Monday: WORKDAY,
  Tuesday: WORKDAY,
  Wednesday: WORKDAY,
  Thursday: WORKDAY,
  Friday: WORKDAY,
  Saturday: { isDayOff: false, startTime: '11:00:00', endTime: '18:00:00' },
})

describe('salonHoursFromApi', () => {
  it('на пустых часах начинает с будней 10:00–20:00', () => {
    const values = salonHoursFromApi([])

    expect(values).toHaveLength(7)
    expect(values[0]).toStrictEqual({
      dayOfWeek: 'Monday',
      isDayOff: false,
      startTime: '10:00',
      endTime: '20:00',
    })
    expect(values[5]).toStrictEqual({
      dayOfWeek: 'Saturday',
      isDayOff: true,
      startTime: '10:00',
      endTime: '20:00',
    })
  })

  it('сохраняет время полной недели в HH:mm и нормализует выходной', () => {
    const values = salonHoursFromApi(
      week({
        Monday: {
          isDayOff: false,
          startTime: '09:30:00',
          endTime: '18:15:00',
        },
      })
    )

    expect(values[0]).toStrictEqual({
      dayOfWeek: 'Monday',
      isDayOff: false,
      startTime: '09:30',
      endTime: '18:15',
    })
    // Выходной с `00:00:00` не должен оставлять в полях невалидную полночь.
    expect(values[1]).toStrictEqual({
      dayOfWeek: 'Tuesday',
      isDayOff: true,
      startTime: '10:00',
      endTime: '20:00',
    })
  })

  it('неполную неделю считает незаданными часами', () => {
    expect(salonHoursFromApi(SALON_WEEK.slice(0, 6))).toStrictEqual(
      salonHoursFromApi([])
    )
  })
})

describe('validateSalonHours', () => {
  const values = salonHoursFromApi(SALON_WEEK)

  it('на корректной неделе ошибок нет', () => {
    expect(validateSalonHours(values)).toStrictEqual({})
  })

  it('требует конец позже начала у рабочего дня', () => {
    const invalid = values.map((day) =>
      day.dayOfWeek === 'Monday'
        ? { ...day, startTime: '20:00', endTime: '10:00' }
        : day
    )

    expect(validateSalonHours(invalid)).toStrictEqual({
      Monday: 'Конец должен быть позже начала.',
    })
  })

  it('считает равные границы ошибкой', () => {
    const invalid = values.map((day) =>
      day.dayOfWeek === 'Tuesday' ? { ...day, endTime: '10:00' } : day
    )

    expect(validateSalonHours(invalid)).toStrictEqual({
      Tuesday: 'Конец должен быть позже начала.',
    })
  })

  it('выходной не проверяет', () => {
    const withClosedSunday = values.map((day) =>
      day.dayOfWeek === 'Sunday'
        ? { ...day, isDayOff: true, startTime: '20:00', endTime: '08:00' }
        : day
    )

    expect(validateSalonHours(withClosedSunday)).toStrictEqual({})
  })
})

describe('findOutsideDays', () => {
  it('график внутри рамки нарушений не даёт', () => {
    const barberDays = week({
      Monday: { isDayOff: false, startTime: '11:00:00', endTime: '19:00:00' },
      Saturday: { isDayOff: false, startTime: '12:00:00', endTime: '17:00:00' },
    })

    expect(findOutsideDays(barberDays, SALON_WEEK)).toStrictEqual([])
  })

  it('касание границ нарушением не считается', () => {
    const barberDays = week({
      Monday: WORKDAY,
      Saturday: {
        isDayOff: false,
        startTime: '11:00:00',
        endTime: '18:00:00',
      },
    })

    expect(findOutsideDays(barberDays, SALON_WEEK)).toStrictEqual([])
  })

  it('раньше открылся — нарушение', () => {
    const barberDays = week({
      Monday: { isDayOff: false, startTime: '09:00:00', endTime: '20:00:00' },
    })

    expect(findOutsideDays(barberDays, SALON_WEEK)).toStrictEqual(['Monday'])
  })

  it('позже закрылся — нарушение', () => {
    const barberDays = week({
      Monday: { isDayOff: false, startTime: '10:00:00', endTime: '21:00:00' },
    })

    expect(findOutsideDays(barberDays, SALON_WEEK)).toStrictEqual(['Monday'])
  })

  it('выходной салона при рабочем дне мастера — нарушение', () => {
    const barberDays = week({
      Sunday: WORKDAY,
    })

    expect(findOutsideDays(barberDays, SALON_WEEK)).toStrictEqual(['Sunday'])
  })

  it('выходной мастера нарушением не считается', () => {
    expect(findOutsideDays(week({}), SALON_WEEK)).toStrictEqual([])
  })

  it('неполная неделя салона рамки не образует', () => {
    const barberDays = week({
      Monday: { isDayOff: false, startTime: '08:00:00', endTime: '23:00:00' },
      Sunday: WORKDAY,
    })

    expect(
      findOutsideDays(barberDays, SALON_WEEK.slice(0, 6))
    ).toStrictEqual([])
  })

  it('перечисляет дни в порядке недели', () => {
    const barberDays = week({
      Friday: { isDayOff: false, startTime: '10:00:00', endTime: '22:00:00' },
      Monday: { isDayOff: false, startTime: '08:00:00', endTime: '20:00:00' },
      Sunday: WORKDAY,
    })

    expect(findOutsideDays(barberDays, SALON_WEEK)).toStrictEqual([
      'Monday',
      'Friday',
      'Sunday',
    ])
  })
})
