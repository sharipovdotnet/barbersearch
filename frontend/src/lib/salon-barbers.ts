import { t } from '@/i18n'
import { ApiError, apiRequest } from '@/lib/api'
import { mutateWithCsrf } from '@/lib/csrf'
import { describeApiFailure } from '@/lib/errors'
import { isSalonBarberList } from '@/lib/response-guards'

/**
 * Состав салона в кабинете владельца.
 *
 * Владелец салона (и администратор) читает прикреплённых барберов, ищет кандидатов
 * по имени или email и прикрепляет/открепляет их. Публичная карточка и поиск
 * по-прежнему отдают только активных и подтверждённых барберов; этот экран — рабочий
 * список владельца, поэтому в нём видны и неподтверждённые, и выключенные профили.
 */

export type SalonBarber = {
  barberProfileId: string
  userId: string
  displayName: string
  email: string
  isActive: boolean
  isVerified: boolean
}

/** Минимум символов в поиске: короче — сервер отвечает `400`. */
export const SALON_BARBER_SEARCH_MIN_LENGTH = 3

/** Максимум символов в поиске: длиннее — сервер отвечает `400`. */
export const SALON_BARBER_SEARCH_MAX_LENGTH = 100

/**
 * Полный email: без пробелов, с `@` и доменом с точкой.
 *
 * Это не проверка адреса, а признак «строка — email, а не имя»: диалог по нему
 * решает предложить добавление по email, когда поиск кандидатов ничего не нашёл.
 */
const EMAIL_QUERY_PATTERN = /^[^\s@]+@[^\s@]+\.[^\s@]+$/

export function isEmailQuery(value: string): boolean {
  return EMAIL_QUERY_PATTERN.test(value)
}

export function fetchSalonBarbers(
  salonId: string,
  signal?: AbortSignal
): Promise<SalonBarber[]> {
  return apiRequest<SalonBarber[]>(
    `/salons/${salonId}/barbers`,
    signal ? { signal } : {},
    { validate: isSalonBarberList }
  )
}

export function searchSalonBarberCandidates(
  salonId: string,
  search: string,
  signal?: AbortSignal
): Promise<SalonBarber[]> {
  const query = new URLSearchParams({ search })

  return apiRequest<SalonBarber[]>(
    `/salons/${salonId}/barber-candidates?${query.toString()}`,
    signal ? { signal } : {},
    { validate: isSalonBarberList }
  )
}

/** Прикрепляет профиль к салону; ответ `204`. */
export async function attachSalonBarber(
  salonId: string,
  barberProfileId: string
): Promise<void> {
  await mutateWithCsrf<void>(`/salons/${salonId}/barbers`, {
    method: 'POST',
    body: JSON.stringify({ barberProfileId }),
  })
}

/** Открепляет профиль от салона; ответ `204`, владельца убрать нельзя (`409`). */
export async function detachSalonBarber(
  salonId: string,
  barberProfileId: string
): Promise<void> {
  await mutateWithCsrf<void>(`/salons/${salonId}/barbers/${barberProfileId}`, {
    method: 'DELETE',
  })
}

/**
 * Прикрепляет мастера по email; ответ `204`.
 *
 * В отличие от поиска кандидатов сервер находит пользователя с ролью мастера даже
 * без профиля и создаёт минимальный профиль сам — поэтому это единственный путь
 * добавить мастера, который ещё не прошёл онбординг.
 */
export async function attachSalonBarberByEmail(
  salonId: string,
  email: string
): Promise<void> {
  await mutateWithCsrf<void>(`/salons/${salonId}/barbers/by-email`, {
    method: 'POST',
    body: JSON.stringify({ email }),
  })
}

/**
 * Русский текст ошибки состава салона. Публичные коды важнее английского `detail`;
 * `403` и `401` объясняют, почему действие не дошло до домена.
 */
export function describeSalonBarberError(
  error: unknown,
  fallback = 'Не удалось изменить состав салона. Попробуйте ещё раз.'
): string {
  if (!(error instanceof ApiError)) {
    return t(fallback)
  }

  if (error.hasCode('barberProfile.addSalon.duplicate')) {
    return t('Этот мастер уже работает в салоне.')
  }

  if (error.hasCode('barberProfile.notFound')) {
    return t('Мастер не найден — возможно, профиль удалён.')
  }

  if (error.hasCode('salon.barbers.inactive')) {
    return t('Профиль мастера выключен: его нельзя прикрепить к салону.')
  }

  // Добавление по email: `email.notFound` — тоже `404`, поэтому стоит выше общей
  // ветки `salon.notFound`, иначе диалог сказал бы «Салон больше не доступен».
  if (error.hasCode('salon.barbers.email.invalid')) {
    return t('Проверьте email.')
  }

  if (error.hasCode('salon.barbers.email.notFound')) {
    return t('Пользователь с таким email не найден.')
  }

  if (error.hasCode('salon.barbers.notBarber')) {
    return t(
      'Этот пользователь ещё не мастер: нужно подать заявку «Стать мастером» и дождаться одобрения.'
    )
  }

  if (error.hasCode('salon.barbers.accountInactive')) {
    return t('Аккаунт мастера выключен.')
  }

  if (error.hasCode('salon.barbers.owner')) {
    return t('Владельца салона нельзя убрать из его салона.')
  }

  if (error.hasCode('barberProfile.removeSalon.notFound')) {
    return t('Этот мастер уже не работает в салоне.')
  }

  if (error.hasCode('salon.notFound') || error.status === 404) {
    return t('Салон больше не доступен.')
  }

  if (error.status === 403 || error.hasCode('auth.forbidden')) {
    return t('Нет доступа к салону.')
  }

  if (error.status === 401) {
    return t('Сессия истекла — войдите снова.')
  }

  if (error.status === 409) {
    return t('Состав салона изменился. Обновите список и попробуйте снова.')
  }

  return describeApiFailure(error, fallback)
}

/** `409`/`404` значат, что список устарел: диалог перечитывает состав. */
export function isSalonBarberActionStale(error: unknown): boolean {
  return (
    error instanceof ApiError
    && (error.status === 404 || error.status === 409)
  )
}
