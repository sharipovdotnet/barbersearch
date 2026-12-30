import { http, HttpResponse } from 'msw'
import { describe, expect, it } from 'vitest'

import { ApiError } from '@/lib/api'
import {
  DEFAULT_SUPPORT_TOPIC,
  SUPPORT_HISTORY_PAGE_SIZE,
  SUPPORT_MESSAGE_MAX_LENGTH,
  SUPPORT_TOPICS,
  SUPPORT_REQUESTER_STATUS_LABELS,
  SUPPORT_STATUS_LABELS,
  SUPPORT_TOPIC_LABELS,
  createSupportRequest,
  describeSupportFailure,
  fetchActiveSupportRequest,
  fetchSupportHistory,
  fetchSupportRequest,
  fetchSupportUnreadCount,
  generateClientMessageId,
  markSupportRequestRead,
  sendSupportMessage,
} from '@/lib/support'
import {
  isSupportActiveResponse,
  isSupportRequestDetail,
  isSupportRequestSummary,
  isSupportUnreadCountPayload,
} from '@/lib/response-guards'
import { problemDetails } from '@/test/msw/handlers'
import { server } from '@/test/msw/server'

const REQUEST_ID = 'aaaaaaaa-aaaa-4aaa-8aaa-aaaaaaaaaaaa'
const MESSAGE_ID = 'bbbbbbbb-bbbb-4bbb-8bbb-bbbbbbbbbbbb'
const CLIENT_MESSAGE_ID = 'cccccccc-cccc-4ccc-8ccc-cccccccccccc'

const DETAIL = {
  id: REQUEST_ID,
  topic: 'Booking',
  status: 'AwaitingSupport',
  hasUnread: false,
  createdAt: '2026-12-10T10:00:00Z',
  lastMessageAt: '2026-12-10T10:05:00Z',
  closedAt: null,
  messages: [
    {
      id: MESSAGE_ID,
      sender: 'Customer',
      body: 'Не могу отменить запись',
      createdAt: '2026-12-10T10:05:00Z',
    },
  ],
}

const SUMMARY = {
  id: REQUEST_ID,
  topic: 'Payment',
  status: 'Closed',
  createdAt: '2026-12-01T10:00:00Z',
  lastMessageAt: '2026-12-02T10:00:00Z',
  closedAt: '2026-12-02T11:00:00Z',
  lastMessagePreview: 'Оплата прошла',
  lastMessageSender: 'Operator',
}

const MESSAGE = {
  id: MESSAGE_ID,
  sender: 'Customer',
  body: 'Не могу отменить запись',
  createdAt: '2026-12-10T10:05:00Z',
}

function failure(status: number, errorCodes: string[]): ApiError {
  return new ApiError(
    status,
    {
      type: `https://httpstatuses.io/${status}`,
      title: 'Ошибка запроса',
      status,
      errorCodes,
    },
    'Request failed'
  )
}

