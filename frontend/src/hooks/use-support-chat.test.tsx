import { act, renderHook, waitFor } from '@testing-library/react'
import { http, HttpResponse } from 'msw'
import { beforeEach, describe, expect, it } from 'vitest'

import { useSupportChat } from '@/hooks/use-support-chat'
import { problemDetails } from '@/test/msw/handlers'
import { server } from '@/test/msw/server'

const USER_ID = '11111111-1111-4111-8111-111111111111'
const REQUEST_ID = 'aaaaaaaa-aaaa-4aaa-8aaa-aaaaaaaaaaaa'
const SECOND_REQUEST_ID = 'dddddddd-dddd-4ddd-8ddd-dddddddddddd'
const MESSAGE_ID = 'bbbbbbbb-bbbb-4bbb-8bbb-bbbbbbbbbbbb'
const ANSWER_ID = 'eeeeeeee-eeee-4eee-8eee-eeeeeeeeeeee'

const MESSAGE = {
  id: MESSAGE_ID,
  sender: 'Customer',
  body: 'Не могу отменить запись',
  createdAt: '2026-12-10T10:05:00Z',
}

const ACTIVE = {
  id: REQUEST_ID,
  topic: 'Booking',
  status: 'AwaitingSupport',
  hasUnread: false,
  createdAt: '2026-12-10T10:00:00Z',
  lastMessageAt: '2026-12-10T10:05:00Z',
  closedAt: null,
  messages: [MESSAGE],
}

const ANSWER = {
  id: ANSWER_ID,
  sender: 'Operator',
  body: 'Проверяю вашу запись',
  createdAt: '2026-12-10T10:06:00Z',
}

const ANSWERED = {
  ...ACTIVE,
  status: 'AwaitingCustomer',
  hasUnread: true,
  lastMessageAt: ANSWER.createdAt,
  messages: [...ACTIVE.messages, ANSWER],
}

const CLOSED = {
  ...ACTIVE,
  status: 'Closed',
  hasUnread: false,
  closedAt: '2026-12-10T11:00:00Z',
  lastMessageAt: '2026-12-10T10:07:00Z',
  messages: [
    ...ACTIVE.messages,
    {
      id: ANSWER_ID,
      sender: 'Operator',
      body: 'Обращение закрыто.',
      createdAt: '2026-12-10T10:07:00Z',
    },
  ],
}

const CLOSED_SUMMARY = {
  id: REQUEST_ID,
  topic: 'Booking',
  status: 'Closed',
  createdAt: '2026-12-10T10:00:00Z',
  lastMessageAt: '2026-12-10T10:07:00Z',
  closedAt: '2026-12-10T11:00:00Z',
  lastMessagePreview: 'Обращение закрыто.',
  lastMessageSender: 'Operator',
}

let visibility: DocumentVisibilityState = 'visible'

Object.defineProperty(document, 'visibilityState', {
  configurable: true,
  get: () => visibility,
})

function activeHandler(request: unknown) {
  return HttpResponse.json({ request })
}

beforeEach(() => {
  visibility = 'visible'
})

describe('useSupportChat: загрузка', () => {
  it('загружает активное обращение и историю при монтировании', async () => {
    server.use(
      http.get('/api/v1/support/active', () =>
        activeHandler(ACTIVE)
      ),
      http.get('/api/v1/support/requests', () =>
        HttpResponse.json({ items: [CLOSED_SUMMARY], nextCursor: null })
      )
    )

    const { result } = renderHook(() => useSupportChat(USER_ID))

    expect(result.current.isLoading).toBe(true)

    await waitFor(() => {
      expect(result.current.isLoading).toBe(false)
      expect(result.current.isHistoryLoading).toBe(false)
    })

    expect(result.current.active).toStrictEqual(ACTIVE)
    expect(result.current.history).toStrictEqual([CLOSED_SUMMARY])
    expect(result.current.historyNextCursor).toBeNull()
    expect(result.current.activeError).toBeNull()
    expect(result.current.historyError).toBeNull()
  })

  it('показывает пустое состояние, когда активного обращения и истории нет', async () => {
    const { result } = renderHook(() => useSupportChat(USER_ID))

    await waitFor(() => {
      expect(result.current.isLoading).toBe(false)
      expect(result.current.isHistoryLoading).toBe(false)
    })

    expect(result.current.active).toBeNull()
    expect(result.current.history).toStrictEqual([])
    expect(result.current.activeError).toBeNull()
    expect(result.current.historyError).toBeNull()
  })

  it('показывает ошибку загрузки и повторяет запрос', async () => {
    let fail = true

    server.use(
      http.get('/api/v1/support/active', () =>
        fail
          ? HttpResponse.json(problemDetails(500), { status: 500 })
          : activeHandler(ACTIVE)
      )
    )

    const { result } = renderHook(() => useSupportChat(USER_ID))

    await waitFor(() => {
      expect(result.current.activeError).toBe('Не удалось загрузить обращения.')
    })
    expect(result.current.isLoading).toBe(false)

    fail = false

    act(() => {
      result.current.retryActive()
    })

    await waitFor(() => {
      expect(result.current.active).toStrictEqual(ACTIVE)
    })
    expect(result.current.activeError).toBeNull()
  })
})

