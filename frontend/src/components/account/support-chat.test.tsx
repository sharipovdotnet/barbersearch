import {
  act,
  fireEvent,
  render,
  screen,
  waitFor,
  within,
} from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import { http, HttpResponse } from 'msw'
import { afterEach, describe, expect, it, vi } from 'vitest'

import { SupportChat } from '@/components/account/support-chat'
import { SUPPORT_CHAT_POLL_INTERVAL_MS } from '@/hooks/use-support-chat'
import { problemDetails } from '@/test/msw/handlers'
import { server } from '@/test/msw/server'

const USER_ID = '11111111-1111-4111-8111-111111111111'
const REQUEST_ID = 'aaaaaaaa-aaaa-4aaa-8aaa-aaaaaaaaaaaa'
const MESSAGE_ID = 'bbbbbbbb-bbbb-4bbb-8bbb-bbbbbbbbbbbb'
const ANSWER_ID = 'eeeeeeee-eeee-4eee-8eee-eeeeeeeeeeee'
const SENT_ID = 'ffffffff-ffff-4fff-8fff-ffffffffffff'

const MESSAGE = {
  id: MESSAGE_ID,
  sender: 'Customer',
  body: 'Не могу отменить запись',
  createdAt: '2026-12-10T10:05:00Z',
}

