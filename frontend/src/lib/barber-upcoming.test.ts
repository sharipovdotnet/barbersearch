import { describe, expect, it } from 'vitest'

import type { BarberBooking } from '@/lib/barber-bookings'
import {
  bookingDurationMinutes,
  findUpcomingGaps,
  groupUpcomingByDay,
  salonDayKey,
  sortUpcomingBookings,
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

const NOW = Date.UTC(2026, 10, 8, 19, 0, 0)

describe('barber-upcoming: окна между записями', () => {
  it('находит окно внутри дня салона и привязывает его к следующей записи', () => {
    const items = [
      // 9 ноября 01:00–01:30 и 02:00–02:30 в Екатеринбурге.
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
    ]

    expect(findUpcomingGaps(items, NOW)).toStrictEqual([
      {
        startAt: '2026-11-08T20:30:00.000Z',
        endAt: '2026-11-08T21:00:00.000Z',
        minutes: 30,
        nextId: 'b',
        date: '2026-11-09',
      },
    ])
  })

  it('окно меньше 20 минут не показывается, ровно 20 минут — показывается', () => {
    const first = booking(
      'a',
      '2026-11-08T20:00:00.000Z',
      '2026-11-08T20:30:00.000Z'
    )
    const nineteenMinutes = [
      first,
      booking(
        'b',
        '2026-11-08T20:49:00.000Z',
        '2026-11-08T21:19:00.000Z'
      ),
    ]
    const twentyMinutes = [
      first,
      booking(
        'b',
        '2026-11-08T20:50:00.000Z',
        '2026-11-08T21:20:00.000Z'
      ),
    ]

    expect(findUpcomingGaps(nineteenMinutes, NOW)).toStrictEqual([])
    expect(findUpcomingGaps(twentyMinutes, NOW)).toStrictEqual([
      {
        startAt: '2026-11-08T20:30:00.000Z',
        endAt: '2026-11-08T20:50:00.000Z',
        minutes: 20,
        nextId: 'b',
        date: '2026-11-09',
      },
    ])
  })

  it('окно через полночь дня салона следующей записи скрыто', () => {
    const items = [
      // 23:30 9 ноября в Екатеринбурге.
      booking(
        'a',
        '2026-11-09T17:45:00.000Z',
        '2026-11-09T18:30:00.000Z'
      ),
      // 00:30 10 ноября в Екатеринбурге.
      booking(
        'b',
        '2026-11-09T19:30:00.000Z',
        '2026-11-09T20:00:00.000Z'
      ),
    ]

    expect(findUpcomingGaps(items, NOW)).toStrictEqual([])
  })

  it('окно между разными днями салона не показывается', () => {
    const items = [
      // 9 ноября 01:00 в Екатеринбурге.
      booking(
        'a',
        '2026-11-08T20:00:00.000Z',
        '2026-11-08T20:30:00.000Z'
      ),
      // 11 ноября 02:00 в Екатеринбурге.
      booking(
        'b',
        '2026-11-10T21:00:00.000Z',
        '2026-11-10T21:30:00.000Z'
      ),
    ]

    expect(findUpcomingGaps(items, NOW)).toStrictEqual([])
  })

  it('окно, у которого конец не позже now, скрыто', () => {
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
    ]
    const gapEnd = Date.parse('2026-11-08T21:00:00.000Z')

    expect(findUpcomingGaps(items, gapEnd)).toStrictEqual([])
    expect(findUpcomingGaps(items, gapEnd - 1)).toStrictEqual([
      {
        startAt: '2026-11-08T20:30:00.000Z',
        endAt: '2026-11-08T21:00:00.000Z',
        minutes: 30,
        nextId: 'b',
        date: '2026-11-09',
      },
    ])
  })

  it('соседние записи разных поясов дают абсолютное окно с датой салона следующей', () => {
    const items = [
      // 10:00–10:30 UTC.
      booking(
        'utc',
        '2026-11-09T10:00:00.000Z',
        '2026-11-09T10:30:00.000Z',
        'UTC'
      ),
      // 18:00–18:30 в Екатеринбурге, то есть 13:00–13:30 UTC.
      booking(
        'ekb',
        '2026-11-09T13:00:00.000Z',
        '2026-11-09T13:30:00.000Z'
      ),
    ]

    expect(findUpcomingGaps(items, NOW)).toStrictEqual([
      {
        startAt: '2026-11-09T10:30:00.000Z',
        endAt: '2026-11-09T13:00:00.000Z',
        minutes: 150,
        nextId: 'ekb',
        date: '2026-11-09',
      },
    ])
  })

  it('чередование поясов не создаёт ложного окна внутри одной группы', () => {
    const items = [
      // 18:00–18:30 в Екатеринбурге.
      booking(
        'a',
        '2026-11-09T13:00:00.000Z',
        '2026-11-09T13:30:00.000Z'
      ),
      // 13:45–14:15 UTC — между двумя екатеринбургскими визитами по абсолютному времени.
      booking(
        'utc',
        '2026-11-09T13:45:00.000Z',
        '2026-11-09T14:15:00.000Z',
        'UTC'
      ),
      // 20:00–20:30 в Екатеринбурге.
      booking(
        'b',
        '2026-11-09T15:00:00.000Z',
        '2026-11-09T15:30:00.000Z'
      ),
    ]

    // Окну a→b «внутри одной группы» (90 минут) неоткуда взяться: между ними
    // стоит чужая запись, а окно a→utc короче 20 минут.
    expect(findUpcomingGaps(items, NOW)).toStrictEqual([
      {
        startAt: '2026-11-09T14:15:00.000Z',
        endAt: '2026-11-09T15:00:00.000Z',
        minutes: 45,
        nextId: 'b',
        date: '2026-11-09',
      },
    ])
  })

  it('не придумывает окно до первой и после последней записи', () => {
    const items = [
      booking(
        'a',
        '2026-11-08T20:00:00.000Z',
        '2026-11-08T20:30:00.000Z'
      ),
      booking(
        'b',
        '2026-11-08T22:00:00.000Z',
        '2026-11-08T22:30:00.000Z'
      ),
    ]

    // now задолго до первой записи: ведущего окна всё равно нет.
    expect(
      findUpcomingGaps(items, Date.UTC(2026, 10, 1))
    ).toStrictEqual([
      {
        startAt: '2026-11-08T20:30:00.000Z',
        endAt: '2026-11-08T22:00:00.000Z',
        minutes: 90,
        nextId: 'b',
        date: '2026-11-09',
      },
    ])
    expect(findUpcomingGaps([items[0]], Date.UTC(2026, 10, 1))).toStrictEqual([])
    expect(findUpcomingGaps([], NOW)).toStrictEqual([])
  })
})

