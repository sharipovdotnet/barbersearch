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

import { BarberRequestsScreen } from '@/components/admin/barber-requests-screen'
import { AUTO_REFRESH_INTERVAL_MS } from '@/hooks/use-auto-refresh'
import type { AdminBarberRequest } from '@/lib/admin-barber-requests'
import { parseAdminPath } from '@/lib/admin-path'
import { useLocation } from '@/lib/router'
import { problemDetails, unauthorized } from '@/test/msw/handlers'
import { countRequests } from '@/test/msw/requests'
import { server } from '@/test/msw/server'

/**
 * jsdom не умеет открывать новую вкладку и печатает «Not implemented: navigation»
 * на непрехваченный Ctrl/Cmd-клик по ссылке. Гасим только такой переход:
 * проверяем обработчик строки, а не браузерную навигацию.
 */
function preventModifiedClickNavigation(event: MouseEvent) {
  if (event.ctrlKey || event.metaKey) {
    event.preventDefault()
  }
}

/**
 * Экран `/admin/barber-requests`: очередь, фильтр в адресе, модальная карточка
 * и два решения.
 *
 * Сеть — только MSW на границе HTTP, данные мутируются обработчиками `POST`, как
 * на сервере: после одобрения строка очереди действительно исчезает, а карточка
 * перечитывается. Русская копия сравнивается целиком: она может меняться.
 */

const LIST_URL = '/api/v1/admin/barber-requests'

const PENDING: AdminBarberRequest = {
  id: '9ea00000-0000-4000-8000-000000000001',
  status: 'Pending',
  displayName: 'Иван Петров',
  phoneNumber: '+79991234567',
  yearsOfExperience: 7,
  city: 'Москва',
  about: 'Стригу и брею',
  hasSalon: false,
  createdAt: '2026-11-06T10:00:00+00:00',
  reviewedAt: null,
  rejectionReason: null,
  reviewedByUserId: null,
  applicant: {
    id: '9e000000-0000-4000-8000-000000000099',
    fullName: 'Иван Петров',
    email: 'e2e-applicant@barbersearch.test',
  },
}

const APPROVED: AdminBarberRequest = {
  ...PENDING,
  id: '9ea00000-0000-4000-8000-000000000002',
  status: 'Approved',
  displayName: 'Пётр Сидоров',
  city: 'Казань',
  // Позже очереди: в фильтре «Все» список идёт новыми сверху, и первая строка — эта.
  createdAt: '2026-11-07T10:00:00+00:00',
  reviewedAt: '2026-11-07T12:00:00+00:00',
  reviewedByUserId: '9e000000-0000-4000-8000-000000000001',
  applicant: {
    id: '9e000000-0000-4000-8000-000000000098',
    fullName: 'Пётр Сидоров',
    email: 'e2e-applicant-2@barbersearch.test',
  },
}

type ActionCall = {
  kind: 'approval' | 'rejection'
  body: string
}

type MockState = {
  listRequests: URLSearchParams[]
  detailRequests: string[]
  actions: ActionCall[]
  rows: AdminBarberRequest[]
}

/** Мутируемое «серверное» состояние: решения меняют строки между запросами. */
function mockAdminRequests(initial: AdminBarberRequest[]): MockState {
  const state: MockState = {
    listRequests: [],
    detailRequests: [],
    actions: [],
    rows: initial.map((row) => ({ ...row })),
  }

  server.use(
    http.get(LIST_URL, ({ request }) => {
      const params = new URL(request.url).searchParams
      state.listRequests.push(params)

      const status = params.get('status')

      return HttpResponse.json({
        items:
          status === 'all'
            ? [...state.rows].sort((left, right) =>
                right.createdAt.localeCompare(left.createdAt)
              )
            : state.rows.filter((row) => row.status === 'Pending'),
        nextCursor: null,
      })
    }),

    http.get(`${LIST_URL}/:id`, ({ params }) => {
      state.detailRequests.push(String(params.id))

      const row = state.rows.find((item) => item.id === params.id)

      return row
        ? HttpResponse.json(row)
        : HttpResponse.json(
            problemDetails(404, { errorCodes: ['barberRequest.notFound'] }),
            { status: 404 }
          )
    }),

    http.post(`${LIST_URL}/:id/approval`, ({ params }) => {
      state.actions.push({ kind: 'approval', body: '' })

      const row = state.rows.find((item) => item.id === params.id)

      if (!row) {
        return new HttpResponse(null, { status: 404 })
      }

      const updated: AdminBarberRequest = {
        ...row,
        status: 'Approved',
        reviewedAt: '2026-11-06T12:00:00+00:00',
        reviewedByUserId: '9e000000-0000-4000-8000-000000000001',
      }

      state.rows = state.rows.map((item) =>
        item.id === updated.id ? updated : item
      )

      return HttpResponse.json(updated)
    }),

    http.post(`${LIST_URL}/:id/rejection`, async ({ request, params }) => {
      const body = await request.text()
      state.actions.push({ kind: 'rejection', body })

      const row = state.rows.find((item) => item.id === params.id)

      if (!row) {
        return new HttpResponse(null, { status: 404 })
      }

      const reason = (JSON.parse(body) as { reason: string }).reason

      const updated: AdminBarberRequest = {
        ...row,
        status: 'Rejected',
        reviewedAt: '2026-11-06T12:00:00+00:00',
        rejectionReason: reason,
      }

      state.rows = state.rows.map((item) =>
        item.id === updated.id ? updated : item
      )

      return HttpResponse.json(updated)
    })
  )

  return state
}