describe('useSupportChat: отправка', () => {
  it('отправляет сообщение, сохраняет текст при ошибке и повторяет с тем же clientMessageId', async () => {
    const bodies: { body: string; clientMessageId: string }[] = []
    let calls = 0

    server.use(
      http.get('/api/v1/support/active', () =>
        activeHandler(ACTIVE)
      ),
      http.post('/api/v1/support/requests/:id/messages', async ({ request }) => {
        calls += 1
        bodies.push(
          (await request.json()) as { body: string; clientMessageId: string }
        )

        return calls === 1
          ? HttpResponse.json(problemDetails(500), { status: 500 })
          : HttpResponse.json(
              {
                id: ANSWER_ID,
                sender: 'Customer',
                body: 'Новое сообщение',
                createdAt: '2026-12-10T10:08:00Z',
              },
              { status: 201 }
            )
      })
    )

    const { result } = renderHook(() => useSupportChat(USER_ID))

    await waitFor(() => {
      expect(result.current.active).toStrictEqual(ACTIVE)
    })

    act(() => {
      result.current.setDraft('Новое сообщение')
    })

    let ok = false

    await act(async () => {
      ok = await result.current.submitMessage()
    })

    expect(ok).toBe(false)
    expect(result.current.draft).toBe('Новое сообщение')
    expect(result.current.messageError).toBe('Не удалось отправить сообщение.')
    expect(result.current.canRetryMessage).toBe(true)
    expect(result.current.isSubmitting).toBe(false)

    await act(async () => {
      ok = await result.current.submitMessage()
    })

    expect(ok).toBe(true)
    expect(bodies).toHaveLength(2)
    expect(bodies[0].body).toBe('Новое сообщение')
    expect(bodies[0].clientMessageId).toBe(bodies[1].clientMessageId)
    expect(result.current.draft).toBe('')
    expect(result.current.messageError).toBeNull()
    expect(result.current.active?.messages).toHaveLength(2)
    expect(result.current.active?.messages[1].body).toBe('Новое сообщение')
    expect(result.current.active?.status).toBe('AwaitingSupport')
  })

  it('создаёт обращение с темой по умолчанию «Другое»', async () => {
    const bodies: { topic: string; message: string; clientMessageId: string }[] =
      []

    server.use(
      http.post('/api/v1/support/requests', async ({ request }) => {
        bodies.push(
          (await request.json()) as {
            topic: string
            message: string
            clientMessageId: string
          }
        )

        return HttpResponse.json(ACTIVE, { status: 201 })
      })
    )

    const { result } = renderHook(() => useSupportChat(USER_ID))

    await waitFor(() => {
      expect(result.current.isLoading).toBe(false)
    })

    expect(result.current.topic).toBe('Other')

    act(() => {
      result.current.setDraft('Помогите с записью')
    })

    await act(async () => {
      await result.current.submitMessage()
    })

    expect(bodies[0].topic).toBe('Other')
    expect(bodies[0].message).toBe('Помогите с записью')
    expect(bodies[0].clientMessageId).toMatch(/^[0-9a-f-]{36}$/i)
    expect(result.current.active).toStrictEqual(ACTIVE)
    expect(result.current.draft).toBe('')
  })

  it('создаёт обращение с явно выбранной темой', async () => {
    const bodies: { topic: string; message: string; clientMessageId: string }[] =
      []

    server.use(
      http.post('/api/v1/support/requests', async ({ request }) => {
        bodies.push(
          (await request.json()) as {
            topic: string
            message: string
            clientMessageId: string
          }
        )

        return HttpResponse.json(
          { ...ACTIVE, topic: 'Payment' },
          { status: 201 }
        )
      })
    )

    const { result } = renderHook(() => useSupportChat(USER_ID))

    await waitFor(() => {
      expect(result.current.isLoading).toBe(false)
    })

    act(() => {
      result.current.setTopic('Payment')
      result.current.setDraft('Вопрос об оплате')
    })

    await act(async () => {
      await result.current.submitMessage()
    })

    expect(bodies).toHaveLength(1)
    expect(bodies[0].topic).toBe('Payment')
    expect(bodies[0].message).toBe('Вопрос об оплате')
  })

  it('409 alreadyActive загружает активное обращение и объясняет причину', async () => {
    let activeCalls = 0

    server.use(
      http.get('/api/v1/support/active', () => {
        activeCalls += 1

        return activeHandler(activeCalls === 1 ? null : ACTIVE)
      }),
      http.post('/api/v1/support/requests', () =>
        HttpResponse.json(
          problemDetails(409, {
            errorCodes: ['support.request.alreadyActive'],
          }),
          { status: 409 }
        )
      )
    )

    const { result } = renderHook(() => useSupportChat(USER_ID))

    await waitFor(() => {
      expect(result.current.isLoading).toBe(false)
    })
    expect(result.current.active).toBeNull()

    act(() => {
      result.current.setDraft('Ещё одно обращение')
    })

    let ok = true

    await act(async () => {
      ok = await result.current.submitMessage()
    })

    expect(ok).toBe(false)

    await waitFor(() => {
      expect(result.current.active).toStrictEqual(ACTIVE)
    })

    expect(result.current.notice).toBe(
      'У вас уже есть активное обращение. Открываем его.'
    )
    expect(result.current.messageError).toBeNull()
    expect(result.current.draft).toBe('Ещё одно обращение')
  })

  it('409 closed при отправке обновляет состояние до закрытого обращения', async () => {
    let activeCalls = 0

    server.use(
      http.get('/api/v1/support/active', () => {
        activeCalls += 1

        return activeHandler(activeCalls === 1 ? ACTIVE : null)
      }),
      http.get('/api/v1/support/requests/:id', () =>
        HttpResponse.json(CLOSED)
      ),
      http.post('/api/v1/support/requests/:id/messages', () =>
        HttpResponse.json(
          problemDetails(409, { errorCodes: ['support.request.closed'] }),
          { status: 409 }
        )
      )
    )

    const { result } = renderHook(() => useSupportChat(USER_ID))

    await waitFor(() => {
      expect(result.current.active).toStrictEqual(ACTIVE)
    })

    act(() => {
      result.current.setDraft('Ещё вопрос')
    })

    await act(async () => {
      await result.current.submitMessage()
    })

    await waitFor(() => {
      expect(result.current.closedRequest).toStrictEqual(CLOSED)
    })

    expect(result.current.active).toBeNull()
    expect(result.current.notice).toBe(
      'Обращение закрыто. Начните новое, чтобы написать снова.'
    )
    expect(result.current.draft).toBe('Ещё вопрос')
  })
})