describe('barber-upcoming: защитный порядок', () => {
  it('сортирует по началу, затем по id', () => {
    const items = [
      booking(
        'b',
        '2026-11-08T20:00:00.000Z',
        '2026-11-08T20:30:00.000Z'
      ),
      booking(
        'a',
        '2026-11-08T20:00:00.000Z',
        '2026-11-08T20:30:00.000Z'
      ),
      booking(
        'first',
        '2026-11-08T19:00:00.000Z',
        '2026-11-08T19:30:00.000Z'
      ),
    ]

    expect(sortUpcomingBookings(items).map((item) => item.id)).toStrictEqual([
      'first',
      'a',
      'b',
    ])
  })

  it('не мутирует входной массив: окна считаются по отсортированной копии', () => {
    const later = booking(
      'b',
      '2026-11-08T21:00:00.000Z',
      '2026-11-08T21:30:00.000Z'
    )
    const earlier = booking(
      'a',
      '2026-11-08T20:00:00.000Z',
      '2026-11-08T20:30:00.000Z'
    )
    const items = [later, earlier]

    const sorted = sortUpcomingBookings(items)

    expect(sorted).not.toBe(items)
    expect(sorted.map((item) => item.id)).toStrictEqual(['a', 'b'])
    expect(items.map((item) => item.id)).toStrictEqual(['b', 'a'])

    // Входной порядок обратный, но окно всё равно ищется между a и b.
    expect(findUpcomingGaps(items, NOW)).toStrictEqual([
      {
        startAt: '2026-11-08T20:30:00.000Z',
        endAt: '2026-11-08T21:00:00.000Z',
        minutes: 30,
        nextId: 'b',
        date: '2026-11-09',
      },
    ])
    expect(items.map((item) => item.id)).toStrictEqual(['b', 'a'])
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
