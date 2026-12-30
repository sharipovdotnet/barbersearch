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
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'

import { SupportScreen } from '@/components/admin/support-screen'
import { ADMIN_SUPPORT_POLL_INTERVAL_MS } from '@/hooks/use-admin-support-request'
import type {
  AdminSupportRequestDetail,
  AdminSupportRequestSummary,
  AdminSupportMessage,
} from '@/lib/admin-support'
import { parseAdminPath } from '@/lib/admin-path'
import { formatShortDateTime } from '@/lib/format'
import { useLocation } from '@/lib/router'
import { problemDetails, unauthorized } from '@/test/msw/handlers'
import { server } from '@/test/msw/server'

/**
 * Экран `/admin/support`: очередь, фильтр в адресе, карточка, ответ и
 * закрытие/переоткрытие.
 *
 * Сеть — только MSW на границе HTTP. Мутируемое «серверное» состояние отвечает
 * как настоящий сервер: ответ меняет статус и превью, прочтение снимает
 * непрочитанное, закрытие/переоткрытие меняет статус. Русская копия сравнивается
 * целиком: она может меняться.
 */

const LIST_URL = '/api/v1/admin/support/requests'
const REQUEST_ID = '9eb00000-0000-4000-8000-000000000001'
const OTHER_ID = '9eb00000-0000-4000-8000-000000000002'

const CUSTOMER = {
  id: '9eb00000-0000-4000-8000-000000000010',
  email: 'client@barbersearch.test',
  fullName: 'Иван Петров',
  role: 'Customer',
  isActive: true,
  isEmailVerified: true,
  createdAt: '2026-01-10T10:00:00Z',
} as const

const ADMIN_AUTHOR = {
  id: '9eb00000-0000-4000-8000-000000000011',
  email: 'admin@barbersearch.test',
  fullName: 'Администратор Пётр',
  role: 'Admin',
} as const

const BOOKING = {
  id: '9eb00000-0000-4000-8000-000000000012',
  startAt: '2026-12-11T15:00:00Z',
  status: 'Confirmed',
  serviceName: 'Стрижка',
  barberName: 'Артём Соколов',
  salonName: 'Klipp Центр',
  salonTimeZoneId: 'Europe/Moscow',
} as const

const CUSTOMER_MESSAGE = {
  id: '9eb00000-0000-4000-8000-000000000020',
  sender: 'Customer',
  body: 'Не могу отменить запись',
  createdAt: '2026-12-10T10:00:00Z',
  author: {
    id: CUSTOMER.id,
    email: CUSTOMER.email,
    fullName: CUSTOMER.fullName,
    role: 'Customer',
  },
} as const

const AWAITING_SUMMARY: AdminSupportRequestSummary = {
  id: REQUEST_ID,
  topic: 'Booking',
  status: 'AwaitingSupport',
  createdAt: '2026-12-10T10:00:00Z',
  lastMessageAt: '2026-12-10T10:00:00Z',
  hasUnread: true,
  lastMessagePreview: 'Не могу отменить запись',
  lastMessageSender: 'Customer',
  customer: {
    id: CUSTOMER.id,
    email: CUSTOMER.email,
    fullName: CUSTOMER.fullName,
    role: 'Customer',
  },
}

const WAITING_SUMMARY: AdminSupportRequestSummary = {
  ...AWAITING_SUMMARY,
  id: OTHER_ID,
  status: 'AwaitingCustomer',
  hasUnread: false,
  lastMessageAt: '2026-12-09T10:00:00Z',
  lastMessagePreview: 'Проверяю ваш вопрос',
  lastMessageSender: 'Operator',
  customer: {
    id: '9eb00000-0000-4000-8000-000000000099',
    email: 'other@barbersearch.test',
    fullName: 'Пётр Сидоров',
    role: 'Customer',
  },
}

const DETAIL: AdminSupportRequestDetail = {
  id: REQUEST_ID,
  topic: 'Booking',
  status: 'AwaitingSupport',
  hasUnread: true,
  createdAt: '2026-12-10T10:00:00Z',
  lastMessageAt: '2026-12-10T10:00:00Z',
  closedAt: null,
  customer: CUSTOMER,
  recentBookings: [BOOKING],
  messages: [CUSTOMER_MESSAGE],
}

const WAITING_DETAIL: AdminSupportRequestDetail = {
  ...DETAIL,
  id: OTHER_ID,
  status: 'AwaitingCustomer',
  hasUnread: false,
  lastMessageAt: '2026-12-09T10:00:00Z',
  customer: {
    id: '9eb00000-0000-4000-8000-000000000099',
    email: 'other@barbersearch.test',
    fullName: 'Пётр Сидоров',
    role: 'Customer',
    isActive: true,
    isEmailVerified: true,
    createdAt: '2026-02-10T10:00:00Z',
  },
  recentBookings: [],
  messages: [
    {
      id: '9eb00000-0000-4000-8000-000000000021',
      sender: 'Operator',
      body: 'Проверяю ваш вопрос',
      createdAt: '2026-12-09T10:00:00Z',
      author: ADMIN_AUTHOR,
    },
  ],
}

const BARBER_CUSTOMER: AdminSupportRequestDetail['customer'] = {
  ...CUSTOMER,
  email: 'barber@barbersearch.test',
  role: 'Barber',
}

