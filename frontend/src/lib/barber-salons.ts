import { t } from '@/i18n'
import { ApiError, apiRequest } from '@/lib/api'
import type { DayOfWeek } from '@/lib/barber-profile-labels'
import {
  parseSalonWorkingHours,
  type BarberScheduleDay,
} from '@/lib/barber-schedule'
import { mutateWithCsrf } from '@/lib/csrf'
import { describeApiFailure } from '@/lib/errors'
import type { PlaceKind } from '@/lib/place-kind'
import {
  isCreatedId,
  isBarberSalonSummaryList,
  isSalonWorkingHoursUpdate,
} from '@/lib/response-guards'
import type { SalonInput } from '@/lib/salon-form'
import type { SalonModerationStatus } from '@/lib/salon-moderation'

/**
 * Салоны барбера в кабинете.
 *
 * `GET /api/v1/barber-profiles/{id}/salons` — все привязки профиля, основной салон первым.
 * Список не фильтруется по активности и модерации: «Мои салоны» — рабочий список,
 * а не витрина, поэтому салон «на проверке» и отклонённый тоже видны владельцу.
 * Строка несёт полные поля салона и `ownerUserId`: по нему UI решает, показывать ли
 * правку, а форма заполняет текущие адрес, координаты и контакты без повторного ввода.
 */

export type BarberSalonSummary = {
  salonId: string
  name: string
  city: string
  address: string
  timeZoneId: string
  /**
   * Часы работы салона: `null` — старый сервер поля не прислал, экран часов
   * недоступен; `[]` — часы ещё не заданы, форма начинается с будней.
   */
  workingHours: BarberScheduleDay[] | null
  /** Тип места; от него зависят бейдж и подпись в «Моих салонах». */
  kind: PlaceKind
  /** `false` — скрытое место: в каталог не попадает и не проходит модерацию. */
  isListed: boolean
  isPrimary: boolean
  country: string
  postalCode: string | null
  latitude: number
  longitude: number
  phoneNumber: string | null
  websiteUrl: string | null
  /** Владелец-барбер; `null` у салона, созданного администратором. */
  ownerUserId: string | null
  moderationStatus: SalonModerationStatus
  rejectionReason: string | null
}

export type AttachSalonInput = {
  salonId: string
  isPrimary: boolean
}

export function fetchBarberProfileSalons(
  barberProfileId: string,
  signal?: AbortSignal
): Promise<BarberSalonSummary[]> {
  return apiRequest<BarberSalonSummary[]>(
    `/barber-profiles/${barberProfileId}/salons`,
    signal ? { signal } : {},
    { validate: isBarberSalonSummaryList }
  ).then((salons) => salons.map(normalizeBarberSalonSummary))
}

/**
 * Приводит строку «Моих салонов» к предсказуемым часам работы.
 *
 * Отсутствие `workingHours` — это старый сервер, а не «часов нет»: экран без данных
 * хуже отсутствующего действия, поэтому карточка скрывает «Часы работы» при `null`.
 * Присланный, но неполный или битый список — «часы не заданы» (`[]`): частичная
 * неделя не должна молча служить рамкой для графиков мастеров.
 */
export function normalizeBarberSalonSummary(
  salon: BarberSalonSummary
): BarberSalonSummary {
  // Guard списка намеренно терпит отсутствие поля, поэтому тип строки его обещает,
  // хотя в рантайме его может не быть. Форму решает `parseSalonWorkingHours`.
  const workingHours = (salon as { workingHours?: unknown }).workingHours

  return {
    ...salon,
    workingHours:
      workingHours === undefined ? null : parseSalonWorkingHours(workingHours),
  }
}

/** Мастер, чей сохранённый график вышел за новую рамку часов салона. */
export type SalonHoursAffected = {
  barberProfileId: string
  displayName: string
  /** Дни, в которые график мастера больше не помещается. */
  days: DayOfWeek[]
}

/** Ответ `PUT /api/v1/salons/{id}/working-hours`. */
export type SalonHoursUpdate = {
  affected: SalonHoursAffected[]
}

/**
 * Полная замена часов работы салона: ровно семь дней.
 *
 * Ответ несёт мастеров, чьи графики вышли за новую рамку: сервер не отказывает
 * в сохранении, а просит владельца попросить их поправить часы.
 */
export function replaceSalonWorkingHours(
  salonId: string,
  days: readonly BarberScheduleDay[]
): Promise<SalonHoursUpdate> {
  return mutateWithCsrf<SalonHoursUpdate>(`/salons/${salonId}/working-hours`, {
    method: 'PUT',
    body: JSON.stringify({ days }),
    validate: isSalonWorkingHoursUpdate,
  })
}

export type CreateOwnSalonResult = {
  id: string
}

/**
 * Создание собственного салона барбера: `POST /api/v1/salons/own`.
 *
 * Тело — те же поля, что у админского `POST /api/v1/salons`, поэтому форма общая.
 * Профиль берётся из claim'а, а не из тела: барбер без профиля получит
 * `403 barberProfile.notFound`. Салон создаётся `Pending` и сразу привязывается
 * к профилю, поэтому после `201` достаточно перечитать «Мои салоны».
 */
export async function createOwnSalon(
  input: SalonInput
): Promise<CreateOwnSalonResult> {
  return mutateWithCsrf<CreateOwnSalonResult>('/salons/own', {
    method: 'POST',
    body: JSON.stringify(input),
    validate: isCreatedId,
  })
}

/**
 * Привязка активного салона к профилю. Контракт `POST` существующий: тело — только
 * `salonId` и `isPrimary`, признак «основной» с прежнего салона снимает домен.
 */
export async function attachSalon(
  barberProfileId: string,
  input: AttachSalonInput
): Promise<void> {
  await mutateWithCsrf<void>(`/barber-profiles/${barberProfileId}/salons`, {
    method: 'POST',
    body: JSON.stringify(input),
  })
}

/** Выбор был сделан по устаревшему каталогу: список «Мои салоны» пора перечитать. */
export function isSalonAttachStale(error: unknown): boolean {
  return (
    error instanceof ApiError
    && (
      error.hasCode('barberProfile.addSalon.duplicate')
      || error.hasCode('barberProfile.addSalon.salonNotFound')
      || error.status === 404
      || error.status === 409
    )
  )
}

/**
 * Ошибки привязки салона: публичные коды важнее английского `detail`.
 *
 * `409` дубликата и `404` исчезнувшего салона не закрывают диалог: пользователь
 * выбирает другую строку, а список «Мои салоны» обновляется.
 */
export function describeSalonAttachError(
  error: unknown,
  fallback = 'Не удалось добавить салон. Попробуйте ещё раз.'
): string {
  if (!(error instanceof ApiError)) {
    return t(fallback)
  }

  if (error.hasCode('barberProfile.addSalon.duplicate')) {
    return t('Этот салон уже добавлен.')
  }

  if (error.hasCode('barberProfile.addSalon.salonNotFound')) {
    return t('Салон больше не доступен.')
  }

  if (error.status === 403 || error.hasCode('auth.forbidden')) {
    return t('Нет доступа к профилю.')
  }

  if (error.status === 401) {
    return t('Сессия истекла — войдите снова.')
  }

  return describeApiFailure(error, fallback)
}