describe('транспорт поддержки', () => {
  it('читает активное обращение и отдаёт null, когда его нет', async () => {
    let url = ''

    server.use(
      http.get('/api/v1/support/active', ({ request }) => {
        url = request.url

        return HttpResponse.json({ request: null })
      })
    )

    await expect(fetchActiveSupportRequest()).resolves.toBeNull()
    expect(new URL(url).pathname).toBe('/api/v1/support/active')

    server.use(
      http.get('/api/v1/support/active', () =>
        HttpResponse.json({ request: DETAIL })
      )
    )

    await expect(fetchActiveSupportRequest()).resolves.toStrictEqual(DETAIL)
  })

  it('отвергает битый ответ активного обращения, а не отдаёт его как есть', async () => {
    server.use(
      http.get('/api/v1/support/active', () =>
        HttpResponse.json({ request: { ...DETAIL, status: 'Unknown' } })
      )
    )

    await expect(fetchActiveSupportRequest()).rejects.toMatchObject({
      status: 200,
      message: 'Сервер вернул неожиданный ответ.',
    })
  })

  it('запрашивает историю с pageSize=10 и без cursor на первой странице', async () => {
    let url = ''

    server.use(
      http.get('/api/v1/support/requests', ({ request }) => {
        url = request.url

        return HttpResponse.json({ items: [SUMMARY], nextCursor: 'next-1' })
      })
    )

    const page = await fetchSupportHistory()

    expect(new URL(url).searchParams.get('pageSize')).toBe('10')
    expect(new URL(url).searchParams.has('cursor')).toBe(false)
    expect(page.items).toStrictEqual([SUMMARY])
    expect(page.nextCursor).toBe('next-1')
  })

  it('передаёт непрозрачный cursor следующей страницы', async () => {
    let url = ''

    server.use(
      http.get('/api/v1/support/requests', ({ request }) => {
        url = request.url

        return HttpResponse.json({ items: [], nextCursor: null })
      })
    )

    await fetchSupportHistory('opaque-cursor')

    expect(new URL(url).searchParams.get('cursor')).toBe('opaque-cursor')
    expect(new URL(url).searchParams.get('pageSize')).toBe('10')
  })

  it('отвергает битую страницу истории', async () => {
    server.use(
      http.get('/api/v1/support/requests', () =>
        HttpResponse.json({
          items: [{ ...SUMMARY, lastMessageSender: 'Robot' }],
          nextCursor: null,
        })
      )
    )

    await expect(fetchSupportHistory()).rejects.toBeInstanceOf(ApiError)
  })

  it('читает своё обращение по id и кодирует id в пути', async () => {
    let url = ''

    server.use(
      http.get('/api/v1/support/requests/:id', ({ request }) => {
        url = request.url

        return HttpResponse.json(DETAIL)
      })
    )

    await expect(fetchSupportRequest(REQUEST_ID)).resolves.toStrictEqual(DETAIL)
    expect(url).toBe(`http://localhost:5173/api/v1/support/requests/${REQUEST_ID}`)
  })

  it('создаёт обращение POST-ом с CSRF, темой и clientMessageId', async () => {
    let method = ''
    let csrf: string | null = null
    let body: unknown = null

    server.use(
      http.post('/api/v1/support/requests', async ({ request }) => {
        method = request.method
        csrf = request.headers.get('x-csrf-token')
        body = await request.json()

        return HttpResponse.json(DETAIL, { status: 201 })
      })
    )

    const result = await createSupportRequest({
      topic: 'Booking',
      message: 'Не могу отменить запись',
      clientMessageId: CLIENT_MESSAGE_ID,
    })

    expect(result).toStrictEqual(DETAIL)
    expect(method).toBe('POST')
    expect(csrf).toBe('csrf-token')
    expect(body).toStrictEqual({
      topic: 'Booking',
      message: 'Не могу отменить запись',
      clientMessageId: CLIENT_MESSAGE_ID,
    })
  })

  it('отправляет сообщение POST-ом с CSRF и телом body/clientMessageId', async () => {
    let url = ''
    let csrf: string | null = null
    let body: unknown = null

    server.use(
      http.post('/api/v1/support/requests/:id/messages', async ({ request }) => {
        url = request.url
        csrf = request.headers.get('x-csrf-token')
        body = await request.json()

        return HttpResponse.json(MESSAGE, { status: 201 })
      })
    )

    await expect(
      sendSupportMessage(REQUEST_ID, {
        body: 'Не могу отменить запись',
        clientMessageId: CLIENT_MESSAGE_ID,
      })
    ).resolves.toStrictEqual(MESSAGE)

    expect(url).toBe(
      `http://localhost:5173/api/v1/support/requests/${REQUEST_ID}/messages`
    )
    expect(csrf).toBe('csrf-token')
    expect(body).toStrictEqual({
      body: 'Не могу отменить запись',
      clientMessageId: CLIENT_MESSAGE_ID,
    })
  })

  it('отвергает битое сообщение в ответе', async () => {
    server.use(
      http.post('/api/v1/support/requests/:id/messages', () =>
        HttpResponse.json({ ...MESSAGE, body: 42 }, { status: 201 })
      )
    )

    await expect(
      sendSupportMessage(REQUEST_ID, {
        body: 'Текст',
        clientMessageId: CLIENT_MESSAGE_ID,
      })
    ).rejects.toMatchObject({
      status: 201,
      message: 'Сервер вернул неожиданный ответ.',
    })
  })

  it('отмечает обращение прочитанным POST-ом с CSRF', async () => {
    let url = ''
    let csrf: string | null = null

    server.use(
      http.post('/api/v1/support/requests/:id/read', ({ request }) => {
        url = request.url
        csrf = request.headers.get('x-csrf-token')

        return new HttpResponse(null, { status: 204 })
      })
    )

    await markSupportRequestRead(REQUEST_ID)

    expect(url).toBe(
      `http://localhost:5173/api/v1/support/requests/${REQUEST_ID}/read`
    )
    expect(csrf).toBe('csrf-token')
  })

  it('читает счётчик непрочитанных и отвергает отрицательное значение', async () => {
    let url = ''

    server.use(
      http.get('/api/v1/support/unread-count', ({ request }) => {
        url = request.url

        return HttpResponse.json({ unreadCount: 3 })
      })
    )

    await expect(fetchSupportUnreadCount()).resolves.toBe(3)
    expect(new URL(url).pathname).toBe('/api/v1/support/unread-count')

    server.use(
      http.get('/api/v1/support/unread-count', () =>
        HttpResponse.json({ unreadCount: -1 })
      )
    )

    await expect(fetchSupportUnreadCount()).rejects.toBeInstanceOf(ApiError)
  })

  it('принимает 404 при чтении своего обращения как ApiError с кодом', async () => {
    server.use(
      http.get('/api/v1/support/requests/:id', () =>
        HttpResponse.json(
          problemDetails(404, { errorCodes: ['support.request.notFound'] }),
          { status: 404 }
        )
      )
    )

    await expect(fetchSupportRequest(REQUEST_ID)).rejects.toMatchObject({
      status: 404,
      codes: ['support.request.notFound'],
    })
  })
})

