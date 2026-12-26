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

import { BookingsScreen } from '@/components/admin/bookings-screen'
import { AUTO_REFRESH_INTERVAL_MS } from '@/hooks/use-auto-refresh'
import type { AdminBooking } from '@/lib/admin-bookings'
import { parseAdminPath } from '@/lib/admin-path'
import { useLocation } from '@/lib/router'
import { problemDetails, unauthorized } from '@/test/msw/handlers'
import { server } from '@/test/msw/server'
import { stubImageLoading } from '@/test/image'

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
 * Экран броней: список, фильтры, модальная карточка и состояния.
 *
 * Сеть — только MSW на границе HTTP. Проверяем обещания, которые не видит
 * unit-тест транспорта: строки списка, смену фильтра (новая первая страница),
 * ошибку следующей страницы без стирания строк, пустые состояния, открытие
 * карточки по строке и по прямому адресу, возврат фокуса и вложенный диалог
 * правки цены. Русская копия сравнивается целиком.
 */

const BOOKING: AdminBooking = {
  id: '9e900000-0000-4000-8000-000000000001',
  status: 'Pending',
  startAt: '2026-09-12T20:30:00+00:00',
  endAt: '2026-09-12T21:00:00+00:00',
  price: 30,
  customerNote: null,
  barberNote: null,
  cancellationReason: null,
  createdAt: '2026-09-11T12:00:00+00:00',
  customer: {
    id: '9e000000-0000-4000-8000-000000000009',
    firstName: 'Ирина',
    lastName: 'Волкова',
    email: 'e2e-bookings@barbersearch.test',
    phoneNumber: '+70000000009',
    avatarUrl: null,
  },
  barber: {
    profileId: '9e100000-0000-4000-8000-000000000001',
    displayName: 'Артём Соколов',
    avatarUrl: null,
  },
  service: { name: 'Стрижка' },
  salon: {
    id: '9e400000-0000-4000-8000-000000000001',
    name: 'Klipp Тверская',
    address: 'ул. Тверская, 12',
    city: 'Москва',
    timeZoneId: 'Europe/Moscow',
  },
}

/** Ответ списка с запоминанием параметров каждого запроса. */
function mockList(
  items: AdminBooking[],
  nextCursor: string | null = null
): URLSearchParams[] {
  const requests: URLSearchParams[] = []

  server.use(
    http.get('/api/v1/admin/bookings', ({ request }) => {
      requests.push(new URL(request.url).searchParams)

      return HttpResponse.json({ items, nextCursor })
    })
  )

  return requests
}

/** Подменяет карточку брони: прямой заход и открытие строки читают её отдельно. */
function mockDetail(booking: AdminBooking = BOOKING) {
  server.use(
    http.get('/api/v1/admin/bookings/:bookingId', () =>
      HttpResponse.json(booking)
    )
  )
}

/** Повторяет разбор адреса из `AdminPage`: экран получает id брони из пути. */
function BookingsRoute() {
  const location = useLocation()
  const index = location.indexOf('?')
  const pathname = index === -1 ? location : location.slice(0, index)
  const search = index === -1 ? '' : location.slice(index)
  const route = parseAdminPath(pathname, search)

  return route.kind === 'bookings' ? (
    <BookingsScreen bookingId={route.bookingId} />
  ) : null
}

function openAt(address: string) {
  window.history.replaceState(null, '', address)
}

function renderScreen(address = '/admin/bookings') {
  openAt(address)
  return render(<BookingsRoute />)
}

/**
 * Ширина списка в jsdom.
 *
 * `ResizeObserver` в jsdom нет, поэтому таблица броней не включается сама:
 * тест подменяет наблюдатель и сам сообщает измеренную ширину. Возвращает
 * функцию, которая «доставляет» ширину после того, как список отрисован.
 */
function stubListWidth(width: number): () => void {
  const callbacks: Array<
    (entries: Array<{ contentRect: { width: number } }>) => void
  > = []

  class ResizeObserverStub {
    constructor(
      callback: (entries: Array<{ contentRect: { width: number } }>) => void
    ) {
      callbacks.push(callback)
    }

    observe(): void {}
    unobserve(): void {}
    disconnect(): void {}
  }

  vi.stubGlobal('ResizeObserver', ResizeObserverStub)

  return () => {
    act(() => {
      for (const callback of callbacks) {
        callback([{ contentRect: { width } }])
      }
    })
  }
}

