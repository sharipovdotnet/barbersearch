import { http, HttpResponse } from 'msw'
import { describe, expect, it } from 'vitest'

import { ApiError } from '@/lib/api'
import {
  ADMIN_SUPPORT_FILTERS,
  ADMIN_SUPPORT_FILTER_LABELS,
  ADMIN_SUPPORT_MESSAGE_MAX_LENGTH,
  ADMIN_SUPPORT_PAGE_SIZE,
  ADMIN_SUPPORT_REPLY_TEMPLATES,
  canRetryAdminSupportReply,
  closeAdminSupportRequest,
  describeAdminSupportActionError,
  describeAdminSupportDetailError,
  describeAdminSupportListError,
  fetchAdminSupportRequest,
  fetchAdminSupportRequests,
  getAdminSupportCustomerName,
  getAdminSupportMessageAuthorName,
  getAdminSupportRequesterLabel,
  isAdminSupportUnauthorized,
  markAdminSupportRequestRead,
  reopenAdminSupportRequest,
  sendAdminSupportReply,
  shouldReloadAdminSupportAfterError,
} from '@/lib/admin-support'
import { problemDetails } from '@/test/msw/handlers'
import { server } from '@/test/msw/server'

const REQUEST_ID = '9eb00000-0000-4000-8000-000000000001'
const MESSAGE_ID = '9eb00000-0000-4000-8000-000000000002'
const CLIENT_MESSAGE_ID = '9eb00000-0000-4000-8000-000000000003'

const CUSTOMER_SUMMARY = {
  id: '9eb00000-0000-4000-8000-000000000010',
  email: 'client@barbersearch.test',
  fullName: 'Иван Петров',
  role: 'Customer',
} as const

const CUSTOMER = {
  ...CUSTOMER_SUMMARY,
  isActive: true,
  isEmailVerified: true,
  createdAt: '2026-01-10T10:00:00Z',
}

const AUTHOR = {
  id: '9eb00000-0000-4000-8000-000000000011',
  email: 'admin@barbersearch.test',
  fullName: 'Администратор Пётр',
  role: 'Admin',
} as const

const MESSAGE = {
  id: MESSAGE_ID,
  sender: 'Operator',
  body: 'Здравствуйте! Проверяю ваш вопрос.',
  createdAt: '2026-12-10T10:05:00Z',
  author: AUTHOR,
} as const

const BOOKING = {
  id: '9eb00000-0000-4000-8000-000000000012',
  startAt: '2026-12-11T15:00:00Z',
  status: 'Confirmed',
  serviceName: 'Стрижка',
  barberName: 'Артём Соколов',
  salonName: 'Klipp Центр',
  salonTimeZoneId: 'Europe/Moscow',
}

const SUMMARY = {
  id: REQUEST_ID,
  topic: 'Booking',
  status: 'AwaitingSupport',
  createdAt: '2026-12-10T10:00:00Z',
  lastMessageAt: '2026-12-10T10:05:00Z',
  hasUnread: true,
  lastMessagePreview: 'Не могу отменить запись',
  lastMessageSender: 'Customer',
  customer: CUSTOMER_SUMMARY,
}

const DETAIL = {
  id: REQUEST_ID,
  topic: 'Booking',
  status: 'AwaitingSupport',
  hasUnread: true,
  createdAt: '2026-12-10T10:00:00Z',
  lastMessageAt: '2026-12-10T10:05:00Z',
  closedAt: null,
  customer: CUSTOMER,
  recentBookings: [BOOKING],
  messages: [MESSAGE],
}

function failure(status: number, errorCodes: string[]): ApiError {
  return new ApiError(
    status,
    problemDetails(status, { errorCodes }),
    'Request failed'
  )
}

/** Запросы к API с запоминанием метода, URL, заголовка CSRF и тела. */
type SeenRequest = {
  method: string
  url: string
  csrf: string | null
  body: string | null
}

function recordRequest(
  method: 'GET' | 'POST',
  path: string,
  seen: SeenRequest[],
  respond: () => Response
) {
  const handler = async ({ request }: { request: Request }) => {
      seen.push({
        method: request.method,
        url: request.url,
        csrf: request.headers.get('X-CSRF-TOKEN'),
        body: method === 'POST' ? await request.text() : null,
      })

      return respond()
    }

  server.use(method === 'GET' ? http.get(path, handler) : http.post(path, handler))
}

