import { describe, expect, it } from 'vitest'

import {
  buildBarberPrefillQuery,
  EMPTY_BARBER_BOOKING_PREFILL,
  parseBarberPrefill,
  pickPrefillSlot,
} from '@/lib/barber-booking-prefill'
import type { BarberSearchFilters } from '@/lib/barber-search'
import type { BarberSlot } from '@/lib/barber-slots'

const DATE = '2026-12-11'
const TIME = '14:30'
const SERVICE_ID = 'dddddddd-dddd-4ddd-8ddd-dddddddddddd'

const FILTERS: BarberSearchFilters = {
  city: 'Екатеринбург',
  date: DATE,
  specializationId: '66666666-7777-4888-8999-aaaaaaaaaaaa',
  hairServiceId: SERVICE_ID,
  time: TIME,
  additionalService: 'борода',
  salonType: 'Barbershop',
}

/** Каждый слот — 30 минут; время задаётся локальным часом Екатеринбурга (UTC+5). */
function localSlot(hour: number, minute = 0): BarberSlot {
  const start = Date.UTC(2026, 11, 11, hour - 5, minute, 0)

  return {
    startAt: new Date(start).toISOString(),
    endAt: new Date(start + 30 * 60_000).toISOString(),
  }
}

describe('buildBarberPrefillQuery', () => {
  it('пустые фильтры не добавляют query', () => {
    expect(buildBarberPrefillQuery({})).toBe('')
    expect(buildBarberPrefillQuery({ date: '', time: '', hairServiceId: '' })).toBe(
      ''
    )
  })

  it('переносит только заполненные поля', () => {
    expect(buildBarberPrefillQuery({ time: TIME })).toBe('?time=14%3A30')
    expect(buildBarberPrefillQuery({ date: DATE, hairServiceId: SERVICE_ID })).toBe(
      `?date=${DATE}&service=${SERVICE_ID}`
    )
  })

  it('берёт ровно date, time и service и не тащит остальные фильтры', () => {
    expect(buildBarberPrefillQuery(FILTERS)).toBe(
      `?date=${DATE}&time=14%3A30&service=${SERVICE_ID}`
    )
  })

  it('собранный адрес читается обратно теми же значениями', () => {
    expect(parseBarberPrefill(buildBarberPrefillQuery(FILTERS))).toStrictEqual({
      date: DATE,
      time: TIME,
      serviceId: SERVICE_ID,
    })
  })
})

describe('parseBarberPrefill', () => {
  it('без параметров отдаёт пустую подстановку', () => {
    expect(parseBarberPrefill('')).toStrictEqual(EMPTY_BARBER_BOOKING_PREFILL)
    expect(parseBarberPrefill('?')).toStrictEqual(EMPTY_BARBER_BOOKING_PREFILL)
  })

  it('понимает и query, и полный адрес карточки', () => {
    const expected = { date: DATE, time: TIME, serviceId: SERVICE_ID }

    expect(
      parseBarberPrefill(`?date=${DATE}&time=${TIME}&service=${SERVICE_ID}`)
    ).toStrictEqual(expected)
    expect(
      parseBarberPrefill(
        `/barbers/11111111-1111-4111-8111-111111111111?date=${DATE}&time=${TIME}&service=${SERVICE_ID}`
      )
    ).toStrictEqual(expected)
  })

  it('невалидную дату оставляет пустой', () => {
    for (const date of ['2026-02-30', '2026-13-01', '11.12.2026', '2026-1-1']) {
      expect(parseBarberPrefill(`?date=${date}`).date).toBe('')
    }
  })

  it('невалидное время оставляет пустым', () => {
    for (const time of ['24:00', '9:30', '14:60', '14:3']) {
      expect(parseBarberPrefill(`?time=${time}`).time).toBe('')
    }
  })

  it('невалидный id услуги оставляет пустым', () => {
    expect(parseBarberPrefill('?service=not-a-guid').serviceId).toBe('')
    expect(parseBarberPrefill('?service=').serviceId).toBe('')
  })

  it('каждое поле проверяется отдельно: битая услуга не прячет дату', () => {
    expect(
      parseBarberPrefill(`?date=${DATE}&time=${TIME}&service=not-a-guid`)
    ).toStrictEqual({
      date: DATE,
      time: TIME,
      serviceId: '',
    })
  })

  it('прошлую дату не отбрасывает: это делает карточка в поясе салона', () => {
    expect(parseBarberPrefill('?date=2020-01-01').date).toBe('2020-01-01')
  })
})

describe('pickPrefillSlot', () => {
  const slots = [localSlot(14), localSlot(14, 30), localSlot(15)]

  it('точное совпадение старта с перенесённым временем', () => {
    expect(pickPrefillSlot(slots, '14:30', 'Asia/Yekaterinburg')).toBe(
      slots[1]
    )
  })

  it('иначе первый слот позже перенесённого времени', () => {
    expect(pickPrefillSlot(slots, '14:15', 'Asia/Yekaterinburg')).toBe(
      slots[1]
    )
  })

  it('если позже времени слотов нет — первый слот дня', () => {
    expect(pickPrefillSlot(slots, '18:00', 'Asia/Yekaterinburg')).toBe(
      slots[0]
    )
  })

  it('пустой день не даёт слота', () => {
    expect(pickPrefillSlot([], '14:30', 'Asia/Yekaterinburg')).toBeNull()
  })

  it('без перенесённого времени берёт первый слот', () => {
    expect(pickPrefillSlot(slots, '', 'Asia/Yekaterinburg')).toBe(slots[0])
  })

  it('сравнивает время в поясе салона, а не в UTC', () => {
    // 09:00Z — это 14:00 в Екатеринбурге и 10:00 в Берлине.
    expect(pickPrefillSlot(slots, '14:00', 'Asia/Yekaterinburg')).toBe(
      slots[0]
    )
    expect(pickPrefillSlot(slots, '10:00', 'Europe/Berlin')).toBe(slots[0])
  })

  it('порядок ответа не важен: берётся самый ранний слот', () => {
    const reversed = [localSlot(15), localSlot(14, 30), localSlot(14)]

    expect(pickPrefillSlot(reversed, '18:00', 'Asia/Yekaterinburg')).toBe(
      reversed[2]
    )
  })
})