describe('useSupportChat: опрос и прочтение', () => {
  it('опрос показывает новый ответ, отмечает прочитанным и не повторяет read', async () => {
    let returnAnswered = false
    let readDone = false
    let readCalls = 0
    let unreadCalls = 0

    server.use(
      http.get('/api/v1/support/active', () =>
        activeHandler(
          returnAnswered
            ? { ...ANSWERED, hasUnread: !readDone }
            : ACTIVE
        )
      ),
      http.post('/api/v1/support/requests/:id/read', () => {
        readCalls += 1
        readDone = true

        return new HttpResponse(null, { status: 204 })
      }),
      http.get('/api/v1/support/unread-count', () => {
        unreadCalls += 1

        return HttpResponse.json({ unreadCount: 0 })
      })
    )

    const { result } = renderHook(() =>
      useSupportChat(USER_ID, { pollIntervalMs: 20 })
    )

    await waitFor(() => {
      expect(result.current.active).toStrictEqual(ACTIVE)
    })
    expect(readCalls).toBe(0)

    returnAnswered = true

    await waitFor(() => {
      expect(result.current.active?.messages).toHaveLength(2)
    })

    await waitFor(() => {
      expect(readCalls).toBe(1)
    })
    await waitFor(() => {
      expect(result.current.active?.hasUnread).toBe(false)
    })
    await waitFor(() => {
      expect(unreadCalls).toBeGreaterThan(0)
    })

    await new Promise((resolve) => setTimeout(resolve, 80))

    expect(readCalls).toBe(1)
  })

  it('не отправляет read, пока вкладка скрыта, и отправляет при возврате', async () => {
    let readCalls = 0
    let readDone = false
    visibility = 'hidden'

    server.use(
      http.get('/api/v1/support/active', () =>
        activeHandler({ ...ANSWERED, hasUnread: !readDone })
      ),
      http.post('/api/v1/support/requests/:id/read', () => {
        readCalls += 1
        readDone = true

        return new HttpResponse(null, { status: 204 })
      })
    )

    const { result } = renderHook(() =>
      useSupportChat(USER_ID, { pollIntervalMs: 20 })
    )

    await waitFor(() => {
      expect(result.current.active).toStrictEqual(ANSWERED)
    })

    await new Promise((resolve) => setTimeout(resolve, 60))

    expect(readCalls).toBe(0)

    visibility = 'visible'

    act(() => {
      document.dispatchEvent(new Event('visibilitychange'))
    })

    await waitFor(() => {
      expect(readCalls).toBe(1)
    })

    await new Promise((resolve) => setTimeout(resolve, 80))

    expect(readCalls).toBe(1)
  })

  it('не опрашивает активное обращение, пока открыта история', async () => {
    let activeCalls = 0

    server.use(
      http.get('/api/v1/support/active', () => {
        activeCalls += 1

        return activeHandler(ACTIVE)
      }),
      http.get('/api/v1/support/requests', () =>
        HttpResponse.json({ items: [CLOSED_SUMMARY], nextCursor: null })
      ),
      http.get('/api/v1/support/requests/:id', () =>
        HttpResponse.json(CLOSED)
      )
    )

    const { result } = renderHook(() =>
      useSupportChat(USER_ID, { pollIntervalMs: 20 })
    )

    await waitFor(() => {
      expect(result.current.active).toStrictEqual(ACTIVE)
    })

    act(() => {
      result.current.selectRequest(REQUEST_ID)
    })

    await waitFor(() => {
      expect(result.current.selectedStatus).toBe('ready')
      expect(result.current.selected).toStrictEqual(CLOSED)
    })

    const callsWhileHistory = activeCalls

    await new Promise((resolve) => setTimeout(resolve, 100))

    expect(activeCalls).toBe(callsWhileHistory)

    act(() => {
      result.current.showChat()
    })

    await waitFor(() => {
      expect(result.current.selected).toBeNull()
      expect(activeCalls).toBeGreaterThan(callsWhileHistory)
    })
  })

  it('тихая ошибка опроса не стирает ленту и не показывает ошибку', async () => {
    let fail = false

    server.use(
      http.get('/api/v1/support/active', () =>
        fail
          ? HttpResponse.json(problemDetails(500), { status: 500 })
          : activeHandler(ACTIVE)
      )
    )

    const { result } = renderHook(() =>
      useSupportChat(USER_ID, { pollIntervalMs: 20 })
    )

    await waitFor(() => {
      expect(result.current.active).toStrictEqual(ACTIVE)
    })

    fail = true

    await new Promise((resolve) => setTimeout(resolve, 100))

    expect(result.current.active).toStrictEqual(ACTIVE)
    expect(result.current.activeError).toBeNull()
  })

  it('404 выбранного обращения даёт ошибку «Обращение не найдено»', async () => {
    server.use(
      http.get('/api/v1/support/requests/:id', () =>
        HttpResponse.json(
          problemDetails(404, { errorCodes: ['support.request.notFound'] }),
          { status: 404 }
        )
      )
    )

    const { result } = renderHook(() => useSupportChat(USER_ID))

    await waitFor(() => {
      expect(result.current.isLoading).toBe(false)
    })

    act(() => {
      result.current.selectRequest(REQUEST_ID)
    })

    await waitFor(() => {
      expect(result.current.selectedStatus).toBe('error')
    })

    expect(result.current.selected).toBeNull()
    expect(result.current.selectedId).toBe(REQUEST_ID)
    expect(result.current.selectedError).toBe('Обращение не найдено.')
  })
})

