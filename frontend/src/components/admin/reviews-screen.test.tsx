import { StrictMode } from 'react'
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

import { ReviewsScreen } from '@/components/admin/reviews-screen'
import { AUTO_REFRESH_INTERVAL_MS } from '@/hooks/use-auto-refresh'
import { parseAdminPath } from '@/lib/admin-path'
import type { AdminReview } from '@/lib/admin-reviews'
import { useLocation } from '@/lib/router'
import { noContent, problemDetails } from '@/test/msw/handlers'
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
 * Экран отзывов: очередь и карточка в модальном диалоге.
 *
 * Сеть — только MSW на границе HTTP. Список остаётся на странице на любой
 * ширине и сам отзыв не открывает; выбранный id живёт в пути, поэтому прямой
 * заход и перезагрузка открывают карточку, а закрытие возвращает к списку.
 * Русская копия и id отзывов — тестовые.
 */

const PENDING_TEXT = 'Текст отзыва на модерации'
const OTHER_PENDING_TEXT = 'Второй отзыв на модерации'
const PUBLISHED_TEXT = 'Текст опубликованного отзыва'
const OTHER_PUBLISHED_TEXT = 'Второй опубликованный отзыв'
const OUTSIDE_TEXT = 'Отзыв вне загруженной страницы'

const PENDING: AdminReview = {
  id: '9e800000-0000-4000-8000-000000000001',
  rating: 2,
  text: PENDING_TEXT,
  isPublished: false,
  createdAt: '2026-09-10T10:00:00+00:00',
  updatedAt: '2026-09-10T10:00:00+00:00',
  barber: {
    id: '9e800000-0000-4000-8000-000000000002',
    displayName: 'Артём Соколов',
    rating: 4.5,
    reviewsCount: 12,
    isActive: true,
    isVerified: true,
  },
  customer: {
    id: '9e800000-0000-4000-8000-000000000003',
    fullName: 'Дмитрий Крылов',
    email: 'dmitry@barbersearch.test',
  },
  visit: {
    bookingId: '9e800000-0000-4000-8000-000000000004',
    startAt: '2026-09-01T09:00:00+00:00',
    price: 2500,
    serviceName: 'Fade',
    salonName: 'Klipp на Ленина',
    timeZoneId: 'Asia/Yekaterinburg',
  },
}

const OTHER_PENDING: AdminReview = {
  ...PENDING,
  id: '9e800000-0000-4000-8000-000000000021',
  rating: 4,
  text: OTHER_PENDING_TEXT,
  createdAt: '2026-09-11T10:00:00+00:00',
  updatedAt: '2026-09-11T10:00:00+00:00',
  customer: {
    id: '9e800000-0000-4000-8000-000000000023',
    fullName: 'Анна Смирнова',
    email: 'anna@barbersearch.test',
  },
}

const PUBLISHED: AdminReview = {
  ...PENDING,
  id: '9e800000-0000-4000-8000-000000000011',
  rating: 5,
  text: PUBLISHED_TEXT,
  isPublished: true,
  createdAt: '2026-09-09T10:00:00+00:00',
  customer: {
    id: '9e800000-0000-4000-8000-000000000013',
    fullName: 'Ирина Волкова',
    email: 'irina@barbersearch.test',
  },
}

const OTHER_PUBLISHED: AdminReview = {
  ...PUBLISHED,
  id: '9e800000-0000-4000-8000-000000000041',
  text: OTHER_PUBLISHED_TEXT,
  createdAt: '2026-09-08T10:00:00+00:00',
  customer: {
    id: '9e800000-0000-4000-8000-000000000043',
    fullName: 'Павел Орлов',
    email: 'pavel@barbersearch.test',
  },
}

/** Отзыв, которого нет на загруженной странице: карточка читается по прямому адресу. */
const OUTSIDE: AdminReview = {
  ...PENDING,
  id: '9e800000-0000-4000-8000-000000000031',
  rating: 3,
  text: OUTSIDE_TEXT,
  createdAt: '2026-09-12T10:00:00+00:00',
  updatedAt: '2026-09-12T10:00:00+00:00',
  customer: {
    id: '9e800000-0000-4000-8000-000000000033',
    fullName: 'Олег Лебедев',
    email: 'oleg@barbersearch.test',
  },
}

