/**
 * Ввод телефона в формах.
 *
 * Правила те же, что в мобильном клиенте (`PhoneInput` и доменный `PhoneNumber`):
 * в поле стоит нестираемое начало `+79`, разделители отбрасываются, а номер
 * проверяется как российский мобильный. Общий модуль нужен профилю и будущим
 * формам, чтобы веб и телефон принимали одинаковые записи.
 */

/** Нестираемое начало поля: код страны и обязательная девятка мобильного. */
export const PHONE_MOBILE_PREFIX = '+79'

/** Длина {@link PHONE_MOBILE_PREFIX} в символах. */
export const PHONE_MOBILE_PREFIX_LENGTH = 3

/**
 * Сколько цифр национальной части помещается в номер: две из одиннадцати уже
 * заняты кодом страны и обязательной девяткой.
 */
const NATIONAL_DIGITS_LENGTH = 9

/** Верхняя граница исходной строки — как у серверного `PhoneNumber.MAX_INPUT_LENGTH`. */
const MAX_PHONE_INPUT_LENGTH = 32

export type PhoneInputEdit = {
  /** Текст, который должен стоять в поле; `null`-значение нормализуется в префикс. */
  text: string
  /** Позиция курсора сразу после нормализованного текста. */
  caret: number
}

/**
 * Приводит текст поля к скелету `+79XXXXXXXXX` и пересчитывает курсор.
 *
 * Разделители не сохраняются: курсор после отбрасывания скобок и дефисов указывал бы
 * в другое место. Пустое значение становится началом `+79` — его показывает поле в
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
 * В значении есть цифры национальной части, а не только начало `+79`.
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
 * Оставляет цифры национальной части: отбрасывает код страны, местную восьмёрку и
 * обязательную девятку, обрезая остаток до девяти цифр.
 */
function readNationalDigits(raw: string): { digits: string; dropped: number } {
  const all: string[] = []

  for (const symbol of raw) {
    if (isAsciiDigit(symbol)) {
      all.push(symbol)
    }
  }

  let start = 0
  let dropped = 0

  if (all.length > 0 && (all[0] === '7' || all[0] === '8')) {
    start += 1
    dropped += 1
  }

  if (start < all.length && all[start] === '9') {
    start += 1
    dropped += 1
  }

  // Полный номер мог попасть в поле уже после подставленного `+79` (вставка,
  // автозаполнение): тогда код страны и обязательная девятка повторяются.
  // Национальная часть начинается с `9`, поэтому повторное «79» — код страны.
  if (
    start + 1 < all.length &&
    (all[start] === '7' || all[start] === '8') &&
    all[start + 1] === '9'
  ) {
    start += 2
    dropped += 2
  }

  return {
    digits: all.slice(start, start + NATIONAL_DIGITS_LENGTH).join(''),
    dropped,
  }
}

/** Телефонная клавиатура присылает только ASCII-цифры, в отличие от `\d`. */
function isAsciiDigit(symbol: string): boolean {
  return symbol >= '0' && symbol <= '9'
}