describe('clientMessageId', () => {
  it('генерирует уникальный UUID не длиннее 64 символов', () => {
    const first = generateClientMessageId()
    const second = generateClientMessageId()

    expect(first).toMatch(
      /^[0-9a-f]{8}-[0-9a-f]{4}-4[0-9a-f]{3}-[89ab][0-9a-f]{3}-[0-9a-f]{12}$/i
    )
    expect(first.length).toBeLessThanOrEqual(64)
    expect(first).not.toBe(second)
  })
})

describe('describeSupportFailure', () => {
  const fallback = 'Не удалось выполнить действие.'
  const fallbackMessage = 'Не удалось выполнить действие.'

  it('маппит 401 в требование входа', () => {
    expect(describeSupportFailure(failure(401, []), fallback)).toMatchObject({
      message: 'Сессия истекла — войдите снова.',
      requiresSignIn: true,
      isNotFound: false,
      alreadyActive: false,
      isClosed: false,
      canRetry: false,
    })
  })

  it('маппит 404 и support.request.notFound в «не найдено»', () => {
    for (const error of [
      failure(404, []),
      failure(404, ['support.request.notFound']),
    ]) {
      expect(describeSupportFailure(error, fallback)).toMatchObject({
        message: 'Обращение не найдено.',
        isNotFound: true,
        canRetry: false,
      })
    }
  })

  it('маппит 409 alreadyActive и closed флагами', () => {
    expect(
      describeSupportFailure(
        failure(409, ['support.request.alreadyActive']),
        fallback
      )
    ).toMatchObject({
      message: 'У вас уже есть активное обращение. Открываем его.',
      alreadyActive: true,
      canRetry: false,
    })

    expect(
      describeSupportFailure(failure(409, ['support.request.closed']), fallback)
    ).toMatchObject({
      message: 'Обращение закрыто. Начните новое, чтобы написать снова.',
      isClosed: true,
      canRetry: false,
    })
  })

  it('маппит 409 invalidStatus как конфликт без повтора', () => {
    expect(
      describeSupportFailure(
        failure(409, ['support.request.invalidStatus']),
        fallback
      )
    ).toMatchObject({
      message: 'Обращение уже изменилось. Обновите переписку.',
      canRetry: false,
    })
  })

  it('маппит 400 коды валидации сообщения и темы', () => {
    expect(
      describeSupportFailure(
        failure(400, ['support.topic.invalid']),
        fallback
      ).message
    ).toBe('Выберите тему обращения.')
    expect(
      describeSupportFailure(
        failure(400, ['support.message.empty']),
        fallback
      ).message
    ).toBe('Введите сообщение.')
    expect(
      describeSupportFailure(
        failure(400, ['support.message.tooLong']),
        fallback
      ).message
    ).toBe(
      `Слишком длинное сообщение: максимум ${SUPPORT_MESSAGE_MAX_LENGTH} символов.`
    )
    expect(
      describeSupportFailure(
        failure(400, ['support.message.clientMessageId.invalid']),
        fallback
      ).message
    ).toBe('Не удалось отправить сообщение. Попробуйте ещё раз.')
  })

  it('маппит 429 и сеть в понятные тексты с повтором', () => {
    expect(describeSupportFailure(failure(429, []), fallback)).toMatchObject({
      message: 'Слишком много запросов. Подождите минуту и повторите.',
      canRetry: true,
    })
    expect(describeSupportFailure(failure(0, []), fallback)).toMatchObject({
      message: 'Нет связи с сервером. Проверьте подключение и повторите попытку.',
      canRetry: true,
    })
  })

  it('для неизвестной ошибки отдаёт fallback', () => {
    expect(
      describeSupportFailure(new Error('boom'), fallback)
    ).toStrictEqual({
      message: fallbackMessage,
      requiresSignIn: false,
      isNotFound: false,
      alreadyActive: false,
      isClosed: false,
      canRetry: true,
    })
  })

  it('для 403 отдаёт общий fallback и не раскрывает деталей', () => {
    expect(describeSupportFailure(failure(403, []), fallback)).toMatchObject({
      message: fallbackMessage,
      requiresSignIn: false,
      canRetry: true,
    })
  })
})