describe('BookingsScreen', () => {
  beforeEach(() => {
    document.addEventListener('click', preventModifiedClickNavigation)
  })

  afterEach(() => {
    document.removeEventListener('click', preventModifiedClickNavigation)
    vi.useRealTimers()
    window.history.replaceState(null, '', '/')
  })
  it('показывает заголовок, подпись, строки и ссылку на карточку', async () => {
    mockList([BOOKING])

    renderScreen()

    expect(
      screen.getByRole('heading', { name: 'Брони', level: 1 })
    ).toBeInTheDocument()
    expect(
      screen.getByText('Все записи клиентов. Время показано в поясе салона.')
    ).toBeInTheDocument()

    const list = await screen.findByRole('list', { name: 'Список броней' })

    expect(within(list).getByText('Ирина Волкова')).toBeInTheDocument()
    expect(
      within(list).getByText('e2e-bookings@barbersearch.test')
    ).toBeInTheDocument()
    expect(within(list).getByText('Артём Соколов')).toBeInTheDocument()
    expect(within(list).getByText('Стрижка')).toBeInTheDocument()
    expect(within(list).getAllByText(/23:30/).length).toBeGreaterThan(0)
    expect(within(list).getByText('Ждёт подтверждения')).toBeInTheDocument()

    const link = within(list).getByRole('link')

    expect(link).toHaveAttribute('href', `/admin/bookings/${BOOKING.id}`)
  })

  it('показывает аватары клиента и барбера в строке списка', async () => {
    const customerAvatarUrl =
      '/api/media/avatars/9e000000-0000-4000-8000-000000000009/0192f0c4e5b67c8d9a0b1c2d3e4f5a6b.jpg'
    const barberAvatarUrl =
      '/api/media/avatars/9e000000-0000-4000-8000-000000000115/0192f0c4e5b67c8d9a0b1c2d3e4f5a6b.jpg'

    stubImageLoading()
    mockList([
      {
        ...BOOKING,
        customer: { ...BOOKING.customer, avatarUrl: customerAvatarUrl },
        barber: { ...BOOKING.barber, avatarUrl: barberAvatarUrl },
      },
    ])

    const { container } = renderScreen()

    const list = await screen.findByRole('list', { name: 'Список броней' })

    await waitFor(() => {
      expect(
        list.querySelectorAll('[data-slot="avatar-image"]')
      ).toHaveLength(2)
    })
    expect(
      container.querySelector(`[data-slot="avatar-image"][src="${customerAvatarUrl}"]`)
    ).not.toBeNull()
    expect(
      container.querySelector(`[data-slot="avatar-image"][src="${barberAvatarUrl}"]`)
    ).not.toBeNull()
    // Имена остаются текстом рядом с декоративными изображениями.
    expect(within(list).getByText('Ирина Волкова')).toBeInTheDocument()
    expect(within(list).getByText('Артём Соколов')).toBeInTheDocument()
  })

  it('без фото показывает инициалы клиента и барбера', async () => {
    mockList([BOOKING])

    renderScreen()

    const list = await screen.findByRole('list', { name: 'Список броней' })

    expect(within(list).getByText('ИВ')).toBeInTheDocument()
    expect(within(list).getByText('АС')).toBeInTheDocument()
    expect(list.querySelector('[data-slot="avatar-image"]')).toBeNull()
  })

  it('в широком списке показывает таблицу с ценами и статусами', async () => {
    mockList([BOOKING])
    const notify = stubListWidth(600)

    renderScreen()

    await screen.findByRole('list', { name: 'Список броней' })
    notify()

    const table = await screen.findByRole('table', { name: 'Список броней' })

    expect(
      within(table).getByRole('columnheader', { name: 'Статус' })
    ).toBeInTheDocument()
    expect(within(table).getByText('Ждёт подтверждения')).toBeInTheDocument()
    expect(within(table).getByText('30 ₽')).toBeInTheDocument()
    expect(
      screen.queryByRole('list', { name: 'Список броней' })
    ).not.toBeInTheDocument()
  })

  it('в таблице показывает аватары клиента и барбера', async () => {
    const avatarUrl =
      '/api/media/avatars/9e000000-0000-4000-8000-000000000115/0192f0c4e5b67c8d9a0b1c2d3e4f5a6b.jpg'

    stubImageLoading()
    mockList([
      {
        ...BOOKING,
        customer: { ...BOOKING.customer, avatarUrl },
        barber: { ...BOOKING.barber, avatarUrl },
      },
    ])
    const notify = stubListWidth(600)

    renderScreen()

    await screen.findByRole('list', { name: 'Список броней' })
    notify()

    const table = await screen.findByRole('table', { name: 'Список броней' })

    await waitFor(() => {
      expect(
        table.querySelectorAll('[data-slot="avatar-image"]')
      ).toHaveLength(2)
    })
  })

  it('в узком списке оставляет карточки вместо таблицы', async () => {
    mockList([BOOKING])
    const notify = stubListWidth(420)

    renderScreen()

    await screen.findByRole('list', { name: 'Список броней' })
    notify()

    expect(screen.queryByRole('table')).not.toBeInTheDocument()
    expect(
      screen.getByRole('list', { name: 'Список броней' })
    ).toBeInTheDocument()
  })

  it('показывает гостя без аккаунта по телефону вместо email', async () => {
    mockList([
      {
        ...BOOKING,
        customer: {
          id: null,
          firstName: 'Анна',
          lastName: 'Смирнова',
          email: null,
          phoneNumber: '+79991112233',
          avatarUrl: null,
        },
      },
    ])

    renderScreen()

    const list = await screen.findByRole('list', { name: 'Список броней' })

    expect(within(list).getByText('Анна Смирнова')).toBeInTheDocument()
    expect(within(list).getByText('+79991112233')).toBeInTheDocument()
  })

  it('выбранная строка помечена aria-current, а карточка открывается в диалоге', async () => {
    mockList([BOOKING])
    mockDetail()

    renderScreen(`/admin/bookings/${BOOKING.id}`)

    // Список остаётся в DOM под модальным диалогом, но Base UI прячет фон
    // от скринридера — поэтому ищем его с `hidden: true`.
    const list = await screen.findByRole('list', {
      name: 'Список броней',
      hidden: true,
    })
    const link = within(list).getByRole('link', { hidden: true })

    expect(link).toHaveAttribute('aria-current', 'page')
    expect(link).toHaveAttribute('href', `/admin/bookings/${BOOKING.id}`)

    const dialog = await screen.findByRole('dialog', { name: 'Бронь' })

    const detail = await within(dialog).findByRole('region', {
      name: 'Бронь',
    })

    expect(
      within(detail).getByRole('heading', { name: 'Бронь', level: 2 })
    ).toBeInTheDocument()
    expect(within(dialog).getByText('Ирина Волкова')).toBeInTheDocument()
  })

  it('строка открывает диалог, «Закрыть» и Escape убирают id и возвращают фокус на строку', async () => {
    const user = userEvent.setup()
    mockList([BOOKING])
    mockDetail()

    renderScreen()

    const list = await screen.findByRole('list', { name: 'Список броней' })
    const row = within(list).getByRole('link', { name: /Ирина Волкова/ })

    expect(row).toHaveAttribute('href', `/admin/bookings/${BOOKING.id}`)

    await user.click(row)

    const firstDialog = await screen.findByRole('dialog', { name: 'Бронь' })

    expect(window.location.pathname).toBe(`/admin/bookings/${BOOKING.id}`)
    await within(firstDialog).findByRole('region', { name: 'Бронь' })

    await user.click(
      within(firstDialog).getByRole('button', { name: 'Закрыть' })
    )

    await waitFor(() => {
      expect(screen.queryByRole('dialog')).not.toBeInTheDocument()
    })
    expect(window.location.pathname).toBe('/admin/bookings')
    await waitFor(() => {
      expect(row).toHaveFocus()
    })

    // Второе открытие закрываем с клавиатуры: результат тот же.
    await user.click(row)

    const secondDialog = await screen.findByRole('dialog', { name: 'Бронь' })

    await within(secondDialog).findByRole('region', { name: 'Бронь' })
    expect(window.location.pathname).toBe(`/admin/bookings/${BOOKING.id}`)

    await user.keyboard('{Escape}')

    await waitFor(() => {
      expect(screen.queryByRole('dialog')).not.toBeInTheDocument()
    })
    expect(window.location.pathname).toBe('/admin/bookings')
    await waitFor(() => {
      expect(row).toHaveFocus()
    })
  })

  it('клик с модификатором по строке не открывает диалог, а обычный открывает', async () => {
    const user = userEvent.setup()

    mockList([BOOKING])
    mockDetail()
    renderScreen()

    const list = await screen.findByRole('list', { name: 'Список броней' })
    const row = within(list).getByRole('link', { name: /Ирина Волкова/ })

    await user.keyboard('{Control>}')
    await user.click(row)
    await user.keyboard('{/Control}')
    await user.keyboard('{Meta>}')
    await user.click(row)
    await user.keyboard('{/Meta}')

    expect(window.location.pathname).toBe('/admin/bookings')
    expect(screen.queryByRole('dialog')).not.toBeInTheDocument()
    expect(row).toHaveAttribute('href', `/admin/bookings/${BOOKING.id}`)

    await user.click(row)

    expect(
      await screen.findByRole('dialog', { name: 'Бронь' })
    ).toBeInTheDocument()
    expect(window.location.pathname).toBe(`/admin/bookings/${BOOKING.id}`)
  })

  it('закрытие диалога не сбрасывает поиск и фильтр статуса', async () => {
    const user = userEvent.setup()
    const requests = mockList([BOOKING])

    mockDetail()
    renderScreen()

    await screen.findByRole('list', { name: 'Список броней' })
    await user.selectOptions(
      screen.getByRole('combobox', { name: 'Статус' }),
      'Confirmed'
    )
    await user.type(
      screen.getByRole('searchbox', { name: 'Клиент или номер брони' }),
      'e2e-bookings'
    )
    await waitFor(
      () => {
        expect(requests.at(-1)?.get('search')).toBe('e2e-bookings')
      },
      { timeout: 2000 }
    )

    const list = await screen.findByRole('list', { name: 'Список броней' })

    await user.click(
      within(list).getByRole('link', { name: /Ирина Волкова/ })
    )

    const dialog = await screen.findByRole('dialog', { name: 'Бронь' })

    await user.click(within(dialog).getByRole('button', { name: 'Закрыть' }))

    await waitFor(() => {
      expect(screen.queryByRole('dialog')).not.toBeInTheDocument()
    })
    expect(screen.getByRole('combobox', { name: 'Статус' })).toHaveValue(
      'Confirmed'
    )
    expect(
      screen.getByRole('searchbox', { name: 'Клиент или номер брони' })
    ).toHaveValue('e2e-bookings')
  })

  it('прямой заход открывает диалог: загрузка и карточка рендерятся внутри него', async () => {
    const user = userEvent.setup()
    let releaseDetail: (() => void) | undefined
    const detailGate = new Promise<void>((resolve) => {
      releaseDetail = resolve
    })

    mockList([BOOKING])
    server.use(
      http.get('/api/v1/admin/bookings/:bookingId', async () => {
        await detailGate

        return HttpResponse.json(BOOKING)
      })
    )

    renderScreen(`/admin/bookings/${BOOKING.id}`)

    // Диалог появляется сразу по id из пути, ещё до ответа карточки.
    const dialog = await screen.findByRole('dialog', { name: 'Бронь' })

    expect(within(dialog).getByRole('status')).toHaveTextContent(
      'Загружаем бронь…'
    )
    expect(
      within(dialog).queryByRole('region', { name: 'Бронь' })
    ).not.toBeInTheDocument()

    // Список остаётся в DOM под модальным диалогом.
    expect(
      await screen.findByRole('list', {
        name: 'Список броней',
        hidden: true,
      })
    ).toBeInTheDocument()

    releaseDetail?.()

    const detail = await within(dialog).findByRole('region', {
      name: 'Бронь',
    })

    expect(
      within(detail).getByRole('heading', { name: 'Бронь', level: 2 })
    ).toBeInTheDocument()
    expect(within(dialog).getByText('Ирина Волкова')).toBeInTheDocument()

    // Без строки-триггера закрытие возвращает фокус на заголовок страницы.
    const pageHeading = screen.getByRole('heading', {
      name: 'Брони',
      level: 1,
      hidden: true,
    })

    await user.click(within(dialog).getByRole('button', { name: 'Закрыть' }))

    await waitFor(() => {
      expect(screen.queryByRole('dialog')).not.toBeInTheDocument()
    })
    expect(window.location.pathname).toBe('/admin/bookings')
    await waitFor(() => {
      expect(pageHeading).toHaveFocus()
    })
  })

  it('404 на карточке показывает «Бронь не найдена.» внутри диалога и возвращает к списку', async () => {
    const user = userEvent.setup()

    mockList([])
    server.use(
      http.get('/api/v1/admin/bookings/:bookingId', () =>
        HttpResponse.json(
          problemDetails(404, { errorCodes: ['admin.bookings.notFound'] }),
          { status: 404 }
        )
      )
    )

    renderScreen(`/admin/bookings/${BOOKING.id}`)

    const dialog = await screen.findByRole('dialog', { name: 'Бронь' })

    expect(
      await within(dialog).findByText('Бронь не найдена.')
    ).toBeInTheDocument()
    expect(
      within(dialog).getByText(
        'Возможно, ссылка устарела. Вернитесь к списку — он покажет актуальные брони.'
      )
    ).toBeInTheDocument()

    await user.click(within(dialog).getByRole('button', { name: 'К списку' }))

    await waitFor(() => {
      expect(screen.queryByRole('dialog')).not.toBeInTheDocument()
    })
    expect(window.location.pathname).toBe('/admin/bookings')
    expect(await screen.findByText('Броней нет')).toBeInTheDocument()
  })

  it('ошибка карточки показывается внутри диалога, «Повторить» перечитывает её', async () => {
    const user = userEvent.setup()
    let failed = false

    mockList([BOOKING])
    server.use(
      http.get('/api/v1/admin/bookings/:bookingId', () => {
        if (!failed) {
          failed = true

          return HttpResponse.json(problemDetails(500), { status: 500 })
        }

        return HttpResponse.json(BOOKING)
      })
    )

    renderScreen(`/admin/bookings/${BOOKING.id}`)

    const dialog = await screen.findByRole('dialog', { name: 'Бронь' })

    expect(
      await within(dialog).findByText('Не удалось загрузить бронь')
    ).toBeInTheDocument()
    expect(within(dialog).getByRole('alert')).toHaveTextContent(
      'Не удалось загрузить бронь.'
    )
    expect(
      await screen.findByRole('list', {
        name: 'Список броней',
        hidden: true,
      })
    ).toBeInTheDocument()

    await user.click(within(dialog).getByRole('button', { name: 'Повторить' }))

    expect(
      await within(dialog).findByRole('region', { name: 'Бронь' })
    ).toBeInTheDocument()
    expect(
      within(dialog).queryByText('Не удалось загрузить бронь')
    ).not.toBeInTheDocument()
  })

  it('правка цены открывается поверх карточки и возвращает результат в карточку', async () => {
    const user = userEvent.setup()
    const calls: string[] = []

    mockList([BOOKING])
    mockDetail()
    server.use(
      http.put('/api/v1/bookings/:bookingId/price', async ({ request }) => {
        calls.push(await request.text())

        return new HttpResponse(null, { status: 204 })
      })
    )

    renderScreen(`/admin/bookings/${BOOKING.id}`)

    const detailDialog = await screen.findByRole('dialog', { name: 'Бронь' })

    await within(detailDialog).findByRole('region', { name: 'Бронь' })
    await user.click(
      within(detailDialog).getByRole('button', {
        name: 'Изменить цену визита',
      })
    )

    // Вложенный диалог ищется по своему доступному имени: у внешней карточки
    // имя другое, и оба role="dialog" остаются в дереве.
    const priceDialog = await screen.findByRole('dialog', {
      name: 'Изменить цену визита',
    })
    // Пока вложенный диалог открыт, внешняя карточка скрыта из дерева доступности.
    expect(
      screen.queryByRole('dialog', { name: 'Бронь' })
    ).not.toBeInTheDocument()
    const input = within(priceDialog).getByLabelText('Цена, ₽')

    await user.clear(input)
    await user.type(input, '2500')
    await user.click(
      within(priceDialog).getByRole('button', { name: 'Сохранить' })
    )

    expect(await within(detailDialog).findByRole('status')).toHaveTextContent(
      'Цена визита обновлена.'
    )
    expect(calls).toStrictEqual([JSON.stringify({ price: 2500 })])
    await waitFor(() => {
      expect(
        screen.queryByRole('dialog', { name: 'Изменить цену визита' })
      ).not.toBeInTheDocument()
    })
    // Внешняя карточка осталась открытой и доступной после закрытия вложенной.
    expect(
      screen.getByRole('dialog', { name: 'Бронь' })
    ).toBeInTheDocument()
  })

  it('смена статуса начинает первую страницу и не сбрасывает поиск', async () => {
    const user = userEvent.setup()
    const requests = mockList([BOOKING])

    renderScreen()

    await screen.findByRole('list', { name: 'Список броней' })

    await user.selectOptions(
      screen.getByRole('combobox', { name: 'Статус' }),
      'Confirmed'
    )

    await waitFor(() => {
      expect(requests.at(-1)?.get('status')).toBe('Confirmed')
    })
    expect(requests.at(-1)?.has('cursor')).toBe(false)

    await user.selectOptions(
      screen.getByRole('combobox', { name: 'Статус' }),
      'NoShow'
    )

    await waitFor(() => {
      expect(requests.at(-1)?.get('status')).toBe('NoShow')
    })
  })

  it('поиск отправляется с задержкой и только непустым', async () => {
    const user = userEvent.setup()
    const requests = mockList([BOOKING])

    renderScreen()

    await screen.findByRole('list', { name: 'Список броней' })

    await user.type(
      screen.getByRole('searchbox', { name: 'Клиент или номер брони' }),
      'e2e-bookings'
    )

    await waitFor(
      () => {
        expect(requests.at(-1)?.get('search')).toBe('e2e-bookings')
      },
      { timeout: 2000 }
    )

    expect(requests.at(-1)?.get('status')).toBe('all')
    expect(requests.at(-1)?.has('cursor')).toBe(false)
  })

  it('«Сбросить фильтры» возвращает статус и поиск к значениям по умолчанию', async () => {
    const user = userEvent.setup()
    const requests = mockList([BOOKING])

    renderScreen()

    await screen.findByRole('list', { name: 'Список броней' })

    await user.selectOptions(
      screen.getByRole('combobox', { name: 'Статус' }),
      'Pending'
    )
    await user.click(
      await screen.findByRole('button', { name: 'Сбросить фильтры' })
    )

    await waitFor(() => {
      expect(requests.at(-1)?.get('status')).toBe('all')
    })
    expect(requests.at(-1)?.has('search')).toBe(false)
    expect(
      screen.queryByRole('button', { name: 'Сбросить фильтры' })
    ).not.toBeInTheDocument()
  })

  it('без фильтров пустой ответ показывает «Броней нет»', async () => {
    mockList([])

    renderScreen()

    expect(await screen.findByText('Броней нет')).toBeInTheDocument()
  })

  it('с фильтром пустой ответ показывает «Ничего не найдено»', async () => {
    const user = userEvent.setup()

    mockList([])
    renderScreen()

    await screen.findByText('Броней нет')

    await user.selectOptions(
      screen.getByRole('combobox', { name: 'Статус' }),
      'NoShow'
    )

    expect(await screen.findByText('Ничего не найдено')).toBeInTheDocument()
  })

  it('403 показывает текст про роль, а не английский detail', async () => {
    server.use(
      http.get('/api/v1/admin/bookings', () =>
        HttpResponse.json(
          problemDetails(403, {
            detail: 'Forbidden.',
            errorCodes: ['auth.forbidden'],
          }),
          { status: 403 }
        )
      )
    )

    renderScreen()

    expect(
      await screen.findByText('Раздел доступен только администратору.')
    ).toBeInTheDocument()
    expect(screen.getByText('Не удалось загрузить брони')).toBeInTheDocument()
    expect(screen.queryByText('Forbidden.')).not.toBeInTheDocument()
  })

  it('401 внутри экрана показывает гейт входа', async () => {
    server.use(http.get('/api/v1/admin/bookings', () => unauthorized()))

    renderScreen()

    expect(
      await screen.findByText('Вход для администраторов')
    ).toBeInTheDocument()
  })

  it('ошибка следующей страницы не стирает показанные строки', async () => {
    const user = userEvent.setup()

    server.use(
      http.get('/api/v1/admin/bookings', ({ request }) => {
        const cursor = new URL(request.url).searchParams.get('cursor')

        if (cursor === null) {
          return HttpResponse.json({
            items: [BOOKING],
            nextCursor: 'cursor-2',
          })
        }

        return HttpResponse.json(
          problemDetails(500, { detail: 'Boom.', errorCodes: ['server.error'] }),
          { status: 500 }
        )
      })
    )

    renderScreen()

    const list = await screen.findByRole('list', { name: 'Список броней' })

    await user.click(
      screen.getByRole('button', { name: 'Дальше — следующая страница' })
    )

    expect(
      await screen.findByText('Не удалось загрузить следующую страницу броней.')
    ).toBeInTheDocument()
    expect(within(list).getByText('Ирина Волкова')).toBeInTheDocument()
    expect(
      screen.getByRole('button', {
        name: 'Повторить — загрузить следующую страницу',
      })
    ).toBeInTheDocument()
  })

  it('в списке нет действий и лишних кнопок', async () => {
    mockList([BOOKING])

    renderScreen()

    const list = await screen.findByRole('list', { name: 'Список броней' })

    expect(within(list).queryAllByRole('button')).toHaveLength(0)

    for (const text of [
      'Создать бронь',
      'Показать ещё',
      'Перенести',
      'Редактировать',
      'Удалить',
    ]) {
      expect(screen.queryByText(text)).not.toBeInTheDocument()
    }
  })

  it('ошибка тихого обновления списка при открытой карточке показывается в диалоге, а после закрытия — в списке', async () => {
    vi.useFakeTimers()

    mockList([BOOKING])
    mockDetail()
    renderScreen(`/admin/bookings/${BOOKING.id}`)

    // Первая загрузка списка и карточки; эффект автообновления подписывается
    // на интервал только при готовом списке.
    await act(async () => {
      await vi.advanceTimersByTimeAsync(0)
    })

    const dialog = screen.getByRole('dialog', { name: 'Бронь' })

    expect(
      within(dialog).getByRole('region', { name: 'Бронь' })
    ).toBeInTheDocument()
    expect(
      screen.getByRole('list', { name: 'Список броней', hidden: true })
    ).toBeInTheDocument()

    // Следующие тихие обновления списка падают: строки остаются, а ошибка
    // должна быть видна внутри инертного фона — то есть в диалоге.
    server.use(
      http.get('/api/v1/admin/bookings', () =>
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

    expect(alert).toHaveTextContent('Не удалось загрузить брони.')
    // Фон под модалкой скрыт от скринридера, поэтому проверяем весь DOM:
    // второго экземпляра того же alert быть не должно.
    expect(screen.getAllByRole('alert', { hidden: true })).toStrictEqual([alert])

    fireEvent.click(within(dialog).getByRole('button', { name: 'Закрыть' }))

    await act(async () => {
      await vi.advanceTimersByTimeAsync(0)
    })

    expect(screen.queryByRole('dialog')).not.toBeInTheDocument()
    expect(screen.getByRole('alert')).toHaveTextContent(
      'Не удалось загрузить брони.'
    )
    expect(screen.getAllByRole('alert', { hidden: true })).toHaveLength(1)
  })

  it('через период опроса перечитывает список сам', async () => {
    vi.useFakeTimers()
    const requests = mockList([BOOKING])

    renderScreen()

    await act(async () => {
      await vi.advanceTimersByTimeAsync(0)
    })
    const initial = requests.length

    expect(initial).toBeGreaterThanOrEqual(1)

    await act(async () => {
      await vi.advanceTimersByTimeAsync(AUTO_REFRESH_INTERVAL_MS)
    })

    expect(requests).toHaveLength(initial + 1)
  })

  it('через период опроса перечитывает открытую карточку', async () => {
    vi.useFakeTimers()
    mockList([BOOKING])

    let detailRequests = 0

    server.use(
      http.get(`/api/v1/admin/bookings/${BOOKING.id}`, () => {
        detailRequests += 1

        return HttpResponse.json(BOOKING)
      })
    )

    renderScreen(`/admin/bookings/${BOOKING.id}`)

    await act(async () => {
      await vi.advanceTimersByTimeAsync(0)
    })
    const initial = detailRequests

    expect(initial).toBeGreaterThanOrEqual(1)

    await act(async () => {
      await vi.advanceTimersByTimeAsync(AUTO_REFRESH_INTERVAL_MS)
    })

    expect(detailRequests).toBe(initial + 1)
  })
})
