import { render, screen, waitFor } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import { http, HttpResponse } from 'msw'
import { beforeEach, describe, expect, it } from 'vitest'

import { FavoritesScreen } from '@/components/account/favorites-screen'
import { resetFavoritesStore } from '@/hooks/use-favorites'
import type { FavoriteBarber } from '@/lib/favorites'
import { problemDetails, unauthorized } from '@/test/msw/handlers'
import { server } from '@/test/msw/server'

const USER_ID = '11111111-1111-4111-8111-111111111111'
const FAVORITES_URL = '/api/v1/users/me/favorites'
const FAVORITE_URL = '/api/v1/users/:userId/favorites/:barberProfileId'

const IVAN: FavoriteBarber = {
  barberProfileId: '22222222-2222-4222-8222-222222222222',
  displayName: 'Иван Петров',
  avatarUrl: null,
  grade: 'SeniorBarber',
  rating: 4.87,
  reviewsCount: 12,
  isVerified: true,
  isActive: true,
  primarySalonName: 'Барбершоп на Ленина',
  city: 'Екатеринбург',
  primaryPlaceKind: 'Salon',
  addedAt: '2026-11-30T09:00:00Z',
}

const PETR: FavoriteBarber = {
  ...IVAN,
  barberProfileId: '33333333-3333-4333-8333-333333333333',
  displayName: 'Пётр Сидоров',
  rating: 4.5,
  addedAt: '2026-11-29T09:00:00Z',
}

const ALEX: FavoriteBarber = {
  ...IVAN,
  barberProfileId: '44444444-4444-4444-8444-444444444444',
  displayName: 'Алексей Смирнов',
  rating: null,
  primarySalonName: null,
  city: null,
  primaryPlaceKind: null,
  addedAt: '2026-11-28T09:00:00Z',
}

const HIDDEN: FavoriteBarber = {
  ...IVAN,
  barberProfileId: '55555555-5555-4555-8555-555555555555',
  displayName: 'Скрытый Барбер',
  isActive: false,
  rating: null,
  primarySalonName: null,
  city: null,
  primaryPlaceKind: null,
  addedAt: '2026-11-27T09:00:00Z',
}

function mockFavorites(items: FavoriteBarber[]): void {
  server.use(
    http.get(FAVORITES_URL, () => HttpResponse.json({ items }))
  )
}

function mockRemove(status: 'ok' | 'error' | 'unauthorized'): void {
  server.use(
    http.delete(FAVORITE_URL, () => {
      if (status === 'ok') {
        return new HttpResponse(null, { status: 204 })
      }

      if (status === 'unauthorized') {
        return unauthorized()
      }

      return HttpResponse.json(problemDetails(500), { status: 500 })
    })
  )
}

beforeEach(() => {
  resetFavoritesStore()
})

