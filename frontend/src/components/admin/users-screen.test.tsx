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

import { UsersScreen } from '@/components/admin/users-screen'
import { AUTO_REFRESH_INTERVAL_MS } from '@/hooks/use-auto-refresh'
import {
  SessionContext,
  type SessionContextValue,
} from '@/hooks/use-session'
import type { AdminUserDetail, AdminUserRow } from '@/lib/admin-users'
import { parseAdminPath } from '@/lib/admin-path'
import type { SessionUser } from '@/lib/auth'
import { useLocation } from '@/lib/router'
import { problemDetails } from '@/test/msw/handlers'
import { server } from '@/test/msw/server'

/**
 * Экран «Пользователи»: список, карточка в модальном диалоге, автообновление.
 *
 * Список занимает всю ширину, а карточка открывается диалогом по клику на
 * строку-ссылку или по прямой ссылке. Сеть — только MSW на границе HTTP;
 * `matchMedia` больше не участвует: экран не зависит от ширины экрана.
 */

const USER_ID = '9e000000-0000-4000-8000-000000000101'
const OTHER_ID = '9e000000-0000-4000-8000-000000000102'

/**
 * Строка списка и карточка — один и тот же аккаунт.
 *
 * Фикстура минимальна, но проходит строгие `isAdminUserPage`/`isAdminUser`:
 * битое поле превратило бы экран в его error-состояние, а не в список.
 */
const ROW: AdminUserRow = {
  id: USER_ID,
  email: 'anna@barbersearch.test',
  firstName: 'Анна',
  lastName: 'Иванова',
  avatarUrl: null,
  isAvatarBlocked: false,
  avatarModerationStatus: 'Approved',
  role: 'Customer',
  isActive: true,
  isEmailVerified: true,
  isPhoneVerified: false,
  barberProfileId: null,
  lastLoginAt: null,
  createdAt: '2026-10-01T10:00:00+00:00',
}

const OTHER_ROW: AdminUserRow = {
  ...ROW,
  id: OTHER_ID,
  email: 'boris@barbersearch.test',
  firstName: 'Борис',
  lastName: 'Петров',
  role: 'Barber',
}

const DETAIL: AdminUserDetail = {
  ...ROW,
  phoneNumber: null,
  avatarRejectionReason: null,
  barberProfile: null,
  lockoutEnd: null,
  failedLoginAttempts: 0,
  consentPolicyVersion: null,
  consentedAt: null,
  updatedAt: '2026-10-01T10:00:00+00:00',
}

const ADMIN: SessionUser = {
  id: '55555555-5555-4555-8555-555555555555',
  email: 'admin@barbersearch.test',
  role: 'Admin',
  barberProfileId: null,
  isEmailVerified: true,
}

const session: SessionContextValue = {
  status: 'authenticated',
  user: ADMIN,
  signIn: async () => ADMIN,
  signOut: async () => {},
  retrySession: () => {},
}

/** Запросы списка, карточки и действий по отдельности. */
type RecordedRequests = {
  list: string[]
  detail: string[]
  block: string[]
  unblock: string[]
}

/**
 * Мутируемое «серверное» состояние списка и карточки.
 *
 * `rows` по умолчанию — `[ROW]`, `detail` — `DETAIL`; `detailGate` позволяет
 * задержать ответ карточки и проверить загрузку внутри диалога.
 */
function mockUsers(
  options: {
    rows?: AdminUserRow[]
    detail?: AdminUserDetail | null
    detailGate?: Promise<void>
  } = {}
): RecordedRequests {
  const requests: RecordedRequests = {
    list: [],
    detail: [],
    block: [],
    unblock: [],
  }
  const rows = options.rows ?? [ROW]
  const detail = options.detail === undefined ? DETAIL : options.detail

  server.use(
    http.get('/api/v1/admin/users', ({ request }) => {
      requests.list.push(request.url)

      return HttpResponse.json({ items: rows, nextCursor: null })
    }),
    http.get('/api/v1/admin/users/:id', async ({ request, params }) => {
      requests.detail.push(request.url)

      if (options.detailGate) {
        await options.detailGate
      }

      if (detail === null) {
        return HttpResponse.json(
          problemDetails(404, { errorCodes: ['admin.users.notFound'] }),
          { status: 404 }
        )
      }

      return HttpResponse.json({ ...detail, id: String(params.id) })
    }),
    http.delete('/api/v1/users/:id/activation', ({ params }) => {
      requests.block.push(String(params.id))

      return new HttpResponse(null, { status: 204 })
    }),
    http.post('/api/v1/users/:id/activation', ({ params }) => {
      requests.unblock.push(String(params.id))

      return new HttpResponse(null, { status: 204 })
    })
  )

  return requests
}

