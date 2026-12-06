import { t } from '@/i18n'

/**
 * Ввод телефона в формах.
 *
 * Правила те же, что в мобильном клиенте (`PhoneInput` и доменный `PhoneNumber`):
 * в поле стоит нестираемое начало `+7`, разделители отбрасываются, а номер
 * проверяется как российский мобильный. Общий модуль нужен профилю и будущим
 * формам, чтобы веб и телефон принимали одинаковые записи.
 */

/** Нестираемое начало поля — только код страны: девятку человек набирает сам. */
export const PHONE_MOBILE_PREFIX = '+7'

/** Длина {@link PHONE_MOBILE_PREFIX} в символах. */
export const PHONE_MOBILE_PREFIX_LENGTH = 2

/**
 * Сколько цифр национальной части помещается в номер: одна из одиннадцати уже
 * занята кодом страны.
 */
const NATIONAL_DIGITS_LENGTH = 10

/** Верхняя граница исходной строки — как у серверного `PhoneNumber.MAX_INPUT_LENGTH`. */
const MAX_PHONE_INPUT_LENGTH = 32

export type PhoneInputEdit = {
  /** Текст, который должен стоять в поле; `null`-значение нормализуется в префикс. */
  text: string
  /** Позиция курсора сразу после нормализованного текста. */
  caret: number
}

/**
 * Приводит текст поля к скелету `+7XXXXXXXXXX` и пересчитывает курсор.
 *
 * Разделители не сохраняются: курсор после отбрасывания скобок и дефисов указывал бы
 * в другое место. Пустое значение становится началом `+7` — его показывает поле в
 * фокусе, а подсказку с примером номера возвращает снятие фокуса.
 */
export function normalizePhoneInput(
  value: string,
  caretPosition: number
): PhoneInputEdit {
  const raw = value
  const { digits, dropped } = readNationalDigits(raw)
  const text = `${PHONE_MOBILE_PREFIX}${digits}`

  // Уже нормализованное значение не трогаем: иначе курсор дёргался бы при наборе
  // в конце номера.
  if (text === raw) {
    return { text: raw, caret: caretPosition }
  }

  const caret = Math.max(0, Math.min(caretPosition, raw.length))
  let digitsBefore = 0

  for (let index = 0; index < caret; index += 1) {
    if (isAsciiDigit(raw[index])) {
      digitsBefore += 1
    }
  }

  const restBefore = Math.max(0, Math.min(digitsBefore - dropped, digits.length))

  return { text, caret: PHONE_MOBILE_PREFIX_LENGTH + restBefore }
}

/**
 * В значении есть цифры национальной части, а не только начало `+7`.
 *
 * Проверка идёт по цифрам, а не по префиксу строки: значение могло прийти из модели
 * без `+` («9991234567») или с местной восьмёркой.
 */
export function hasNationalPhoneDigits(
  value: string | null | undefined
): boolean {
  return readNationalDigits(value ?? '').digits.length > 0
}

/**
 * Проверяет, что непустая строка — российский мобильный номер.
 *
 * Повторяет серверное правило `PhoneNumber.TryNormalize`: принимаются 10 или 11
 * цифр, `+` только первым символом, а национальная часть начинается с `9`.
 * Разделители привычной записи — пробелы, дефисы и скобки — допускаются.
 */
export function isValidRussianMobilePhone(
  value: string | null | undefined
): boolean {
  if (value === null || value === undefined) {
    return false
  }

  const trimmed = value.trim()

  if (trimmed.length === 0 || trimmed.length > MAX_PHONE_INPUT_LENGTH) {
    return false
  }

  let digits = ''
  let hasPlus = false

  for (let index = 0; index < trimmed.length; index += 1) {
    const symbol = trimmed[index]

    if (isAsciiDigit(symbol)) {
      digits += symbol

      continue
    }

    if (symbol === '+') {
      if (index !== 0) {
        return false
      }

      hasPlus = true

      continue
    }

    if (
      /\s/u.test(symbol) ||
      symbol === '-' ||
      symbol === '(' ||
      symbol === ')'
    ) {
      continue
    }

    return false
  }

  if (digits.length < 10 || digits.length > 11) {
    return false
  }

  let start = 0

  if (digits.length === 11) {
    // «+8…» — уже другой код страны, а не российский номер.
    if (digits[0] === '7' || (digits[0] === '8' && !hasPlus)) {
      start = 1
    } else {
      return false
    }
  } else if (hasPlus) {
    // «+7» и всего десять цифр — в номере не хватает цифры.
    return false
  }

  // Российские мобильные начинаются с 9: городские диапазоны не подходят.
  return digits[start] === '9'
}

