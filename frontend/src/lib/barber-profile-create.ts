import { t } from '@/i18n'
import { ApiError } from '@/lib/api'
import type { BarberGrade } from '@/lib/barber-grade'
import type { Language, PaymentMethod } from '@/lib/barber-profile-labels'
import { mutateWithCsrf } from '@/lib/csrf'
import { describeApiFailure } from '@/lib/errors'
import { FIELD_LIMITS } from '@/lib/field-limits'
import { MESSENGER_USERNAMES_REQUIRED_MESSAGE } from '@/lib/messenger-usernames'
import { WORK_PHONE_INVALID_MESSAGE } from '@/lib/phone'
import { isCreatedId } from '@/lib/response-guards'
import { MAX_USERNAME_INVALID_MESSAGE } from '@/lib/max-username'
import { TELEGRAM_USERNAME_INVALID_MESSAGE } from '@/lib/telegram-username'

/**
 * Создание профиля барбера.
 *
 * Контракт `POST /api/v1/barber-profiles` закрыт политикой `BarberOnly`, профиль всегда
 * принадлежит текущему пользователю: `userId`, рейтинг и подтверждение в теле
 * не передаются — их назначает сервер. Грейд барбер выбирает сам при создании;
 * администратор может изменить его позже. Владелец профиля появляется в claim только
 * в следующем выданном токене, поэтому экран после `201` продлевает сессию.
 */

/** Ограничения домена: те же числа стоят в валидаторах сервера. */
export const BARBER_PROFILE_DISPLAY_NAME_MAX = FIELD_LIMITS.barberDisplayName
/** Длина исходной записи телефона — как у `PhoneNumber.MAX_INPUT_LENGTH`. */
export const BARBER_PROFILE_PHONE_MAX = FIELD_LIMITS.userPhone
export const BARBER_PROFILE_EXPERIENCE_MIN = 1
export const BARBER_PROFILE_EXPERIENCE_MAX = 70
export const BARBER_PROFILE_BUFFER_MIN = 0
export const BARBER_PROFILE_BUFFER_MAX = 60
export const BARBER_PROFILE_BIO_MAX = FIELD_LIMITS.barberBio
export const BARBER_PROFILE_LATE_POLICY_MAX = FIELD_LIMITS.barberLatePolicy

/** Тело запроса: строки обрезаны, пустые списки — `[]`, пустые необязательные — `null`. */
export type BarberProfileDraft = {
  displayName: string
  /** Рабочий телефон в каноническом виде `+7XXXXXXXXXX`. */
  phoneNumber: string
  yearsOfExperience: number
  grade: BarberGrade
  bio: string | null
  /** Имя Telegram в каноническом виде; `null` — имя не задано. */
  telegramUsername: string | null
  /** Имя MAX в каноническом виде; `null` — имя не задано. */
  maxUsername: string | null
  languages: Language[]
  certificatesAndTraining: string[]
  achievements: string[]
  paymentMethods: PaymentMethod[]
  communicationFormat: string[]
  goodies: string[]
  additionalServices: string[]
  latePolicy: string | null
}

export async function createBarberProfile(
  draft: BarberProfileDraft
): Promise<{ id: string }> {
  // Cookie-мутация: antiforgery-токен обязателен (§9.4).
  return mutateWithCsrf<{ id: string }>('/barber-profiles', {
    method: 'POST',
    body: JSON.stringify(draft),
    validate: isCreatedId,
  })
}

/** Поля, к которым сервер умеет привязать отказ валидации. */
export type BarberProfileField =
  | 'displayName'
  | 'phoneNumber'
  | 'telegramUsername'
  | 'maxUsername'
  | 'yearsOfExperience'
  | 'bufferMinutes'
  | 'grade'
  | 'languages'
  | 'paymentMethods'