/** Повторяет разбор адреса из `AdminPage`: экран получает id из URL. */
function AdminUsersRoute() {
  const location = useLocation()
  const index = location.indexOf('?')
  const pathname = index === -1 ? location : location.slice(0, index)
  const search = index === -1 ? '' : location.slice(index)
  const route = parseAdminPath(pathname, search)

  return route.kind === 'users' ? <UsersScreen userId={route.userId} /> : null
}

function openAt(address: string) {
  window.history.replaceState(null, '', address)
}

function renderScreen() {
  return render(
    <SessionContext.Provider value={session}>
      <AdminUsersRoute />
    </SessionContext.Provider>
  )
}

/** Прокручивает время опроса и даёт MSW завершить начатые запросы. */
async function tick(ms = AUTO_REFRESH_INTERVAL_MS): Promise<void> {
  await act(async () => {
    await vi.advanceTimersByTimeAsync(ms)
  })
}

/** Скрытость вкладки: jsdom по умолчанию считает документ видимым. */
function setVisibility(state: 'visible' | 'hidden'): void {
  Object.defineProperty(document, 'visibilityState', {
    configurable: true,
    get: () => state,
  })
  document.dispatchEvent(new Event('visibilitychange'))
}

beforeEach(() => {
  openAt('/admin/users')
})

afterEach(() => {
  vi.useRealTimers()
  // Удаляем собственный геттер — возвращается настоящий из прототипа jsdom.
  Reflect.deleteProperty(document, 'visibilityState')
})

