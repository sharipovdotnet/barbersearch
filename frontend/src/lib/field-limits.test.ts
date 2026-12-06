import { describe, expect, it } from 'vitest'

import { FIELD_LIMITS } from '@/lib/field-limits'

/**
 * Явная сверка каждого числа с канонической таблицей `00-overview.md`.
 *
 * Числа не вычисляются из `FIELD_LIMITS`: тест должен падать, если значение в
 * `field-limits.ts` изменится. Так расхождение с бэкендом видно в CI, а не на
 * сохранении формы.
 */
describe('FIELD_LIMITS', () => {
  it('салон', () => {
    expect(FIELD_LIMITS.salonName).toBe(200)
    expect(FIELD_LIMITS.salonAddress).toBe(255)
    expect(FIELD_LIMITS.salonCity).toBe(100)
    expect(FIELD_LIMITS.salonPostalCode).toBe(20)
    expect(FIELD_LIMITS.salonCountry).toBe(100)
    expect(FIELD_LIMITS.salonTimeZoneId).toBe(100)
    expect(FIELD_LIMITS.salonPhone).toBe(32)
    expect(FIELD_LIMITS.salonWebsiteUrl).toBe(2048)
  })

  it('справочник услуг и специализаций', () => {
    expect(FIELD_LIMITS.hairServiceName).toBe(200)
    expect(FIELD_LIMITS.hairServiceDescription).toBe(2000)
    expect(FIELD_LIMITS.specializationName).toBe(100)
    expect(FIELD_LIMITS.specializationDescription).toBe(2000)
  })

  it('отзывы и заметки к записи', () => {
    expect(FIELD_LIMITS.reviewText).toBe(2000)
    expect(FIELD_LIMITS.timeOffReason).toBe(500)
    expect(FIELD_LIMITS.bookingCustomerNote).toBe(500)
    expect(FIELD_LIMITS.bookingBarberNote).toBe(1000)
  })

  it('профиль мастера', () => {
    expect(FIELD_LIMITS.barberBio).toBe(2000)
    expect(FIELD_LIMITS.barberLatePolicy).toBe(500)
    expect(FIELD_LIMITS.barberDisplayName).toBe(120)
  })

  it('пользователь и гостевая запись', () => {
    expect(FIELD_LIMITS.userFirstName).toBe(100)
    expect(FIELD_LIMITS.userLastName).toBe(100)
    expect(FIELD_LIMITS.userPhone).toBe(32)
    expect(FIELD_LIMITS.guestFirstName).toBe(100)
    expect(FIELD_LIMITS.guestLastName).toBe(100)
    expect(FIELD_LIMITS.guestPhone).toBe(32)
  })

  it('не содержит лишних ключей', () => {
    expect(Object.keys(FIELD_LIMITS)).toHaveLength(25)
  })
})
