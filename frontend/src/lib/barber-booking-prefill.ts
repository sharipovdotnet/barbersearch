import { isGuid } from '@/lib/barber-path'
import type { BarberSearchFilters } from '@/lib/barber-search'
import type { BarberSlot } from '@/lib/barber-slots'
import { formatTime } from '@/lib/format'

/**
 * Перенос фильтров поиска в карточку барбера.
 *
 * Витрина уже знает дату, время и услугу, но карточка начинала запись с чистого
 * листа. Три значения уходят в query-параметры ссылки результата и читаются на
 * карточке один раз. Город, специализация, дополнительная услуга и тип заведения
 * не переносятся: на карточке для них нет поля, а менять место или салон за клиента
 * нельзя (§2 требований среза).
 *
 * Модуль чистый: разбор не доверяет адресу и отбрасывает всё, что не похоже на
 * `YYYY-MM-DD`, `HH:mm` или GUID услуги. «Не в прошлом» проверяет карточка: только
 * у неё есть пояс салона. Отсутствующее или невалидное значение остаётся пустым,
 * поэтому карточка ведёт себя как при обычной прямой ссылке.
 */

/** Три значения, которые карточка принимает из поиска. */
export type BarberBookingPrefill = {
  /** Локальная дата салона `YYYY-MM-DD`; пустая строка — не переносить. */
  date: string
  /** Локальное время салона `HH:mm`; пустая строка — не переносить. */
  time: string
  /** `hair_services.id`; пустая строка — не переносить. */
  serviceId: string
}

/** Значения `date`, `time` и `service` в адресе карточки. */
const DATE_PARAM = 'date'
const TIME_PARAM = 'time'
const SERVICE_PARAM = 'service'

const DATE_PATTERN = /^\d{4}-\d{2}-\d{2}$/
const TIME_PATTERN = /^([01]\d|2[0-3]):[0-5]\d$/

/** Фильтры, из которых собирается адрес: остальные поля поиска не переносятся. */
export type BarberPrefillFilters = Partial<
  Pick<BarberSearchFilters, 'date' | 'time' | 'hairServiceId'>
>

/** Пустой перенос: карточка не подставляет ничего. */
export const EMPTY_BARBER_BOOKING_PREFILL: BarberBookingPrefill = {
  date: '',
  time: '',
  serviceId: '',
}

/**
 * Query-строка карточки или пустая строка, если переносить нечего.
 *
 * Порядок фиксирован (`date`, `time`, `service`), чтобы ссылки на одну и ту же
 * выдачу совпадали. Только непустые значения: пустое поле фильтра не должно
 * появиться в адресе даже пустым параметром.
 */
export function buildBarberPrefillQuery(
  filters: BarberPrefillFilters
): string {
  const query = new URLSearchParams()

  if (filters.date !== undefined && filters.date !== '') {
    query.set(DATE_PARAM, filters.date)
  }

  if (filters.time !== undefined && filters.time !== '') {
    query.set(TIME_PARAM, filters.time)
  }

  if (
    filters.hairServiceId !== undefined &&
    filters.hairServiceId !== ''
  ) {
    query.set(SERVICE_PARAM, filters.hairServiceId)
  }

  const value = query.toString()

  return value === '' ? '' : `?${value}`
}

/**
 * Разбирает адрес карточки: принимает и `?date=…`, и полный `pathname?date=…`.
 *
 * Каждое поле проверяется отдельно: битая дата не должна прятать валидную услугу,
 * и наоборот. Невалидное значение становится пустой строкой, то есть «не переносить».
 */
export function parseBarberPrefill(search: string): BarberBookingPrefill {
  const queryStart = search.indexOf('?')
  const params = new URLSearchParams(
    queryStart === -1 ? search : search.slice(queryStart + 1)
  )

  const date = params.get(DATE_PARAM) ?? ''
  const time = params.get(TIME_PARAM) ?? ''
  const service = params.get(SERVICE_PARAM) ?? ''

  return {
    date: isCalendarDate(date) ? date : '',
    time: isTimeOfDay(time) ? time : '',
    serviceId: isGuid(service) ? service : '',
  }
}

/**
 * Слот, который карточка выбирает за клиента.
 *
 * Порядок правила: точное совпадение старта с перенесённым временем, затем первый
 * старт позже него, затем первый слот дня. Слоты сервера уже свободны, поэтому
 * «занятость» здесь не проверяется, а выдумать слот нельзя: пустой список даёт
 * `null`, и карточка оставляет пустое состояние.
 *
 * Сравниваются локальные `HH:mm` в поясе салона: клиент видел в поиске именно это
 * время, а `startAt` приходит UTC-инстантом. Порядок ответа не гарантирован,
 * поэтому список сортируется по инстанту, а не по строке.
 */
export function pickPrefillSlot(
  slots: readonly BarberSlot[],
  time: string,
  timeZoneId: string
): BarberSlot | null {
  if (slots.length === 0) {
    return null
  }

  const ordered = [...slots].sort(
    (left, right) => Date.parse(left.startAt) - Date.parse(right.startAt)
  )

  if (!isTimeOfDay(time)) {
    return ordered[0] ?? null
  }

  let firstLater: BarberSlot | null = null

  for (const slot of ordered) {
    const localTime = formatTime(slot.startAt, timeZoneId)

    if (localTime === time) {
      return slot
    }

    if (firstLater === null && localTime > time) {
      firstLater = slot
    }
  }

  return firstLater ?? ordered[0] ?? null
}

/** Реальная календарная дата: `2026-02-30` не должна дойти до поля и запроса. */
function isCalendarDate(value: string): boolean {
  if (!DATE_PATTERN.test(value)) {
    return false
  }

  const parsed = new Date(`${value}T00:00:00Z`)

  return (
    !Number.isNaN(parsed.getTime()) &&
    parsed.toISOString().slice(0, 10) === value
  )
}

/** `HH:mm` в сутках: `24:00` и `9:30` не должны попасть в поле времени. */
function isTimeOfDay(value: string): boolean {
  return TIME_PATTERN.test(value)
}
