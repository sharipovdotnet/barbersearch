import { t } from '@/i18n'
import { ApiError, apiRequest } from '@/lib/api'
import { mutateWithCsrf } from '@/lib/csrf'
import { describeApiFailure } from '@/lib/errors'
import type { Page } from '@/lib/paging'
import {
  isSupportActiveResponse,
  isSupportMessage,
  isSupportRequestDetail,
  isSupportRequestSummaryPage,
  isSupportUnreadCountPayload,
} from '@/lib/response-guards'

/**
 * Обращения в поддержку клиента.
 *
 * Клиент говорит только со своим обращением: владелец берётся из сессии, чужие и
 * несуществующие id одинаково отвечают `404`. У пользователя не больше одного
 * активного обращения и есть история закрытых; переписка живёт на сервере, поэтому
 * `localStorage`/`sessionStorage` не используются. Тексты статусов и тем — русские
 * ключи для `t()` на месте вывода: сами значения API остаются английскими.
 */

export type SupportTopic = 'Booking' | 'Payment' | 'Account' | 'Other'

export type SupportRequestStatus =
  | 'AwaitingSupport'
  | 'AwaitingCustomer'
  | 'Closed'

export type SupportMessageSender = 'Customer' | 'Operator'

export type SupportMessage = {
  id: string
  sender: SupportMessageSender
  body: string
  createdAt: string
}

export type SupportRequestDetail = {
  id: string
  topic: SupportTopic
  status: SupportRequestStatus
  /** Есть ли для клиента непрочитанный ответ поддержки. */
  hasUnread: boolean
  createdAt: string
  lastMessageAt: string
  closedAt: string | null
  messages: SupportMessage[]
}

export type SupportRequestSummary = {
  id: string
  topic: SupportTopic
  status: SupportRequestStatus
  createdAt: string
  lastMessageAt: string
  closedAt: string | null
  lastMessagePreview: string
  lastMessageSender: SupportMessageSender
}

/** Ответ `GET /api/v1/support/active`: обращения может не быть. */
export type SupportActiveResponse = {
  request: SupportRequestDetail | null
}

/** Ответ `GET /api/v1/support/unread-count`: число для бейджа. */
export type SupportUnreadCountResponse = {
  unreadCount: number
}

export type CreateSupportRequestInput = {
  topic: SupportTopic
  message: string
  clientMessageId: string
}

export type SendSupportMessageInput = {
  body: string
  clientMessageId: string
}

/** Темы в порядке чипов UI: «Другое» — последним и по умолчанию. */
export const SUPPORT_TOPICS: readonly SupportTopic[] = [
  'Booking',
  'Payment',
  'Account',
  'Other',
]

export const DEFAULT_SUPPORT_TOPIC: SupportTopic = 'Other'

/** Русские ключи подписей; переводит их `t()` там, где они видны. */
export const SUPPORT_TOPIC_LABELS: Record<SupportTopic, string> = {
  Booking: 'Запись',
  Payment: 'Оплата',
  Account: 'Аккаунт',
  Other: 'Другое',
}

export const SUPPORT_STATUS_LABELS: Record<SupportRequestStatus, string> = {
  AwaitingSupport: 'Ожидает ответа поддержки',
  AwaitingCustomer: 'Ожидает ответа клиента',
  Closed: 'Закрыто',
}

/**
 * Подписи статусов для кабинета клиента и мастера (сторона заявителя):
 * `AwaitingCustomer` — последним ответил оператор, ход за пользователем.
 * Админка и очередь поддержки остаются на `SUPPORT_STATUS_LABELS`.
 */
export const SUPPORT_REQUESTER_STATUS_LABELS: Record<
  SupportRequestStatus,
  string
> = {
  AwaitingSupport: 'Ожидает ответа поддержки',
  AwaitingCustomer: 'Ожидает вашего ответа',
  Closed: 'Закрыто',
}

/** Предел текста сообщения — тот же, что в домене (1..2000 после trim). */
export const SUPPORT_MESSAGE_MAX_LENGTH = 2000

/** Размер страницы истории: дефолт сервера. */
export const SUPPORT_HISTORY_PAGE_SIZE = 10

/** `GET api/v1/support/active`; `401` для анонимного посетителя. */
export async function fetchActiveSupportRequest(
  signal?: AbortSignal
): Promise<SupportRequestDetail | null> {
  const response = await apiRequest<SupportActiveResponse>(
    '/support/active',
    signal ? { signal } : {},
    { validate: isSupportActiveResponse }
  )

  return response.request
}

/**
 * `GET api/v1/support/requests`: история закрытых, свежие сверху.
 *
 * `cursor` — непрозрачная строка из `nextCursor`; на первой странице не передаётся.
 */
export async function fetchSupportHistory(
  cursor?: string | null,
  signal?: AbortSignal
): Promise<Page<SupportRequestSummary>> {
  const query = new URLSearchParams({
    pageSize: String(SUPPORT_HISTORY_PAGE_SIZE),
  })

  if (cursor) {
    query.set('cursor', cursor)
  }

  return apiRequest<Page<SupportRequestSummary>>(
    `/support/requests?${query.toString()}`,
    signal ? { signal } : {},
    { validate: isSupportRequestSummaryPage }
  )
}

