import { t } from '@/i18n'
import { ApiError, apiRequest } from '@/lib/api'
import type { AdminSupportFilter } from '@/lib/admin-path'
import type { AdminUserRole } from '@/lib/admin-users'
import type { BookingStatus } from '@/lib/bookings'
import { mutateWithCsrf } from '@/lib/csrf'
import { describeApiFailure } from '@/lib/errors'
import type { Page } from '@/lib/paging'
import {
  isAdminSupportMessage,
  isAdminSupportRequestDetail,
  isAdminSupportRequestSummaryPage,
} from '@/lib/response-guards'
import {
  SUPPORT_MESSAGE_MAX_LENGTH,
  SUPPORT_STATUS_LABELS,
  SUPPORT_TOPIC_LABELS,
  generateClientMessageId,
  type SupportMessageSender,
  type SupportRequestStatus,
  type SupportTopic,
} from '@/lib/support'

/**
 * Админская очередь обращений в поддержку.
 *
 * Контракт отдельный от клиентского: сервер отдаёт клиента (имя, email, роль,
 * подтверждения), последние брони и автора каждого сообщения. Email и имя клиента —
 * PII, поэтому они допустимы только в этом админском ответе. Счётчика «всего» нет:
 * сервер отдаёт курсорную страницу с `nextCursor`.
 *
 * Все `POST` — cookie-мутации через `mutateWithCsrf`. Ошибки ветвятся по `status` и
 * публичным кодам `support.*`; английский `detail` наружу не показывается.
 */

/** Клиент в строке очереди: минимальный контекст для выбора обращения. */
export type AdminSupportCustomerSummary = {
  id: string
  email: string
  fullName: string
  role: AdminUserRole
}

/** Клиент в карточке: контакты, доступ и подтверждения. */
export type AdminSupportCustomer = AdminSupportCustomerSummary & {
  isActive: boolean
  isEmailVerified: boolean
  createdAt: string
}

/** Автор сообщения: администратор либо клиент. `null` — администратор удалён. */
export type AdminSupportMessageAuthor = {
  id: string
  email: string
  fullName: string
  role: AdminUserRole
}

/** Последняя бронь клиента: время показывается в поясе салона. */
export type AdminSupportRecentBooking = {
  id: string
  startAt: string
  status: BookingStatus
  serviceName: string
  barberName: string
  salonName: string
  salonTimeZoneId: string
}

export type AdminSupportMessage = {
  id: string
  sender: SupportMessageSender
  body: string
  createdAt: string
  author: AdminSupportMessageAuthor | null
}

export type AdminSupportRequestSummary = {
  id: string
  topic: SupportTopic
  status: SupportRequestStatus
  createdAt: string
  lastMessageAt: string
  hasUnread: boolean
  lastMessagePreview: string
  lastMessageSender: SupportMessageSender
  customer: AdminSupportCustomerSummary
}

export type AdminSupportRequestDetail = {
  id: string
  topic: SupportTopic
  status: SupportRequestStatus
  hasUnread: boolean
  createdAt: string
  lastMessageAt: string
  closedAt: string | null
  customer: AdminSupportCustomer
  recentBookings: AdminSupportRecentBooking[]
  messages: AdminSupportMessage[]
}

export type AdminSupportRequestSummaryPage =
  Page<AdminSupportRequestSummary>

export type AdminSupportReplyInput = {
  body: string
  clientMessageId: string
}

/** Фильтр — часть адреса раздела (`?status=`), поэтому тип живёт в `admin-path`. */
export type { AdminSupportFilter } from '@/lib/admin-path'
export type { AdminUserRole } from '@/lib/admin-users'

/** Размер страницы совпадает с дефолтом сервера. */
export const ADMIN_SUPPORT_PAGE_SIZE = 20

/** Порядок фильтров в очереди: рабочая очередь первой. */
export const ADMIN_SUPPORT_FILTERS: readonly AdminSupportFilter[] = [
  'awaiting',
  'waiting',
  'closed',
  'all',
]

/**
 * Подписи фильтров. Это русские ключи для `t()`: значения API (`awaiting` и др.)
 * остаются английскими и в URL.
 */
export const ADMIN_SUPPORT_FILTER_LABELS: Record<AdminSupportFilter, string> = {
  awaiting: 'Ждут ответа',
  waiting: 'Ждёт клиента',
  closed: 'Закрыто',
  all: 'Все',
}

/** Предел текста ответа — тот же, что у домена (1..2000 после trim). */
export const ADMIN_SUPPORT_MESSAGE_MAX_LENGTH = SUPPORT_MESSAGE_MAX_LENGTH

/**
 * Короткие заготовки ответа оператора.
 *
 * Клик вставляет текст в поле, но ничего не отправляет: оператор дописывает
 * детали и отправляет сам. Тексты — русские ключи, их переводит `t()` на месте
 * вывода; одно сообщение не должно уходить клиенту без проверки.
 */