/**
 * Текст «номер не заполнен»: один источник для заявки и профиля мастера.
 *
 * Это константа-источник, как в доменных правилах: на месте вывода её передают
 * в `t()`, а `check-i18n` находит перевод по значению.
 */
export const WORK_PHONE_REQUIRED_MESSAGE = 'Укажите рабочий телефон.'

/** Текст «номер не похож на российский мобильный»: общий для обеих форм. */
export const WORK_PHONE_INVALID_MESSAGE =
  'Похоже, в номере опечатка. Нужен российский мобильный номер, например +7 999 123-45-67.'

/**
 * Проверяет рабочий телефон мастера: обязателен и должен быть российским мобильным.
 *
 * Заявка «Стать мастером» и профиль спрашивают одно и то же поле, поэтому правило
 * живёт здесь, а не дублируется в двух компонентах. `null` — значение корректно,
 * иначе готовый русский текст ошибки.
 */
export function validateWorkPhone(value: string): string | null {
  if (!hasNationalPhoneDigits(value)) {
    return t(WORK_PHONE_REQUIRED_MESSAGE)
  }

  return isValidRussianMobilePhone(value) ? null : t(WORK_PHONE_INVALID_MESSAGE)
}

/**
 * Каноническая запись `+7XXXXXXXXXX` из того, что человек ввёл в поле.
 *
 * Номер отправляется на сервер только в этом виде: разделители и местная
 * восьмёрка — детали ввода, а контракт ждёт `+7` и десять цифр. Пустое значение
 * остаётся пустым — `+7` из одного префикса номером не считается.
 */
export function canonicalizeRussianMobilePhone(value: string): string {
  if (!hasNationalPhoneDigits(value)) {
    return ''
  }

  return normalizePhoneInput(value, value.length).text
}

/**
 * Оставляет цифры национальной части: отбрасывает код страны и местную восьмёрку,
 * обрезая остаток до десяти цифр.
 *
 * Код страны уже стоит в поле префиксом, поэтому из него вычитается ровно одна цифра.
 * Повторный код — след вставки или автозаполнения — отбрасывается, пока без него в
 * номере всё ещё помещается национальная часть; так же распознаётся «9», набранная
 * перед вставленным полным номером.
 */
function readNationalDigits(raw: string): { digits: string; dropped: number } {
  const hasPrefix = raw.startsWith(PHONE_MOBILE_PREFIX)
  const source = hasPrefix ? raw.slice(PHONE_MOBILE_PREFIX_LENGTH) : raw
  const all: string[] = []

  for (const symbol of source) {
    if (isAsciiDigit(symbol)) {
      all.push(symbol)
    }
  }

  let start = 0

  // Значение без префикса могло прийти из модели: «8…» — местная запись, «7…» —
  // код страны без плюса. Национальная часть начинается с девятки, поэтому такие
  // ведущие цифры — не её первая цифра.
  if (!hasPrefix && (all[0] === '7' || all[0] === '8')) {
    start = 1
  }

  while (all.length - start > NATIONAL_DIGITS_LENGTH) {
    if (all[start] === '7' || all[start] === '8') {
      start += 1

      continue
    }

    if (all[start] === '9' && (all[start + 1] === '7' || all[start + 1] === '8')) {
      start += 2

      continue
    }

    break
  }

  return {
    digits: all.slice(start, start + NATIONAL_DIGITS_LENGTH).join(''),
    dropped: (hasPrefix ? 1 : 0) + start,
  }
}

/** Телефонная клавиатура присылает только ASCII-цифры, в отличие от `\d`. */
function isAsciiDigit(symbol: string): boolean {
  return symbol >= '0' && symbol <= '9'
}
