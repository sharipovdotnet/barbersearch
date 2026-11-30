import { describe, expect, it } from 'vitest'

import {
  DEFAULT_SALON_TYPE,
  isSalonType,
  SALON_TYPE_HINTS,
  SALON_TYPE_LABELS,
  SALON_TYPE_ORDER,
  salonTypeLabel,
  type SalonType,
} from '@/lib/salon-type'

/**
 * Торговый формат заведения — словарь и проверка значения.
 *
 * Формат приходит из API именем и ортогонален типу места, поэтому проверяем
 * все четыре подписи, порядок радио-группы и то, что число или чужое имя
 * не считаются форматом.
 */

describe('salon-type', () => {
  it('переводит все четыре значения на русский', () => {
    expect(SALON_TYPE_LABELS).toStrictEqual({
      Barbershop: 'Барбершоп',
      HairdressingSalon: 'Парикмахерская',
      ColorStudio: 'Студия колористики',
      BeautySalon: 'Салон красоты',
    })
    expect(SALON_TYPE_HINTS).toStrictEqual({
      Barbershop: 'Стрижки и борода, мужской формат.',
      HairdressingSalon: 'Классические стрижки, укладка и уход.',
      ColorStudio: 'Окрашивание, блонд и тонирование.',
      BeautySalon: 'Волосы, ногти и косметология в одном месте.',
    })
  })

  it('держит порядок радио-группы от барбершопа к салону красоты', () => {
    expect(SALON_TYPE_ORDER).toStrictEqual([
      'Barbershop',
      'HairdressingSalon',
      'ColorStudio',
      'BeautySalon',
    ])
  })

  it('создаёт салон барбершопом по умолчанию', () => {
    expect(DEFAULT_SALON_TYPE).toBe('Barbershop')
  })

  it('узнаёт только известные значения', () => {
    for (const type of SALON_TYPE_ORDER) {
      expect(isSalonType(type)).toBe(true)
    }

    expect(isSalonType('Penthouse')).toBe(false)
    expect(isSalonType('barbershop')).toBe(false)
    expect(isSalonType(1)).toBe(false)
    expect(isSalonType(null)).toBe(false)
    expect(isSalonType(undefined)).toBe(false)
    expect(isSalonType({ type: 'Barbershop' })).toBe(false)
  })

  it('подписывает известный формат и молчит на неизвестном', () => {
    expect(salonTypeLabel('Barbershop')).toBe('Барбершоп')
    expect(salonTypeLabel('ColorStudio')).toBe('Студия колористики')
    expect(salonTypeLabel('Penthouse')).toBeNull()
    expect(salonTypeLabel(4)).toBeNull()
    expect(salonTypeLabel(null)).toBeNull()

    // Тип сужает union: список ниже не компилируется с чужим значением.
    const types: SalonType[] = [...SALON_TYPE_ORDER]
    expect(types).toHaveLength(4)
  })
})
