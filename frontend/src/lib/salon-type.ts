/**
 * Торговый формат заведения: что это за место по виду бизнеса.
 *
 * `Barbershop` — барбершоп, `HairdressingSalon` — парикмахерская,
 * `ColorStudio` — студия колористики, `BeautySalon` — салон красоты. Формат
 * ортогонален `PlaceKind` (как устроен приём) и приходит из API именем, поэтому
 * здесь union, а не `enum`: `erasableSyntaxOnly` запрещает `enum` (§4).
 */

import { t } from '@/i18n'

export type SalonType =
  | 'Barbershop'
  | 'HairdressingSalon'
  | 'ColorStudio'
  | 'BeautySalon'

/** Русские подписи формата: в API значения остаются английскими. */
export const SALON_TYPE_LABELS: Record<SalonType, string> = {
  Barbershop: 'Барбершоп',
  HairdressingSalon: 'Парикмахерская',
  ColorStudio: 'Студия колористики',
  BeautySalon: 'Салон красоты',
}

/** Подсказки радио-группы — по одной строке на вариант (§5.2). */
export const SALON_TYPE_HINTS: Record<SalonType, string> = {
  Barbershop: 'Стрижки и борода, мужской формат.',
  HairdressingSalon: 'Классические стрижки, укладка и уход.',
  ColorStudio: 'Окрашивание, блонд и тонирование.',
  BeautySalon: 'Волосы, ногти и косметология в одном месте.',
}

/** Порядок радио-группы: от мужского формата к универсальному салону. */
export const SALON_TYPE_ORDER: readonly SalonType[] = [
  'Barbershop',
  'HairdressingSalon',
  'ColorStudio',
  'BeautySalon',
]

/** Формат по умолчанию: сервер тоже создаёт салон барбершопом. */
export const DEFAULT_SALON_TYPE: SalonType = 'Barbershop'

/** Проверка значения из ответа API: неизвестный `type` — битый контракт (§9.1). */
export function isSalonType(value: unknown): value is SalonType {
  return (
    typeof value === 'string' &&
    SALON_TYPE_ORDER.includes(value as SalonType)
  )
}

/**
 * Подпись формата из непроверенного значения.
 *
 * Строгий guard уже отбрасывает неизвестный `type`, но частичные источники
 * (старый DTO или кэш) могут прийти без поля: `null` честнее выдуманной подписи,
 * а UI решает, показать прочерк или скрыть строку.
 */
export function salonTypeLabel(value: unknown): string | null {
  return isSalonType(value) ? t(SALON_TYPE_LABELS[value]) : null
}