/** Отказ сохранения карточки: где показать ошибку, что сказать и можно ли повторить. */
export type BarberProfileFailure = {
  /** Поле или группа, у которой показывается ошибка; `null` — общая ошибка формы. */
  field: BarberProfileField | null
  message: string
  /** Транспортный сбой: повтор отправки осмыслен и не дублирует сохранение. */
  canRetry: boolean
}

/** Историческое имя: создание пользуется тем же разбором, что и правка. */
export type BarberProfileCreateFailure = BarberProfileFailure

const FALLBACK_ERROR = 'Не удалось создать профиль. Попробуйте ещё раз.'

/** Коды домена → поле и русский текст; английский `detail` не показываем никогда. */
const FIELD_ERRORS: readonly {
  code: string
  field: BarberProfileField | null
  message: string
}[] = [
  {
    code: 'barberProfile.displayName',
    field: 'displayName',
    message: 'Укажите, как вас представить.',
  },
  {
    code: 'barberProfile.displayName.tooLong',
    field: 'displayName',
    message: 'Не длиннее 120 символов.',
  },
  {
    code: 'barberProfile.phoneNumber',
    field: 'phoneNumber',
    message: WORK_PHONE_INVALID_MESSAGE,
  },
  {
    code: 'barberProfile.telegramUsername',
    field: 'telegramUsername',
    message: TELEGRAM_USERNAME_INVALID_MESSAGE,
  },
  {
    code: 'barberProfile.maxUsername',
    field: 'maxUsername',
    message: MAX_USERNAME_INVALID_MESSAGE,
  },
  {
    code: 'barberProfile.updateProfile.maxUsername',
    field: 'maxUsername',
    message: MAX_USERNAME_INVALID_MESSAGE,
  },
  {
    code: 'barberProfile.updateProfile.usernameRequired',
    field: null,
    message: MESSENGER_USERNAMES_REQUIRED_MESSAGE,
  },
  {
    code: 'barberProfile.yearsOfExperience',
    field: 'yearsOfExperience',
    message: 'Опыт — от 1 до 70 лет.',
  },
  {
    code: 'barberProfile.bufferMinutes.range',
    field: 'bufferMinutes',
    message: 'Перерыв — от 0 до 60 минут.',
  },
  {
    code: 'barberProfile.grade.unknown',
    field: 'grade',
    message: 'Выберите грейд из списка.',
  },
  {
    code: 'barberProfile.languages.unknown',
    field: 'languages',
    message: 'Выберите языки из списка.',
  },
  {
    code: 'barberProfile.paymentMethods.unknown',
    field: 'paymentMethods',
    message: 'Выберите способы оплаты из списка.',
  },
]

/**
 * Отказ сохранения карточки барбера в виде «где показать» и «что сказать».
 *
 * Общий разбор для создания и правки: коды полей и правила повтора одни и те же,
 * различается только общий текст. `409 barberProfile.create.alreadyExists` сюда не
 * попадает: профиль уже создан, и экран переходит в кабинет вместо показа ошибки.
 */
export function describeBarberProfileFailure(
  error: unknown,
  fallback: string
): BarberProfileFailure {
  if (!(error instanceof ApiError)) {
    return { field: null, message: t(fallback), canRetry: false }
  }

  const fieldError = FIELD_ERRORS.find((entry) => error.hasCode(entry.code))

  if (fieldError) {
    return {
      field: fieldError.field,
      message: t(fieldError.message),
      canRetry: false,
    }
  }

  return {
    field: null,
    message: describeApiFailure(error, fallback),
    canRetry: isRetryable(error.status),
  }
}

/** Отказ `POST /api/v1/barber-profiles`; тексты онбординга не меняются. */
export function describeBarberProfileCreateError(
  error: unknown
): BarberProfileCreateFailure {
  return describeBarberProfileFailure(error, FALLBACK_ERROR)
}

/** `0` — запрос не дошёл, `429` — лимит, `5xx` — сервер: профиль не создан, повторяем. */
function isRetryable(status: number): boolean {
  return status === 0 || status === 429 || status >= 500
}
