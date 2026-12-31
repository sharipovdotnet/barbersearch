import { describe, expect, it } from 'vitest'

import {
  isValidMaxUsername,
  MAX_USERNAME_INVALID_MESSAGE,
  maxUsernameError,
  maxUsernameUpdateValue,
  maxUsernameValue,
  normalizeMaxUsername,
} from '@/lib/max-username'

/**
 * Правила имени MAX совпадают с доменным `MaxUsername`: нормализация,
 * обязательный алфавит и семантика `null` / `''` в правке.
 */
describe('normalizeMaxUsername', () => {
  it('срезает пробелы, снимает один ведущий @ и переводит в нижний регистр', () => {
    expect(normalizeMaxUsername('  @Ivan_Max  ')).toBe('ivan_max')
    expect(normalizeMaxUsername('Ivan_Max')).toBe('ivan_max')
    expect(normalizeMaxUsername('@ivan_max')).toBe('ivan_max')
  })

  it('снимает только один @: второй остаётся и делает имя невалидным', () => {
    expect(normalizeMaxUsername('@@ivan_max')).toBe('@ivan_max')
    expect(isValidMaxUsername('@ivan_max')).toBe(false)
  })
})

describe('isValidMaxUsername', () => {
  it('принимает границы 5 и 32 и допустимые символы', () => {
    expect(isValidMaxUsername('abcde')).toBe(true)
    expect(isValidMaxUsername('abc_123')).toBe(true)
    expect(isValidMaxUsername('a'.repeat(32))).toBe(true)
  })

  it('отвергает длину вне границ и кириллицу, дефис, точку и пробел', () => {
    expect(isValidMaxUsername('abcd')).toBe(false)
    expect(isValidMaxUsername('a'.repeat(33))).toBe(false)
    expect(isValidMaxUsername('ivan_макс')).toBe(false)
    expect(isValidMaxUsername('ivan-max')).toBe(false)
    expect(isValidMaxUsername('ivan.max')).toBe(false)
    expect(isValidMaxUsername('ivan max')).toBe(false)
  })
})

describe('maxUsernameError', () => {
  it('пустое и пробельное значение ошибкой не считается', () => {
    expect(maxUsernameError('')).toBeNull()
    expect(maxUsernameError('   ')).toBeNull()
  })

  it('принимает @ и верхний регистр, а недопустимое значение объясняет', () => {
    expect(maxUsernameError('@Ivan_Max')).toBeNull()
    expect(maxUsernameError('@')).toBe(MAX_USERNAME_INVALID_MESSAGE)
    expect(maxUsernameError('макс')).toBe(MAX_USERNAME_INVALID_MESSAGE)
  })
})

describe('maxUsernameValue', () => {
  it('пустое значение — null, иначе канонический вид', () => {
    expect(maxUsernameValue('')).toBeNull()
    expect(maxUsernameValue('   ')).toBeNull()
    expect(maxUsernameValue('  @Ivan_Max ')).toBe('ivan_max')
  })
})

describe('maxUsernameUpdateValue', () => {
  it('нетронутое поле — null, чтобы не затереть сохранённое имя', () => {
    expect(maxUsernameUpdateValue('ivan_max', 'ivan_max')).toBeNull()
    expect(maxUsernameUpdateValue('', '')).toBeNull()
  })

  it('очищенное поле — пустая строка, а не null', () => {
    expect(maxUsernameUpdateValue('', 'ivan_max')).toBe('')
    expect(maxUsernameUpdateValue('   ', 'ivan_max')).toBe('')
  })

  it('новое имя уходит в каноническом виде', () => {
    expect(maxUsernameUpdateValue('@New_Max', 'ivan_max')).toBe('new_max')
    expect(maxUsernameUpdateValue('@New_Max', '')).toBe('new_max')
  })
})