describe('транспорт админской поддержки: очередь', () => {
  it('по умолчанию читает awaiting, pageSize 20 и без курсора', async () => {
    const seen: SeenRequest[] = []

    recordRequest(
      'GET',
      '/api/v1/admin/support/requests',
      seen,
      () => HttpResponse.json({ items: [SUMMARY], nextCursor: null })
    )

    await expect(fetchAdminSupportRequests()).resolves.toStrictEqual({
      items: [SUMMARY],
      nextCursor: null,
    })

    const url = new URL(seen[0].url)

    expect(seen[0].method).toBe('GET')
    expect(url.pathname).toBe('/api/v1/admin/support/requests')
    expect(url.searchParams.get('status')).toBe('awaiting')
    expect(url.searchParams.get('pageSize')).toBe(
      String(ADMIN_SUPPORT_PAGE_SIZE)
    )
    expect(url.searchParams.has('cursor')).toBe(false)
    expect(seen[0].csrf).toBeNull()
  })

  it('передаёт фильтр и курсор', async () => {
    const seen: SeenRequest[] = []

    recordRequest(
      'GET',
      '/api/v1/admin/support/requests',
      seen,
      () => HttpResponse.json({ items: [], nextCursor: 'next-cursor' })
    )

    await expect(
      fetchAdminSupportRequests({ status: 'closed', cursor: 'cursor-2' })
    ).resolves.toStrictEqual({ items: [], nextCursor: 'next-cursor' })

    const params = new URL(seen[0].url).searchParams

    expect(params.get('status')).toBe('closed')
    expect(params.get('cursor')).toBe('cursor-2')
  })

  it('отвергает битую страницу очереди', async () => {
    server.use(
      http.get('/api/v1/admin/support/requests', () =>
        HttpResponse.json({ items: [{ ...SUMMARY, status: 'Open' }], nextCursor: null })
      )
    )

    await expect(fetchAdminSupportRequests()).rejects.toMatchObject({
      status: 200,
      message: 'Сервер вернул неожиданный ответ.',
    })
  })
})

describe('транспорт админской поддержки: карточка и действия', () => {
  it('читает карточку по id', async () => {
    const seen: SeenRequest[] = []

    recordRequest(
      'GET',
      `/api/v1/admin/support/requests/${REQUEST_ID}`,
      seen,
      () => HttpResponse.json(DETAIL)
    )

    await expect(fetchAdminSupportRequest(REQUEST_ID)).resolves.toStrictEqual(
      DETAIL
    )
    expect(new URL(seen[0].url).pathname).toBe(
      `/api/v1/admin/support/requests/${REQUEST_ID}`
    )
  })

  it('отправляет ответ через CSRF с body и clientMessageId', async () => {
    const seen: SeenRequest[] = []

    recordRequest(
      'POST',
      `/api/v1/admin/support/requests/${REQUEST_ID}/messages`,
      seen,
      () => HttpResponse.json(MESSAGE, { status: 201 })
    )

    await expect(
      sendAdminSupportReply(REQUEST_ID, {
        body: MESSAGE.body,
        clientMessageId: CLIENT_MESSAGE_ID,
      })
    ).resolves.toStrictEqual(MESSAGE)

    expect(seen[0].method).toBe('POST')
    expect(seen[0].csrf).toBe('csrf-token')
    expect(JSON.parse(seen[0].body ?? '')).toStrictEqual({
      body: MESSAGE.body,
      clientMessageId: CLIENT_MESSAGE_ID,
    })
  })

  it('идемпотентный повтор 200 тоже принимается', async () => {
    server.use(
      http.post(
        `/api/v1/admin/support/requests/${REQUEST_ID}/messages`,
        () => HttpResponse.json(MESSAGE, { status: 200 })
      )
    )

    await expect(
      sendAdminSupportReply(REQUEST_ID, {
        body: MESSAGE.body,
        clientMessageId: CLIENT_MESSAGE_ID,
      })
    ).resolves.toStrictEqual(MESSAGE)
  })

  it('отмечает прочитанным через CSRF и принимает 204', async () => {
    const seen: SeenRequest[] = []

    recordRequest(
      'POST',
      `/api/v1/admin/support/requests/${REQUEST_ID}/read`,
      seen,
      () => new HttpResponse(null, { status: 204 })
    )

    await expect(markAdminSupportRequestRead(REQUEST_ID)).resolves.toBeUndefined()
    expect(seen[0].method).toBe('POST')
    expect(seen[0].csrf).toBe('csrf-token')
    expect(seen[0].body).toBe('')
  })

  it('закрывает и переоткрывает обращение, возвращая карточку', async () => {
    const closed: SeenRequest[] = []
    const reopened: SeenRequest[] = []
    const closedDetail = { ...DETAIL, status: 'Closed', closedAt: '2026-12-10T11:00:00Z' }

    recordRequest(
      'POST',
      `/api/v1/admin/support/requests/${REQUEST_ID}/close`,
      closed,
      () => HttpResponse.json(closedDetail)
    )
    recordRequest(
      'POST',
      `/api/v1/admin/support/requests/${REQUEST_ID}/reopen`,
      reopened,
      () => HttpResponse.json(DETAIL)
    )

    await expect(closeAdminSupportRequest(REQUEST_ID)).resolves.toStrictEqual(
      closedDetail
    )
    await expect(reopenAdminSupportRequest(REQUEST_ID)).resolves.toStrictEqual(
      DETAIL
    )

    expect(closed[0].csrf).toBe('csrf-token')
    expect(reopened[0].csrf).toBe('csrf-token')
  })

  it('отвергает битый ответ действия', async () => {
    server.use(
      http.post(
        `/api/v1/admin/support/requests/${REQUEST_ID}/close`,
        () => HttpResponse.json({ ...DETAIL, customer: null })
      )
    )

    await expect(closeAdminSupportRequest(REQUEST_ID)).rejects.toBeInstanceOf(
      ApiError
    )
  })
})

