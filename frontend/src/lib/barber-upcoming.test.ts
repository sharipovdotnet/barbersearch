import { describe, expect, it } from 'vitest'

import type { BarberBooking } from '@/lib/barber-bookings'
import {
  bookingDurationMinutes,
  groupUpcomingByDay,
  salonDayKey,
} from '@/lib/barber-upcoming'

/**
 * «Ближайшие» по дням салона.
 *
 * Пояс в фикстурах задан явно (`Asia/Yekaterinburg`, UTC): день записи не должен
 * зависеть от пояса машины, на которой идёт тест.
 */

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
    price: 2000,
    customerNote: null,
    barberNote: null,
    cancellationReason: null,
    customer: { displayName: 'Анна Петрова', phoneNumber: null, avatarUrl: null },
    service: { name: 'Стрижка' },
    salon: {
      name: 'Салон на Ленина',
      address: 'ул. Ленина, 1',
      city: 'Екатеринбург',
      timeZoneId,
    },
  }
}

describe('barber-upcoming: день салона', () => {
  it('один момент — разные календарные дни в разных поясах', () => {
    const at = '2026-11-08T22:30:00.000Z'

    expect(salonDayKey(at, 'UTC')).toBe('2026-11-08')
    expect(salonDayKey(at, 'Asia/Yekaterinburg')).toBe('2026-11-09')
  })

  it('неизвестный пояс не роняет группировку', () => {
    expect(salonDayKey('2026-11-08T22:30:00.000Z', 'Not/AZone')).toBe(
      '2026-11-08'
    )
  })
})

describe('barber-upcoming: группировка', () => {
  it('группирует по дню салона и сохраняет порядок сервера', () => {
    const items = [
      // 9 ноября 01:00 в Екатеринбурге, хотя в UTC ещё 8 ноября.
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
      // 23:30 того же дня салона.
      booking(
        'c',
        '2026-11-09T18:30:00.000Z',
        '2026-11-09T19:00:00.000Z'
      ),
      // 00:30 уже следующего дня салона.
      booking(
        'd',
        '2026-11-09T19:30:00.000Z',
        '2026-11-09T20:00:00.000Z'
      ),
    ]

    const groups = groupUpcomingByDay(items)

    expect(groups).toHaveLength(2)
    expect(groups[0].date).toBe('2026-11-09')
    expect(groups[0].timeZoneId).toBe('Asia/Yekaterinburg')
    expect(groups[0].key).toBe('Asia/Yekaterinburg|2026-11-09')
    expect(groups[0].items.map((item) => item.id)).toStrictEqual(['a', 'b', 'c'])
    expect(groups[1].date).toBe('2026-11-10')
    expect(groups[1].items.map((item) => item.id)).toStrictEqual(['d'])
  })

  it('один день в разных поясах — разные группы', () => {
    const items = [
      booking(
        'ekb',
        '2026-11-08T01:00:00.000Z',
        '2026-11-08T01:30:00.000Z'
      ),
      booking(
        'utc',
        '2026-11-08T10:00:00.000Z',
        '2026-11-08T10:30:00.000Z',
        'UTC'
      ),
    ]

    const groups = groupUpcomingByDay(items)

    expect(groups.map((group) => group.key)).toStrictEqual([
      'Asia/Yekaterinburg|2026-11-08',
      'UTC|2026-11-08',
    ])
  })

  it('повторный день после другого пояса — отдельная группа с уникальным ключом', () => {
    const items = [
      // 9 ноября 01:00 в Екатеринбурге.
      booking(
        'b1',
        '2026-11-08T20:00:00.000Z',
        '2026-11-08T20:30:00.000Z'
      ),
      // 9 ноября 01:00 в UTC.
      booking(
        'u1',
        '2026-11-09T01:00:00.000Z',
        '2026-11-09T01:30:00.000Z',
        'UTC'
      ),
      // 9 ноября 15:00 в Екатеринбурге — тот же день салона после UTC.
      booking(
        'b2',
        '2026-11-09T10:00:00.000Z',
        '2026-11-09T10:30:00.000Z'
      ),
    ]

    const groups = groupUpcomingByDay(items)

    expect(
      groups.map((group) => group.items.map((item) => item.id))
    ).toStrictEqual([['b1'], ['u1'], ['b2']])
    expect(groups.map((group) => group.key)).toStrictEqual([
      'Asia/Yekaterinburg|2026-11-09',
      'UTC|2026-11-09',
      'Asia/Yekaterinburg|2026-11-09#1',
    ])
    expect(new Set(groups.map((group) => group.key)).size).toBe(groups.length)
  })

  it('пустой список — без групп, входной массив не меняется', () => {
    expect(groupUpcomingByDay([])).toStrictEqual([])

    const items = [
      booking(
        'a',
        '2026-11-08T10:00:00.000Z',
        '2026-11-08T10:30:00.000Z'
      ),
    ]
    const before = [...items]

    groupUpcomingByDay(items)

    expect(items).toStrictEqual(before)
  })
})

describe('barber-upcoming: длительность', () => {
  it('считает минуты между началом и концом визита', () => {
    expect(
      bookingDurationMinutes(
        booking(
          'a',
          '2026-11-08T10:00:00.000Z',
          '2026-11-08T10:45:00.000Z'
        )
      )
    ).toBe(45)
    expect(
      bookingDurationMinutes(
        booking(
          'b',
          '2026-11-08T10:00:00.000Z',
          '2026-11-08T11:30:00.000Z'
        )
      )
    ).toBe(90)
  })

  it('битые или обратные даты дают ноль', () => {
    expect(
      bookingDurationMinutes(
        booking(
          'a',
          '2026-11-08T10:00:00.000Z',
          '2026-11-08T09:30:00.000Z'
        )
      )
    ).toBe(0)
    expect(
      bookingDurationMinutes(
        booking('b', 'не-дата', '2026-11-08T09:30:00.000Z')
      )
    ).toBe(0)
  })
})
