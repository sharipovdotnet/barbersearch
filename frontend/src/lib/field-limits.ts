/**
 * Пределы длины строковых полей веба.
 *
 * Зеркало `backend/BarberSearch/src/BarberSearch.Domain/Constants.cs`: веб не может
 * ссылаться на C#, поэтому значения продублированы здесь и закреплены
 * `field-limits.test.ts`. Расхождение с бэкендом роняет тест, а не превращается в
 * `400`/`500` на сохранении.
 *
 * Правило: новые лимиты добавляются сначала в `Constants.cs` и `00-overview.md`,
 * отсюда — только читаются. Числа в других модулях не выдумываются.
 */
export const FIELD_LIMITS = {
  salonName: 200,
  salonAddress: 255,
  salonCity: 100,
  salonPostalCode: 20,
  salonCountry: 100,
  salonTimeZoneId: 100,
  salonPhone: 32,
  salonWebsiteUrl: 2048,
  hairServiceName: 200,
  hairServiceDescription: 2000,
  specializationName: 100,
  specializationDescription: 2000,
  reviewText: 2000,
  timeOffReason: 500,
  bookingCustomerNote: 500,
  bookingBarberNote: 1000,
  barberBio: 2000,
  barberLatePolicy: 500,
  barberDisplayName: 120,
  userFirstName: 100,
  userLastName: 100,
  userPhone: 32,
  guestFirstName: 100,
  guestLastName: 100,
  guestPhone: 32,
} as const
