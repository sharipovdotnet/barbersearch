import { apiRequest } from '@/lib/api'
import type { BarberGrade } from '@/lib/barber-grade'
import type { Language } from '@/lib/barber-profile-labels'
import type { Page } from '@/lib/paging'
import type { PlaceKind } from '@/lib/place-kind'
import { isBarberSearchPage } from '@/lib/response-guards'
import type { SalonType } from '@/lib/salon-type'

/**
 * Публичный поиск барберов.
 *
 * `GET api/v1/barbers` не умеет текстовый поиск и не отдаёт цены, специализации или
 * услуги: витрина фильтрует по городу, дате, времени, специализации, услуге,
 * дополнительной услуге и типу заведения. Город сервер сравнивает точно
 * (`salon.City == city`), поэтому клиент лишь обрезает пробелы и не меняет регистр.
 * `time` — необязательное время `HH:mm`; сервер понимает его только вместе с датой
 * и трактует пару в поясе салона, поэтому форма сама подставляет сегодняшнюю дату,
 * когда клиент выбрал одно время. Справочные `specializationId`, `hairServiceId`,
 * `time` и `salonType` уходят только при выбранном значении: пустая строка —
 * «фильтра нет», и сервер такой параметр не получает вовсе. `additionalService` —
 * свободная подстрока: сервер сравнивает её без учёта регистра с любым элементом
 * списка дополнительных услуг барбера. `salonType` — имя формата заведения
 * (`Barbershop`, `BeautySalon`, …), а не подпись: подпись локализует только интерфейс.
 */

export type BarberSearchFilters = {
  /** Город салона; пустая строка — без фильтра. */
  city: string
  /** `YYYY-MM-DD` либо пустая строка — без фильтра. */
  date: string
  /** `''` — без фильтра. */
  specializationId: string
  /** `''` — без фильтра. */
  hairServiceId: string
  /** `HH:mm` — искать свободных в это время; `''` — без фильтра. */
  time: string
  /** Подстрока дополнительной услуги; `''` — без фильтра. */
  additionalService: string
  /** Формат заведения; `''` — без фильтра, любой тип. */
  salonType: SalonType | ''
}

/** Свежий объект пустых фильтров: форма и страница не делят одно состояние. */
export function emptyBarberSearchFilters(): BarberSearchFilters {
  return {
    city: '',
    date: '',
    specializationId: '',
    hairServiceId: '',
    time: '',
    additionalService: '',
    salonType: '',
  }
}

/**
 * Нормализует фильтры перед отправкой: город и дополнительная услуга обрезаются,
 * остальные значения передаются как есть. Общая функция нужна и странице, и хуку,
 * иначе новые поля теряются по дороге.
 */
export function normalizeBarberSearchFilters(
  filters: BarberSearchFilters
): BarberSearchFilters {
  return {
    city: filters.city.trim(),
    date: filters.date,
    specializationId: filters.specializationId,
    hairServiceId: filters.hairServiceId,
    time: filters.time,
    additionalService: filters.additionalService.trim(),
    salonType: filters.salonType,
  }
}

/** Строка выдачи; полей цены и услуг здесь нет по контракту. */
export type BarberSearchItem = {
  id: string
  displayName: string
  grade: BarberGrade
  yearsOfExperience: number
  /** Языки общения в том же виде, что и в карточке профиля. */
  languages: Language[]
  /** `null` — отзывов ещё нет; такие барберы идут в конце выдачи. */
  rating: number | null
  reviewsCount: number
  isVerified: boolean
  primarySalonId: string | null
  primarySalonName: string | null
  /** Тип основного места; `null` — барбер ещё не указал место приёма. */
  primaryPlaceKind: PlaceKind | null
  city: string | null
  /** Дополнительные услуги: карточка показывает, чем ещё занимается барбер. */
  additionalServices: string[]
  /** Аватар владельца профиля; `null`, если не загружен. */
  avatarUrl: string | null
}

/** Ровно 3 колонки × 4 ряда на десктопе. */
export const BARBER_SEARCH_PAGE_SIZE = 12

/**
 * Убирает из выдачи карточку самого мастера.
 *
 * Вошедший барбер не должен видеть и бронировать себя как клиента: его карточка
 * в публичном поиске ведёт на собственный профиль, где запись к себе — тупик.
 * `barberProfileId` — профиль текущей сессии, `null` (гость, клиент, админ)
 * значит «фильтровать нечего». Когда исключать нечего, возвращается исходный
 * массив: витрина перерисовывается на каждом ответе сервера, и лишняя копия
 * списка там не нужна.
 *
 * Фильтр живёт на рендере, а не в запросе: карточка исчезает сразу, как только
 * сессия подтвердила роль, и возвращается после выхода из аккаунта. Сервер про
 * профиль клиента не знает, поэтому страница выдачи остаётся прежней — одна
 * снятая карточка на страницу курсор не ломает.
 */
export function excludeOwnBarberProfile(
  items: BarberSearchItem[],
  barberProfileId: string | null
): BarberSearchItem[] {
  if (barberProfileId === null || barberProfileId === '') {
    return items
  }

  const visible = items.filter((item) => item.id !== barberProfileId)

  return visible.length === items.length ? items : visible
}

/**
 * Запрашивает одну страницу выдачи. `cursor` передаётся из прошлого ответа как есть;
 * `null` — первая страница.
 */
export async function searchBarbers(
  filters: BarberSearchFilters,
  cursor: string | null,
  signal: AbortSignal
): Promise<Page<BarberSearchItem>> {
  const query = new URLSearchParams({
    pageSize: String(BARBER_SEARCH_PAGE_SIZE),
  })

  const city = filters.city.trim()
  if (city !== '') {
    query.set('city', city)
  }

  if (filters.date !== '') {
    query.set('date', filters.date)
  }

  if (filters.specializationId !== '') {
    query.set('specializationId', filters.specializationId)
  }

  if (filters.hairServiceId !== '') {
    query.set('hairServiceId', filters.hairServiceId)
  }

  if (filters.time !== '') {
    query.set('time', filters.time)
  }

  if (filters.salonType !== '') {
    query.set('salonType', filters.salonType)
  }

  const additionalService = filters.additionalService.trim()
  if (additionalService !== '') {
    query.set('additionalService', additionalService)
  }

  if (cursor) {
    query.set('cursor', cursor)
  }

  return apiRequest<Page<BarberSearchItem>>(
    `/barbers?${query.toString()}`,
    { signal },
    { validate: isBarberSearchPage }
  )
}