export type AdminSupportReplyTemplate = {
  id: 'greeting' | 'checking' | 'closing'
  label: string
  text: string
}

export const ADMIN_SUPPORT_REPLY_TEMPLATES: readonly AdminSupportReplyTemplate[] =
  [
    {
      id: 'greeting',
      label: 'Приветствие',
      text: 'Здравствуйте! Уточните, пожалуйста, детали вопроса — проверим и вернёмся с ответом.',
    },
    {
      id: 'checking',
      label: 'Проверяю',
      text: 'Проверяю информацию по вашему вопросу. Вернусь с ответом в этом чате.',
    },
    {
      id: 'closing',
      label: 'Закрытие',
      text: 'Вопрос решён. Закрываю обращение — если что-то останется, напишите новое.',
    },
  ]

/** Подписи темы и статуса — те же ключи, что у клиентского чата. */
export { SUPPORT_STATUS_LABELS, SUPPORT_TOPIC_LABELS }

/** Имя клиента для строки и карточки: пустое имя не должно давать пустую строку. */
export function getAdminSupportCustomerName(
  customer: Pick<AdminSupportCustomerSummary, 'fullName' | 'email'>
): string {
  const name = customer.fullName.trim()

  return name === '' ? customer.email : name
}

/**
 * Как назвать автора обращения в админке: мастер приходит в поддержку со своей
 * ролью, поэтому «Клиент» для него неверен. Остальные роли — клиенты поддержки.
 */
export function getAdminSupportRequesterLabel(role: AdminUserRole): string {
  return role === 'Barber' ? 'Мастер' : 'Клиент'
}

/**
 * Автор сообщения. У клиентских сообщений берётся имя клиента, у операторских —
 * имя администратора; удалённый администратор остаётся просто «Оператор».
 */
export function getAdminSupportMessageAuthorName(
  message: Pick<AdminSupportMessage, 'sender' | 'author'>,
  customerName: string
): string {
  if (message.sender === 'Customer') {
    return customerName
  }

  if (message.author === null) {
    return t('Оператор')
  }

  const name = message.author.fullName.trim()

  return name === '' ? message.author.email : name
}

/** `GET api/v1/admin/support/requests?status=&cursor=&pageSize=`. */
export async function fetchAdminSupportRequests({
  status = 'awaiting',
  cursor,
  signal,
}: {
  status?: AdminSupportFilter
  cursor?: string | null
  signal?: AbortSignal
} = {}): Promise<AdminSupportRequestSummaryPage> {
  const query = new URLSearchParams({
    status,
    pageSize: String(ADMIN_SUPPORT_PAGE_SIZE),
  })

  if (cursor) {
    query.set('cursor', cursor)
  }

  return apiRequest<AdminSupportRequestSummaryPage>(
    `/admin/support/requests?${query.toString()}`,
    { signal },
    { validate: isAdminSupportRequestSummaryPage }
  )
}

/** `GET api/v1/admin/support/requests/{id}`: переписка, клиент и последние брони. */
export async function fetchAdminSupportRequest(
  requestId: string,
  signal?: AbortSignal
): Promise<AdminSupportRequestDetail> {
  return apiRequest<AdminSupportRequestDetail>(
    `/admin/support/requests/${encodeURIComponent(requestId)}`,
    { signal },
    { validate: isAdminSupportRequestDetail }
  )
}

/** `POST api/v1/admin/support/requests/{id}/messages`: повтор по id идемпотентен. */
export async function sendAdminSupportReply(
  requestId: string,
  input: AdminSupportReplyInput,
  signal?: AbortSignal
): Promise<AdminSupportMessage> {
  return mutateWithCsrf<AdminSupportMessage>(
    `/admin/support/requests/${encodeURIComponent(requestId)}/messages`,
    {
      method: 'POST',
      body: JSON.stringify(input),
      ...(signal ? { signal } : {}),
      validate: isAdminSupportMessage,
    }
  )
}

/** `POST api/v1/admin/support/requests/{id}/read`: `204`, повтор безопасен. */
export async function markAdminSupportRequestRead(
  requestId: string,
  signal?: AbortSignal
): Promise<void> {
  await mutateWithCsrf<void>(
    `/admin/support/requests/${encodeURIComponent(requestId)}/read`,
    { method: 'POST', ...(signal ? { signal } : {}) }
  )
}

/** `POST api/v1/admin/support/requests/{id}/close`: возвращает обновлённую карточку. */
export async function closeAdminSupportRequest(
  requestId: string
): Promise<AdminSupportRequestDetail> {
  return mutateWithCsrf<AdminSupportRequestDetail>(
    `/admin/support/requests/${encodeURIComponent(requestId)}/close`,
    { method: 'POST', validate: isAdminSupportRequestDetail }
  )
}