const ANSWER = {
  id: ANSWER_ID,
  sender: 'Operator',
  body: 'Проверяю вашу запись',
  createdAt: '2026-12-10T10:06:00Z',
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

const ANSWERED = {
  ...ACTIVE,
  status: 'AwaitingCustomer',
  hasUnread: true,
  lastMessageAt: ANSWER.createdAt,
  messages: [MESSAGE, ANSWER],
}

const CLOSED = {
  ...ACTIVE,
  status: 'Closed',
  hasUnread: false,
  closedAt: '2026-12-10T11:00:00Z',
  lastMessageAt: '2026-12-10T10:07:00Z',
  messages: [
    MESSAGE,
    {
      id: ANSWER_ID,
      sender: 'Operator',
      body: 'Обращение закрыто.',
      createdAt: '2026-12-10T10:07:00Z',
    },
  ],
}

const SUMMARY = {
  id: REQUEST_ID,
  topic: 'Booking',
  status: 'Closed',
  createdAt: '2026-12-10T10:00:00Z',
  lastMessageAt: '2026-12-10T10:07:00Z',
  closedAt: '2026-12-10T11:00:00Z',
  lastMessagePreview: 'Обращение закрыто.',
  lastMessageSender: 'Operator',
}

function activeResponse(request: unknown) {
  return HttpResponse.json({ request })
}

function historyResponse(
  items: readonly unknown[] = [],
  nextCursor: string | null = null
) {
  return HttpResponse.json({ items, nextCursor })
}

afterEach(() => {
  vi.useRealTimers()
})

describe('SupportChat: нет активного обращения', () => {
  it('показывает вводное объяснение, тему по умолчанию «Другое» и предупреждение', async () => {
    const userEvents = userEvent.setup()

    render(<SupportChat userId={USER_ID} />)

    expect(
      await screen.findByRole('radio', { name: 'Оплата' })
    ).toBeInTheDocument()

    expect(
      screen.getByRole('heading', { name: 'Чат с поддержкой', level: 2 })
    ).toBeInTheDocument()
    expect(
      screen.getByText('Опишите вопрос — ответ появится здесь.')
    ).toBeInTheDocument()
    expect(
      screen.getByText(
        'Поддержка никогда не просит пароль или код из письма. Не отправляйте их в чат.'
      )
    ).toBeInTheDocument()

    expect(screen.getByRole('radio', { name: 'Запись' })).not.toBeChecked()
    expect(screen.getByRole('radio', { name: 'Оплата' })).not.toBeChecked()
    expect(screen.getByRole('radio', { name: 'Аккаунт' })).not.toBeChecked()
    expect(screen.getByRole('radio', { name: 'Другое' })).toBeChecked()

    const textarea = screen.getByRole('textbox', { name: 'Ваше сообщение' })
    expect(textarea).toHaveAttribute('maxlength', '2000')
    expect(screen.getByRole('button', { name: 'Отправить' })).toBeDisabled()

    expect(
      screen.getByRole('heading', { name: 'История обращений', level: 2 })
    ).toBeInTheDocument()

    await userEvents.click(
      screen.getByRole('button', { name: 'История обращений' })
    )

    expect(
      await screen.findByText('Закрытых обращений пока нет.')
    ).toBeVisible()
  })

  it('создаёт обращение с выбранной темой, показывает первое сообщение и возвращает фокус', async () => {
    const userEvents = userEvent.setup()
    const bodies: { topic: string; message: string; clientMessageId: string }[] =
      []

    server.use(
      http.post('/api/v1/support/requests', async ({ request }) => {
        const body = (await request.json()) as {
          topic: string
          message: string
          clientMessageId: string
        }

        bodies.push(body)

        return HttpResponse.json(
          {
            ...ACTIVE,
            topic: body.topic,
            messages: [
              {
                id: SENT_ID,
                sender: 'Customer',
                body: body.message,
                createdAt: '2026-12-10T10:10:00Z',
              },
            ],
            lastMessageAt: '2026-12-10T10:10:00Z',
          },
          { status: 201 }
        )
      })
    )

    render(<SupportChat userId={USER_ID} />)

    const textarea = await screen.findByRole('textbox', {
      name: 'Ваше сообщение',
    })

    await userEvents.click(screen.getByRole('radio', { name: 'Оплата' }))
    await userEvents.type(textarea, 'Вопрос об оплате')
    await userEvents.click(screen.getByRole('button', { name: 'Отправить' }))

    const log = await screen.findByRole('log', {
      name: 'Переписка с поддержкой',
    })

    expect(within(log).getByText('Вопрос об оплате')).toBeInTheDocument()
    expect(within(log).getByText('Вы')).toBeInTheDocument()
    expect(
      screen.getByText('Ожидает ответа поддержки')
    ).toBeInTheDocument()
    expect(screen.queryByRole('radio', { name: 'Оплата' })).not.toBeInTheDocument()
    expect(textarea).toHaveValue('')
    expect(textarea).toHaveFocus()
    expect(bodies).toHaveLength(1)
    expect(bodies[0].topic).toBe('Payment')
    expect(bodies[0].message).toBe('Вопрос об оплате')
    expect(bodies[0].clientMessageId).toMatch(/^[0-9a-f-]{36}$/i)
  })

  it('409 alreadyActive загружает активное обращение и сохраняет черновик', async () => {
    const userEvents = userEvent.setup()
    let activeCalls = 0

    server.use(
      http.get('/api/v1/support/active', () => {
        activeCalls += 1

        return activeResponse(activeCalls === 1 ? null : ACTIVE)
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

    render(<SupportChat userId={USER_ID} />)

    const textarea = await screen.findByRole('textbox', {
      name: 'Ваше сообщение',
    })

    await userEvents.type(textarea, 'Мой вопрос')
    await userEvents.click(screen.getByRole('button', { name: 'Отправить' }))

    expect(
      await screen.findByText(
        'У вас уже есть активное обращение. Открываем его.'
      )
    ).toBeInTheDocument()
    expect(
      await screen.findByRole('log', { name: 'Переписка с поддержкой' })
    ).toBeInTheDocument()
    expect(textarea).toHaveValue('Мой вопрос')
  })
})

describe('SupportChat: активное обращение', () => {
  it('показывает ленту с aria-live, подписи авторов и статус без выдуманного приветствия', async () => {
    let readCalls = 0

    server.use(
      http.get('/api/v1/support/active', () =>
        activeResponse({
          ...ANSWERED,
          hasUnread: false,
        })
      ),
      http.post('/api/v1/support/requests/:id/read', () => {
        readCalls += 1

        return new HttpResponse(null, { status: 204 })
      })
    )

    render(<SupportChat userId={USER_ID} />)

    const log = await screen.findByRole('log', {
      name: 'Переписка с поддержкой',
    })

    expect(log).toHaveAttribute('aria-live', 'polite')
    expect(within(log).getByText('Не могу отменить запись')).toBeInTheDocument()
    expect(within(log).getByText('Проверяю вашу запись')).toBeInTheDocument()
    expect(within(log).getByText('Вы')).toBeInTheDocument()
    expect(within(log).getByText('Поддержка')).toBeInTheDocument()
    expect(log.querySelectorAll('time')).toHaveLength(2)
    expect(screen.getByText('Ожидает ответа клиента')).toBeInTheDocument()
    expect(
      screen.getByRole('textbox', { name: 'Ваше сообщение' })
    ).toBeInTheDocument()
    expect(screen.queryByText(/печатает/)).not.toBeInTheDocument()
    expect(screen.queryByText(/Я поддержка Klipp/)).not.toBeInTheDocument()
    expect(readCalls).toBe(0)
  })

  it('отправляет сообщение по Enter, очищает поле и не добавляет автоответов', async () => {
    const userEvents = userEvent.setup()
    const bodies: { body: string; clientMessageId: string }[] = []

    server.use(
      http.get('/api/v1/support/active', () => activeResponse(ACTIVE)),
      http.post('/api/v1/support/requests/:id/messages', async ({ request }) => {
        const body = (await request.json()) as {
          body: string
          clientMessageId: string
        }

        bodies.push(body)

        return HttpResponse.json(
          {
            id: SENT_ID,
            sender: 'Customer',
            body: 'Новое сообщение',
            createdAt: '2026-12-10T10:10:00Z',
          },
          { status: 201 }
        )
      })
    )

    render(<SupportChat userId={USER_ID} />)

    const log = await screen.findByRole('log', {
      name: 'Переписка с поддержкой',
    })
    const textarea = screen.getByRole('textbox', { name: 'Ваше сообщение' })

    await userEvents.type(textarea, 'Новое сообщение')
    await userEvents.keyboard('{Enter}')

    await waitFor(() => {
      expect(within(log).getByText('Новое сообщение')).toBeInTheDocument()
    })

    expect(textarea).toHaveValue('')
    expect(textarea).toHaveFocus()
    expect(bodies).toHaveLength(1)
    expect(bodies[0].body).toBe('Новое сообщение')
    expect(screen.getByText('Ожидает ответа поддержки')).toBeInTheDocument()

    await new Promise((resolve) => setTimeout(resolve, 80))

    expect(bodies).toHaveLength(1)
    expect(within(log).getAllByRole('listitem')).toHaveLength(2)
    expect(screen.queryByText(/печатает/)).not.toBeInTheDocument()
    expect(screen.queryByText(/Я поддержка Klipp/)).not.toBeInTheDocument()
  })

  it('при ошибке сохраняет текст, показывает ошибку и повторяет с тем же clientMessageId', async () => {
    const userEvents = userEvent.setup()
    const bodies: { body: string; clientMessageId: string }[] = []
    let calls = 0

    server.use(
      http.get('/api/v1/support/active', () => activeResponse(ACTIVE)),
      http.post('/api/v1/support/requests/:id/messages', async ({ request }) => {
        calls += 1
        bodies.push(
          (await request.json()) as { body: string; clientMessageId: string }
        )

        return calls === 1
          ? HttpResponse.json(problemDetails(500), { status: 500 })
          : HttpResponse.json(
              {
                id: SENT_ID,
                sender: 'Customer',
                body: 'Новое сообщение',
                createdAt: '2026-12-10T10:10:00Z',
              },
              { status: 201 }
            )
      })
    )

    render(<SupportChat userId={USER_ID} />)

    await screen.findByRole('log', { name: 'Переписка с поддержкой' })

    const textarea = screen.getByRole('textbox', { name: 'Ваше сообщение' })

    await userEvents.type(textarea, 'Новое сообщение')
    await userEvents.click(screen.getByRole('button', { name: 'Отправить' }))

    const alert = await screen.findByRole('alert')

    expect(alert).toHaveTextContent('Не удалось отправить сообщение.')
    expect(textarea).toHaveValue('Новое сообщение')
    expect(textarea).toHaveAttribute('aria-invalid', 'true')

    await userEvents.click(screen.getByRole('button', { name: 'Повторить' }))

    await waitFor(() => {
      expect(textarea).toHaveValue('')
    })

    expect(bodies).toHaveLength(2)
    expect(bodies[0].clientMessageId).toBe(bodies[1].clientMessageId)
    expect(screen.queryByRole('alert')).not.toBeInTheDocument()
  })

  it('блокирует кнопку отправки на время запроса', async () => {
    const userEvents = userEvent.setup()
    let release: (() => void) | null = null

    server.use(
      http.get('/api/v1/support/active', () => activeResponse(ACTIVE)),
      http.post('/api/v1/support/requests/:id/messages', async () => {
        await new Promise<void>((resolve) => {
          release = resolve
        })

        return HttpResponse.json(
          {
            id: SENT_ID,
            sender: 'Customer',
            body: 'Новое сообщение',
            createdAt: '2026-12-10T10:10:00Z',
          },
          { status: 201 }
        )
      })
    )

    render(<SupportChat userId={USER_ID} />)

    await screen.findByRole('log', { name: 'Переписка с поддержкой' })

    const textarea = screen.getByRole('textbox', { name: 'Ваше сообщение' })

    await userEvents.type(textarea, 'Новое сообщение')
    await userEvents.click(screen.getByRole('button', { name: 'Отправить' }))

    await waitFor(() => {
      expect(screen.getByRole('button', { name: 'Отправить' })).toBeDisabled()
    })

    act(() => {
      release?.()
    })

    await waitFor(() => {
      expect(textarea).toHaveValue('')
    })
  })

  it('Shift+Enter добавляет перенос строки, IME-композиция не отправляет', async () => {
    const userEvents = userEvent.setup()
    let posts = 0

    server.use(
      http.get('/api/v1/support/active', () => activeResponse(ACTIVE)),
      http.post('/api/v1/support/requests/:id/messages', () => {
        posts += 1

        return HttpResponse.json(
          {
            id: SENT_ID,
            sender: 'Customer',
            body: 'Текст',
            createdAt: '2026-12-10T10:10:00Z',
          },
          { status: 201 }
        )
      })
    )

    render(<SupportChat userId={USER_ID} />)

    await screen.findByRole('log', { name: 'Переписка с поддержкой' })

    const textarea = screen.getByRole('textbox', { name: 'Ваше сообщение' })

    await userEvents.type(textarea, 'Привет')
    await userEvents.keyboard('{Shift>}{Enter}{/Shift}')

    expect(textarea).toHaveValue('Привет\n')
    expect(posts).toBe(0)

    fireEvent.keyDown(textarea, { key: 'Enter', isComposing: true })
    fireEvent.keyDown(textarea, { key: 'Enter', keyCode: 229 })

    expect(posts).toBe(0)
    expect(textarea).toHaveValue('Привет\n')
  })

  it('обновляет ленту, когда приходит новый ответ оператора', async () => {
    // Фейковый только интервал опроса: ждём именно тик 7 секунд, а не
    // перерисовку после visibilitychange (её подписка могла ещё не успеть).
    vi.useFakeTimers({ toFake: ['setInterval', 'clearInterval'] })
    let activeCalls = 0

    server.use(
      http.get('/api/v1/support/active', () => {
        activeCalls += 1

        return activeResponse(activeCalls === 1 ? ACTIVE : ANSWERED)
      }),
      http.post('/api/v1/support/requests/:id/read', () =>
        new HttpResponse(null, { status: 204 })
      )
    )

    render(<SupportChat userId={USER_ID} />)

    const log = await screen.findByRole('log', {
      name: 'Переписка с поддержкой',
    })

    expect(activeCalls).toBe(1)

    await act(async () => {
      await vi.advanceTimersByTimeAsync(SUPPORT_CHAT_POLL_INTERVAL_MS)
    })

    expect(
      await within(log).findByText('Проверяю вашу запись')
    ).toBeInTheDocument()
    expect(screen.getByText('Ожидает ответа клиента')).toBeInTheDocument()
    expect(activeCalls).toBeGreaterThan(1)
  })

  it('опрос не стирает черновик в поле ввода', async () => {
    vi.useFakeTimers({ toFake: ['setInterval', 'clearInterval'] })
    const userEvents = userEvent.setup()
    let activeCalls = 0

    server.use(
      http.get('/api/v1/support/active', () => {
        activeCalls += 1

        return activeResponse(
          activeCalls === 1 ? ACTIVE : { ...ANSWERED, hasUnread: false }
        )
      })
    )

    render(<SupportChat userId={USER_ID} />)

    const log = await screen.findByRole('log', {
      name: 'Переписка с поддержкой',
    })
    const textarea = screen.getByRole('textbox', { name: 'Ваше сообщение' })

    await userEvents.type(textarea, 'Черновик')

    await act(async () => {
      await vi.advanceTimersByTimeAsync(SUPPORT_CHAT_POLL_INTERVAL_MS)
    })

    expect(
      await within(log).findByText('Проверяю вашу запись')
    ).toBeInTheDocument()
    expect(textarea).toHaveValue('Черновик')
    expect(activeCalls).toBeGreaterThan(1)
  })

  it('закрытие оператором переводит экран в режим только для чтения', async () => {
    vi.useFakeTimers({ toFake: ['setInterval', 'clearInterval'] })
    const userEvents = userEvent.setup()
    let activeCalls = 0

    server.use(
      http.get('/api/v1/support/active', () => {
        activeCalls += 1

        return activeResponse(activeCalls === 1 ? ACTIVE : null)
      }),
      http.get('/api/v1/support/requests/:id', () => HttpResponse.json(CLOSED)),
      http.get('/api/v1/support/requests', () =>
        historyResponse([SUMMARY])
      )
    )

    render(<SupportChat userId={USER_ID} />)

    await screen.findByRole('log', { name: 'Переписка с поддержкой' })

    await act(async () => {
      await vi.advanceTimersByTimeAsync(SUPPORT_CHAT_POLL_INTERVAL_MS)
    })

    const startNew = await screen.findByRole('button', {
      name: 'Начать новое обращение',
    })

    expect(activeCalls).toBeGreaterThan(1)
    expect(screen.getAllByText('Закрыто').length).toBeGreaterThan(0)
    expect(
      screen.queryByRole('textbox', { name: 'Ваше сообщение' })
    ).not.toBeInTheDocument()
    expect(
      screen.queryByRole('button', { name: 'Отправить' })
    ).not.toBeInTheDocument()
    expect(
      within(
        screen.getByRole('log', { name: 'Переписка с поддержкой' })
      ).getByText('Обращение закрыто.')
    ).toBeInTheDocument()

    await userEvents.click(startNew)

    expect(
      await screen.findByRole('radio', { name: 'Оплата' })
    ).toBeInTheDocument()
    expect(
      screen.getByRole('textbox', { name: 'Ваше сообщение' })
    ).toBeInTheDocument()
  })

  it('показывает ошибку загрузки активного обращения и повторяет запрос', async () => {
    const userEvents = userEvent.setup()
    let fail = true

    server.use(
      http.get('/api/v1/support/active', () =>
        fail
          ? HttpResponse.json(problemDetails(500), { status: 500 })
          : activeResponse(ACTIVE)
      )
    )

    render(<SupportChat userId={USER_ID} />)

    expect(
      await screen.findByRole('alert')
    ).toHaveTextContent('Не удалось загрузить обращения.')

    fail = false

    await userEvents.click(screen.getByRole('button', { name: 'Повторить' }))

    expect(
      await screen.findByRole('log', { name: 'Переписка с поддержкой' })
    ).toBeInTheDocument()
  })
})

describe('SupportChat: история закрытых обращений', () => {
  it('выбор строки истории открывает ленту только для чтения и возвращает к активной', async () => {
    const userEvents = userEvent.setup()

    server.use(
      http.get('/api/v1/support/active', () => activeResponse(ACTIVE)),
      http.get('/api/v1/support/requests', () =>
        historyResponse([SUMMARY])
      ),
      http.get('/api/v1/support/requests/:id', () => HttpResponse.json(CLOSED))
    )

    render(<SupportChat userId={USER_ID} />)

    await screen.findByRole('log', { name: 'Переписка с поддержкой' })

    await userEvents.click(
      screen.getByRole('button', { name: 'История обращений' })
    )

    const row = await screen.findByRole('button', {
      name: /Обращение закрыто/,
    })

    expect(within(row).getByText('Запись')).toBeInTheDocument()
    expect(within(row).getByText('Закрыто')).toBeInTheDocument()

    await userEvents.click(row)

    const back = await screen.findByRole('button', {
      name: 'Вернуться к текущему обращению',
    })

    const log = screen.getByRole('log', { name: 'Переписка с поддержкой' })

    expect(within(log).getByText('Обращение закрыто.')).toBeInTheDocument()
    expect(
      screen.queryByRole('textbox', { name: 'Ваше сообщение' })
    ).not.toBeInTheDocument()
    expect(
      screen.getAllByText('Закрыто', { selector: '[data-slot="badge"]' }).length
    ).toBeGreaterThan(0)

    await userEvents.click(back)

    expect(
      await screen.findByRole('textbox', { name: 'Ваше сообщение' })
    ).toBeInTheDocument()
    expect(
      screen.queryByRole('button', { name: 'Вернуться к текущему обращению' })
    ).not.toBeInTheDocument()
  })

  it('догружает страницу истории по курсору и повторяет после ошибки', async () => {
    const userEvents = userEvent.setup()
    const second = {
      ...SUMMARY,
      id: 'dddddddd-dddd-4ddd-8ddd-dddddddddddd',
      lastMessagePreview: 'Второе обращение',
    }
    let failNext = true

    server.use(
      http.get('/api/v1/support/requests', ({ request }) => {
        const cursor = new URL(request.url).searchParams.get('cursor')

        if (cursor === null) {
          return historyResponse([SUMMARY], 'cursor-2')
        }

        return failNext
          ? HttpResponse.json(problemDetails(500), { status: 500 })
          : historyResponse([second])
      })
    )

    render(<SupportChat userId={USER_ID} />)

    await userEvents.click(
      screen.getByRole('button', { name: 'История обращений' })
    )

    await screen.findByRole('button', { name: /Показать ещё/ })
    await userEvents.click(
      screen.getByRole('button', { name: /Показать ещё/ })
    )

    expect(
      await screen.findByRole('alert')
    ).toHaveTextContent('Не удалось загрузить историю обращений.')

    failNext = false

    await userEvents.click(screen.getByRole('button', { name: 'Повторить' }))

    expect(
      await screen.findByRole('button', { name: /Второе обращение/ })
    ).toBeInTheDocument()
  })

  it('404 выбранного обращения показывает «Обращение не найдено» и возвращает', async () => {
    const userEvents = userEvent.setup()

    server.use(
      http.get('/api/v1/support/requests', () =>
        historyResponse([SUMMARY])
      ),
      http.get('/api/v1/support/requests/:id', () =>
        HttpResponse.json(
          problemDetails(404, { errorCodes: ['support.request.notFound'] }),
          { status: 404 }
        )
      )
    )

    render(<SupportChat userId={USER_ID} />)

    await userEvents.click(
      screen.getByRole('button', { name: 'История обращений' })
    )

    const row = await screen.findByRole('button', {
      name: /Обращение закрыто/,
    })

    await userEvents.click(row)

    expect(
      await screen.findByText('Обращение не найдено.')
    ).toBeInTheDocument()
    expect(
      screen.queryByRole('button', { name: 'Повторить' })
    ).not.toBeInTheDocument()

    await userEvents.click(
      screen.getByRole('button', { name: 'Вернуться к переписке' })
    )

    expect(
      await screen.findByRole('radio', { name: 'Оплата' })
    ).toBeInTheDocument()
  })
})

describe('SupportChat: сворачиваемая история обращений', () => {
  it('по умолчанию свёрнута, разворачивается по клику и сворачивается обратно', async () => {
    const userEvents = userEvent.setup()

    render(<SupportChat userId={USER_ID} />)

    const toggle = await screen.findByRole('button', {
      name: 'История обращений',
    })
    const panelId = toggle.getAttribute('aria-controls')
    const panel = panelId === null ? null : document.getElementById(panelId)
    const heading = screen.getByRole('heading', {
      name: 'История обращений',
      level: 2,
    })

    expect(
      within(heading).getByRole('button', { name: 'История обращений' })
    ).toBe(toggle)
    expect(toggle).toHaveAttribute('aria-expanded', 'false')
    expect(panel).not.toBeNull()
    expect(panel).toHaveAttribute('hidden')
    expect(
      screen.getByRole('region', { name: 'История обращений' })
    ).toBeInTheDocument()
    expect(
      await screen.findByText('Закрытых обращений пока нет.')
    ).not.toBeVisible()

    await userEvents.click(toggle)

    expect(toggle).toHaveAttribute('aria-expanded', 'true')
    expect(panel).not.toHaveAttribute('hidden')
    expect(screen.getByText('Закрытых обращений пока нет.')).toBeVisible()

    await userEvents.click(toggle)

    expect(toggle).toHaveAttribute('aria-expanded', 'false')
    expect(panel).toHaveAttribute('hidden')
    expect(
      screen.getByText('Закрытых обращений пока нет.')
    ).not.toBeVisible()
  })

  it('активируется клавиатурой как нативная кнопка', async () => {
    const userEvents = userEvent.setup()

    server.use(
      http.get('/api/v1/support/active', () => activeResponse(ACTIVE)),
      http.get('/api/v1/support/requests', () =>
        historyResponse([SUMMARY])
      )
    )

    render(<SupportChat userId={USER_ID} />)

    const toggle = await screen.findByRole('button', {
      name: 'История обращений',
    })

    toggle.focus()
    expect(toggle).toHaveFocus()

    await userEvents.keyboard('{Enter}')

    expect(toggle).toHaveAttribute('aria-expanded', 'true')
    expect(
      await screen.findByRole('button', { name: /Обращение закрыто/ })
    ).toBeVisible()

    await userEvents.keyboard(' ')

    expect(toggle).toHaveAttribute('aria-expanded', 'false')
    expect(
      screen.queryByRole('button', { name: /Обращение закрыто/ })
    ).not.toBeInTheDocument()
  })

  it('показывает счётчик с «+» как aria-hidden и не меняет имена заголовка и региона', async () => {
    server.use(
      http.get('/api/v1/support/requests', () =>
        historyResponse([SUMMARY], 'cursor-2')
      )
    )

    render(<SupportChat userId={USER_ID} />)

    const toggle = await screen.findByRole('button', {
      name: 'История обращений',
    })
    const count = await screen.findByText('1+')

    expect(count).toHaveAttribute('data-slot', 'badge')
    expect(count).toHaveAttribute('aria-hidden', 'true')
    expect(toggle).toHaveAccessibleName('История обращений')
    expect(
      screen.getByRole('heading', { name: 'История обращений', level: 2 })
    ).toBeInTheDocument()
    expect(
      screen.getByRole('region', { name: 'История обращений' })
    ).toBeInTheDocument()
  })
})