describe('UsersScreen: список и карточка в диалоге', () => {
  it('показывает список и фильтры на любой ширине, строки — ссылки на карточку', async () => {
    const requests = mockUsers({ rows: [ROW, OTHER_ROW] })

    renderScreen()

    expect(
      await screen.findByRole('heading', { name: 'Пользователи', level: 1 })
    ).toBeInTheDocument()
    expect(
      screen.getByRole('group', { name: 'Статус пользователей' })
    ).toBeInTheDocument()
    expect(
      screen.getByRole('group', { name: 'Роль пользователей' })
    ).toBeInTheDocument()
    expect(
      screen.getByLabelText('Поиск по имени или email')
    ).toBeInTheDocument()

    const anna = await screen.findByRole('link', { name: /Анна Иванова/ })

    expect(anna).toHaveAttribute('href', `/admin/users/${USER_ID}`)
    expect(anna).not.toHaveAttribute('aria-label')
    expect(anna).not.toHaveAttribute('aria-current')
    expect(anna).toHaveTextContent('anna@barbersearch.test')

    const boris = screen.getByRole('link', { name: /Борис Петров/ })

    expect(boris).toHaveAttribute('href', `/admin/users/${OTHER_ID}`)
    expect(
      screen.queryByRole('button', { name: /Анна Иванова/ })
    ).not.toBeInTheDocument()

    // Первая строка сама не открывается: диалога, запроса карточки и заглушки нет.
    await act(async () => {
      await new Promise((resolve) => setTimeout(resolve, 20))
    })
    expect(window.location.pathname).toBe('/admin/users')
    expect(screen.queryByRole('dialog')).not.toBeInTheDocument()
    expect(
      screen.queryByRole('heading', { name: 'Анна Иванова', level: 2 })
    ).not.toBeInTheDocument()
    expect(screen.queryByText('Выберите пользователя')).not.toBeInTheDocument()
    expect(requests.detail).toStrictEqual([])
  })

  it('строка открывает диалог; «Закрыть» и Escape убирают id и возвращают фокус на строку', async () => {
    const user = userEvent.setup()

    mockUsers()
    renderScreen()

    const row = await screen.findByRole('link', { name: /Анна Иванова/ })

    expect(row).toHaveAttribute('href', `/admin/users/${USER_ID}`)

    await user.click(row)

    const dialog = await screen.findByRole('dialog', {
      name: 'Пользователь',
    })

    expect(
      await within(dialog).findByRole('heading', {
        name: 'Анна Иванова',
        level: 2,
      })
    ).toBeInTheDocument()
    expect(
      within(dialog).getAllByText('anna@barbersearch.test').length
    ).toBeGreaterThan(0)
    expect(window.location.pathname).toBe(`/admin/users/${USER_ID}`)
    expect(row).toHaveAttribute('aria-current', 'page')

    // Список остаётся на странице под модальным диалогом: фон скрыт от
    // скринридера, поэтому проверяем присутствие через `hidden: true`.
    expect(
      screen.getByRole('heading', { name: 'Пользователи', level: 1, hidden: true })
    ).toBeInTheDocument()
    expect(
      screen.getByRole('link', { name: /Анна Иванова/, hidden: true })
    ).toHaveAttribute('href', `/admin/users/${USER_ID}`)

    await user.click(within(dialog).getByRole('button', { name: 'Закрыть' }))

    await waitFor(() => {
      expect(screen.queryByRole('dialog')).not.toBeInTheDocument()
    })
    expect(window.location.pathname).toBe('/admin/users')
    await waitFor(() => {
      expect(row).toHaveFocus()
    })

    // Второе открытие закрываем с клавиатуры: результат тот же.
    await user.click(row)

    await screen.findByRole('dialog', { name: 'Пользователь' })
    expect(window.location.pathname).toBe(`/admin/users/${USER_ID}`)

    await user.keyboard('{Escape}')

    await waitFor(() => {
      expect(screen.queryByRole('dialog')).not.toBeInTheDocument()
    })
    expect(window.location.pathname).toBe('/admin/users')
    await waitFor(() => {
      expect(row).toHaveFocus()
    })
  })

  it('прямой заход открывает диалог: загрузка и карточка рендерятся внутри него', async () => {
    const user = userEvent.setup()
    let releaseDetail: (() => void) | undefined
    const detailGate = new Promise<void>((resolve) => {
      releaseDetail = resolve
    })

    mockUsers({ detailGate })
    openAt(`/admin/users/${USER_ID}`)
    renderScreen()

    // Диалог появляется сразу по id из пути, ещё до ответа карточки.
    const dialog = await screen.findByRole('dialog', {
      name: 'Пользователь',
    })

    expect(within(dialog).getByRole('status')).toHaveTextContent(
      'Загружаем пользователя…'
    )
    expect(
      within(dialog).queryByRole('heading', { name: 'Анна Иванова', level: 2 })
    ).not.toBeInTheDocument()

    // Список остаётся в DOM под модальным диалогом.
    expect(
      await screen.findByRole('link', {
        name: /Анна Иванова/,
        hidden: true,
      })
    ).toHaveAttribute('href', `/admin/users/${USER_ID}`)

    releaseDetail?.()

    expect(
      await within(dialog).findByRole('heading', {
        name: 'Анна Иванова',
        level: 2,
      })
    ).toBeInTheDocument()
    expect(
      within(dialog).getByRole('button', { name: 'Изменить роль' })
    ).toBeInTheDocument()

    // Без строки-триггера закрытие возвращает фокус на заголовок страницы.
    const pageHeading = screen.getByRole('heading', {
      name: 'Пользователи',
      level: 1,
      hidden: true,
    })

    await user.click(within(dialog).getByRole('button', { name: 'Закрыть' }))

    await waitFor(() => {
      expect(screen.queryByRole('dialog')).not.toBeInTheDocument()
    })
    expect(window.location.pathname).toBe('/admin/users')
    await waitFor(() => {
      expect(pageHeading).toHaveFocus()
    })
  })

  it('карточка читается по прямому id, даже если её нет на загруженной странице', async () => {
    mockUsers({ rows: [], detail: DETAIL })
    openAt(`/admin/users/${USER_ID}`)
    renderScreen()

    const dialog = await screen.findByRole('dialog', {
      name: 'Пользователь',
    })

    expect(
      await within(dialog).findByRole('heading', {
        name: 'Анна Иванова',
        level: 2,
      })
    ).toBeInTheDocument()
    expect(
      await screen.findByText('В загруженной странице нет пользователей.')
    ).toBeInTheDocument()
    expect(screen.queryByText('Пользователей пока нет')).not.toBeInTheDocument()
  })

  it('ошибка карточки показывается внутри диалога, «Повторить» перечитывает её', async () => {
    const user = userEvent.setup()
    let failed = false

    mockUsers()
    server.use(
      http.get('/api/v1/admin/users/:id', () => {
        if (!failed) {
          failed = true

          return HttpResponse.json(problemDetails(500), { status: 500 })
        }

        return HttpResponse.json(DETAIL)
      })
    )

    openAt(`/admin/users/${USER_ID}`)
    renderScreen()

    const dialog = await screen.findByRole('dialog', {
      name: 'Пользователь',
    })

    expect(
      await within(dialog).findByText('Не удалось загрузить пользователя')
    ).toBeInTheDocument()
    expect(within(dialog).getByRole('alert')).toHaveTextContent(
      'Не удалось загрузить пользователя.'
    )
    expect(
      screen.getByRole('link', { name: /Анна Иванова/, hidden: true })
    ).toBeInTheDocument()

    await user.click(within(dialog).getByRole('button', { name: 'Повторить' }))

    expect(
      await within(dialog).findByRole('heading', {
        name: 'Анна Иванова',
        level: 2,
      })
    ).toBeInTheDocument()
    expect(
      within(dialog).queryByText('Не удалось загрузить пользователя')
    ).not.toBeInTheDocument()
  })

  it('404 на карточке показывает «Пользователь не найден» внутри диалога и возвращает к списку', async () => {
    const user = userEvent.setup()

    mockUsers({ rows: [], detail: null })
    openAt(`/admin/users/${USER_ID}`)
    renderScreen()

    const dialog = await screen.findByRole('dialog', {
      name: 'Пользователь',
    })

    expect(
      await within(dialog).findByText('Пользователь не найден')
    ).toBeInTheDocument()
    expect(
      within(dialog).getByText(
        'Возможно, ссылка устарела. Вернитесь к списку — он покажет актуальные аккаунты.'
      )
    ).toBeInTheDocument()

    await user.click(within(dialog).getByRole('button', { name: 'К списку' }))

    await waitFor(() => {
      expect(screen.queryByRole('dialog')).not.toBeInTheDocument()
    })
    expect(window.location.pathname).toBe('/admin/users')
    expect(await screen.findByText('Пользователей пока нет')).toBeInTheDocument()
  })

  it('успех и отмена действия показываются внутри открытого диалога и работают', async () => {
    const user = userEvent.setup()
    const requests = mockUsers()

    renderScreen()

    await user.click(await screen.findByRole('link', { name: /Анна Иванова/ }))

    const dialog = await screen.findByRole('dialog', {
      name: 'Пользователь',
    })

    await within(dialog).findByRole('heading', {
      name: 'Анна Иванова',
      level: 2,
    })

    // Вложенное подтверждение работает поверх карточки.
    await user.click(
      within(dialog).getByRole('button', { name: 'Заблокировать доступ' })
    )

    const confirm = screen.getByRole('alertdialog')

    expect(within(confirm).getByText('Заблокировать доступ?')).toBeInTheDocument()

    await user.click(
      within(confirm).getByRole('button', { name: 'Заблокировать доступ' })
    )

    const status = await within(dialog).findByRole('status')

    expect(status).toHaveTextContent(
      'Доступ заблокирован: «Анна Иванова». Все сессии завершены.'
    )
    expect(requests.block).toStrictEqual([USER_ID])

    // Фон под модалкой инертен, но отмена достижима прямо в диалоге.
    const undo = within(status).getByRole('button', { name: 'Разблокировать' })

    await waitFor(() => {
      expect(undo).toBeEnabled()
    })

    await user.click(undo)

    await waitFor(() => {
      expect(requests.unblock).toStrictEqual([USER_ID])
    })
    expect(await within(dialog).findByRole('status')).toHaveTextContent(
      'Доступ восстановлен: «Анна Иванова».'
    )

    // После закрытия карточки то же объявление с отменой живёт уже в списке.
    await user.click(within(dialog).getByRole('button', { name: 'Закрыть' }))

    await waitFor(() => {
      expect(screen.queryByRole('dialog')).not.toBeInTheDocument()
    })
    expect(
      screen.getByText('Доступ восстановлен: «Анна Иванова».')
    ).toBeInTheDocument()
    expect(
      screen.getByRole('button', { name: 'Заблокировать' })
    ).toBeInTheDocument()
  })
})

