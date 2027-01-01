import { t } from '@/i18n'
import { ApiError, apiRequest } from '@/lib/api'
import type { TelegramLink } from '@/lib/barber-notifications'
import { mutateWithCsrf } from '@/lib/csrf'
import { describeApiFailure } from '@/lib/errors'
import {
  isClientTelegramSettings,
  isTelegramLink,
} from '@/lib/response-guards'

/**
 * Уведомления клиента в Telegram: чтение привязки, выдача кода и отвязка.
 *
 * Контракт — `api/v1/users/me/telegram`. `chatId` наружу не отдаётся: интерфейсу
 * достаточно факта привязки, времени подключения и доступности канала. Код и
 * deep link одноразовые, сервер хранит только SHA-256 кода.
 */

export type ClientTelegramSettings = {
  telegramLinked: boolean
  telegramLinkedAt: string | null
  /** Настроен ли бот на сервере: без него код привязки не выдаётся. */
  botConfigured: boolean
  /** Глобальный выключатель канала: при `false` подключать нечего. */
  notificationsEnabled: boolean
}

export type { TelegramLink }

export const CLIENT_TELEGRAM_LOAD_FALLBACK =
  'Не удалось загрузить настройки Telegram.'

/** `GET api/v1/users/me/telegram`; строки настроек может не быть — сервер шлёт значения по умолчанию. */
export async function fetchClientTelegramSettings(
  signal?: AbortSignal
): Promise<ClientTelegramSettings> {
  return apiRequest<ClientTelegramSettings>(
    '/users/me/telegram',
    signal ? { signal } : {},
    { validate: isClientTelegramSettings }
  )
}

/** `POST api/v1/users/me/telegram/link`: код, deep link и срок жизни кода. */
export async function createClientTelegramLink(): Promise<TelegramLink> {
  return mutateWithCsrf<TelegramLink>('/users/me/telegram/link', {
    method: 'POST',
    validate: isTelegramLink,
  })
}

/** `POST api/v1/users/me/telegram/unlink`: идемпотентно, уже отвязанный чат — не ошибка. */
export async function unlinkClientTelegram(): Promise<void> {
  await mutateWithCsrf<void>('/users/me/telegram/unlink', { method: 'POST' })
}

/**
 * Ошибка чтения настроек.
 *
 * `403` сюда не входит по контракту, но если прокси или фильтр его вернёт, текст
 * всё равно должен быть человеческим, а не общим фолбэком.
 */
export function describeClientTelegramLoadError(
  error: unknown,
  fallback = CLIENT_TELEGRAM_LOAD_FALLBACK
): string {
  if (error instanceof ApiError && error.status === 403) {
    return t('Нет доступа к настройкам Telegram. Войдите снова.')
  }

  return describeApiFailure(error, fallback)
}

/**
 * Ошибка получения кода привязки.
 *
 * `409 notification.telegram.notConfigured` — бот выключен на сервере;
 * `409 notification.telegram.alreadyLinked` — чат привязали в другой вкладке,
 * поможет только повторное чтение. `403` — не «только мастер»: этот экран доступен
 * любому аутентифицированному пользователю, поэтому подсказка про мастера здесь была
 * бы ложной.
 */
export function describeClientTelegramLinkError(
  error: unknown,
  fallback = 'Не удалось подключить Telegram.'
): string {
  if (error instanceof ApiError) {
    if (error.hasCode('notification.telegram.notConfigured')) {
      return t('Telegram не настроен на сервере.')
    }

    if (error.hasCode('notification.telegram.alreadyLinked')) {
      return t('Telegram уже подключён. Обновите страницу.')
    }

    if (error.status === 403) {
      return t('Нет доступа к настройкам Telegram. Войдите снова.')
    }
  }

  return describeApiFailure(error, fallback)
}

export function describeClientTelegramUnlinkError(
  error: unknown,
  fallback = 'Не удалось отключить Telegram.'
): string {
  if (error instanceof ApiError && error.status === 403) {
    return t('Нет доступа к настройкам Telegram. Войдите снова.')
  }

  return describeApiFailure(error, fallback)
}