describe('ошибки админской поддержки', () => {
  const fallback = 'Не удалось загрузить обращения.'

  it('403 объясняет роль, 429 просит подождать, курсор — начать заново', () => {
    expect(
      describeAdminSupportListError(
        failure(403, ['auth.forbidden']),
        fallback
      )
    ).toBe('Раздел доступен только администратору.')
    expect(describeAdminSupportListError(failure(429, []), fallback)).toBe(
      'Слишком много запросов. Подождите минуту и повторите.'
    )
    expect(
      describeAdminSupportListError(
        failure(400, ['support.cursor.invalid']),
        fallback
      )
    ).toBe('Список устарел. Обновите и начните с первой страницы.')
    expect(describeAdminSupportListError(new Error('сеть'), fallback)).toBe(
      fallback
    )
  })

  it('карточка: 404 и support.request.notFound — «Обращение не найдено.»', () => {
    for (const error of [
      failure(404, []),
      failure(404, ['support.request.notFound']),
    ]) {
      expect(describeAdminSupportDetailError(error)).toBe(
        'Обращение не найдено.'
      )
    }

    expect(
      describeAdminSupportDetailError(
        failure(403, ['auth.forbidden'])
      )
    ).toBe('Раздел доступен только администратору.')
    expect(describeAdminSupportDetailError(failure(429, []))).toBe(
      'Слишком много запросов. Подождите минуту и повторите.'
    )
    expect(describeAdminSupportDetailError(new Error('сеть'))).toBe(
      'Не удалось загрузить обращение.'
    )
  })

  it('действие: коды 409 дают понятный текст и требуют перечитать карточку', () => {
    expect(
      describeAdminSupportActionError(
        failure(409, ['support.request.closed']),
        'fallback'
      )
    ).toBe('Обращение закрыто. Обновите карточку.')
    expect(
      describeAdminSupportActionError(
        failure(409, ['support.request.alreadyActive']),
        'fallback'
      )
    ).toBe('У клиента уже есть активное обращение.')
    expect(
      describeAdminSupportActionError(
        failure(409, ['support.request.invalidStatus']),
        'fallback'
      )
    ).toBe('Обращение уже изменилось. Обновите карточку.')
    expect(
      describeAdminSupportActionError(
        failure(409, ['support.request.conflict']),
        'fallback'
      )
    ).toBe('Обращение уже изменилось. Обновите карточку.')
    expect(
      describeAdminSupportActionError(
        failure(400, ['support.message.empty']),
        'fallback'
      )
    ).toBe('Введите сообщение.')
    expect(
      describeAdminSupportActionError(
        failure(400, ['support.message.tooLong']),
        'fallback'
      )
    ).toBe(
      `Слишком длинное сообщение: максимум ${ADMIN_SUPPORT_MESSAGE_MAX_LENGTH} символов.`
    )
    expect(
      describeAdminSupportActionError(
        failure(400, ['support.message.clientMessageId.invalid']),
        'fallback'
      )
    ).toBe('Не удалось отправить сообщение. Попробуйте ещё раз.')
    expect(
      describeAdminSupportActionError(
        failure(404, ['support.request.notFound']),
        'fallback'
      )
    ).toBe('Обращение не найдено.')
    expect(
      describeAdminSupportActionError(failure(429, []), 'fallback')
    ).toBe('Слишком много запросов. Подождите минуту и повторите.')
    expect(
      describeAdminSupportActionError(new Error('сеть'), 'fallback')
    ).toBe('fallback')
  })

  it('классифицирует ошибки: 401, перечитывание, повтор с тем же id', () => {
    expect(isAdminSupportUnauthorized(failure(401, ['auth.required']))).toBe(true)
    expect(isAdminSupportUnauthorized(failure(403, []))).toBe(false)
    expect(isAdminSupportUnauthorized(new Error('сеть'))).toBe(false)

    expect(shouldReloadAdminSupportAfterError(failure(409, []))).toBe(true)
    expect(shouldReloadAdminSupportAfterError(failure(404, []))).toBe(true)
    expect(shouldReloadAdminSupportAfterError(failure(429, []))).toBe(false)
    expect(shouldReloadAdminSupportAfterError(new Error('сеть'))).toBe(false)

    expect(canRetryAdminSupportReply(new Error('сеть'))).toBe(true)
    expect(canRetryAdminSupportReply(failure(429, []))).toBe(true)
    expect(canRetryAdminSupportReply(failure(503, []))).toBe(true)
    expect(canRetryAdminSupportReply(failure(409, []))).toBe(false)
    expect(canRetryAdminSupportReply(failure(400, []))).toBe(false)
  })
})

