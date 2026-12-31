import { describe, expect, it } from 'vitest'

import {
  isValidTelegramUsername,
  normalizeTelegramUsername,
  TELEGRAM_USERNAME_INVALID_MESSAGE,
  telegramUsernameError,
  telegramUsernameUpdateValue,
  telegramUsernameValue,
} from '@/lib/telegram-username'

/**
 * Правила имени Telegram совпадают с доменным `TelegramUsername`: нормализация,
 * обязательный алфавит и семантика `null` / `''` в правке.
 */
describe('normalizeTelegramUsername', () => {
  it('срезает пробелы, снимает один ведущий @ и переводит в нижний регистр', () => {
    expect(normalizeTelegramUsername('  @Ivan_Barber  ')).toBe('ivan_barber')
    expect(normalizeTelegramUsername('Ivan_Barber')).toBe('ivan_barber')
    expect(normalizeTelegramUsername('@ivan_barber')).toBe('ivan_barber')
  })

  it('снимает только один @: второй остаётся и делает имя невалидным', () => {
    expect(normalizeTelegramUsername('@@ivan_barber')).toBe('@ivan_barber')
    expect(isValidTelegramUsername('@ivan_barber')).toBe(false)
  })
})

describe('isValidTelegramUsername', () => {
  it('принимает границы 5 и 32 и допустимые символы', () => {
    expect(isValidTelegramUsername('abcde')).toBe(true)
    expect(isValidTelegramUsername('abc_123')).toBe(true)
    expect(isValidTelegramUsername('a'.repeat(32))).toBe(true)
  })

  it('отвергает длину вне границ и кириллицу, дефис, точку и пробел', () => {
    expect(isValidTelegramUsername('abcd')).toBe(false)
    expect(isValidTelegramUsername('a'.repeat(33))).toBe(false)
    expect(isValidTelegramUsername('ivan_барбер')).toBe(false)
    expect(isValidTelegramUsername('ivan-barber')).toBe(false)
    expect(isValidTelegramUsername('ivan.barber')).toBe(false)
    expect(isValidTelegramUsername('ivan barber')).toBe(false)
  })
})

describe('telegramUsernameError', () => {
  it('пустое и пробельное значение ошибкой не считается', () => {
    expect(telegramUsernameError('')).toBeNull()
    expect(telegramUsernameError('   ')).toBeNull()
  })

  it('принимает @ и верхний регистр, а недопустимое значение объясняет', () => {
    expect(telegramUsernameError('@Ivan_Barber')).toBeNull()
    expect(telegramUsernameError('@')).toBe(TELEGRAM_USERNAME_INVALID_MESSAGE)
    expect(telegramUsernameError('тим')).toBe(TELEGRAM_USERNAME_INVALID_MESSAGE)
  })
})

describe('telegramUsernameValue', () => {
  it('пустое значение — null, иначе канонический вид', () => {
    expect(telegramUsernameValue('')).toBeNull()
    expect(telegramUsernameValue('   ')).toBeNull()
    expect(telegramUsernameValue('  @Ivan_Barber ')).toBe('ivan_barber')
  })
})

describe('telegramUsernameUpdateValue', () => {
  it('нетронутое поле — null, чтобы не затереть сохранённое имя', () => {
    expect(telegramUsernameUpdateValue('ivan_barber', 'ivan_barber')).toBeNull()
    expect(telegramUsernameUpdateValue('', '')).toBeNull()
  })

  it('очищенное поле — пустая строка, а не null', () => {
    expect(telegramUsernameUpdateValue('', 'ivan_barber')).toBe('')
    expect(telegramUsernameUpdateValue('   ', 'ivan_barber')).toBe('')
  })

  it('новое имя уходит в каноническом виде', () => {
    expect(telegramUsernameUpdateValue('@New_Barber', 'ivan_barber')).toBe(
      'new_barber'
    )
    expect(telegramUsernameUpdateValue('@New_Barber', '')).toBe('new_barber')
  })
})