describe('UsersScreen: автообновление списка', () => {
  it('через период опроса сам перечитывает список', async () => {
    vi.useFakeTimers()
    const requests = mockUsers()

    renderScreen()
    await tick(0)

    // Монтирование — ровно один запрос: таймер не дублирует первую загрузку.
    expect(requests.list).toHaveLength(1)

    await tick(AUTO_REFRESH_INTERVAL_MS - 1)
    expect(requests.list).toHaveLength(1)

    await tick(1)
    expect(requests.list).toHaveLength(2)
  })

  it('тик не закрывает открытую карточку в диалоге', async () => {
    vi.useFakeTimers()
    const requests = mockUsers()

    openAt(`/admin/users/${USER_ID}`)
    renderScreen()
    await tick(0)

    expect(
      screen.getByRole('heading', { name: 'Анна Иванова', level: 2 })
    ).toBeInTheDocument()

    await tick()

    // Карточка осталась на месте, а адрес по-прежнему указывает на выбранный аккаунт.
    expect(
      screen.getByRole('heading', { name: 'Анна Иванова', level: 2 })
    ).toBeInTheDocument()
    expect(window.location.pathname).toBe(`/admin/users/${USER_ID}`)
    // Тик перечитывает только список: карточка продолжает жить своим запросом.
    expect(requests.detail).toHaveLength(1)
  })

  it('тик не мешает открытому диалогу', async () => {
    vi.useFakeTimers()
    const requests = mockUsers()

    renderScreen()
    await tick(0)

    // Клик синхронный: fake timers ломают пошаговый `userEvent`, а Base UI
    // открывает диалог на обычном `click`.
    fireEvent.click(
      screen.getByRole('button', { name: 'Создать пользователя' })
    )

    expect(
      screen.getByRole('heading', { name: 'Новый пользователь' })
    ).toBeInTheDocument()

    await tick()

    // Список обновился под диалогом, но форма осталась открытой.
    expect(requests.list).toHaveLength(2)
    expect(screen.getByRole('dialog')).toBeInTheDocument()
    expect(
      within(screen.getByRole('dialog')).getByRole('heading', {
        name: 'Новый пользователь',
      })
    ).toBeInTheDocument()
  })

  it('на скрытой вкладке не опрашивает', async () => {
    vi.useFakeTimers()
    const requests = mockUsers()

    renderScreen()
    await tick(0)
    expect(requests.list).toHaveLength(1)

    act(() => {
      setVisibility('hidden')
    })

    // Три периода подряд: тик молчит, пока вкладка не видна.
    await tick(AUTO_REFRESH_INTERVAL_MS * 3)

    expect(requests.list).toHaveLength(1)
  })

  it('ошибка тихого обновления списка при открытой карточке показывается в диалоге, а после закрытия — в списке', async () => {
    vi.useFakeTimers()

    mockUsers()
    openAt(`/admin/users/${USER_ID}`)
    renderScreen()

    // Первая загрузка списка и карточки; эффект автообновления подписывается
    // на интервал только при готовом списке.
    await tick(0)

    const dialog = screen.getByRole('dialog', { name: 'Пользователь' })

    expect(
      within(dialog).getByRole('heading', { name: 'Анна Иванова', level: 2 })
    ).toBeInTheDocument()
    expect(
      screen.getByRole('link', { name: /Анна Иванова/, hidden: true })
    ).toBeInTheDocument()

    // Следующие тихие обновления списка падают: строки остаются, а ошибка
    // должна быть видна внутри инертного фона — то есть в диалоге.
    server.use(
      http.get('/api/v1/admin/users', () =>
        HttpResponse.json(problemDetails(500), { status: 500 })
      )
    )

    await tick()
    await tick(0)

    const alert = within(dialog).getByRole('alert')

    expect(alert).toHaveTextContent('Не удалось загрузить пользователей.')
    // Фон под модалкой скрыт от скринридера, поэтому проверяем весь DOM:
    // второго экземпляра того же alert быть не должно.
    expect(screen.getAllByRole('alert', { hidden: true })).toStrictEqual([alert])

    fireEvent.click(within(dialog).getByRole('button', { name: 'Закрыть' }))
    await tick(0)

    expect(screen.queryByRole('dialog')).not.toBeInTheDocument()
    expect(screen.getByRole('alert')).toHaveTextContent(
      'Не удалось загрузить пользователей.'
    )
    expect(screen.getAllByRole('alert', { hidden: true })).toHaveLength(1)
  })
})