/** Повторяет разбор адреса из `AdminPage`: экран получает фильтр и id из URL. */
function AdminBarberRequestsRoute() {
  const location = useLocation()
  const index = location.indexOf('?')
  const pathname = index === -1 ? location : location.slice(0, index)
  const search = index === -1 ? '' : location.slice(index)
  const route = parseAdminPath(pathname, search)

  return route.kind === 'barberRequests' ? (
    <BarberRequestsScreen
      requestId={route.requestId}
      status={route.status}
    />
  ) : null
}

function openAt(address: string) {
  window.history.replaceState(null, '', address)
}

function renderScreen() {
  return render(<AdminBarberRequestsRoute />)
}

describe('BarberRequestsScreen', () => {
  beforeEach(() => {
    document.addEventListener('click', preventModifiedClickNavigation)
  })

  afterEach(() => {
    document.removeEventListener('click', preventModifiedClickNavigation)
    vi.useRealTimers()
  })

  it('показывает очередь, строки-ссылки и не открывает карточку сама', async () => {
    const state = mockAdminRequests([PENDING])

    openAt('/admin/barber-requests')
    renderScreen()

    expect(
      await screen.findByRole('heading', { name: 'Заявки', level: 1 })
    ).toBeInTheDocument()

    const row = await screen.findByRole('link', { name: /Иван Петров/ })

    expect(row).toHaveAttribute('href', `/admin/barber-requests/${PENDING.id}`)
    // Доступное имя строки собрано из её видимого содержимого.
    expect(row).toHaveAccessibleName(/Москва/)

    // Даём эффектам экрана шанс сработать после загрузки списка.
    await act(async () => {
      await new Promise((resolve) => setTimeout(resolve, 20))
    })

    expect(window.location.pathname).toBe('/admin/barber-requests')
    expect(window.location.search).toBe('')
    expect(screen.queryByRole('dialog')).not.toBeInTheDocument()
    expect(
      screen.queryByRole('heading', { name: PENDING.displayName, level: 2 })
    ).not.toBeInTheDocument()
    expect(screen.queryByText('Выберите заявку')).not.toBeInTheDocument()
    expect(state.detailRequests).toStrictEqual([])

    const params = state.listRequests[0]

    expect(params.get('status')).toBe('pending')
    expect(params.has('cursor')).toBe(false)
  })

  it('клик с модификатором по строке не открывает диалог, а обычный открывает', async () => {
    const user = userEvent.setup()

    mockAdminRequests([PENDING])
    openAt('/admin/barber-requests')
    renderScreen()

    const row = await screen.findByRole('link', { name: /Иван Петров/ })

    await user.keyboard('{Control>}')
    await user.click(row)
    await user.keyboard('{/Control}')
    await user.keyboard('{Meta>}')
    await user.click(row)
    await user.keyboard('{/Meta}')

    expect(window.location.pathname).toBe('/admin/barber-requests')
    expect(window.location.search).toBe('')
    expect(screen.queryByRole('dialog')).not.toBeInTheDocument()
    expect(row).toHaveAttribute(
      'href',
      `/admin/barber-requests/${PENDING.id}`
    )

    await user.click(row)

    expect(
      await screen.findByRole('dialog', { name: 'Заявка' })
    ).toBeInTheDocument()
    expect(window.location.pathname).toBe(
      `/admin/barber-requests/${PENDING.id}`
    )
  })

  it('прямой заход по id открывает диалог: загрузка и карточка рендерятся внутри него', async () => {
    const user = userEvent.setup()
    let releaseDetail: (() => void) | undefined
    const detailGate = new Promise<void>((resolve) => {
      releaseDetail = resolve
    })

    mockAdminRequests([PENDING])
    server.use(
      http.get(`${LIST_URL}/:id`, async () => {
        await detailGate

        return HttpResponse.json(PENDING)
      })
    )

    openAt(`/admin/barber-requests/${PENDING.id}?status=all`)
    renderScreen()

    const dialog = await screen.findByRole('dialog', { name: 'Заявка' })

    expect(within(dialog).getByRole('status')).toHaveTextContent(
      'Загружаем заявку…'
    )
    expect(
      within(dialog).queryByRole('heading', {
        name: PENDING.displayName,
        level: 2,
      })
    ).not.toBeInTheDocument()

    // Список остаётся в DOM под модальным диалогом.
    expect(
      await screen.findByRole('link', { name: /Иван Петров/, hidden: true })
    ).toHaveAttribute(
      'href',
      `/admin/barber-requests/${PENDING.id}?status=all`
    )

    releaseDetail?.()

    expect(
      await within(dialog).findByRole('heading', {
        name: PENDING.displayName,
        level: 2,
      })
    ).toBeInTheDocument()
    expect(
      within(dialog).getByRole('link', { name: '+79991234567' })
    ).toBeInTheDocument()

    // Без строки-триггера закрытие возвращает фокус на заголовок страницы.
    const pageHeading = screen.getByRole('heading', {
      name: 'Заявки',
      level: 1,
      hidden: true,
    })
    await user.click(within(dialog).getByRole('button', { name: 'Закрыть' }))

    await waitFor(() => {
      expect(screen.queryByRole('dialog')).not.toBeInTheDocument()
    })
    expect(window.location.pathname).toBe('/admin/barber-requests')
    expect(window.location.search).toBe('?status=all')
    await waitFor(() => {
      expect(pageHeading).toHaveFocus()
    })
  })

  it('показывает рабочий телефон заявителя кликабельной tel:-ссылкой', async () => {
    mockAdminRequests([PENDING])

    openAt(`/admin/barber-requests/${PENDING.id}`)
    renderScreen()

    const dialog = await screen.findByRole('dialog', { name: 'Заявка' })
    const detail = await within(dialog).findByRole('region', {
      name: PENDING.displayName,
    })

    expect(within(detail).getByText('Телефон')).toBeInTheDocument()
    expect(
      within(detail).getByRole('link', { name: '+79991234567' })
    ).toHaveAttribute('href', 'tel:+79991234567')
  })

  it('у заявки без телефона показывает «Не указан» вместо ссылки', async () => {
    mockAdminRequests([{ ...PENDING, phoneNumber: null }])

    openAt(`/admin/barber-requests/${PENDING.id}`)
    renderScreen()

    const dialog = await screen.findByRole('dialog', { name: 'Заявка' })
    const detail = await within(dialog).findByRole('region', {
      name: PENDING.displayName,
    })

    expect(within(detail).getByText('Телефон')).toBeInTheDocument()
    expect(within(detail).getByText('Не указан')).toBeInTheDocument()
    expect(
      within(detail).queryByRole('link', { name: '+79991234567' })
    ).not.toBeInTheDocument()
  })

  it('смена фильтра начинает новую выборку и не оставляет карточку прошлой', async () => {
    const user = userEvent.setup()
    const state = mockAdminRequests([PENDING, APPROVED])

    openAt('/admin/barber-requests')
    renderScreen()

    expect(
      await screen.findByRole('link', { name: /Иван Петров/ })
    ).toBeInTheDocument()

    await user.click(screen.getByRole('button', { name: 'Все' }))

    expect(
      await screen.findByRole('link', { name: /Пётр Сидоров/ })
    ).toBeInTheDocument()
    expect(window.location.pathname).toBe('/admin/barber-requests')
    expect(window.location.search).toBe('?status=all')
    expect(screen.queryByRole('dialog')).not.toBeInTheDocument()
    expect(state.listRequests.at(-1)?.get('status')).toBe('all')
    expect(state.listRequests.at(-1)?.has('cursor')).toBe(false)
    expect(state.detailRequests).toStrictEqual([])
  })

  it('одобрение: alertdialog предупреждает о сессиях и строка уходит из очереди', async () => {
    const user = userEvent.setup()
    const state = mockAdminRequests([PENDING])

    openAt('/admin/barber-requests')
    renderScreen()

    await user.click(await screen.findByRole('link', { name: /Иван Петров/ }))

    const modal = await screen.findByRole('dialog', { name: 'Заявка' })
    const detail = await within(modal).findByRole('region', {
      name: PENDING.displayName,
    })

    await user.click(within(detail).getByRole('button', { name: 'Одобрить' }))

    const confirm = screen.getByRole('alertdialog')

    expect(confirm).toHaveTextContent('Одобрить заявку?')
    expect(confirm).toHaveTextContent(/завершит все его сессии/)
    expect(confirm).toHaveTextContent(/создаст профиль мастера/)

    await user.click(within(confirm).getByRole('button', { name: 'Одобрить' }))

    // Пока карточка открыта, результат объявляется внутри диалога: фон инертен.
    expect(await within(modal).findByRole('status')).toHaveTextContent(
      /одобрена/
    )
    expect(screen.getAllByRole('status', { hidden: true })).toHaveLength(1)

    await waitFor(() => {
      expect(state.actions).toStrictEqual([{ kind: 'approval', body: '' }])
    })

    // Очередь перечитана: одобренная заявка в неё больше не входит.
    expect(
      await screen.findByText('В загруженной странице нет заявок.')
    ).toBeInTheDocument()

    await waitFor(() => {
      expect(
        within(
          within(modal).getByRole('region', { name: PENDING.displayName })
        ).getByText('Одобрена')
      ).toBeInTheDocument()
    })
  })

  it('отказ требует причину: пустая не отправляется, заполненная уходит в теле', async () => {
    const user = userEvent.setup()
    const state = mockAdminRequests([PENDING])

    openAt('/admin/barber-requests')
    renderScreen()

    await user.click(await screen.findByRole('link', { name: /Иван Петров/ }))

    const modal = await screen.findByRole('dialog', { name: 'Заявка' })
    const detail = await within(modal).findByRole('region', {
      name: PENDING.displayName,
    })

    await user.click(within(detail).getByRole('button', { name: 'Отклонить' }))

    const confirm = screen.getByRole('alertdialog')

    expect(confirm).toHaveTextContent('Отклонить заявку?')

    await user.click(within(confirm).getByRole('button', { name: 'Отклонить' }))

    expect(
      within(confirm).getByText('Укажите причину отказа.')
    ).toBeInTheDocument()
    expect(state.actions).toStrictEqual([])

    await user.type(
      within(confirm).getByLabelText('Причина отказа'),
      'Не хватает подтверждённого опыта'
    )
    await user.click(within(confirm).getByRole('button', { name: 'Отклонить' }))

    expect(await within(modal).findByRole('status')).toHaveTextContent(
      /отклонена/
    )

    await waitFor(() => {
      expect(state.actions).toStrictEqual([
        {
          kind: 'rejection',
          body: JSON.stringify({ reason: 'Не хватает подтверждённого опыта' }),
        },
      ])
    })
    expect(screen.queryByRole('alertdialog')).not.toBeInTheDocument()
  })

  it('ошибка решения остаётся в alertdialog поверх карточки', async () => {
    const user = userEvent.setup()

    mockAdminRequests([PENDING])
    server.use(
      http.post(`${LIST_URL}/:id/approval`, () =>
        HttpResponse.json(problemDetails(500), { status: 500 })
      )
    )

    openAt('/admin/barber-requests')
    renderScreen()

    await user.click(await screen.findByRole('link', { name: /Иван Петров/ }))

    const modal = await screen.findByRole('dialog', { name: 'Заявка' })
    const detail = await within(modal).findByRole('region', {
      name: PENDING.displayName,
    })

    await user.click(within(detail).getByRole('button', { name: 'Одобрить' }))
    await user.click(
      within(screen.getByRole('alertdialog')).getByRole('button', {
        name: 'Одобрить',
      })
    )

    const confirm = screen.getByRole('alertdialog')

    expect(await within(confirm).findByRole('alert')).toHaveTextContent(
      'Не удалось одобрить заявку. Попробуйте ещё раз.'
    )
    // Родительская карточка остаётся смонтированной под вложенным alertdialog,
    // но на время подтверждения скрыта от скринридера (имя у неё тоже скрыто).
    expect(screen.getByRole('dialog', { hidden: true })).toBeInTheDocument()
    expect(
      screen.queryByRole('status', { hidden: true })
    ).not.toBeInTheDocument()
  })

  it('403 показывает текст про роль, а не английский detail', async () => {
    server.use(
      http.get(LIST_URL, () =>
        HttpResponse.json(
          problemDetails(403, {
            detail: 'Forbidden.',
            errorCodes: ['auth.forbidden'],
          }),
          { status: 403 }
        )
      )
    )

    openAt('/admin/barber-requests')
    renderScreen()

    expect(
      await screen.findByText('Раздел доступен только администратору.')
    ).toBeInTheDocument()
    expect(screen.getByText('Не удалось загрузить заявки')).toBeInTheDocument()
    expect(screen.queryByText('Forbidden.')).not.toBeInTheDocument()
  })

  it('401 показывает гейт входа', async () => {
    server.use(http.get(LIST_URL, () => unauthorized()))

    openAt('/admin/barber-requests')
    renderScreen()

    expect(
      await screen.findByText('Вход для администраторов')
    ).toBeInTheDocument()
  })

  it('404 на решение убирает строку и объявляет это через role="status"', async () => {
    const user = userEvent.setup()
    let removed = false

    server.use(
      http.get(LIST_URL, () =>
        HttpResponse.json({ items: removed ? [] : [PENDING], nextCursor: null })
      ),
      http.get(`${LIST_URL}/:id`, () =>
        removed
          ? HttpResponse.json(
              problemDetails(404, { errorCodes: ['barberRequest.notFound'] }),
              { status: 404 }
            )
          : HttpResponse.json(PENDING)
      ),
      http.post(`${LIST_URL}/:id/approval`, () => {
        removed = true

        return HttpResponse.json(
          problemDetails(404, { errorCodes: ['barberRequest.notFound'] }),
          { status: 404 }
        )
      })
    )

    openAt('/admin/barber-requests')
    renderScreen()

    await user.click(await screen.findByRole('link', { name: /Иван Петров/ }))

    const modal = await screen.findByRole('dialog', { name: 'Заявка' })
    const detail = await within(modal).findByRole('region', {
      name: PENDING.displayName,
    })

    await user.click(within(detail).getByRole('button', { name: 'Одобрить' }))
    await user.click(
      within(screen.getByRole('alertdialog')).getByRole('button', {
        name: 'Одобрить',
      })
    )

    const announcement = await within(modal).findByText(
      /больше не существует/
    )

    expect(announcement.closest('[role="status"]')).not.toBeNull()
    expect(screen.queryByRole('alert')).not.toBeInTheDocument()
    expect(
      await screen.findByText('В загруженной странице нет заявок.')
    ).toBeInTheDocument()
  })

  it('«Закрыть» и Escape убирают id, сохраняют фильтр и возвращают фокус на строку', async () => {
    const user = userEvent.setup()
    mockAdminRequests([PENDING])

    openAt('/admin/barber-requests?status=all')
    renderScreen()

    const row = await screen.findByRole('link', { name: /Иван Петров/ })

    expect(row).toHaveAttribute(
      'href',
      `/admin/barber-requests/${PENDING.id}?status=all`
    )

    await user.click(row)

    const modal = await screen.findByRole('dialog', { name: 'Заявка' })
    await within(modal).findByRole('region', { name: PENDING.displayName })
    expect(window.location.pathname).toBe(
      `/admin/barber-requests/${PENDING.id}`
    )
    expect(window.location.search).toBe('?status=all')

    await user.click(within(modal).getByRole('button', { name: 'Закрыть' }))

    await waitFor(() => {
      expect(screen.queryByRole('dialog')).not.toBeInTheDocument()
    })
    expect(window.location.pathname).toBe('/admin/barber-requests')
    expect(window.location.search).toBe('?status=all')
    await waitFor(() => {
      expect(row).toHaveFocus()
    })

    // Второе открытие закрываем с клавиатуры: результат тот же.
    await user.click(row)
    await screen.findByRole('dialog', { name: 'Заявка' })
    await user.keyboard('{Escape}')

    await waitFor(() => {
      expect(screen.queryByRole('dialog')).not.toBeInTheDocument()
    })
    expect(window.location.pathname).toBe('/admin/barber-requests')
    expect(window.location.search).toBe('?status=all')
    await waitFor(() => {
      expect(row).toHaveFocus()
    })
  })

  it('ошибка карточки показывается внутри диалога, «Повторить» перечитывает её', async () => {
    const user = userEvent.setup()
    let failed = false

    mockAdminRequests([PENDING])
    server.use(
      http.get(`${LIST_URL}/:id`, () => {
        if (!failed) {
          failed = true

          return HttpResponse.json(problemDetails(500), { status: 500 })
        }

        return HttpResponse.json(PENDING)
      })
    )

    openAt(`/admin/barber-requests/${PENDING.id}`)
    renderScreen()

    const modal = await screen.findByRole('dialog', { name: 'Заявка' })

    expect(
      await within(modal).findByText('Не удалось загрузить заявку')
    ).toBeInTheDocument()
    expect(within(modal).getByRole('alert')).toHaveTextContent(
      'Не удалось загрузить заявку.'
    )
    expect(
      screen.getByRole('link', { name: /Иван Петров/, hidden: true })
    ).toBeInTheDocument()

    await user.click(within(modal).getByRole('button', { name: 'Повторить' }))

    expect(
      await within(modal).findByRole('heading', {
        name: PENDING.displayName,
        level: 2,
      })
    ).toBeInTheDocument()
    expect(
      within(modal).queryByText('Не удалось загрузить заявку')
    ).not.toBeInTheDocument()
  })

  it('404 карточки показывает «Заявка не найдена.» внутри диалога и возвращает к списку', async () => {
    const user = userEvent.setup()
    mockAdminRequests([])

    openAt(`/admin/barber-requests/${PENDING.id}`)
    renderScreen()

    const modal = await screen.findByRole('dialog', { name: 'Заявка' })

    expect(
      await within(modal).findByText('Заявка не найдена.')
    ).toBeInTheDocument()
    expect(
      within(modal).getByText(
        'Возможно, ссылка устарела. Вернитесь к списку — он покажет актуальные заявки.'
      )
    ).toBeInTheDocument()

    await user.click(within(modal).getByRole('button', { name: 'К списку' }))

    await waitFor(() => {
      expect(screen.queryByRole('dialog')).not.toBeInTheDocument()
    })
    expect(window.location.pathname).toBe('/admin/barber-requests')
    expect(await screen.findByText('Заявок нет')).toBeInTheDocument()
  })

  it('объявление о решении доступно внутри диалога и остаётся в списке после закрытия', async () => {
    const user = userEvent.setup()
    mockAdminRequests([PENDING])

    openAt('/admin/barber-requests')
    renderScreen()

    await user.click(await screen.findByRole('link', { name: /Иван Петров/ }))

    const modal = await screen.findByRole('dialog', { name: 'Заявка' })
    const detail = await within(modal).findByRole('region', {
      name: PENDING.displayName,
    })

    await user.click(within(detail).getByRole('button', { name: 'Одобрить' }))
    await user.click(
      within(screen.getByRole('alertdialog')).getByRole('button', {
        name: 'Одобрить',
      })
    )

    expect(await within(modal).findByRole('status')).toHaveTextContent(
      /одобрена/
    )
    expect(screen.getAllByRole('status', { hidden: true })).toHaveLength(1)

    await user.click(within(modal).getByRole('button', { name: 'Закрыть' }))

    await waitFor(() => {
      expect(screen.queryByRole('dialog')).not.toBeInTheDocument()
    })

    const listStatus = screen.getByRole('status')

    expect(listStatus).toHaveTextContent(/одобрена/)
    expect(screen.getAllByRole('status', { hidden: true })).toHaveLength(1)
  })

  it('пустая очередь и пустой список всех заявок — разные тексты', async () => {
    mockAdminRequests([])

    openAt('/admin/barber-requests')
    const { unmount } = renderScreen()

    expect(await screen.findByText('Заявок нет')).toBeInTheDocument()

    unmount()
    window.history.replaceState(null, '', '/admin/barber-requests?status=all')

    renderScreen()

    expect(
      await screen.findByText('Заявок с таким статусом нет')
    ).toBeInTheDocument()
  })

  it('«Дальше» грузит следующую страницу по курсору, «Назад» запросов не делает', async () => {
    const user = userEvent.setup()
    const cursors: (string | null)[] = []

    server.use(
      http.get(LIST_URL, ({ request }) => {
        const cursor = new URL(request.url).searchParams.get('cursor')
        cursors.push(cursor)

        return cursor === null
          ? HttpResponse.json({ items: [PENDING], nextCursor: 'cursor-2' })
          : HttpResponse.json({ items: [APPROVED], nextCursor: null })
      }),
      http.get(`${LIST_URL}/:id`, ({ params }) => {
        const row = [PENDING, APPROVED].find((item) => item.id === params.id)

        return row ? HttpResponse.json(row) : new HttpResponse(null, { status: 404 })
      })
    )

    openAt('/admin/barber-requests')
    renderScreen()

    await screen.findByRole('link', { name: /Иван Петров/ })

    await user.click(
      screen.getByRole('button', { name: 'Дальше — следующая страница' })
    )

    expect(
      await screen.findByRole('link', { name: /Пётр Сидоров/ })
    ).toBeInTheDocument()
    expect(cursors.at(-1)).toBe('cursor-2')

    const requestsBefore = countRequests(LIST_URL)

    await user.click(
      screen.getByRole('button', { name: 'Назад — предыдущая страница' })
    )

    expect(await screen.findByRole('link', { name: /Иван Петров/ })).toBeInTheDocument()
    // Кэш страниц: «Назад» не ходит в сеть.
    expect(requestsBefore()).toBe(0)
  })

  it('ошибка тихого обновления списка при открытой заявке показывается в диалоге, а после закрытия — в списке', async () => {
    vi.useFakeTimers()

    mockAdminRequests([PENDING])
    openAt(`/admin/barber-requests/${PENDING.id}`)
    renderScreen()

    // Первая загрузка списка и заявки; эффект автообновления подписывается
    // на интервал только при готовом списке.
    await act(async () => {
      await vi.advanceTimersByTimeAsync(0)
    })

    const dialog = screen.getByRole('dialog', { name: 'Заявка' })

    expect(
      within(dialog).getByRole('region', { name: PENDING.displayName })
    ).toBeInTheDocument()
    expect(
      screen.getByRole('link', { name: /Иван Петров/, hidden: true })
    ).toBeInTheDocument()

    // Следующие тихие обновления списка падают: строки остаются, а ошибка
    // должна быть видна внутри инертного фона — то есть в диалоге.
    server.use(
      http.get(LIST_URL, () =>
        HttpResponse.json(problemDetails(500), { status: 500 })
      )
    )

    await act(async () => {
      await vi.advanceTimersByTimeAsync(AUTO_REFRESH_INTERVAL_MS)
    })
    await act(async () => {
      await vi.advanceTimersByTimeAsync(0)
    })

    const alert = within(dialog).getByRole('alert')

    expect(alert).toHaveTextContent('Не удалось загрузить заявки.')
    // Фон под модалкой скрыт от скринридера, поэтому проверяем весь DOM:
    // второго экземпляра того же alert быть не должно.
    expect(screen.getAllByRole('alert', { hidden: true })).toStrictEqual([alert])

    fireEvent.click(within(dialog).getByRole('button', { name: 'Закрыть' }))

    await act(async () => {
      await vi.advanceTimersByTimeAsync(0)
    })

    expect(screen.queryByRole('dialog')).not.toBeInTheDocument()
    expect(screen.getByRole('alert')).toHaveTextContent(
      'Не удалось загрузить заявки.'
    )
    expect(screen.getAllByRole('alert', { hidden: true })).toHaveLength(1)
  })

  it('через период опроса перечитывает очередь без ручного обновления', async () => {
    vi.useFakeTimers()
    const state = mockAdminRequests([PENDING])

    openAt('/admin/barber-requests')
    renderScreen()

    await act(async () => {
      await vi.advanceTimersByTimeAsync(0)
    })
    const initial = state.listRequests.length

    expect(initial).toBeGreaterThanOrEqual(1)

    await act(async () => {
      await vi.advanceTimersByTimeAsync(AUTO_REFRESH_INTERVAL_MS)
    })

    expect(state.listRequests).toHaveLength(initial + 1)
  })
})
