import { act, fireEvent, render, screen, waitFor, within } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import { http, HttpResponse } from 'msw'
import { afterEach, describe, expect, it, vi } from 'vitest'

import { BarbersScreen } from '@/components/admin/barbers-screen'
import { AUTO_REFRESH_INTERVAL_MS } from '@/hooks/use-auto-refresh'
import type { AdminBarber, AdminBarberDetail } from '@/lib/admin-barbers'
import { parseAdminPath } from '@/lib/admin-path'
import type { PortfolioPhoto } from '@/lib/portfolio-photos'
import { useLocation } from '@/lib/router'
import { noContent, problemDetails } from '@/test/msw/handlers'
import { server } from '@/test/msw/server'

/**
 * Экран барберов: список всегда на месте, карточка — в модальном диалоге.
 *
 * Сеть — только MSW на границе HTTP. Сценарии: выбор строки кладёт id в путь,
 * прямое открытие показывает карточку, закрытие убирает id и возвращает фокус,
 * а объявление с отменой остаётся доступным, пока фон недоступен.
 */

const VERIFIED: AdminBarber = {
  id: '9e800000-0000-4000-8000-000000000001',
  displayName: 'Артём Соколов',
  email: 'artem@barbersearch.test',
  avatarUrl: null,
  isAvatarBlocked: false,
  avatarModerationStatus: 'Approved',
  grade: 'ArtDirector',
  rating: 4.5,
  reviewsCount: 29,
  isActive: true,
  isVerified: true,
  createdAt: '2026-09-28T15:12:00+00:00',
  updatedAt: '2026-11-02T10:53:00+00:00',
}

const PENDING: AdminBarber = {
  ...VERIFIED,
  id: '9e800000-0000-4000-8000-000000000002',
  displayName: 'Иван Петров',
  email: 'ivan@barbersearch.test',
  grade: 'MiddleBarber',
  rating: null,
  reviewsCount: 0,
  isVerified: false,
}

/** В фикстурах нет скрытых профилей: очередь «Скрытые» пуста, как на скриншоте. */
const ROWS = [VERIFIED, PENDING]

/** Портфолио админской карточки: один опубликованный кадр, который можно скрыть. */
const PHOTO: PortfolioPhoto = {
  id: '9e200000-0000-4000-8000-000000000001',
  url: '/api/media/portfolio/9e800000-0000-4000-8000-000000000001/9e200000000040008000000000000001.jpg',
  thumbnailUrl: null,
  description: 'Стрижка',
  sortOrder: 0,
  isPublished: true,
  isBlocked: false,
  moderationStatus: 'Approved',
  rejectionReason: null,
}

function toDetail(row: AdminBarber): AdminBarberDetail {
  return {
    ...row,
    userId: `9e800000-0000-4000-8000-00000000000${row.id.at(-1)}`,
    phoneNumber: null,
    avatarUrl: null,
    avatarRejectionReason: null,
    bio: null,
    yearsOfExperience: 5,
    readiness: {
      isProfileFilled: false,
      isEmailVerified: true,
      servicesCount: 0,
      salonsCount: 0,
      scheduleDaysCount: 0,
      photosCount: 0,
    },
    photos: [],
  }
}

/** Ответы списка по `status`/`search` и карточки по id; запросы пишутся для отладки. */
function mockAdminBarbers() {
  const listRequests: URLSearchParams[] = []
  const detailRequests: string[] = []

  server.use(
    http.get('/api/v1/admin/barbers', ({ request }) => {
      const params = new URL(request.url).searchParams
      const status = params.get('status')
      const search = (params.get('search') ?? '').toLowerCase()

      listRequests.push(params)

      const matching = ROWS.filter((row) => {
        if (status === 'pending' && row.isVerified) {
          return false
        }

        if (status === 'hidden' && row.isActive) {
          return false
        }

        return (
          search === '' ||
          `${row.displayName} ${row.email}`.toLowerCase().includes(search)
        )
      })

      return HttpResponse.json({ items: matching, nextCursor: null })
    }),
    http.get('/api/v1/admin/barbers/:id', ({ params }) => {
      const id = String(params.id)
      const row = ROWS.find((item) => item.id === id)

      detailRequests.push(id)

      return row
        ? HttpResponse.json(toDetail(row))
        : new HttpResponse(null, { status: 404 })
    })
  )

  return { listRequests, detailRequests }
}

