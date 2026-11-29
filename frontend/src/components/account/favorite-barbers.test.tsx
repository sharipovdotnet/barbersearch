import { render, screen, waitFor } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import { http, HttpResponse } from 'msw'
import { beforeEach, describe, expect, it } from 'vitest'

import { FavoriteBarbers } from '@/components/account/favorite-barbers'
import { resetFavoritesStore } from '@/hooks/use-favorites'
import type { FavoriteBarber } from '@/lib/favorites'
import { problemDetails, unauthorized } from '@/test/msw/handlers'
import { server } from '@/test/msw/server'

const USER_ID = '11111111-1111-4111-8111-111111111111'

const activeFavorite: FavoriteBarber = {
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

const hiddenFavorite: FavoriteBarber = {
  barberProfileId: '33333333-3333-4333-8333-333333333333',
  displayName: 'Скрытый Барбер',
  avatarUrl: null,
  grade: 'MiddleBarber',
  rating: null,
  reviewsCount: 0,
  isVerified: false,
  isActive: false,
  primarySalonName: null,
  city: null,
  primaryPlaceKind: null,
  addedAt: '2026-11-29T09:00:00Z',
}

beforeEach(() => {
  resetFavoritesStore()
})

/** Ссылки на карточки: служебная «Все избранные» ведёт не на `/barbers/`. */
function cardLinks(): HTMLElement[] {
  return screen
    .getAllByRole('link')
    .filter((link) => link.getAttribute('href')?.startsWith('/barbers/'))
}

describe('FavoriteBarbers: список в кабинете', () => {
  it('рисует только активных и ссылается на публичную карточку', async () => {
    server.use(
      http.get('/api/users/me/favorites', () =>
        HttpResponse.json({ items: [activeFavorite, hiddenFavorite] })
      )
    )

    render(<FavoriteBarbers userId={USER_ID} />)

    // Ждём готовый список: пока он грузится, заголовок уже есть, но без счётчика.
    const link = await screen.findByRole('link', { name: /Иван Петров/ })

    expect(
      screen.getByRole('heading', { name: 'Избранные (1)' })
    ).toBeInTheDocument()

    expect(link).toHaveAttribute(
      'href',
      `/barbers/${activeFavorite.barberProfileId}`
    )
    expect(link).toHaveTextContent('4,9')
    expect(link).toHaveTextContent('Барбершоп на Ленина')
    expect(link).toHaveTextContent('Екатеринбург')

    // Скрытый профиль остаётся в ответе, но в кабинете его нет.
    expect(screen.queryByText('Скрытый Барбер')).not.toBeInTheDocument()
  })

  it('пустой готовый список не занимает места даже заголовком', async () => {
    render(<FavoriteBarbers userId={USER_ID} />)

    await waitFor(() => {
      expect(screen.queryByText('Избранные')).not.toBeInTheDocument()
    })
  })

  it('пока список грузится, показывает скелетон и status для скринридера', async () => {
    let release: () => void = () => {}
    const gate = new Promise<void>((resolve) => {
      release = resolve
    })

    server.use(
      http.get('/api/users/me/favorites', async () => {
        await gate
        return HttpResponse.json({ items: [] })
      })
    )

    render(<FavoriteBarbers userId={USER_ID} />)

    expect(screen.getByRole('heading', { name: /Избранные/ })).toBeInTheDocument()
    expect(screen.getByRole('status')).toHaveTextContent('Загружаем избранное…')

    release()
  })

  it('ошибка — тихая строка с «Повторить», повтор дочитывает список', async () => {
    const user = userEvent.setup()
    let reads = 0

    server.use(
      http.get('/api/users/me/favorites', () => {
        reads += 1

        if (reads === 1) {
          return HttpResponse.json(problemDetails(500), { status: 500 })
        }

        return HttpResponse.json({ items: [activeFavorite] })
      })
    )

    render(<FavoriteBarbers userId={USER_ID} />)

    const alert = await screen.findByRole('alert')

    expect(alert).toHaveTextContent('Не удалось загрузить избранное.')
    expect(screen.getByRole('heading', { name: /Избранные/ })).toBeInTheDocument()

    await user.click(screen.getByRole('button', { name: 'Повторить' }))

    expect(
      await screen.findByRole('link', { name: /Иван Петров/ })
    ).toBeInTheDocument()
    expect(reads).toBe(2)
  })

  it('401 прячется за гейтом входа, а не показывает ошибку', async () => {
    server.use(http.get('/api/users/me/favorites', () => unauthorized()))

    render(<FavoriteBarbers userId={USER_ID} />)

    await waitFor(() => {
      expect(screen.queryByText('Избранные')).not.toBeInTheDocument()
    })

    expect(screen.queryByRole('alert')).not.toBeInTheDocument()
  })

  it('десяток избранных показывает шесть карточек и ссылку на страницу', async () => {
    const many = Array.from({ length: 10 }, (_, index) => ({
      ...activeFavorite,
      barberProfileId: `22222222-2222-4222-8222-${String(index).padStart(12, '0')}`,
      displayName: `Барбер ${index + 1}`,
    }))

    server.use(
      http.get('/api/users/me/favorites', () =>
        HttpResponse.json({ items: many })
      )
    )

    render(<FavoriteBarbers userId={USER_ID} />)

    // Счётчик объясняет, что за краем прокрутки есть ещё мастера.
    expect(
      await screen.findByRole('heading', { name: 'Избранные (10)' })
    ).toBeInTheDocument()
    expect(cardLinks()).toHaveLength(6)
    expect(screen.getAllByRole('listitem')).toHaveLength(6)
    expect(cardLinks().map((link) => link.getAttribute('href'))).toStrictEqual(
      many
        .slice(0, 6)
        .map((barber) => `/barbers/${barber.barberProfileId}`)
    )

    expect(screen.getByRole('link', { name: 'Все избранные' })).toHaveAttribute(
      'href',
      '/account/favorites'
    )
    // Седьмой и дальше остаются только на полной странице.
    expect(screen.queryByText('Барбер 7')).not.toBeInTheDocument()
  })

  it('ровно шесть избранных показываются без ссылки «Все избранные»', async () => {
    const six = Array.from({ length: 6 }, (_, index) => ({
      ...activeFavorite,
      barberProfileId: `22222222-2222-4222-8222-${String(index).padStart(12, '0')}`,
      displayName: `Барбер ${index + 1}`,
    }))

    server.use(
      http.get('/api/users/me/favorites', () =>
        HttpResponse.json({ items: six })
      )
    )

    render(<FavoriteBarbers userId={USER_ID} />)

    expect(
      await screen.findByRole('heading', { name: 'Избранные (6)' })
    ).toBeInTheDocument()
    expect(cardLinks()).toHaveLength(6)
    expect(screen.getAllByRole('listitem')).toHaveLength(6)
    expect(
      screen.queryByRole('link', { name: 'Все избранные' })
    ).not.toBeInTheDocument()
  })

  it('седьмой избранный добавляет ссылку «Все избранные»', async () => {
    const seven = Array.from({ length: 7 }, (_, index) => ({
      ...activeFavorite,
      barberProfileId: `22222222-2222-4222-8222-${String(index).padStart(12, '0')}`,
      displayName: `Барбер ${index + 1}`,
    }))

    server.use(
      http.get('/api/users/me/favorites', () =>
        HttpResponse.json({ items: seven })
      )
    )

    render(<FavoriteBarbers userId={USER_ID} />)

    expect(
      await screen.findByRole('heading', { name: 'Избранные (7)' })
    ).toBeInTheDocument()
    expect(cardLinks()).toHaveLength(6)
    expect(screen.getByRole('link', { name: 'Все избранные' })).toHaveAttribute(
      'href',
      '/account/favorites'
    )
  })
})