describe('строгие guard-ы поддержки', () => {
  it('отвергает битую деталь обращения', () => {
    expect(isSupportRequestDetail(DETAIL)).toBe(true)

    for (const broken of [
      { ...DETAIL, hasUnread: undefined },
      { ...DETAIL, hasUnread: 'false' },
      { ...DETAIL, closedAt: 42 },
      { ...DETAIL, messages: 'нет' },
      { ...DETAIL, messages: [{ ...MESSAGE, sender: 'Robot' }] },
      { ...DETAIL, messages: [{ ...MESSAGE, body: 42 }] },
      { ...DETAIL, topic: 'Refund' },
      { ...DETAIL, status: 'Open' },
      { ...DETAIL, id: '' },
      { ...DETAIL, createdAt: null },
      null,
      [],
    ]) {
      expect(isSupportRequestDetail(broken)).toBe(false)
    }
  })

  it('отвергает битую сводку истории', () => {
    expect(isSupportRequestSummary(SUMMARY)).toBe(true)

    for (const broken of [
      { ...SUMMARY, lastMessagePreview: null },
      { ...SUMMARY, lastMessageSender: 'Robot' },
      { ...SUMMARY, closedAt: 1 },
      { ...SUMMARY, topic: 'Refund' },
      { ...SUMMARY, status: 'Open' },
      { ...SUMMARY, id: '' },
    ]) {
      expect(isSupportRequestSummary(broken)).toBe(false)
    }
  })

  it('проверяет ответ active и счётчик непрочитанных', () => {
    expect(isSupportActiveResponse({ request: null })).toBe(true)
    expect(isSupportActiveResponse({ request: DETAIL })).toBe(true)
    expect(isSupportActiveResponse({})).toBe(false)
    expect(isSupportActiveResponse({ request: null, extra: true })).toBe(true)
    expect(
      isSupportActiveResponse({
        request: {
          ...DETAIL,
          messages: [MESSAGE, { ...MESSAGE, id: '' }],
        },
      })
    ).toBe(false)

    expect(isSupportUnreadCountPayload({ unreadCount: 0 })).toBe(true)
    expect(isSupportUnreadCountPayload({ unreadCount: 150 })).toBe(true)
    expect(isSupportUnreadCountPayload({ unreadCount: -1 })).toBe(false)
    expect(isSupportUnreadCountPayload({ unreadCount: 1.5 })).toBe(false)
    expect(isSupportUnreadCountPayload({ count: 1 })).toBe(false)
  })
})

describe('константы и подписи поддержки', () => {
  it('предлагает четыре темы в порядке UI и тему по умолчанию «Другое»', () => {
    expect(SUPPORT_TOPICS).toStrictEqual([
      'Booking',
      'Payment',
      'Account',
      'Other',
    ])
    expect(DEFAULT_SUPPORT_TOPIC).toBe('Other')
    expect(SUPPORT_TOPIC_LABELS).toStrictEqual({
      Booking: 'Запись',
      Payment: 'Оплата',
      Account: 'Аккаунт',
      Other: 'Другое',
    })
    expect(SUPPORT_STATUS_LABELS).toStrictEqual({
      AwaitingSupport: 'Ожидает ответа поддержки',
      AwaitingCustomer: 'Ожидает ответа клиента',
      Closed: 'Закрыто',
    })
    expect(SUPPORT_REQUESTER_STATUS_LABELS).toStrictEqual({
      AwaitingSupport: 'Ожидает ответа поддержки',
      AwaitingCustomer: 'Ожидает вашего ответа',
      Closed: 'Закрыто',
    })
    expect(SUPPORT_HISTORY_PAGE_SIZE).toBe(10)
  })
})