const BARBER_SUMMARY: AdminSupportRequestSummary = {
  ...AWAITING_SUMMARY,
  customer: {
    id: BARBER_CUSTOMER.id,
    email: BARBER_CUSTOMER.email,
    fullName: BARBER_CUSTOMER.fullName,
    role: BARBER_CUSTOMER.role,
  },
}

const BARBER_MESSAGE: AdminSupportMessage = {
  ...CUSTOMER_MESSAGE,
  author: {
    ...CUSTOMER_MESSAGE.author,
    email: BARBER_CUSTOMER.email,
    role: 'Barber',
  },
}

const BARBER_DETAIL: AdminSupportRequestDetail = {
  ...DETAIL,
  customer: BARBER_CUSTOMER,
  messages: [BARBER_MESSAGE],
}

type SentMessage = {
  requestId: string
  body: string
  clientMessageId: string
  csrf: string | null
}

type MockState = {
  rows: AdminSupportRequestSummary[]
  details: Map<string, AdminSupportRequestDetail>
  listRequests: URLSearchParams[]
  detailRequests: string[]
  readCalls: string[]
  closeCalls: string[]
  reopenCalls: string[]
  sent: SentMessage[]
}

/** Синхронизирует строку очереди с карточкой после мутации. */
function syncRow(
  state: MockState,
  detail: AdminSupportRequestDetail
): void {
  const lastMessage = detail.messages.at(-1)

  state.rows = state.rows.map((row) =>
    row.id === detail.id
      ? {
          ...row,
          status: detail.status,
          hasUnread: detail.hasUnread,
          lastMessageAt: detail.lastMessageAt,
          lastMessagePreview:
            lastMessage?.body.slice(0, 200) ?? row.lastMessagePreview,
          lastMessageSender:
            lastMessage?.sender ?? row.lastMessageSender,
        }
      : row
  )
}

/**
 * Мутируемое «серверное» состояние очереди, карточки и действий.
 *
 * `detail` по умолчанию — `DETAIL`, `rows` — `[AWAITING_SUMMARY]`.
 */
function mockSupport(options: {
  rows?: AdminSupportRequestSummary[]
  detail?: AdminSupportRequestDetail | null
  waitingDetail?: AdminSupportRequestDetail
} = {}): MockState {
  const state: MockState = {
    rows: (options.rows ?? [AWAITING_SUMMARY]).map((row) => ({ ...row })),
    details: new Map(),
    listRequests: [],
    detailRequests: [],
    readCalls: [],
    closeCalls: [],
    reopenCalls: [],
    sent: [],
  }

  if (options.detail !== null) {
    const detail = options.detail ?? DETAIL

    state.details.set(detail.id, detail)
  }

  if (options.waitingDetail !== undefined) {
    state.details.set(WAITING_DETAIL.id, options.waitingDetail)
  } else if (
    options.rows?.some((row) => row.id === OTHER_ID) &&
    !state.details.has(OTHER_ID)
  ) {
    state.details.set(OTHER_ID, WAITING_DETAIL)
  }

  server.use(
    http.get(LIST_URL, ({ request }) => {
      const params = new URL(request.url).searchParams
      state.listRequests.push(params)

      const status = params.get('status') ?? 'awaiting'
      const items = state.rows.filter((row) => {
        if (status === 'all') {
          return true
        }

        if (status === 'awaiting') {
          return row.status === 'AwaitingSupport'
        }

        if (status === 'waiting') {
          return row.status === 'AwaitingCustomer'
        }

        return row.status === 'Closed'
      })

      return HttpResponse.json({ items, nextCursor: null })
    }),

    http.get(`${LIST_URL}/:id`, ({ params }) => {
      const id = String(params.id)
      state.detailRequests.push(id)

      const detail = state.details.get(id)

      return detail
        ? HttpResponse.json(detail)
        : HttpResponse.json(
            problemDetails(404, { errorCodes: ['support.request.notFound'] }),
            { status: 404 }
          )
    }),

    http.post(`${LIST_URL}/:id/read`, ({ params }) => {
      const id = String(params.id)
      state.readCalls.push(id)

      const detail = state.details.get(id)

      if (detail !== undefined) {
        const next = { ...detail, hasUnread: false }

        state.details.set(id, next)
        syncRow(state, next)
      }

      return new HttpResponse(null, { status: 204 })
    }),

    http.post(`${LIST_URL}/:id/messages`, async ({ request, params }) => {
      const id = String(params.id)
      const body = (await request.json()) as {
        body: string
        clientMessageId: string
      }

      state.sent.push({
        requestId: id,
        body: body.body,
        clientMessageId: body.clientMessageId,
        csrf: request.headers.get('X-CSRF-TOKEN'),
      })

      const detail = state.details.get(id)

      if (detail === undefined) {
        return HttpResponse.json(
          problemDetails(404, { errorCodes: ['support.request.notFound'] }),
          { status: 404 }
        )
      }

      const message: AdminSupportMessage = {
        id: `operator-${state.sent.length}`,
        sender: 'Operator',
        body: body.body,
        createdAt: '2026-12-10T11:00:00Z',
        author: ADMIN_AUTHOR,
      }
      const next: AdminSupportRequestDetail = {
        ...detail,
        status: 'AwaitingCustomer',
        lastMessageAt: message.createdAt,
        messages: [...detail.messages, message],
      }

      state.details.set(id, next)
      syncRow(state, next)

      return HttpResponse.json(message, { status: 201 })
    }),

    http.post(`${LIST_URL}/:id/close`, ({ params }) => {
      const id = String(params.id)
      state.closeCalls.push(id)

      const detail = state.details.get(id)

      if (detail === undefined) {
        return HttpResponse.json(
          problemDetails(404, { errorCodes: ['support.request.notFound'] }),
          { status: 404 }
        )
      }

      const next: AdminSupportRequestDetail = {
        ...detail,
        status: 'Closed',
        closedAt: '2026-12-10T12:00:00Z',
      }

      state.details.set(id, next)
      syncRow(state, next)

      return HttpResponse.json(next)
    }),

    http.post(`${LIST_URL}/:id/reopen`, ({ params }) => {
      const id = String(params.id)
      state.reopenCalls.push(id)

      const detail = state.details.get(id)

      if (detail === undefined) {
        return HttpResponse.json(
          problemDetails(404, { errorCodes: ['support.request.notFound'] }),
          { status: 404 }
        )
      }

      const next: AdminSupportRequestDetail = {
        ...detail,
        status: 'AwaitingSupport',
        closedAt: null,
      }

      state.details.set(id, next)
      syncRow(state, next)

      return HttpResponse.json(next)
    })
  )

  return state
}

