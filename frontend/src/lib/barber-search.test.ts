import { http, HttpResponse } from 'msw'
import { describe, expect, it } from 'vitest'

import {
  BARBER_SEARCH_PAGE_SIZE,
  emptyBarberSearchFilters,
  excludeOwnBarberProfile,
  normalizeBarberSearchFilters,
  searchBarbers,
  type BarberSearchItem,
} from '@/lib/barber-search'
import { server } from '@/test/msw/server'

const ITEM: BarberSearchItem = {
  id: '11111111-1111-4111-8111-111111111111',
  displayName: 'Тимур Барберов',
  grade: 'SeniorBarber',
  yearsOfExperience: 8,
  languages: ['Ru'],
  rating: null,
  reviewsCount: 0,
  isVerified: true,
  primarySalonId: null,
  primarySalonName: null,
  primaryPlaceKind: null,
  city: null,
  additionalServices: ['Бритьё головы', 'Уход за бородой'],
  avatarUrl: null,
}

/** Строка выдачи с другим id: остальные поля для проверок не важны. */
function itemWithId(id: string, displayName: string): BarberSearchItem {
  return { ...ITEM, id, displayName }
}

/** Фильтры с одним изменённым полем — остальные остаются «без фильтра». */
function filters(additionalService: string) {
  return {
    ...emptyBarberSearchFilters(),
    additionalService,
  }
}

describe('normalizeBarberSearchFilters', () => {
  it('обрезает город и дополнительную услугу, остальное не трогает', () => {
    expect(
      normalizeBarberSearchFilters({
        city: '  Москва  ',
        date: '2026-12-01',
        specializationId: 'specialization-id',
        hairServiceId: 'hair-service-id',
        time: '14:30',
        additionalService: '  борода  ',
        salonType: 'BeautySalon',
      })
    ).toStrictEqual({
      city: 'Москва',
      date: '2026-12-01',
      specializationId: 'specialization-id',
      hairServiceId: 'hair-service-id',
      time: '14:30',
      additionalService: 'борода',
      salonType: 'BeautySalon',
    })
  })
})

describe('excludeOwnBarberProfile', () => {
  it('убирает свою карточку, а остальные оставляет в прежнем порядке', () => {
    const first = itemWithId(
      '22222222-2222-4222-8222-222222222222',
      'Алексей Смирнов'
    )
    const own = itemWithId('33333333-3333-4333-8333-333333333333', 'Иван Петров')
    const last = itemWithId(
      '44444444-4444-4444-8444-444444444444',
      'Рустам Каримов'
    )

    expect(
      excludeOwnBarberProfile([first, own, last], own.id)
    ).toStrictEqual([first, last])
  })

  it('без профиля барбера и с пустым id не трогает список', () => {
    const items = [
      itemWithId('22222222-2222-4222-8222-222222222222', 'Алексей Смирнов'),
      itemWithId('33333333-3333-4333-8333-333333333333', 'Иван Петров'),
    ]

    // Тот же массив, а не копия: витрина перерисовывается часто.
    expect(excludeOwnBarberProfile(items, null)).toBe(items)
    expect(excludeOwnBarberProfile(items, '')).toBe(items)
  })

  it('чужой id, которого нет в выдаче, не меняет список', () => {
    const items = [
      itemWithId('22222222-2222-4222-8222-222222222222', 'Алексей Смирнов'),
      itemWithId('33333333-3333-4333-8333-333333333333', 'Иван Петров'),
    ]

    expect(
      excludeOwnBarberProfile(items, '99999999-9999-4999-8999-999999999999')
    ).toBe(items)
  })

  it('единственная своя карточка даёт пустой список', () => {
    expect(excludeOwnBarberProfile([ITEM], ITEM.id)).toStrictEqual([])
  })
})

describe('searchBarbers, дополнительная услуга', () => {
  it('уходит подстрокой в query и не дублирует пустые фильтры', async () => {
    let requestUrl = ''

    server.use(
      http.get('/api/v1/barbers', ({ request }) => {
        requestUrl = request.url

        return HttpResponse.json({ items: [ITEM], nextCursor: null })
      })
    )

    const result = await searchBarbers(
      filters('  бород  '),
      null,
      new AbortController().signal
    )

    const query = new URL(requestUrl).searchParams

    expect(query.get('pageSize')).toBe(String(BARBER_SEARCH_PAGE_SIZE))
    expect(query.get('additionalService')).toBe('бород')
    expect(query.has('city')).toBe(false)
    expect(query.has('date')).toBe(false)
    expect(query.has('specializationId')).toBe(false)
    expect(query.has('hairServiceId')).toBe(false)
    expect(query.has('time')).toBe(false)
    expect(query.has('language')).toBe(false)
    expect(query.has('salonType')).toBe(false)
    expect(result.items[0]?.additionalServices).toStrictEqual([
      'Бритьё головы',
      'Уход за бородой',
    ])
  })

  it('пустая подстрока не попадает в запрос', async () => {
    let requestUrl = ''

    server.use(
      http.get('/api/v1/barbers', ({ request }) => {
        requestUrl = request.url

        return HttpResponse.json({ items: [], nextCursor: null })
      })
    )

    await searchBarbers(filters('   '), null, new AbortController().signal)

    expect(new URL(requestUrl).searchParams.has('additionalService')).toBe(
      false
    )
  })
})

describe('searchBarbers, время', () => {
  it('передаёт время вместе с датой', async () => {
    let requestUrl = ''

    server.use(
      http.get('/api/v1/barbers', ({ request }) => {
        requestUrl = request.url

        return HttpResponse.json({ items: [ITEM], nextCursor: null })
      })
    )

    await searchBarbers(
      { ...emptyBarberSearchFilters(), date: '2026-12-09', time: '14:30' },
      null,
      new AbortController().signal
    )

    const query = new URL(requestUrl).searchParams

    expect(query.get('date')).toBe('2026-12-09')
    expect(query.get('time')).toBe('14:30')
  })

  it('пустое время не попадает в запрос', async () => {
    let requestUrl = ''

    server.use(
      http.get('/api/v1/barbers', ({ request }) => {
        requestUrl = request.url

        return HttpResponse.json({ items: [], nextCursor: null })
      })
    )

    await searchBarbers(
      { ...emptyBarberSearchFilters(), time: '' },
      null,
      new AbortController().signal
    )

    const query = new URL(requestUrl).searchParams

    expect(query.has('time')).toBe(false)
    expect(query.has('date')).toBe(false)
  })
})

describe('searchBarbers, тип заведения', () => {
  it('передаёт salonType именем формата', async () => {
    let requestUrl = ''

    server.use(
      http.get('/api/v1/barbers', ({ request }) => {
        requestUrl = request.url

        return HttpResponse.json({ items: [ITEM], nextCursor: null })
      })
    )

    await searchBarbers(
      { ...emptyBarberSearchFilters(), salonType: 'Barbershop' },
      null,
      new AbortController().signal
    )

    expect(new URL(requestUrl).searchParams.get('salonType')).toBe('Barbershop')
  })

  it('пустой тип не попадает в запрос', async () => {
    let requestUrl = ''

    server.use(
      http.get('/api/v1/barbers', ({ request }) => {
        requestUrl = request.url

        return HttpResponse.json({ items: [], nextCursor: null })
      })
    )

    await searchBarbers(
      { ...emptyBarberSearchFilters(), salonType: '' },
      null,
      new AbortController().signal
    )

    expect(new URL(requestUrl).searchParams.has('salonType')).toBe(false)
  })
})