describe('useSupportChat: история', () => {
  it('догружает следующую страницу по курсору и сохраняет список при ошибке', async () => {
    const second = {
      ...CLOSED_SUMMARY,
      id: SECOND_REQUEST_ID,
      lastMessagePreview: 'Второе обращение',
    }
    let failNext = true
    let seenCursor: string | null = null

    server.use(
      http.get('/api/v1/support/requests', ({ request }) => {
        const cursor = new URL(request.url).searchParams.get('cursor')

        if (cursor === null) {
          return HttpResponse.json({
            items: [CLOSED_SUMMARY],
            nextCursor: 'cursor-2',
          })
        }

        seenCursor = cursor

        return failNext
          ? HttpResponse.json(problemDetails(500), { status: 500 })
          : HttpResponse.json({ items: [second], nextCursor: null })
      })
    )

    const { result } = renderHook(() => useSupportChat(USER_ID))

    await waitFor(() => {
      expect(result.current.isHistoryLoading).toBe(false)
    })
    expect(result.current.historyNextCursor).toBe('cursor-2')

    act(() => {
      result.current.loadMoreHistory()
    })

    await waitFor(() => {
      expect(result.current.historyMoreError).toBe(
        'Не удалось загрузить историю обращений.'
      )
    })
    expect(seenCursor).toBe('cursor-2')
    expect(result.current.history).toHaveLength(1)
    expect(result.current.historyNextCursor).toBe('cursor-2')
    expect(result.current.isHistoryLoadingMore).toBe(false)

    failNext = false

    act(() => {
      result.current.loadMoreHistory()
    })

    await waitFor(() => {
      expect(result.current.history).toHaveLength(2)
    })
    expect(result.current.history[1]).toStrictEqual(second)
    expect(result.current.historyNextCursor).toBeNull()
    expect(result.current.historyMoreError).toBeNull()
  })

  it('отдаёт ошибку истории с повтором, не блокируя активное обращение', async () => {
    let fail = true

    server.use(
      http.get('/api/v1/support/active', () =>
        activeHandler(ACTIVE)
      ),
      http.get('/api/v1/support/requests', () =>
        fail
          ? HttpResponse.json(problemDetails(500), { status: 500 })
          : HttpResponse.json({ items: [CLOSED_SUMMARY], nextCursor: null })
      )
    )

    const { result } = renderHook(() => useSupportChat(USER_ID))

    await waitFor(() => {
      expect(result.current.active).toStrictEqual(ACTIVE)
      expect(result.current.historyError).toBe(
        'Не удалось загрузить историю обращений.'
      )
    })

    fail = false

    act(() => {
      result.current.retryHistory()
    })

    await waitFor(() => {
      expect(result.current.history).toStrictEqual([CLOSED_SUMMARY])
    })
    expect(result.current.historyError).toBeNull()
  })
})

describe('useSupportChat: отмена запросов', () => {
  it('при размонтировании отменяет незавершённый запрос', async () => {
    let started = false
    let aborted = false

    server.use(
      http.get('/api/v1/support/active', async ({ request }) => {
        started = true

        await new Promise<void>((resolve) => {
          request.signal.addEventListener('abort', () => {
            aborted = true
            resolve()
          })
          setTimeout(resolve, 500)
        })

        return HttpResponse.json({ request: null })
      })
    )

    const { unmount } = renderHook(() => useSupportChat(USER_ID))

    await waitFor(() => {
      expect(started).toBe(true)
    })

    unmount()

    await waitFor(() => {
      expect(aborted).toBe(true)
    })
  })
})