type ReviewsMock = {
  listRequests: URLSearchParams[]
  detailRequests: string[]
  publishCalls: string[]
  hideCalls: string[]
}

/**
 * Мутируемое «серверное» состояние очереди и действий.
 *
 * `pending`/`published` — содержимое вкладок, `extraDetails` — карточки, которые
 * сервер отдаёт по id, но которых нет на первой странице. Публикация переносит
 * отзыв в опубликованные, скрытие возвращает его в очередь: обновление списка
 * после мутации видит честный ответ сервера.
 *
 * `publicationGate`/`hideGate` задерживают ответ действия: пока кнопка disabled,
 * тест может воспроизвести потерю фокуса, как это делает Chromium.
 */
function mockAdminReviews(options: {
  pending?: AdminReview[]
  published?: AdminReview[]
  extraDetails?: AdminReview[]
  publicationGate?: Promise<void>
  hideGate?: Promise<void>
} = {}): ReviewsMock {
  const pending = (options.pending ?? [PENDING]).map((review) => ({ ...review }))
  const published = (options.published ?? [PUBLISHED]).map((review) => ({
    ...review,
  }))
  const details = new Map<string, AdminReview>(
    [...pending, ...published, ...(options.extraDetails ?? [])].map((review) => [
      review.id,
      review,
    ])
  )
  const state: ReviewsMock = {
    listRequests: [],
    detailRequests: [],
    publishCalls: [],
    hideCalls: [],
  }

  server.use(
    http.get('/api/v1/admin/reviews', ({ request }) => {
      const params = new URL(request.url).searchParams
      state.listRequests.push(params)

      return HttpResponse.json({
        items: params.get('status') === 'published' ? published : pending,
        nextCursor: null,
      })
    }),
    http.get('/api/v1/admin/reviews/:id', ({ params }) => {
      const id = String(params.id)
      state.detailRequests.push(id)
      const review = details.get(id)

      return review
        ? HttpResponse.json(review)
        : HttpResponse.json(
            problemDetails(404, { errorCodes: ['review.notFound'] }),
            { status: 404 }
          )
    }),
    http.post('/api/v1/reviews/:id/publication', async ({ params }) => {
      if (options.publicationGate) {
        await options.publicationGate
      }

      const id = String(params.id)
      state.publishCalls.push(id)
      const index = pending.findIndex((review) => review.id === id)

      if (index === -1) {
        return HttpResponse.json(
          problemDetails(404, { errorCodes: ['review.notFound'] }),
          { status: 404 }
        )
      }

      const [review] = pending.splice(index, 1)
      const next = { ...review, isPublished: true }
      published.unshift(next)
      details.set(id, next)

      return noContent()
    }),
    http.delete('/api/v1/reviews/:id/publication', async ({ params }) => {
      if (options.hideGate) {
        await options.hideGate
      }

      const id = String(params.id)
      state.hideCalls.push(id)
      const index = published.findIndex((review) => review.id === id)

      if (index === -1) {
        return HttpResponse.json(
          problemDetails(404, { errorCodes: ['review.notFound'] }),
          { status: 404 }
        )
      }

      const [review] = published.splice(index, 1)
      const next = { ...review, isPublished: false }
      pending.unshift(next)
      details.set(id, next)

      return noContent()
    })
  )

  return state
}

/** Повторяет разбор адреса из `AdminPage`: экран получает вкладку и id из URL. */
function AdminReviewsRoute() {
  const location = useLocation()
  const index = location.indexOf('?')
  const pathname = index === -1 ? location : location.slice(0, index)
  const search = index === -1 ? '' : location.slice(index)
  const route = parseAdminPath(pathname, search)

  return route.kind === 'reviews' ? (
    <ReviewsScreen tab={route.tab} reviewId={route.reviewId} />
  ) : null
}

function openAt(address: string) {
  window.history.replaceState(null, '', address)
}

function renderScreen() {
  return render(<AdminReviewsRoute />)
}