/** `GET api/v1/support/requests/{id}`: своё обращение, активное или закрытое. */
export async function fetchSupportRequest(
  id: string,
  signal?: AbortSignal
): Promise<SupportRequestDetail> {
  return apiRequest<SupportRequestDetail>(
    `/support/requests/${encodeURIComponent(id)}`,
    signal ? { signal } : {},
    { validate: isSupportRequestDetail }
  )
}

/** `POST api/v1/support/requests`: обращение и первое сообщение одним запросом. */
export async function createSupportRequest(
  input: CreateSupportRequestInput,
  signal?: AbortSignal
): Promise<SupportRequestDetail> {
  return mutateWithCsrf<SupportRequestDetail>('/support/requests', {
    method: 'POST',
    body: JSON.stringify(input),
    ...(signal ? { signal } : {}),
    validate: isSupportRequestDetail,
  })
}

/** `POST api/v1/support/requests/{id}/messages`: повтор по id идемпотентен. */
export async function sendSupportMessage(
  requestId: string,
  input: SendSupportMessageInput,
  signal?: AbortSignal
): Promise<SupportMessage> {
  return mutateWithCsrf<SupportMessage>(
    `/support/requests/${encodeURIComponent(requestId)}/messages`,
    {
      method: 'POST',
      body: JSON.stringify(input),
      ...(signal ? { signal } : {}),
      validate: isSupportMessage,
    }
  )
}

/** `POST api/v1/support/requests/{id}/read`: `204`, повтор безопасен. */
export async function markSupportRequestRead(
  requestId: string,
  signal?: AbortSignal
): Promise<void> {
  await mutateWithCsrf<void>(
    `/support/requests/${encodeURIComponent(requestId)}/read`,
    { method: 'POST', ...(signal ? { signal } : {}) }
  )
}

/** `GET api/v1/support/unread-count`: лёгкий счётчик для бейджа кабинета. */
export async function fetchSupportUnreadCount(
  signal?: AbortSignal
): Promise<number> {
  const response = await apiRequest<SupportUnreadCountResponse>(
    '/support/unread-count',
    signal ? { signal } : {},
    { validate: isSupportUnreadCountPayload }
  )

  return response.unreadCount
}

/** Один и тот же id на повторной попытке не создаёт дубль на сервере. */
export function generateClientMessageId(): string {
  return crypto.randomUUID()
}

/** Чем закончилась операция поддержки — от этого зависит вид ошибки. */
export type SupportFailure = {
  message: string
  /** `401`: сессия закончилась, экран закрыт гейтом кабинета. */
  requiresSignIn: boolean
  /** `404`: обращения нет или оно чужое. */
  isNotFound: boolean
  /** `409 support.request.alreadyActive`: нужно открыть уже существующее. */
  alreadyActive: boolean
  /** `409 support.request.closed`: обращение закрыто, ввод недоступен. */
  isClosed: boolean
  /** Есть ли смысл предлагать «Повторить». */
  canRetry: boolean
}

/**
 * Ошибки поддержки в русский текст.
 *
 * Ветвимся по статусу и публичным кодам, английский `detail` не показываем.
 * Конкретные коды валидации (`support.message.*`, `support.topic.invalid`) дают
 * понятную причину; `409` с `alreadyActive`/`closed` возвращают флаги, чтобы экран
 * перечитал состояние, а не просто показал ошибку.
 */
export function describeSupportFailure(
  error: unknown,
  fallback: string
): SupportFailure {
  const base = {
    requiresSignIn: false,
    isNotFound: false,
    alreadyActive: false,
    isClosed: false,
    canRetry: false,
  }

  if (!(error instanceof ApiError)) {
    return { ...base, message: t(fallback), canRetry: true }
  }

  if (error.status === 401) {
    return {
      ...base,
      message: t('Сессия истекла — войдите снова.'),
      requiresSignIn: true,
    }
  }

  if (error.status === 404 || error.hasCode('support.request.notFound')) {
    return {
      ...base,
      message: t('Обращение не найдено.'),
      isNotFound: true,
    }
  }

  if (error.hasCode('support.request.alreadyActive')) {
    return {
      ...base,
      message: t('У вас уже есть активное обращение. Открываем его.'),
      alreadyActive: true,
    }
  }

  if (error.hasCode('support.request.closed')) {
    return {
      ...base,
      message: t(
        'Обращение закрыто. Начните новое, чтобы написать снова.'
      ),
      isClosed: true,
    }
  }

  if (error.hasCode('support.request.invalidStatus')) {
    return {
      ...base,
      message: t('Обращение уже изменилось. Обновите переписку.'),
    }
  }

  if (error.hasCode('support.topic.invalid')) {
    return { ...base, message: t('Выберите тему обращения.'), canRetry: true }
  }

  if (error.hasCode('support.message.empty')) {
    return { ...base, message: t('Введите сообщение.'), canRetry: true }
  }

  if (error.hasCode('support.message.tooLong')) {
    return {
      ...base,
      message: t(
        'Слишком длинное сообщение: максимум {count} символов.',
        { count: SUPPORT_MESSAGE_MAX_LENGTH }
      ),
      canRetry: true,
    }
  }

  if (error.hasCode('support.message.clientMessageId.invalid')) {
    return {
      ...base,
      message: t('Не удалось отправить сообщение. Попробуйте ещё раз.'),
      canRetry: true,
    }
  }

  return {
    ...base,
    message: describeApiFailure(error, fallback),
    canRetry: true,
  }
}