/** Повторяет разбор адреса из `AdminPage`: экран получает фильтр и id из URL. */
function AdminSupportRoute() {
  const location = useLocation()
  const index = location.indexOf('?')
  const pathname = index === -1 ? location : location.slice(0, index)
  const search = index === -1 ? '' : location.slice(index)
  const route = parseAdminPath(pathname, search)

  return route.kind === 'support' ? (
    <SupportScreen requestId={route.requestId} status={route.status} />
  ) : null
}

function stubWideScreen(): void {
  vi.stubGlobal('matchMedia', (query: string) => ({
    matches: true,
    media: query,
    onchange: null,
    addListener: () => {},
    removeListener: () => {},
    addEventListener: () => {},
    removeEventListener: () => {},
    dispatchEvent: () => false,
  }))
}

function openAt(address: string) {
  window.history.replaceState(null, '', address)
}

function renderScreen() {
  return render(<AdminSupportRoute />)
}

describe('SupportScreen', () => {
  beforeEach(() => {
    vi.unstubAllGlobals()
  })

  afterEach(() => {
    vi.useRealTimers()
    vi.unstubAllGlobals()
    Reflect.deleteProperty(document, 'visibilityState')
  })

  it('показывает очередь, фильтры и открывает карточку в диалоге по клику', async () => {
    const user = userEvent.setup()
    const state = mockSupport()

    openAt('/admin/support')
    renderScreen()

    expect(
      await screen.findByRole('heading', { name: 'Обращения', level: 1 })
    ).toBeInTheDocument()
    expect(
      screen.getByRole('button', { name: 'Ждут ответа' })
    ).toHaveAttribute('aria-pressed', 'true')
    expect(
      screen.getByRole('button', { name: 'Ждёт клиента' })
    ).toHaveAttribute('aria-pressed', 'false')

    const row = await screen.findByRole('link', { name: /Иван Петров/ })

    expect(row).toHaveAttribute('href', `/admin/support/${REQUEST_ID}`)
    expect(row).toHaveTextContent('client@barbersearch.test')
    expect(row).toHaveTextContent('Запись')
    expect(row).toHaveTextContent('Не могу отменить запись')
    expect(row).toHaveTextContent('Ожидает ответа поддержки')
    expect(row).toHaveTextContent('Есть непрочитанные сообщения.')
    expect(screen.getByText('Сначала старые')).toBeInTheDocument()
    expect(state.listRequests[0].get('status')).toBe('awaiting')
    expect(state.listRequests[0].has('cursor')).toBe(false)

    await user.click(row)

    const dialog = await screen.findByRole('dialog', { name: 'Иван Петров' })
    const detail = within(dialog).getByRole('region', {
      name: 'Иван Петров',
    })

    expect(
      within(detail).getByRole('heading', { name: 'Иван Петров', level: 2 })
    ).toBeInTheDocument()
    expect(window.location.pathname).toBe(`/admin/support/${REQUEST_ID}`)
    expect(window.location.search).toBe('')
    expect(state.detailRequests).toContain(REQUEST_ID)

    // Список занимает всю ширину и остаётся на странице под модальным
    // диалогом. Base UI прячет фон от скринридера (`aria-hidden`), поэтому
    // проверяем присутствие в DOM через `hidden: true`, а не видимость в дереве.
    expect(
      screen.getByRole('heading', { name: 'Обращения', level: 1, hidden: true })
    ).toBeInTheDocument()
    expect(
      screen.getByRole('list', { name: 'Список обращений', hidden: true })
    ).toBeInTheDocument()
    expect(
      screen.getByRole('link', { name: /Иван Петров/, hidden: true })
    ).toHaveAttribute('href', `/admin/support/${REQUEST_ID}`)

    // Карточка: лента, автор клиента и оператора, контекст, бронь.
    expect(
      within(detail).getByRole('log', { name: 'Переписка с поддержкой' })
    ).toBeInTheDocument()
    expect(
      within(detail).getByText('Не могу отменить запись')
    ).toBeInTheDocument()
    expect(
      within(detail).getByText('Клиент: Иван Петров')
    ).toBeInTheDocument()
    expect(within(detail).getByText('ФИО')).toBeInTheDocument()
    expect(within(detail).getByText('Регистрация')).toBeInTheDocument()
    expect(within(detail).getByText('Email подтверждён')).toBeInTheDocument()
    expect(within(detail).getByText('Последние брони')).toBeInTheDocument()
    expect(within(detail).getByText('Стрижка')).toBeInTheDocument()
    expect(
      within(detail).getByText('Артём Соколов · Klipp Центр')
    ).toBeInTheDocument()
    expect(
      within(detail).getByText(
        formatShortDateTime(BOOKING.startAt, BOOKING.salonTimeZoneId)
      )
    ).toBeInTheDocument()
    expect(within(detail).getByText('Подтверждена')).toBeInTheDocument()
    expect(
      within(detail).getByRole('link', { name: 'Открыть бронь' })
    ).toHaveAttribute('href', `/admin/bookings/${BOOKING.id}`)
    // Переходы в пользователя и общий список броней из контекста убраны.
    expect(
      within(detail).queryByRole('link', { name: 'Открыть пользователя' })
    ).not.toBeInTheDocument()
    expect(
      within(detail).queryByRole('link', { name: 'Открыть брони' })
    ).not.toBeInTheDocument()
    expect(
      screen.queryByRole('link', { name: 'Открыть пользователя' })
    ).not.toBeInTheDocument()
    expect(
      screen.queryByRole('link', { name: 'Открыть брони' })
    ).not.toBeInTheDocument()

    // Открытие карточки с hasUnread отправило read; опрос и refresh не повторяют.
    await waitFor(() => {
      expect(state.readCalls).toStrictEqual([REQUEST_ID])
    })
  })

  it('показывает имя оператора у его сообщения и «Оператор» у удалённого автора', async () => {
    mockSupport({
      rows: [WAITING_SUMMARY],
      detail: {
        ...WAITING_DETAIL,
        messages: [
          ...WAITING_DETAIL.messages,
          {
            id: '9eb00000-0000-4000-8000-000000000022',
            sender: 'Operator',
            body: 'Администратор удалён, но сообщение осталось',
            createdAt: '2026-12-09T11:00:00Z',
            author: null,
          },
        ],
      },
    })

    openAt(`/admin/support/${OTHER_ID}`)
    renderScreen()

    const dialog = await screen.findByRole('dialog', {
      name: 'Пётр Сидоров',
    })

    expect(
      await within(dialog).findByRole('heading', {
        name: 'Пётр Сидоров',
        level: 2,
      })
    ).toBeInTheDocument()
    expect(
      within(dialog).getByText('Оператор: Администратор Пётр')
    ).toBeInTheDocument()
    expect(within(dialog).getByText('Оператор')).toBeInTheDocument()
  })

  it('не отправляет read, если обращение уже прочитано', async () => {
    const state = mockSupport({ detail: { ...DETAIL, hasUnread: false } })

    openAt(`/admin/support/${REQUEST_ID}`)
    renderScreen()

    const dialog = await screen.findByRole('dialog', { name: 'Иван Петров' })

    expect(
      await within(dialog).findByRole('heading', {
        name: 'Иван Петров',
        level: 2,
      })
    ).toBeInTheDocument()
    expect(state.readCalls).toStrictEqual([])
  })

  it('фильтры меняют ?status= и выборку, пустые состояния различаются', async () => {
    const user = userEvent.setup()
    mockSupport({ rows: [AWAITING_SUMMARY, WAITING_SUMMARY] })

    openAt('/admin/support')
    const { unmount } = renderScreen()

    expect(
      await screen.findByRole('link', { name: /Иван Петров/ })
    ).toBeInTheDocument()

    await user.click(screen.getByRole('button', { name: 'Ждёт клиента' }))

    expect(window.location.search).toBe('?status=waiting')
    expect(
      await screen.findByRole('link', { name: /Пётр Сидоров/ })
    ).toBeInTheDocument()
    expect(screen.getByText('Сначала новые')).toBeInTheDocument()
    unmount()

    const empty = mockSupport({ rows: [] })

    for (const [address, title] of [
      ['/admin/support', 'Нет обращений, ждущих ответа'],
      ['/admin/support?status=waiting', 'Нет обращений, ждущих клиента'],
      ['/admin/support?status=closed', 'Закрытых обращений нет'],
      ['/admin/support?status=all', 'Обращений нет'],
    ] as const) {
      openAt(address)
      const view = renderScreen()

      expect(await screen.findByText(title)).toBeInTheDocument()
      view.unmount()
    }

    expect(empty.listRequests.every((params) => params.has('status'))).toBe(true)
  })

  it('шаблоны вставляют текст в поле, но не отправляют сообщение', async () => {
    const user = userEvent.setup()
    const state = mockSupport({ detail: { ...DETAIL, hasUnread: false } })

    openAt(`/admin/support/${REQUEST_ID}`)
    renderScreen()

    const dialog = await screen.findByRole('dialog', { name: 'Иван Петров' })
    const textarea = await within(dialog).findByLabelText('Ваш ответ')

    await user.click(
      within(dialog).getByRole('button', { name: 'Приветствие' })
    )

    expect(textarea).toHaveValue(
      'Здравствуйте! Уточните, пожалуйста, детали вопроса — проверим и вернёмся с ответом.'
    )
    await waitFor(() => {
      expect(textarea).toHaveFocus()
    })
    expect(state.sent).toStrictEqual([])

    await user.click(within(dialog).getByRole('button', { name: 'Проверяю' }))

    expect(textarea).toHaveValue(
      'Здравствуйте! Уточните, пожалуйста, детали вопроса — проверим и вернёмся с ответом.\nПроверяю информацию по вашему вопросу. Вернусь с ответом в этом чате.'
    )
    expect(state.sent).toStrictEqual([])
  })

  it('Enter отправляет, Shift+Enter переносит строку, поле очищается и получает фокус', async () => {
    const user = userEvent.setup()
    const state = mockSupport({ detail: { ...DETAIL, hasUnread: false } })

    openAt(`/admin/support/${REQUEST_ID}`)
    renderScreen()

    const dialog = await screen.findByRole('dialog', { name: 'Иван Петров' })
    const textarea = await within(dialog).findByLabelText('Ваш ответ')

    await user.click(textarea)
    await user.keyboard('Первая{Shift>}{Enter}{/Shift}Вторая')

    expect(textarea).toHaveValue('Первая\nВторая')
    expect(state.sent).toStrictEqual([])

    await user.keyboard('{Enter}')

    await waitFor(() => {
      expect(state.sent).toHaveLength(1)
    })
    expect(state.sent[0].requestId).toBe(REQUEST_ID)
    expect(state.sent[0].body).toBe('Первая\nВторая')
    expect(state.sent[0].clientMessageId).toMatch(/\S/)
    expect(state.sent[0].csrf).toBe('csrf-token')
    expect(textarea).toHaveValue('')
    expect(await within(dialog).findByRole('status')).toHaveTextContent(
      'Ответ отправлен.'
    )

    await waitFor(() => {
      expect(textarea).toHaveFocus()
    })
  })

  it('IME-композиция не отправляет сообщение по Enter', async () => {
    const state = mockSupport({ detail: { ...DETAIL, hasUnread: false } })

    openAt(`/admin/support/${REQUEST_ID}`)
    renderScreen()

    const dialog = await screen.findByRole('dialog', { name: 'Иван Петров' })
    const textarea = await within(dialog).findByLabelText('Ваш ответ')

    fireEvent.change(textarea, { target: { value: 'Текст в составе' } })
    fireEvent.keyDown(textarea, { key: 'Enter', isComposing: true })

    expect(state.sent).toStrictEqual([])
    expect(textarea).toHaveValue('Текст в составе')
  })

  it('ошибка отправки сохраняет текст и повторяет с тем же clientMessageId', async () => {
    const user = userEvent.setup()
    const state = mockSupport({ detail: { ...DETAIL, hasUnread: false } })
    const attempts: string[] = []

    server.use(
      http.post(`${LIST_URL}/:id/messages`, async ({ request }) => {
        const body = (await request.json()) as { clientMessageId: string }
        attempts.push(body.clientMessageId)

        return attempts.length === 1
          ? HttpResponse.json(problemDetails(429), { status: 429 })
          : HttpResponse.json(
              {
                id: 'operator-retry',
                sender: 'Operator',
                body: 'Ответ',
                createdAt: '2026-12-10T11:00:00Z',
                author: ADMIN_AUTHOR,
              },
              { status: 201 }
            )
      })
    )

    openAt(`/admin/support/${REQUEST_ID}`)
    renderScreen()

    const dialog = await screen.findByRole('dialog', { name: 'Иван Петров' })
    const textarea = await within(dialog).findByLabelText('Ваш ответ')

    await user.type(textarea, 'Ответ')
    await user.click(within(dialog).getByRole('button', { name: 'Отправить' }))

    expect(await within(dialog).findByRole('alert')).toHaveTextContent(
      'Слишком много запросов. Подождите минуту и повторите.'
    )
    expect(textarea).toHaveValue('Ответ')
    expect(state.sent).toStrictEqual([])

    await user.click(within(dialog).getByRole('button', { name: 'Отправить' }))

    await waitFor(() => {
      expect(attempts).toHaveLength(2)
    })
    expect(attempts[0]).not.toBe('')
    expect(attempts[1]).toBe(attempts[0])
    expect(within(dialog).queryByRole('alert')).not.toBeInTheDocument()
    expect(textarea).toHaveValue('')
  })

  it('закрытие: форма недоступна с подсказкой, «Переоткрыть» возвращает ввод', async () => {
    const user = userEvent.setup()
    const state = mockSupport({ detail: { ...DETAIL, hasUnread: false } })

    openAt(`/admin/support/${REQUEST_ID}`)
    renderScreen()

    const dialog = await screen.findByRole('dialog', { name: 'Иван Петров' })
    const heading = await within(dialog).findByRole('heading', {
      name: 'Иван Петров',
      level: 2,
    })
    const textarea = within(dialog).getByLabelText('Ваш ответ')

    expect(textarea).toBeEnabled()
    await user.type(textarea, 'Черновик')
    await user.click(
      within(dialog).getByRole('button', { name: 'Закрыть обращение' })
    )

    expect(await within(dialog).findByRole('status')).toHaveTextContent(
      'Обращение закрыто.'
    )
    expect(state.closeCalls).toStrictEqual([REQUEST_ID])

    await waitFor(() => {
      expect(within(dialog).getByLabelText('Ваш ответ')).toBeDisabled()
    })
    expect(
      within(dialog).getByText(
        'Обращение закрыто. Переоткройте, чтобы ответить.'
      )
    ).toBeInTheDocument()
    expect(
      within(dialog).getByText('Закрыто', { selector: 'span' })
    ).toBeInTheDocument()
    expect(
      within(dialog).getByRole('button', { name: 'Отправить' })
    ).toBeDisabled()
    await waitFor(() => {
      expect(heading).toHaveFocus()
    })

    await user.click(
      within(dialog).getByRole('button', { name: 'Переоткрыть' })
    )

    expect(await within(dialog).findByRole('status')).toHaveTextContent(
      'Обращение переоткрыто.'
    )
    expect(state.reopenCalls).toStrictEqual([REQUEST_ID])
    await waitFor(() => {
      expect(within(dialog).getByLabelText('Ваш ответ')).toBeEnabled()
    })
    // Черновик не потерян ни закрытием, ни переоткрытием.
    expect(within(dialog).getByLabelText('Ваш ответ')).toHaveValue('Черновик')
  })

  it('409 на закрытие: понятный текст, обновление карточки и фокус на заголовке', async () => {
    const user = userEvent.setup()
    const state = mockSupport({ detail: { ...DETAIL, hasUnread: false } })

    server.use(
      http.post(`${LIST_URL}/:id/close`, () =>
        HttpResponse.json(
          problemDetails(409, { errorCodes: ['support.request.invalidStatus'] }),
          { status: 409 }
        )
      )
    )

    openAt(`/admin/support/${REQUEST_ID}`)
    renderScreen()

    const dialog = await screen.findByRole('dialog', { name: 'Иван Петров' })
    await within(dialog).findByRole('heading', {
      name: 'Иван Петров',
      level: 2,
    })

    const before = state.detailRequests.length

    await user.click(
      within(dialog).getByRole('button', { name: 'Закрыть обращение' })
    )

    expect(await within(dialog).findByRole('alert')).toHaveTextContent(
      'Обращение уже изменилось. Обновите карточку.'
    )
    await waitFor(() => {
      expect(state.detailRequests.length).toBeGreaterThan(before)
    })
    expect(within(dialog).queryByRole('status')).not.toBeInTheDocument()
  })

  it('опрос сохраняет черновик ответа и не повторяет read', async () => {
    vi.useFakeTimers()
    const state = mockSupport()

    openAt(`/admin/support/${REQUEST_ID}`)
    renderScreen()

    await act(async () => {
      await vi.advanceTimersByTimeAsync(0)
    })

    const dialog = screen.getByRole('dialog')
    const textarea = within(dialog).getByLabelText('Ваш ответ')
    const beforeDetail = state.detailRequests.length

    fireEvent.change(textarea, { target: { value: 'Черновик ответа' } })

    await act(async () => {
      await vi.advanceTimersByTimeAsync(ADMIN_SUPPORT_POLL_INTERVAL_MS)
    })

    expect(state.detailRequests.length).toBeGreaterThan(beforeDetail)
    expect(within(dialog).getByLabelText('Ваш ответ')).toHaveValue(
      'Черновик ответа'
    )
    expect(state.readCalls).toStrictEqual([REQUEST_ID])
  })

  it('на скрытой вкладке опрос молчит, а при возврате обновляет карточку', async () => {
    vi.useFakeTimers()
    const state = mockSupport({ detail: { ...DETAIL, hasUnread: false } })

    openAt(`/admin/support/${REQUEST_ID}`)
    renderScreen()

    await act(async () => {
      await vi.advanceTimersByTimeAsync(0)
    })
    const dialog = screen.getByRole('dialog')
    expect(
      within(dialog).getByRole('heading', { name: 'Иван Петров', level: 2 })
    ).toBeInTheDocument()

    const before = state.detailRequests.length

    Object.defineProperty(document, 'visibilityState', {
      configurable: true,
      get: () => 'hidden',
    })
    document.dispatchEvent(new Event('visibilitychange'))

    await act(async () => {
      await vi.advanceTimersByTimeAsync(ADMIN_SUPPORT_POLL_INTERVAL_MS * 2)
    })
    expect(state.detailRequests.length).toBe(before)

    await act(async () => {
      Object.defineProperty(document, 'visibilityState', {
        configurable: true,
        get: () => 'visible',
      })
      document.dispatchEvent(new Event('visibilitychange'))
    })
    await act(async () => {
      await vi.advanceTimersByTimeAsync(0)
    })
    expect(state.detailRequests.length).toBeGreaterThan(before)
  })

  it('404 на карточке показывает «Обращение не найдено.» внутри диалога и возвращает к списку', async () => {
    const user = userEvent.setup()
    mockSupport({ rows: [], detail: null })

    openAt(`/admin/support/${REQUEST_ID}`)
    renderScreen()

    const dialog = await screen.findByRole('dialog')

    expect(
      await within(dialog).findByText('Обращение не найдено.')
    ).toBeInTheDocument()
    expect(
      within(dialog).getByText(
        'Возможно, ссылка устарела. Вернитесь к списку — он покажет актуальные обращения.'
      )
    ).toBeInTheDocument()

    await user.click(within(dialog).getByRole('button', { name: 'К списку' }))

    await waitFor(() => {
      expect(screen.queryByRole('dialog')).not.toBeInTheDocument()
    })
    expect(window.location.pathname).toBe('/admin/support')
    expect(window.location.search).toBe('')
    expect(await screen.findByText('Нет обращений, ждущих ответа')).toBeInTheDocument()
  })

  it('прямой заход открывает диалог: загрузка и карточка рендерятся внутри него', async () => {
    const user = userEvent.setup()
    let releaseDetail: (() => void) | undefined
    const detailGate = new Promise<void>((resolve) => {
      releaseDetail = resolve
    })

    mockSupport()
    server.use(
      http.get(`${LIST_URL}/:id`, async () => {
        await detailGate

        return HttpResponse.json({ ...DETAIL, hasUnread: false })
      })
    )

    openAt(`/admin/support/${REQUEST_ID}`)
    renderScreen()

    // Диалог появляется сразу по id из пути, ещё до ответа карточки.
    const dialog = await screen.findByRole('dialog')
    expect(within(dialog).getByRole('status')).toHaveTextContent(
      'Загружаем обращение…'
    )
    expect(
      within(dialog).queryByRole('heading', { name: 'Иван Петров', level: 2 })
    ).not.toBeInTheDocument()

    // Список остаётся в DOM под модальным диалогом.
    expect(
      await screen.findByRole('link', {
        name: /Иван Петров/,
        hidden: true,
      })
    ).toHaveAttribute('href', `/admin/support/${REQUEST_ID}`)

    releaseDetail?.()

    expect(
      await within(dialog).findByRole('heading', {
        name: 'Иван Петров',
        level: 2,
      })
    ).toBeInTheDocument()
    expect(within(dialog).getByLabelText('Ваш ответ')).toBeInTheDocument()

    // Без строки-триггера закрытие возвращает фокус на заголовок страницы.
    const pageHeading = screen.getByRole('heading', {
      name: 'Обращения',
      level: 1,
      hidden: true,
    })
    await user.click(
      within(dialog).getByRole('button', { name: 'Закрыть' })
    )

    await waitFor(() => {
      expect(screen.queryByRole('dialog')).not.toBeInTheDocument()
    })
    expect(window.location.pathname).toBe('/admin/support')
    await waitFor(() => {
      expect(pageHeading).toHaveFocus()
    })
  })

  it('ошибка карточки показывается внутри диалога, «Повторить» перечитывает её', async () => {
    const user = userEvent.setup()
    mockSupport({ detail: { ...DETAIL, hasUnread: false } })
    let failed = false

    server.use(
      http.get(`${LIST_URL}/:id`, () => {
        if (!failed) {
          failed = true

          return HttpResponse.json(problemDetails(500), { status: 500 })
        }

        return HttpResponse.json({ ...DETAIL, hasUnread: false })
      })
    )

    openAt(`/admin/support/${REQUEST_ID}`)
    renderScreen()

    const dialog = await screen.findByRole('dialog')

    expect(
      await within(dialog).findByText('Не удалось загрузить обращение')
    ).toBeInTheDocument()
    expect(within(dialog).getByRole('alert')).toHaveTextContent(
      'Не удалось загрузить обращение.'
    )
    expect(
      screen.getByRole('link', { name: /Иван Петров/, hidden: true })
    ).toBeInTheDocument()

    await user.click(within(dialog).getByRole('button', { name: 'Повторить' }))

    expect(
      await within(dialog).findByRole('heading', {
        name: 'Иван Петров',
        level: 2,
      })
    ).toBeInTheDocument()
    expect(within(dialog).getByLabelText('Ваш ответ')).toBeInTheDocument()
    expect(within(dialog).queryByText('Не удалось загрузить обращение')).not.toBeInTheDocument()
  })

  it('429 на очереди показывает понятный текст и «Повторить»', async () => {
    const user = userEvent.setup()
    let calls = 0

    server.use(
      http.get(LIST_URL, () => {
        calls += 1

        return calls === 1
          ? HttpResponse.json(problemDetails(429), { status: 429 })
          : HttpResponse.json({ items: [AWAITING_SUMMARY], nextCursor: null })
      }),
      http.get(`${LIST_URL}/:id`, () => HttpResponse.json(DETAIL))
    )

    openAt('/admin/support')
    renderScreen()

    expect(
      await screen.findByText('Слишком много запросов. Подождите минуту и повторите.')
    ).toBeInTheDocument()
    expect(screen.getByText('Не удалось загрузить обращения')).toBeInTheDocument()

    await user.click(screen.getByRole('button', { name: 'Повторить' }))

    expect(
      await screen.findByRole('link', { name: /Иван Петров/ })
    ).toBeInTheDocument()
    expect(calls).toBe(2)
  })

  it('401 на очереди показывает гейт входа', async () => {
    server.use(http.get(LIST_URL, () => unauthorized()))

    openAt('/admin/support')
    renderScreen()

    expect(
      await screen.findByText('Вход для администраторов')
    ).toBeInTheDocument()
  })

  it('на широком экране первая строка сама не открывается: нет диалога, запроса карточки и заглушки', async () => {
    const state = mockSupport()

    openAt('/admin/support')
    stubWideScreen()
    renderScreen()

    expect(
      await screen.findByRole('link', { name: /Иван Петров/ })
    ).toHaveAttribute('href', `/admin/support/${REQUEST_ID}`)
    // Даём эффектам экрана шанс сработать после загрузки списка.
    await act(async () => {
      await new Promise((resolve) => setTimeout(resolve, 20))
    })

    expect(window.location.pathname).toBe('/admin/support')
    expect(window.location.search).toBe('')
    expect(screen.queryByRole('dialog')).not.toBeInTheDocument()
    expect(
      screen.queryByRole('heading', { name: 'Иван Петров', level: 2 })
    ).not.toBeInTheDocument()
    expect(screen.queryByText('Выберите обращение')).not.toBeInTheDocument()
    expect(
      screen.queryByText(
        'Слева очередь: откройте строку, чтобы прочитать переписку и ответить клиенту.'
      )
    ).not.toBeInTheDocument()
    expect(state.detailRequests).toStrictEqual([])
    expect(state.readCalls).toStrictEqual([])
  })

  it('«Закрыть» и Escape убирают id, сохраняют фильтр и возвращают фокус на строку', async () => {
    const user = userEvent.setup()
    mockSupport({
      rows: [AWAITING_SUMMARY],
      detail: { ...DETAIL, hasUnread: false },
    })

    openAt('/admin/support?status=all')
    renderScreen()

    const row = await screen.findByRole('link', { name: /Иван Петров/ })

    expect(row).toHaveAttribute(
      'href',
      `/admin/support/${REQUEST_ID}?status=all`
    )

    await user.click(row)

    const firstDialog = await screen.findByRole('dialog', {
      name: 'Иван Петров',
    })
    expect(window.location.pathname).toBe(`/admin/support/${REQUEST_ID}`)
    expect(window.location.search).toBe('?status=all')

    await user.click(
      within(firstDialog).getByRole('button', { name: 'Закрыть' })
    )

    await waitFor(() => {
      expect(screen.queryByRole('dialog')).not.toBeInTheDocument()
    })
    expect(window.location.pathname).toBe('/admin/support')
    expect(window.location.search).toBe('?status=all')
    await waitFor(() => {
      expect(row).toHaveFocus()
    })

    // Второе открытие закрываем с клавиатуры: результат тот же.
    await user.click(row)

    await screen.findByRole('dialog', { name: 'Иван Петров' })
    expect(window.location.pathname).toBe(`/admin/support/${REQUEST_ID}`)
    expect(window.location.search).toBe('?status=all')

    await user.keyboard('{Escape}')

    await waitFor(() => {
      expect(screen.queryByRole('dialog')).not.toBeInTheDocument()
    })
    expect(window.location.pathname).toBe('/admin/support')
    expect(window.location.search).toBe('?status=all')
    await waitFor(() => {
      expect(row).toHaveFocus()
    })
  })

  it('контекст без броней: «Броней нет», выключенный и неподтверждённый клиент', async () => {
    mockSupport({
      detail: {
        ...DETAIL,
        hasUnread: false,
        customer: {
          ...CUSTOMER,
          isActive: false,
          isEmailVerified: false,
        },
        recentBookings: [],
      },
    })

    openAt(`/admin/support/${REQUEST_ID}`)
    renderScreen()

    const dialog = await screen.findByRole('dialog', { name: 'Иван Петров' })
    const context = within(dialog).getByRole('region', {
      name: 'Клиент',
    })

    expect(within(context).getByText('Броней нет')).toBeInTheDocument()
    expect(within(context).getByText('Заблокирован')).toBeInTheDocument()
    expect(within(context).getByText('Нет')).toBeInTheDocument()
    expect(within(context).getByText('Роль')).toBeInTheDocument()
    expect(within(context).getAllByText('Клиент').length).toBeGreaterThan(0)
    expect(
      within(context).queryByRole('link', { name: /Открыть бронь/ })
    ).not.toBeInTheDocument()
    expect(
      within(dialog).queryByRole('link', { name: 'Открыть пользователя' })
    ).not.toBeInTheDocument()
    expect(
      within(dialog).queryByRole('link', { name: 'Открыть брони' })
    ).not.toBeInTheDocument()
  })

  it('обращение мастера: «Мастер» в контексте, авторе сообщения и ответе', async () => {
    mockSupport({
      rows: [BARBER_SUMMARY],
      detail: BARBER_DETAIL,
    })

    openAt(`/admin/support/${REQUEST_ID}`)
    renderScreen()

    const dialog = await screen.findByRole('dialog', { name: 'Иван Петров' })

    expect(
      within(dialog).getByRole('region', { name: 'Мастер' })
    ).toBeInTheDocument()
    expect(
      within(dialog).getByText('Мастер: Иван Петров')
    ).toBeInTheDocument()
    expect(
      within(dialog).getByRole('heading', { name: 'Ответ мастеру' })
    ).toBeInTheDocument()
    expect(within(dialog).getByLabelText('Ваш ответ')).toHaveAttribute(
      'placeholder',
      'Напишите ответ мастеру…'
    )
  })

  it('в очереди последнее сообщение мастера подписано «Мастер:»', async () => {
    mockSupport({ rows: [BARBER_SUMMARY] })

    openAt('/admin/support')
    renderScreen()

    const row = await screen.findByRole('link', { name: /Иван Петров/ })

    expect(row).toHaveTextContent('Мастер: Не могу отменить запись')
  })
})
