import { t } from '@/i18n'

/**
 * Имя пользователя Telegram в формах профиля пользователя и мастера.
 *
 * Правила повторяют доменный объект-значение `TelegramUsername`: значение
 * нормализуется (пробелы по краям, один ведущий `@`, нижний регистр) и должно
 * состоять из 5–32 латинских букв, цифр и подчёркиваний. Пустое значение —
 * «имени нет»: поле необязательно.
 */

/** Нижняя граница совпадает с `Constants.MIN_TELEGRAM_USERNAME_LENGTH`. */
export const TELEGRAM_USERNAME_MIN_LENGTH = 5

/** Верхняя граница совпадает с `Constants.MAX_TELEGRAM_USERNAME_LENGTH`. */
export const TELEGRAM_USERNAME_MAX_LENGTH = 32

/** Одно правило — одна формулировка для клиента и серверных кодов. */
export const TELEGRAM_USERNAME_INVALID_MESSAGE =
  'Имя Telegram — от 5 до 32 символов: латинские буквы, цифры и подчёркивание.'

/** Подсказка под полем: зачем оно нужно. */
export const TELEGRAM_USERNAME_HINT =
  'Используется для уведомлений в Telegram.'

/** Канонический вид: без пробелов по краям, без одного ведущего `@`, в нижнем регистре. */
export function normalizeTelegramUsername(value: string): string {
  const trimmed = value.trim()
  const withoutAt = trimmed.startsWith('@') ? trimmed.slice(1) : trimmed

  return withoutAt.toLowerCase()
}

/** Проверка уже нормализованного имени: латиница, цифры и подчёркивание, 5–32 символа. */
export function isValidTelegramUsername(normalizedValue: string): boolean {
  if (
    normalizedValue.length < TELEGRAM_USERNAME_MIN_LENGTH ||
    normalizedValue.length > TELEGRAM_USERNAME_MAX_LENGTH
  ) {
    return false
  }

  for (const symbol of normalizedValue) {
    if (
      !(
        (symbol >= 'a' && symbol <= 'z') ||
        (symbol >= '0' && symbol <= '9') ||
        symbol === '_'
      )
    ) {
      return false
    }
  }

  return true
}

/**
 * Ошибка необязательного поля или `null`, если значение допустимо.
 *
 * Пустая и пробельная строка — «имени нет», это не ошибка. Ведущий `@` допускается:
 * его снимает нормализация, как на сервере.
 */
export function telegramUsernameError(value: string): string | null {
  if (value.trim() === '') {
    return null
  }

  return isValidTelegramUsername(normalizeTelegramUsername(value))
    ? null
    : t(TELEGRAM_USERNAME_INVALID_MESSAGE)
}

/** Значение для создания: пустое — `null`, иначе канонический вид. */
export function telegramUsernameValue(value: string): string | null {
  const normalized = normalizeTelegramUsername(value)

  return normalized === '' ? null : normalized
}

/**
 * Значение для правки: `null` — «не менять», `''` — очистить, иначе новое имя.
 *
 * Форма сравнивает текущее поле с исходным: нетронутое поле не должно затирать
 * сохранённое имя, а намеренно очищенное обязано отправить явную пустую строку.
 */
export function telegramUsernameUpdateValue(
  current: string,
  baseline: string
): string | null {
  if (current === baseline) {
    return null
  }

  if (current.trim() === '') {
    return ''
  }

  return normalizeTelegramUsername(current)
}