/** Повторяет разбор адреса из `AdminPage`: экран получает фильтр и id из URL. */
function AdminBarbersRoute() {
  const location = useLocation()
  const index = location.indexOf('?')
  const pathname = index === -1 ? location : location.slice(0, index)
  const search = index === -1 ? '' : location.slice(index)
  const route = parseAdminPath(pathname, search)

  return route.kind === 'barbers' ? (
    <BarbersScreen barberId={route.barberId} status={route.status} />
  ) : null
}

function openAt(address: string) {
  window.history.replaceState(null, '', address)
}

function renderScreen() {
  return render(<AdminBarbersRoute />)
}

/** Ссылка строки в таблице: на десктопе она одна на барбера, на телефоне — карточка. */
async function findTableRow(name: RegExp) {
  const table = await screen.findByRole('table')

  return within(table).findByRole('link', { name })
}

describe('BarbersScreen', () => {
  afterEach(() => {
    vi.useRealTimers()
  })

  it('список виден на всю ширину, карточка сама не открывается', async () => {
    const { detailRequests } = mockAdminBarbers()

    openAt('/admin/barbers?status=all')
    renderScreen()

    expect(
      await screen.findByRole('heading', { name: 'Мастера', level: 1 })
    ).toBeInTheDocument()

    const row = await findTableRow(/Артём Соколов/)

    expect(row).toHaveAttribute(
      'href',
      `/admin/barbers/${VERIFIED.id}?status=all`
    )
    // Имя строки собирается из видимых ячеек, а не только из имени в ссылке.
    expect(row).toHaveAccessibleName(/Арт-директор/)
    expect(row).toHaveAccessibleName(/29 отзывов/)
    expect(row).toHaveAccessibleName(/Подтверждён/)

    // Даём эффектам шанс сработать после загрузки списка.
    await act(async () => {
      await new Promise((resolve) => setTimeout(resolve, 20))
    })

    expect(window.location.pathname).toBe('/admin/barbers')
    expect(window.location.search).toBe('?status=all')
    expect(screen.queryByRole('dialog')).not.toBeInTheDocument()
    expect(screen.queryByText('Выберите мастера')).not.toBeInTheDocument()
    expect(detailRequests).toStrictEqual([])
  })

  it('строка открывает диалог, «Закрыть» и Escape убирают id и возвращают фокус', async () => {
    const user = userEvent.setup()
    const { detailRequests } = mockAdminBarbers()

    openAt('/admin/barbers?status=all')
    renderScreen()

    const row = await findTableRow(/Артём Соколов/)

    await user.click(row)

    const dialog = await screen.findByRole('dialog', { name: 'Мастер' })
    const detail = await within(dialog).findByRole('region', {
      name: VERIFIED.displayName,
    })

    expect(
      within(detail).getByRole('heading', {
        name: VERIFIED.displayName,
        level: 2,
      })
    ).toBeInTheDocument()
    expect(window.location.pathname).toBe(`/admin/barbers/${VERIFIED.id}`)
    expect(window.location.search).toBe('?status=all')
    expect(detailRequests).toContain(VERIFIED.id)
    expect(row).toHaveAttribute('aria-current', 'true')
    // Список остаётся в DOM под диалогом, но скрыт от скринридера.
    expect(
      screen.getByRole('heading', { name: 'Мастера', level: 1, hidden: true })
    ).toBeInTheDocument()

    await user.click(within(dialog).getByRole('button', { name: 'Закрыть' }))

    await waitFor(() => {
      expect(screen.queryByRole('dialog')).not.toBeInTheDocument()
    })
    expect(window.location.pathname).toBe('/admin/barbers')
    expect(window.location.search).toBe('?status=all')
    await waitFor(() => {
      expect(row).toHaveFocus()
    })

    // Второе открытие закрываем с клавиатуры: результат тот же.
    await user.click(row)

    await screen.findByRole('dialog', { name: 'Мастер' })
    expect(window.location.pathname).toBe(`/admin/barbers/${VERIFIED.id}`)

    await user.keyboard('{Escape}')

    await waitFor(() => {
      expect(screen.queryByRole('dialog')).not.toBeInTheDocument()
    })
    expect(window.location.pathname).toBe('/admin/barbers')
    expect(window.location.search).toBe('?status=all')
    await waitFor(() => {
      expect(row).toHaveFocus()
    })
  })

  it('прямой заход открывает диалог: загрузка внутри него, закрытие возвращает фокус на заголовок', async () => {
    const user = userEvent.setup()
    let releaseDetail: (() => void) | undefined
    const detailGate = new Promise<void>((resolve) => {
      releaseDetail = resolve
    })

    mockAdminBarbers()
    server.use(
      http.get('/api/v1/admin/barbers/:id', async () => {
        await detailGate

        return HttpResponse.json(toDetail(VERIFIED))
      })
    )

    openAt(`/admin/barbers/${VERIFIED.id}?status=all`)
    renderScreen()

    // Диалог появляется сразу по id из пути, ещё до ответа карточки.
    const dialog = await screen.findByRole('dialog', { name: 'Мастер' })

    expect(within(dialog).getByRole('status')).toHaveTextContent(
      'Загружаем профиль мастера…'
    )
    expect(
      within(dialog).queryByRole('heading', {
        name: VERIFIED.displayName,
        level: 2,
      })
    ).not.toBeInTheDocument()
    expect(
      await screen.findByRole('heading', {
        name: 'Мастера',
        level: 1,
        hidden: true,
      })
    ).toBeInTheDocument()

    releaseDetail?.()

    const detail = await within(dialog).findByRole('region', {
      name: VERIFIED.displayName,
    })

    expect(
      within(detail).getByRole('heading', {
        name: VERIFIED.displayName,
        level: 2,
      })
    ).toBeInTheDocument()
    // Возврат к списку теперь только у диалога: своей кнопки «Назад» в карточке нет.
    expect(
      within(detail).queryByRole('button', { name: 'Назад' })
    ).not.toBeInTheDocument()
    expect(document.getElementById('barber-detail')).not.toBeNull()

    // Без строки-триггера закрытие возвращает фокус на заголовок страницы.
    const pageHeading = screen.getByRole('heading', {
      name: 'Мастера',
      level: 1,
      hidden: true,
    })

    await user.click(within(dialog).getByRole('button', { name: 'Закрыть' }))

    await waitFor(() => {
      expect(screen.queryByRole('dialog')).not.toBeInTheDocument()
    })
    expect(window.location.pathname).toBe('/admin/barbers')
    expect(window.location.search).toBe('?status=all')
    await waitFor(() => {
      expect(pageHeading).toHaveFocus()
    })
  })

  it('неизвестный профиль: «не найден» внутри диалога, «К списку» закрывает его', async () => {
    const user = userEvent.setup()
    const unknownId = '9e800000-0000-4000-8000-000000000099'

    mockAdminBarbers()
    openAt(`/admin/barbers/${unknownId}?status=all`)
    renderScreen()

    const dialog = await screen.findByRole('dialog', { name: 'Мастер' })

    expect(
      await within(dialog).findByText('Профиль не найден')
    ).toBeInTheDocument()

    await user.click(within(dialog).getByRole('button', { name: 'К списку' }))

    await waitFor(() => {
      expect(screen.queryByRole('dialog')).not.toBeInTheDocument()
    })
    expect(window.location.pathname).toBe('/admin/barbers')
    expect(window.location.search).toBe('?status=all')
  })

  it('профиль вне загруженной страницы читается по прямому id', async () => {
    mockAdminBarbers()
    openAt(`/admin/barbers/${VERIFIED.id}`)
    renderScreen()

    const dialog = await screen.findByRole('dialog', { name: 'Мастер' })

    expect(
      await within(dialog).findByRole('region', {
        name: VERIFIED.displayName,
      })
    ).toBeInTheDocument()
    // Очередь «На проверке» не содержит подтверждённый профиль, но карточка
    // открыта по id из пути и не зависит от загруженной страницы списка.
    expect(
      (await screen.findAllByRole('link', {
        name: /Иван Петров/,
        hidden: true,
      })).length
    ).toBeGreaterThan(0)
    expect(
      screen.queryAllByRole('link', {
        name: /Артём Соколов/,
        hidden: true,
      })
    ).toHaveLength(0)
  })

  it('ошибка загрузки карточки показывается внутри диалога, «Повторить» перечитывает её', async () => {
    const user = userEvent.setup()
    let failed = false

    mockAdminBarbers()
    server.use(
      http.get('/api/v1/admin/barbers/:id', () => {
        if (!failed) {
          failed = true

          return HttpResponse.json(problemDetails(500), { status: 500 })
        }

        return HttpResponse.json(toDetail(VERIFIED))
      })
    )

    openAt(`/admin/barbers/${VERIFIED.id}?status=all`)
    renderScreen()

    const dialog = await screen.findByRole('dialog', { name: 'Мастер' })

    expect(
      await within(dialog).findByText('Не удалось загрузить профиль')
    ).toBeInTheDocument()
    expect(within(dialog).getByRole('alert')).toBeInTheDocument()

    await user.click(within(dialog).getByRole('button', { name: 'Повторить' }))

    expect(
      await within(dialog).findByRole('heading', {
        name: VERIFIED.displayName,
        level: 2,
      })
    ).toBeInTheDocument()
    expect(
      within(dialog).queryByText('Не удалось загрузить профиль')
    ).not.toBeInTheDocument()
  })

  it('смена фильтра меняет выборку и не оставляет открытую карточку', async () => {
    const user = userEvent.setup()
    const { detailRequests } = mockAdminBarbers()

    openAt('/admin/barbers?status=all')
    renderScreen()

    expect(await findTableRow(/Артём Соколов/)).toBeInTheDocument()

    await user.click(screen.getByRole('button', { name: 'Скрытые' }))

    expect(await screen.findByText('Скрытых профилей нет')).toBeInTheDocument()
    expect(window.location.pathname).toBe('/admin/barbers')
    expect(window.location.search).toBe('?status=hidden')
    expect(screen.queryByRole('dialog')).not.toBeInTheDocument()
    expect(
      screen.queryByText('В загруженной странице нет мастеров.')
    ).not.toBeInTheDocument()
    expect(detailRequests).toStrictEqual([])
  })

  it('применённый поиск сужает список и не открывает карточку', async () => {
    const user = userEvent.setup()
    const { detailRequests } = mockAdminBarbers()

    openAt('/admin/barbers?status=all')
    renderScreen()

    expect(await findTableRow(/Артём Соколов/)).toBeInTheDocument()

    await user.type(
      screen.getByRole('searchbox', { name: 'Поиск по имени или email' }),
      'Иван'
    )

    await waitFor(() => {
      expect(
        screen.queryAllByRole('link', { name: /Артём Соколов/ })
      ).toHaveLength(0)
      expect(
        screen.getAllByRole('link', { name: /Иван Петров/ }).length
      ).toBeGreaterThan(0)
    })
    expect(window.location.pathname).toBe('/admin/barbers')
    expect(window.location.search).toBe('?status=all')
    expect(screen.queryByRole('dialog')).not.toBeInTheDocument()
    expect(detailRequests).toStrictEqual([])
  })

  it('смена фильтра и применённый поиск закрывают открытую карточку через путь', async () => {
    mockAdminBarbers()
    openAt(`/admin/barbers/${VERIFIED.id}?status=all`)
    const view = renderScreen()

    await screen.findByRole('dialog', { name: 'Мастер' })

    // Пока диалог открыт, фон недоступен; сценарий проверяет путь экрана, когда
    // выборка меняется под открытой карточкой (например, отложенный поиск).
    fireEvent.click(
      screen.getByRole('button', { name: 'Скрытые', hidden: true })
    )

    await waitFor(() => {
      expect(screen.queryByRole('dialog')).not.toBeInTheDocument()
    })
    expect(window.location.pathname).toBe('/admin/barbers')
    expect(window.location.search).toBe('?status=hidden')
    view.unmount()

    mockAdminBarbers()
    openAt(`/admin/barbers/${VERIFIED.id}?status=all`)
    renderScreen()

    const dialog = await screen.findByRole('dialog', { name: 'Мастер' })

    await within(dialog).findByRole('heading', {
      name: VERIFIED.displayName,
      level: 2,
    })

    fireEvent.change(
      screen.getByRole('searchbox', {
        name: 'Поиск по имени или email',
        hidden: true,
      }),
      { target: { value: 'Иван' } }
    )

    await waitFor(
      () => {
        expect(screen.queryByRole('dialog')).not.toBeInTheDocument()
      },
      { timeout: 2000 }
    )
    expect(window.location.pathname).toBe('/admin/barbers')
    expect(window.location.search).toBe('?status=all')
    expect(await findTableRow(/Иван Петров/)).toBeInTheDocument()
  })

  it('объявление и отмена доступны внутри открытого диалога', async () => {
    const user = userEvent.setup()
    let isVerified = false
    let verifyCalls = 0
    let unverifyCalls = 0

    mockAdminBarbers()
    server.use(
      http.get('/api/v1/admin/barbers/:id', ({ params }) => {
        const row = ROWS.find((item) => item.id === params.id)

        if (!row) {
          return new HttpResponse(null, { status: 404 })
        }

        return HttpResponse.json({
          ...toDetail(row),
          isVerified: row.id === PENDING.id ? isVerified : row.isVerified,
        })
      }),
      http.post('/api/v1/barber-profiles/:id/verification', () => {
        verifyCalls += 1
        isVerified = true

        return noContent()
      }),
      http.delete('/api/v1/barber-profiles/:id/verification', () => {
        unverifyCalls += 1
        isVerified = false

        return noContent()
      })
    )

    openAt(`/admin/barbers/${PENDING.id}?status=all`)
    renderScreen()

    const dialog = await screen.findByRole('dialog', { name: 'Мастер' })
    const detail = await within(dialog).findByRole('region', {
      name: PENDING.displayName,
    })

    await user.click(
      within(detail).getByRole('button', { name: 'Подтвердить' })
    )

    const announcement = await within(dialog).findByRole('status')

    expect(announcement).toHaveTextContent(
      'Профиль «Иван Петров» подтверждён и появился в поиске.'
    )
    expect(verifyCalls).toBe(1)

    const undo = within(announcement).getByRole('button', {
      name: 'Снять подтверждение',
    })

    await waitFor(() => {
      expect(undo).toBeEnabled()
    })
    await user.click(undo)

    await waitFor(() => {
      expect(unverifyCalls).toBe(1)
    })
    expect(await within(dialog).findByRole('status')).toHaveTextContent(
      'Подтверждение снято: профиль «Иван Петров» больше не в поиске.'
    )
  })

  it('блокировка фото: alertdialog, вызов и бейдж «Скрыто администратором»', async () => {
    const user = userEvent.setup()
    let isBlocked = false
    let blockCalls = 0

    mockAdminBarbers()
    server.use(
      http.get('/api/v1/admin/barbers/:id', ({ params }) => {
        const row = ROWS.find((item) => item.id === params.id)

        return row
          ? HttpResponse.json({
              ...toDetail(row),
              photos: [{ ...PHOTO, isBlocked }],
            })
          : new HttpResponse(null, { status: 404 })
      }),
      http.post(
        `/api/v1/barber-profiles/${VERIFIED.id}/photos/${PHOTO.id}/block`,
        () => {
          blockCalls += 1
          isBlocked = true

          return new HttpResponse(null, { status: 204 })
        }
      )
    )

    openAt(`/admin/barbers/${VERIFIED.id}?status=all`)
    renderScreen()

    const dialog = await screen.findByRole('dialog', { name: 'Мастер' })

    expect(await within(dialog).findByText('Опубликовано')).toBeInTheDocument()

    await user.click(
      within(dialog).getByRole('button', { name: 'Скрыть: Стрижка' })
    )

    const confirm = screen.getByRole('alertdialog')

    expect(
      within(confirm).getByText(
        'Фото исчезнет с публичной карточки. Мастер не сможет вернуть его сам.'
      )
    ).toBeInTheDocument()

    await user.click(within(confirm).getByRole('button', { name: 'Скрыть' }))

    expect(
      await within(dialog).findByText('Скрыто администратором')
    ).toBeInTheDocument()
    expect(blockCalls).toBe(1)
    expect(
      within(dialog).getByRole('button', { name: 'Разблокировать: Стрижка' })
    ).toBeInTheDocument()

    const announcement = await within(dialog).findByText(
      'Фото скрыто: его больше нет на публичной карточке.'
    )

    expect(announcement.closest('[role="status"]')).not.toBeNull()
  })

  it('скрытие аватара идёт по userId владельца и обновляет карточку', async () => {
    const user = userEvent.setup()
    const ownerId = toDetail(VERIFIED).userId
    const avatarUrl =
      '/api/media/avatars/9e800000-0000-4000-8000-000000000001/0192f0c4e5b67c8d9a0b1c2d3e4f5a6b.jpg'
    let isBlocked = false
    let blockCalls = 0
    let requestedUserId = ''

    mockAdminBarbers()
    server.use(
      http.get('/api/v1/admin/barbers/:id', ({ params }) => {
        const row = ROWS.find((item) => item.id === params.id)

        return row
          ? HttpResponse.json({
              ...toDetail(row),
              avatarUrl,
              isAvatarBlocked: row.id === VERIFIED.id ? isBlocked : false,
            })
          : new HttpResponse(null, { status: 404 })
      }),
      http.post('/api/v1/admin/users/:userId/avatar/block', ({ params }) => {
        blockCalls += 1
        requestedUserId = String(params.userId)
        isBlocked = true

        return new HttpResponse(null, { status: 204 })
      })
    )

    openAt(`/admin/barbers/${VERIFIED.id}?status=all`)
    renderScreen()

    const dialog = await screen.findByRole('dialog', { name: 'Мастер' })
    const card = await within(dialog).findByRole('region', {
      name: VERIFIED.displayName,
    })

    await user.click(
      within(card).getByRole('button', { name: 'Скрыть фото' })
    )

    const confirm = screen.getByRole('alertdialog')

    await user.click(
      within(confirm).getByRole('button', { name: 'Скрыть фото' })
    )

    await waitFor(() => {
      expect(within(card).getByText('Фото скрыто')).toBeInTheDocument()
    })
    expect(blockCalls).toBe(1)
    // Аватар принадлежит владельцу профиля, а не профилю барбера.
    expect(requestedUserId).toBe(ownerId)
    expect(
      within(card).getByRole('button', { name: 'Вернуть фото' })
    ).toBeInTheDocument()

    const announcement = await within(dialog).findByText(
      'Фото скрыто: его больше нет в публичных местах.'
    )

    expect(announcement.closest('[role="status"]')).not.toBeNull()
  })

  it('ошибка тихого обновления списка при открытой карточке показывается в диалоге, а после закрытия — в списке', async () => {
    vi.useFakeTimers()

    mockAdminBarbers()
    openAt(`/admin/barbers/${PENDING.id}`)
    renderScreen()

    // Первая загрузка списка и карточки; эффект автообновления подписывается
    // на интервал только при готовом списке.
    await act(async () => {
      await vi.advanceTimersByTimeAsync(0)
    })

    const dialog = screen.getByRole('dialog', { name: 'Мастер' })

    expect(
      within(dialog).getByRole('region', { name: PENDING.displayName })
    ).toBeInTheDocument()
    expect(screen.getByRole('table', { hidden: true })).toBeInTheDocument()

    // Следующие тихие обновления списка падают: строки остаются, а ошибка
    // должна быть видна внутри инертного фона — то есть в диалоге.
    server.use(
      http.get('/api/v1/admin/barbers', () =>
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

    expect(alert).toHaveTextContent('Не удалось загрузить мастеров.')
    // Фон под модалкой скрыт от скринридера, поэтому проверяем весь DOM:
    // второго экземпляра того же alert быть не должно.
    expect(screen.getAllByRole('alert', { hidden: true })).toStrictEqual([alert])

    fireEvent.click(within(dialog).getByRole('button', { name: 'Закрыть' }))

    await act(async () => {
      await vi.advanceTimersByTimeAsync(0)
    })

    expect(screen.queryByRole('dialog')).not.toBeInTheDocument()
    expect(screen.getByRole('alert')).toHaveTextContent(
      'Не удалось загрузить мастеров.'
    )
    expect(screen.getAllByRole('alert', { hidden: true })).toHaveLength(1)
  })

  it('через период опроса перечитывает очередь и открытую карточку', async () => {
    vi.useFakeTimers()
    const { listRequests, detailRequests } = mockAdminBarbers()

    openAt(`/admin/barbers/${VERIFIED.id}?status=all`)
    renderScreen()

    await act(async () => {
      await vi.advanceTimersByTimeAsync(0)
    })
    const initialList = listRequests.length
    const initialDetail = detailRequests.length

    expect(initialList).toBeGreaterThanOrEqual(1)
    expect(initialDetail).toBeGreaterThanOrEqual(1)

    await act(async () => {
      await vi.advanceTimersByTimeAsync(AUTO_REFRESH_INTERVAL_MS)
    })
    await act(async () => {
      await vi.advanceTimersByTimeAsync(0)
    })

    expect(listRequests).toHaveLength(initialList + 1)
    expect(detailRequests.length).toBeGreaterThan(initialDetail)
  })
})