describe('FavoritesScreen: список избранного', () => {
  it('рисует сетку из ответа: только активных и в порядке сервера', async () => {
    mockFavorites([IVAN, HIDDEN, PETR])

    render(<FavoritesScreen userId={USER_ID} />)

    const links = await screen.findAllByRole('link')

    // Ссылка на карточку — единственный вид ссылок в непустом списке.
    expect(links.map((link) => link.getAttribute('href'))).toStrictEqual([
      `/barbers/${IVAN.barberProfileId}`,
      `/barbers/${PETR.barberProfileId}`,
    ])
    expect(links[0]).toHaveTextContent('Иван Петров')
    expect(links[0]).toHaveTextContent('4,9')
    expect(links[0]).toHaveTextContent('Барбершоп на Ленина')
    expect(links[0]).toHaveTextContent('Екатеринбург')

    expect(screen.getAllByRole('listitem')).toHaveLength(2)
    // Скрытый профиль остаётся в ответе, но на странице его нет.
    expect(screen.queryByText('Скрытый Барбер')).not.toBeInTheDocument()
  })

  it('удаление: строка исчезает, объявление и фокус на следующей кнопке', async () => {
    const user = userEvent.setup()

    mockFavorites([IVAN, PETR, ALEX])
    mockRemove('ok')

    render(<FavoritesScreen userId={USER_ID} />)

    const removeIvan = await screen.findByRole('button', {
      name: 'Убрать Иван Петров из избранного',
    })
    const removePetr = screen.getByRole('button', {
      name: 'Убрать Пётр Сидоров из избранного',
    })

    await user.click(removeIvan)

    await waitFor(() => {
      expect(
        screen.queryByRole('link', { name: /Иван Петров/ })
      ).not.toBeInTheDocument()
    })

    expect(screen.getByRole('status')).toHaveTextContent(
      'Иван Петров удалён из избранного.'
    )
    expect(screen.getAllByRole('listitem')).toHaveLength(2)
    await waitFor(() => expect(document.activeElement).toBe(removePetr))
  })

  it('после удаления последней карточки фокус уходит на заголовок пустого состояния', async () => {
    const user = userEvent.setup()

    mockFavorites([IVAN])
    mockRemove('ok')

    render(<FavoritesScreen userId={USER_ID} />)

    await user.click(
      await screen.findByRole('button', {
        name: 'Убрать Иван Петров из избранного',
      })
    )

    const heading = await screen.findByRole('heading', {
      name: 'Пока никого нет',
    })

    await waitFor(() => expect(document.activeElement).toBe(heading))
    expect(heading).toHaveAttribute('tabindex', '-1')
    expect(screen.getByRole('status')).toHaveTextContent(
      'Иван Петров удалён из избранного.'
    )
  })

  it('ошибка удаления: alert с причиной, строка остаётся', async () => {
    const user = userEvent.setup()

    mockFavorites([IVAN])
    mockRemove('error')

    render(<FavoritesScreen userId={USER_ID} />)

    await user.click(
      await screen.findByRole('button', {
        name: 'Убрать Иван Петров из избранного',
      })
    )

    expect(await screen.findByRole('alert')).toHaveTextContent(
      'Не удалось обновить избранное.'
    )
    expect(
      screen.getByRole('link', { name: /Иван Петров/ })
    ).toBeInTheDocument()
    expect(screen.queryByRole('status')).not.toBeInTheDocument()
  })

  it('неудачное удаление возвращает фокус на кнопку той же карточки', async () => {
    const user = userEvent.setup()

    mockFavorites([IVAN, PETR])
    mockRemove('error')

    render(<FavoritesScreen userId={USER_ID} />)

    const removeIvan = await screen.findByRole('button', {
      name: 'Убрать Иван Петров из избранного',
    })

    await user.click(removeIvan)

    expect(await screen.findByRole('alert')).toHaveTextContent(
      'Не удалось обновить избранное.'
    )
    expect(
      screen.getByRole('link', { name: /Иван Петров/ })
    ).toBeInTheDocument()

    // Пока шёл запрос, кнопка была `disabled` и браузер сбросил фокус на body:
    // после отказа он должен вернуться на ту же кнопку, а не потеряться.
    await waitFor(() => expect(document.activeElement).toBe(removeIvan))
    expect(removeIvan).toHaveAccessibleName(
      'Убрать Иван Петров из избранного'
    )
  })

  it('пустой готовый список: заголовок, объяснение и CTA к поиску', async () => {
    mockFavorites([])

    render(<FavoritesScreen userId={USER_ID} />)

    expect(
      await screen.findByRole('heading', { name: 'Пока никого нет' })
    ).toBeInTheDocument()
    expect(
      screen.getByText(
        'Добавляйте мастеров в избранное сердцем на их карточке — они появятся здесь.'
      )
    ).toBeInTheDocument()

    expect(screen.getByRole('link', { name: 'Найти мастера' })).toHaveAttribute(
      'href',
      '/#barbers'
    )
  })

  it('ошибка чтения: состояние ошибки с «Повторить», повтор показывает список', async () => {
    const user = userEvent.setup()
    let reads = 0

    server.use(
      http.get(FAVORITES_URL, () => {
        reads += 1

        if (reads === 1) {
          return HttpResponse.json(problemDetails(500), { status: 500 })
        }

        return HttpResponse.json({ items: [IVAN] })
      })
    )

    render(<FavoritesScreen userId={USER_ID} />)

    expect(await screen.findByRole('alert')).toHaveTextContent(
      'Не удалось загрузить избранное.'
    )
    expect(screen.getByText('Избранное недоступно')).toBeInTheDocument()

    await user.click(screen.getByRole('button', { name: 'Повторить' }))

    expect(
      await screen.findByRole('link', { name: /Иван Петров/ })
    ).toBeInTheDocument()
    expect(reads).toBe(2)
  })

  it('401 на чтении: гейт входа вместо ошибки', async () => {
    server.use(http.get(FAVORITES_URL, () => unauthorized()))

    render(<FavoritesScreen userId={USER_ID} />)

    expect(await screen.findByText('Сессия истекла')).toBeInTheDocument()
    expect(screen.getByRole('button', { name: 'Войти' })).toBeInTheDocument()
    expect(screen.queryByRole('alert')).not.toBeInTheDocument()
  })

  it('401 на удалении: тот же гейт входа, без alert', async () => {
    const user = userEvent.setup()

    mockFavorites([IVAN])
    mockRemove('unauthorized')

    render(<FavoritesScreen userId={USER_ID} />)

    await user.click(
      await screen.findByRole('button', {
        name: 'Убрать Иван Петров из избранного',
      })
    )

    expect(await screen.findByText('Сессия истекла')).toBeInTheDocument()
    expect(screen.getByRole('button', { name: 'Войти' })).toBeInTheDocument()
    expect(screen.queryByRole('alert')).not.toBeInTheDocument()
  })
})