/** `POST api/v1/admin/support/requests/{id}/reopen`: возвращает обновлённую карточку. */
export async function reopenAdminSupportRequest(
  requestId: string
): Promise<AdminSupportRequestDetail> {
  return mutateWithCsrf<AdminSupportRequestDetail>(
    `/admin/support/requests/${encodeURIComponent(requestId)}/reopen`,
    { method: 'POST', validate: isAdminSupportRequestDetail }
  )
}

/** Новый id на новое сообщение; повтор после сетевой ошибки идёт с тем же id. */
export { generateClientMessageId }

/**
 * Ошибка чтения очереди: `403` — роль, устаревший курсор — начать заново,
 * `429` — частота запросов. Остальное — общий текст без английского `detail`.
 */
export function describeAdminSupportListError(
  error: unknown,
  fallback = 'Не удалось загрузить обращения.'
): string {
  if (!(error instanceof ApiError)) {
    return t(fallback)
  }

  if (error.status === 403 || error.hasCode('auth.forbidden')) {
    return t('Раздел доступен только администратору.')
  }

  if (error.hasCode('support.cursor.invalid')) {
    return t('Список устарел. Обновите и начните с первой страницы.')
  }

  if (error.status === 429) {
    return t('Слишком много запросов. Подождите минуту и повторите.')
  }

  return describeApiFailure(error, fallback)
}

/** Ошибка карточки: `404`/`support.request.notFound` — обращения нет. */
export function describeAdminSupportDetailError(
  error: unknown,
  fallback = 'Не удалось загрузить обращение.'
): string {
  if (!(error instanceof ApiError)) {
    return t(fallback)
  }

  if (error.status === 403 || error.hasCode('auth.forbidden')) {
    return t('Раздел доступен только администратору.')
  }

  if (error.status === 404 || error.hasCode('support.request.notFound')) {
    return t('Обращение не найдено.')
  }

  if (error.status === 429) {
    return t('Слишком много запросов. Подождите минуту и повторите.')
  }

  return describeApiFailure(error, fallback)
}

/**
 * Ошибка действия (ответ, закрытие, переоткрытие).
 *
 * `409 support.request.closed` и `support.request.invalidStatus`/`conflict`
 * означают, что карточка устарела: экран перечитывает её и показывает понятный
 * текст. Коды валидации сообщения дают причину, а не «неверный запрос».
 */
export function describeAdminSupportActionError(
  error: unknown,
  fallback: string
): string {
  if (!(error instanceof ApiError)) {
    return t(fallback)
  }

  if (error.status === 403 || error.hasCode('auth.forbidden')) {
    return t('Раздел доступен только администратору.')
  }

  if (error.status === 404 || error.hasCode('support.request.notFound')) {
    return t('Обращение не найдено.')
  }

  if (error.hasCode('support.request.closed')) {
    return t('Обращение закрыто. Обновите карточку.')
  }

  if (error.hasCode('support.request.alreadyActive')) {
    return t('У клиента уже есть активное обращение.')
  }

  if (
    error.hasCode('support.request.invalidStatus') ||
    error.hasCode('support.request.conflict')
  ) {
    return t('Обращение уже изменилось. Обновите карточку.')
  }

  if (error.hasCode('support.message.empty')) {
    return t('Введите сообщение.')
  }

  if (error.hasCode('support.message.tooLong')) {
    return t('Слишком длинное сообщение: максимум {count} символов.', {
      count: ADMIN_SUPPORT_MESSAGE_MAX_LENGTH,
    })
  }

  if (error.hasCode('support.message.clientMessageId.invalid')) {
    return t('Не удалось отправить сообщение. Попробуйте ещё раз.')
  }

  if (error.status === 429) {
    return t('Слишком много запросов. Подождите минуту и повторите.')
  }

  return describeApiFailure(error, fallback)
}

/** `401`: сессия закончилась, экран должен показать гейт входа. */
export function isAdminSupportUnauthorized(error: unknown): boolean {
  return error instanceof ApiError && error.status === 401
}

/**
 * Нужно ли перечитать карточку после ошибки действия: `409` и `404` лечатся
 * только свежим чтением, а `429` и сеть — повтором того же запроса.
 */
export function shouldReloadAdminSupportAfterError(error: unknown): boolean {
  return (
    error instanceof ApiError &&
    (error.status === 404 ||
      error.status === 409 ||
      error.hasCode('support.request.notFound') ||
      error.hasCode('support.request.closed') ||
      error.hasCode('support.request.invalidStatus') ||
      error.hasCode('support.request.conflict'))
  )
}

/**
 * Можно ли повторить отправку с тем же `clientMessageId`: сеть, `429` и `5xx`
 * безопасны, а `4xx` валидации и `409` — нет (после них id новый).
 */
export function canRetryAdminSupportReply(error: unknown): boolean {
  if (!(error instanceof ApiError)) {
    return true
  }

  return error.status === 0 || error.status === 429 || error.status >= 500
}