describe('подписи, авторы и шаблоны ответа', () => {
  it('в фильтрах четыре значения и непустые подписи', () => {
    expect(ADMIN_SUPPORT_FILTERS).toStrictEqual([
      'awaiting',
      'waiting',
      'closed',
      'all',
    ])

    for (const filter of ADMIN_SUPPORT_FILTERS) {
      expect(ADMIN_SUPPORT_FILTER_LABELS[filter]).not.toBe('')
    }
  })

  it('имя клиента падает на email, если имя пустое', () => {
    expect(getAdminSupportCustomerName(CUSTOMER)).toBe('Иван Петров')
    expect(
      getAdminSupportCustomerName({ ...CUSTOMER, fullName: '  ' })
    ).toBe(CUSTOMER.email)
  })

  it('автор-мастер называется «Мастер», остальные — «Клиент»', () => {
    expect(getAdminSupportRequesterLabel('Barber')).toBe('Мастер')
    expect(getAdminSupportRequesterLabel('Customer')).toBe('Клиент')
    expect(getAdminSupportRequesterLabel('Admin')).toBe('Клиент')
  })

  it('автор оператора — имя администратора, удалённый — «Оператор»', () => {
    expect(
      getAdminSupportMessageAuthorName(
        { sender: 'Customer', author: CUSTOMER_SUMMARY },
        'Иван Петров'
      )
    ).toBe('Иван Петров')
    expect(
      getAdminSupportMessageAuthorName(MESSAGE, 'Иван Петров')
    ).toBe('Администратор Пётр')
    expect(
      getAdminSupportMessageAuthorName(
        { ...MESSAGE, author: null },
        'Иван Петров'
      )
    ).toBe('Оператор')
    expect(
      getAdminSupportMessageAuthorName(
        { ...MESSAGE, author: { ...AUTHOR, fullName: '' } },
        'Иван Петров'
      )
    ).toBe(AUTHOR.email)
  })

  it('заготовки ответа: три непустых шаблона с текстом для вставки', () => {
    expect(ADMIN_SUPPORT_REPLY_TEMPLATES).toHaveLength(3)

    for (const template of ADMIN_SUPPORT_REPLY_TEMPLATES) {
      expect(template.label).not.toBe('')
      expect(template.text).not.toBe('')
      expect(template.text.length).toBeLessThanOrEqual(
        ADMIN_SUPPORT_MESSAGE_MAX_LENGTH
      )
    }
  })
})