describe('ReviewsScreen', () => {
  beforeEach(() => {
    document.addEventListener('click', preventModifiedClickNavigation)
  })

  afterEach(() => {
    document.removeEventListener('click', preventModifiedClickNavigation)
    vi.useRealTimers()
  })

  it('показывает очередь, строки-ссылки и не открывает отзыв сама', async () => {
    mockAdminReviews()

    openAt('/admin/reviews')
    renderScreen()

    expect(
      await screen.findByRole('heading', { name: 'Отзывы', level: 1 })
    ).toBeInTheDocument()

    const row = await screen.findByRole('link', { name: /Дмитрий К\./ })

    expect(row).toHaveAttribute('href', `/admin/reviews/${PENDING.id}`)
    expect(
      screen.getByRole('button', { name: 'Правила модерации' })
    ).toBeInTheDocument()

    // Даём эффектам экрана шанс сработать после загрузки списка.
    await act(async () => {
      await new Promise((resolve) => setTimeout(resolve, 20))
    })

    expect(window.location.pathname).toBe('/admin/reviews')
    expect(window.location.search).toBe('')
    expect(screen.queryByRole('dialog')).not.toBeInTheDocument()
    expect(screen.queryByText('Выберите отзыв')).not.toBeInTheDocument()
  })

  it('клик с модификатором по строке не открывает диалог, а обычный открывает', async () => {
    const user = userEvent.setup()

    mockAdminReviews()
    openAt('/admin/reviews')
    renderScreen()

    const row = await screen.findByRole('link', { name: /Дмитрий К\./ })

    await user.keyboard('{Control>}')
    await user.click(row)
    await user.keyboard('{/Control}')
    await user.keyboard('{Meta>}')
    await user.click(row)
    await user.keyboard('{/Meta}')

    expect(window.location.pathname).toBe('/admin/reviews')
    expect(window.location.search).toBe('')
    expect(screen.queryByRole('dialog')).not.toBeInTheDocument()
    expect(row).toHaveAttribute('href', `/admin/reviews/${PENDING.id}`)

    await user.click(row)

    expect(
      await screen.findByRole('dialog', { name: 'Отзыв' })
    ).toBeInTheDocument()
    expect(window.location.pathname).toBe(`/admin/reviews/${PENDING.id}`)
  })

  it('клик по строке открывает диалог поверх списка, закрытие убирает id и возвращает фокус на строку', async () => {
    const user = userEvent.setup()
    const state = mockAdminReviews()

    openAt('/admin/reviews')
    renderScreen()

    const row = await screen.findByRole('link', { name: /Дмитрий К\./ })

    await user.click(row)

    const dialog = await screen.findByRole('dialog', { name: 'Отзыв' })

    expect(await within(dialog).findByText(PENDING_TEXT)).toBeInTheDocument()
    expect(
      within(dialog).queryByRole('button', { name: 'Назад' })
    ).not.toBeInTheDocument()
    expect(window.location.pathname).toBe(`/admin/reviews/${PENDING.id}`)
    expect(row).toHaveAttribute('aria-current', 'true')
    // Строка уже содержит полный DTO: отдельное чтение карточки не нужно.
    expect(state.detailRequests).toStrictEqual([])

    // Список остаётся на странице под модальным диалогом.
    expect(
      screen.getByRole('link', { name: /Дмитрий К\./, hidden: true })
    ).toHaveAttribute('href', `/admin/reviews/${PENDING.id}`)
    expect(
      screen.getByRole('tab', { name: 'На модерации', hidden: true })
    ).toBeInTheDocument()

    await user.click(within(dialog).getByRole('button', { name: 'Закрыть' }))

    await waitFor(() => {
      expect(screen.queryByRole('dialog')).not.toBeInTheDocument()
    })
    expect(window.location.pathname).toBe('/admin/reviews')
    expect(window.location.search).toBe('')
    await waitFor(() => {
      expect(row).toHaveFocus()
    })
  })

  it('Escape закрывает диалог, сохраняет вкладку в адресе и возвращает фокус на строку', async () => {
    const user = userEvent.setup()
    mockAdminReviews()

    openAt('/admin/reviews?tab=published')
    renderScreen()

    const row = await screen.findByRole('link', { name: /Ирина В\./ })

    expect(row).toHaveAttribute(
      'href',
      `/admin/reviews/${PUBLISHED.id}?tab=published`
    )

    await user.click(row)

    const dialog = await screen.findByRole('dialog', { name: 'Отзыв' })

    expect(await within(dialog).findByText(PUBLISHED_TEXT)).toBeInTheDocument()
    expect(window.location.pathname).toBe(`/admin/reviews/${PUBLISHED.id}`)
    expect(window.location.search).toBe('?tab=published')

    await user.keyboard('{Escape}')

    await waitFor(() => {
      expect(screen.queryByRole('dialog')).not.toBeInTheDocument()
    })
    expect(window.location.pathname).toBe('/admin/reviews')
    expect(window.location.search).toBe('?tab=published')
    await waitFor(() => {
      expect(row).toHaveFocus()
    })
  })

  it('смена вкладки не открывает отзыв и не оставляет id прошлой выборки', async () => {
    const user = userEvent.setup()
    mockAdminReviews()

    openAt('/admin/reviews')
    renderScreen()

    await screen.findByRole('link', { name: /Дмитрий К\./ })

    await user.click(screen.getByRole('tab', { name: 'Опубликованные' }))

    expect(window.location.pathname).toBe('/admin/reviews')
    expect(window.location.search).toBe('?tab=published')
    expect(screen.queryByRole('dialog')).not.toBeInTheDocument()

    const publishedRow = await screen.findByRole('link', {
      name: /Ирина В\./,
    })

    expect(publishedRow).toHaveAttribute(
      'href',
      `/admin/reviews/${PUBLISHED.id}?tab=published`
    )
    expect(screen.queryByText('Выберите отзыв')).not.toBeInTheDocument()
  })

  it('прямой заход открывает диалог сразу: загрузка и карточка рендерятся внутри него', async () => {
    const user = userEvent.setup()
    let releaseDetail: (() => void) | undefined
    const detailGate = new Promise<void>((resolve) => {
      releaseDetail = resolve
    })

    mockAdminReviews({ extraDetails: [OUTSIDE] })
    server.use(
      http.get('/api/v1/admin/reviews/:id', async () => {
        await detailGate

        return HttpResponse.json(OUTSIDE)
      })
    )

    openAt(`/admin/reviews/${OUTSIDE.id}`)
    renderScreen()

    const dialog = await screen.findByRole('dialog', { name: 'Отзыв' })

    expect(within(dialog).getByRole('status')).toHaveTextContent(
      'Загружаем отзыв…'
    )
    expect(within(dialog).queryByText(OUTSIDE_TEXT)).not.toBeInTheDocument()

    // Список остаётся в DOM под модальным диалогом.
    expect(
      await screen.findByRole('link', { name: /Дмитрий К\./, hidden: true })
    ).toHaveAttribute('href', `/admin/reviews/${PENDING.id}`)

    releaseDetail?.()

    expect(await within(dialog).findByText(OUTSIDE_TEXT)).toBeInTheDocument()

    // Без строки-триггера закрытие возвращает фокус на заголовок страницы.
    const pageHeading = screen.getByRole('heading', {
      name: 'Отзывы',
      level: 1,
      hidden: true,
    })
    await user.click(within(dialog).getByRole('button', { name: 'Закрыть' }))

    await waitFor(() => {
      expect(screen.queryByRole('dialog')).not.toBeInTheDocument()
    })
    expect(window.location.pathname).toBe('/admin/reviews')
    await waitFor(() => {
      expect(pageHeading).toHaveFocus()
    })
  })

  it('404 отзыва показывает «Этот отзыв уже разобрали» внутри диалога и возвращает к очереди', async () => {
    const user = userEvent.setup()
    const missingId = '9e800000-0000-4000-8000-0000000000ff'
    mockAdminReviews()

    openAt(`/admin/reviews/${missingId}`)
    renderScreen()

    const dialog = await screen.findByRole('dialog', { name: 'Отзыв' })

    expect(
      await within(dialog).findByText('Этот отзыв уже разобрали')
    ).toBeInTheDocument()
    expect(
      within(dialog).getByText(
        'Возможно, его опубликовал другой администратор. Вернитесь к очереди — она обновится.'
      )
    ).toBeInTheDocument()

    await user.click(within(dialog).getByRole('button', { name: 'К очереди' }))

    await waitFor(() => {
      expect(screen.queryByRole('dialog')).not.toBeInTheDocument()
    })
    expect(window.location.pathname).toBe('/admin/reviews')
    expect(
      await screen.findByRole('link', { name: /Дмитрий К\./ })
    ).toBeInTheDocument()
  })

  it('ошибка списка не мешает открыть карточку по прямому адресу', async () => {
    mockAdminReviews({ extraDetails: [OUTSIDE] })
    server.use(
      http.get('/api/v1/admin/reviews', () =>
        HttpResponse.json(problemDetails(500), { status: 500 })
      )
    )

    openAt(`/admin/reviews/${OUTSIDE.id}`)
    renderScreen()

    const dialog = await screen.findByRole('dialog', { name: 'Отзыв' })

    expect(await within(dialog).findByText(OUTSIDE_TEXT)).toBeInTheDocument()
    expect(
      screen.getByText('Не удалось загрузить отзывы')
    ).toBeInTheDocument()
  })

  it('ошибка загрузки отзыва показывается внутри диалога, «Повторить» перечитывает карточку', async () => {
    const user = userEvent.setup()
    let failed = false

    mockAdminReviews({ extraDetails: [OUTSIDE] })
    server.use(
      http.get('/api/v1/admin/reviews/:id', () => {
        if (!failed) {
          failed = true

          return HttpResponse.json(problemDetails(500), { status: 500 })
        }

        return HttpResponse.json(OUTSIDE)
      })
    )

    openAt(`/admin/reviews/${OUTSIDE.id}`)
    renderScreen()

    const dialog = await screen.findByRole('dialog', { name: 'Отзыв' })

    expect(
      await within(dialog).findByText('Не удалось загрузить отзыв')
    ).toBeInTheDocument()
    expect(within(dialog).getByRole('alert')).toHaveTextContent(
      'Не удалось загрузить отзыв.'
    )

    await user.click(within(dialog).getByRole('button', { name: 'Повторить' }))

    expect(await within(dialog).findByText(OUTSIDE_TEXT)).toBeInTheDocument()
    expect(
      within(dialog).queryByText('Не удалось загрузить отзыв')
    ).not.toBeInTheDocument()
  })

  it('после публикации открывает следующий отзыв, возвращает фокус в карточку и показывает объявление с отменой', async () => {
    const user = userEvent.setup()
    let releasePublish: (() => void) | undefined
    const publishGate = new Promise<void>((resolve) => {
      releasePublish = resolve
    })
    const state = mockAdminReviews({
      pending: [PENDING, OTHER_PENDING],
      publicationGate: publishGate,
    })

    openAt('/admin/reviews')
    renderScreen()

    await user.click(await screen.findByRole('link', { name: /Дмитрий К\./ }))

    const dialog = await screen.findByRole('dialog', { name: 'Отзыв' })
    const detail = within(dialog).getByRole('region', { name: 'Отзыв' })

    await within(dialog).findByText(PENDING_TEXT)

    await user.click(
      within(dialog).getByRole('button', { name: 'Опубликовать' })
    )

    // Пока запрос идёт, кнопка disabled. Chromium снимает с неё фокус —
    // воспроизводим эту потерю, не дожидаясь браузера.
    expect(
      await within(dialog).findByRole('button', { name: 'Публикуем…' })
    ).toBeDisabled()
    act(() => {
      if (document.activeElement instanceof HTMLElement) {
        document.activeElement.blur()
      }
    })
    expect(document.activeElement).toBe(document.body)

    releasePublish?.()

    await waitFor(() => {
      expect(window.location.pathname).toBe(
        `/admin/reviews/${OTHER_PENDING.id}`
      )
    })
    expect(state.publishCalls).toStrictEqual([PENDING.id])
    expect(await within(dialog).findByText(OTHER_PENDING_TEXT)).toBeInTheDocument()

    expect(within(dialog).getByRole('status')).toHaveTextContent(
      'Отзыв опубликован. Рейтинг мастера пересчитан.'
    )
    expect(screen.getAllByRole('status', { hidden: true })).toHaveLength(1)

    // Фокус возвращён в карточку после disabled-кнопки.
    await waitFor(() => {
      expect(detail).toHaveFocus()
    })

    await user.click(
      within(dialog).getByRole('button', { name: 'Скрыть отзыв' })
    )

    await waitFor(() => {
      expect(within(dialog).getByRole('status')).toHaveTextContent(
        'Отзыв снова скрыт и вернулся в очередь.'
      )
    })
    expect(state.hideCalls).toStrictEqual([PENDING.id])
    await waitFor(() => {
      expect(dialog).toContainElement(
        document.activeElement instanceof HTMLElement
          ? document.activeElement
          : null
      )
    })
  })

  it('после скрытия открывает следующий опубликованный отзыв и возвращает фокус в карточку', async () => {
    const user = userEvent.setup()
    let releaseHide: (() => void) | undefined
    const hideGate = new Promise<void>((resolve) => {
      releaseHide = resolve
    })
    const state = mockAdminReviews({
      published: [PUBLISHED, OTHER_PUBLISHED],
      hideGate,
    })

    openAt('/admin/reviews?tab=published')
    renderScreen()

    await user.click(await screen.findByRole('link', { name: /Ирина В\./ }))

    const dialog = await screen.findByRole('dialog', { name: 'Отзыв' })
    const detail = within(dialog).getByRole('region', { name: 'Отзыв' })

    await within(dialog).findByText(PUBLISHED_TEXT)

    await user.click(
      within(dialog).getByRole('button', { name: 'Скрыть отзыв' })
    )

    const confirm = await screen.findByRole('dialog', {
      name: 'Скрыть отзыв?',
    })

    await user.click(
      within(confirm).getByRole('button', { name: 'Скрыть отзыв' })
    )

    expect(
      await within(dialog).findByRole('button', { name: 'Скрываем…' })
    ).toBeDisabled()
    act(() => {
      if (document.activeElement instanceof HTMLElement) {
        document.activeElement.blur()
      }
    })
    expect(document.activeElement).toBe(document.body)

    releaseHide?.()

    await waitFor(() => {
      expect(window.location.pathname).toBe(
        `/admin/reviews/${OTHER_PUBLISHED.id}`
      )
    })
    expect(window.location.search).toBe('?tab=published')
    expect(state.hideCalls).toStrictEqual([PUBLISHED.id])
    expect(
      await within(dialog).findByText(OTHER_PUBLISHED_TEXT)
    ).toBeInTheDocument()
    await waitFor(() => {
      expect(detail).toHaveFocus()
    })
    expect(within(dialog).getByRole('status')).toHaveTextContent(
      'Отзыв скрыт. Он снова в очереди модерации.'
    )
  })

  it('после ошибки действия фокус возвращается в карточку, а не остаётся в <body>', async () => {
    const user = userEvent.setup()
    let releasePublish: (() => void) | undefined
    const publishGate = new Promise<void>((resolve) => {
      releasePublish = resolve
    })

    mockAdminReviews({ pending: [PENDING, OTHER_PENDING] })
    server.use(
      http.post('/api/v1/reviews/:id/publication', async () => {
        await publishGate

        return HttpResponse.json(problemDetails(500), { status: 500 })
      })
    )

    openAt('/admin/reviews')
    renderScreen()

    await user.click(await screen.findByRole('link', { name: /Дмитрий К\./ }))

    const dialog = await screen.findByRole('dialog', { name: 'Отзыв' })
    const detail = within(dialog).getByRole('region', { name: 'Отзыв' })

    await within(dialog).findByText(PENDING_TEXT)

    await user.click(
      within(dialog).getByRole('button', { name: 'Опубликовать' })
    )

    expect(
      await within(dialog).findByRole('button', { name: 'Публикуем…' })
    ).toBeDisabled()
    act(() => {
      if (document.activeElement instanceof HTMLElement) {
        document.activeElement.blur()
      }
    })
    expect(document.activeElement).toBe(document.body)

    releasePublish?.()

    expect(await within(dialog).findByRole('alert')).toHaveTextContent(
      'Не удалось опубликовать отзыв. Попробуйте ещё раз.'
    )
    await waitFor(() => {
      expect(detail).toHaveFocus()
    })
    expect(window.location.pathname).toBe(`/admin/reviews/${PENDING.id}`)
    expect(within(dialog).getByText(PENDING_TEXT)).toBeInTheDocument()
  })

  it('не перехватывает фокус, который уже находится в диалоге, при ошибке действия', async () => {
    const user = userEvent.setup()
    let releasePublish: (() => void) | undefined
    const publishGate = new Promise<void>((resolve) => {
      releasePublish = resolve
    })

    mockAdminReviews({ pending: [PENDING, OTHER_PENDING] })
    server.use(
      http.post('/api/v1/reviews/:id/publication', async () => {
        await publishGate

        return HttpResponse.json(problemDetails(500), { status: 500 })
      })
    )

    openAt('/admin/reviews')
    renderScreen()

    await user.click(await screen.findByRole('link', { name: /Дмитрий К\./ }))

    const dialog = await screen.findByRole('dialog', { name: 'Отзыв' })

    await within(dialog).findByText(PENDING_TEXT)

    await user.click(
      within(dialog).getByRole('button', { name: 'Опубликовать' })
    )

    expect(
      await within(dialog).findByRole('button', { name: 'Публикуем…' })
    ).toBeDisabled()

    const closeButton = within(dialog).getByRole('button', {
      name: 'Закрыть',
    })
    closeButton.focus()

    releasePublish?.()

    expect(await within(dialog).findByRole('alert')).toHaveTextContent(
      'Не удалось опубликовать отзыв. Попробуйте ещё раз.'
    )
    expect(closeButton).toHaveFocus()
  })

  it('последний отзыв: после публикации диалог закрывается, объявление остаётся в списке', async () => {
    const user = userEvent.setup()
    mockAdminReviews({ pending: [PENDING] })

    openAt('/admin/reviews')
    renderScreen()

    await user.click(await screen.findByRole('link', { name: /Дмитрий К\./ }))

    const dialog = await screen.findByRole('dialog', { name: 'Отзыв' })

    await within(dialog).findByText(PENDING_TEXT)

    await user.click(
      within(dialog).getByRole('button', { name: 'Опубликовать' })
    )

    await waitFor(() => {
      expect(screen.queryByRole('dialog')).not.toBeInTheDocument()
    })
    expect(window.location.pathname).toBe('/admin/reviews')

    const status = await screen.findByRole('status')

    expect(status).toHaveTextContent(
      'Отзыв опубликован. Рейтинг мастера пересчитан.'
    )
    expect(
      within(status).getByRole('button', { name: 'Скрыть отзыв' })
    ).toBeInTheDocument()
    expect(screen.getAllByRole('status', { hidden: true })).toHaveLength(1)

    const pageHeading = screen.getByRole('heading', {
      name: 'Отзывы',
      level: 1,
    })

    await waitFor(() => {
      expect(pageHeading).toHaveFocus()
    })
  })

  it('«Пропустить» открывает следующий отзыв, а на последнем возвращает к очереди', async () => {
    const user = userEvent.setup()
    mockAdminReviews({ pending: [PENDING, OTHER_PENDING] })

    openAt('/admin/reviews')
    renderScreen()

    await user.click(await screen.findByRole('link', { name: /Дмитрий К\./ }))

    const dialog = await screen.findByRole('dialog', { name: 'Отзыв' })

    await within(dialog).findByText(PENDING_TEXT)

    await user.click(
      within(dialog).getByRole('button', { name: 'Пропустить' })
    )

    await waitFor(() => {
      expect(window.location.pathname).toBe(
        `/admin/reviews/${OTHER_PENDING.id}`
      )
    })
    expect(await within(dialog).findByText(OTHER_PENDING_TEXT)).toBeInTheDocument()

    await user.click(
      within(dialog).getByRole('button', { name: 'Пропустить' })
    )

    await waitFor(() => {
      expect(screen.queryByRole('dialog')).not.toBeInTheDocument()
    })
    expect(window.location.pathname).toBe('/admin/reviews')
    expect(await screen.findByRole('status')).toHaveTextContent(
      'Это последний отзыв в загруженной очереди.'
    )
  })

  it('подтверждение скрытия открывается поверх карточки: Escape закрывает только его, затем карточку', async () => {
    const user = userEvent.setup()
    mockAdminReviews()

    openAt('/admin/reviews?tab=published')
    renderScreen()

    const row = await screen.findByRole('link', { name: /Ирина В\./ })

    await user.click(row)

    const dialog = await screen.findByRole('dialog', { name: 'Отзыв' })

    await within(dialog).findByText(PUBLISHED_TEXT)

    const hideButton = within(dialog).getByRole('button', {
      name: 'Скрыть отзыв',
    })

    await user.click(hideButton)

    const confirm = await screen.findByRole('dialog', {
      name: 'Скрыть отзыв?',
    })

    expect(
      within(confirm).getByText(
        'Отзыв исчезнет с карточки мастера, рейтинг пересчитается. Вернуть отзыв можно в любой момент — он появится в очереди модерации.'
      )
    ).toBeInTheDocument()

    await user.keyboard('{Escape}')

    await waitFor(() => {
      expect(
        screen.queryByRole('dialog', { name: 'Скрыть отзыв?' })
      ).not.toBeInTheDocument()
    })
    expect(screen.getByRole('dialog', { name: 'Отзыв' })).toBeInTheDocument()
    await waitFor(() => {
      expect(hideButton).toHaveFocus()
    })

    await user.keyboard('{Escape}')

    await waitFor(() => {
      expect(screen.queryByRole('dialog')).not.toBeInTheDocument()
    })
    expect(window.location.pathname).toBe('/admin/reviews')
    expect(window.location.search).toBe('?tab=published')
    await waitFor(() => {
      expect(row).toHaveFocus()
    })
  })

  it('ошибка тихого обновления списка при открытой карточке показывается в диалоге, а после закрытия — в списке', async () => {
    vi.useFakeTimers()

    mockAdminReviews()
    openAt(`/admin/reviews/${PENDING.id}`)
    renderScreen()

    // Первая загрузка списка и карточки; эффект автообновления подписывается
    // на интервал только при готовом списке.
    await act(async () => {
      await vi.advanceTimersByTimeAsync(0)
    })

    const dialog = screen.getByRole('dialog', { name: 'Отзыв' })

    expect(within(dialog).getByText(PENDING_TEXT)).toBeInTheDocument()
    expect(
      screen.getByRole('link', { name: /Дмитрий К\./, hidden: true })
    ).toBeInTheDocument()

    // Следующие тихие обновления списка падают: строки остаются, а ошибка
    // должна быть видна внутри инертного фона — то есть в диалоге.
    server.use(
      http.get('/api/v1/admin/reviews', () =>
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

    expect(alert).toHaveTextContent('Не удалось загрузить отзывы.')
    // Фон под модалкой скрыт от скринридера, поэтому проверяем весь DOM:
    // второго экземпляра того же alert быть не должно.
    expect(screen.getAllByRole('alert', { hidden: true })).toStrictEqual([alert])

    fireEvent.click(within(dialog).getByRole('button', { name: 'Закрыть' }))

    await act(async () => {
      await vi.advanceTimersByTimeAsync(0)
    })

    expect(screen.queryByRole('dialog')).not.toBeInTheDocument()
    expect(screen.getByRole('alert')).toHaveTextContent(
      'Не удалось загрузить отзывы.'
    )
    expect(screen.getAllByRole('alert', { hidden: true })).toHaveLength(1)
  })

  it('через период опроса перечитывает очередь', async () => {
    vi.useFakeTimers()
    const state = mockAdminReviews()

    openAt('/admin/reviews')
    render(
      <StrictMode>
        <AdminReviewsRoute />
      </StrictMode>
    )

    // Первая загрузка; StrictMode может дать два запроса, поэтому сравниваем
    // с исходным числом, а не с единицей.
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
