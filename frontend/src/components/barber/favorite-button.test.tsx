import { render, screen, waitFor, within } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import { http, HttpResponse } from 'msw'
import { beforeEach, describe, expect, it } from 'vitest'

import { FavoriteButton } from '@/components/barber/favorite-button'
import { SessionProvider } from '@/components/session-provider'
import { resetFavoritesStore } from '@/hooks/use-favorites'
import { SessionContext, type SessionContextValue } from '@/hooks/use-session'
import type { BarberProfile } from '@/lib/catalog'
import {
  noContent,
  problemDetails,
  testBarberProfile,
  testUser,
  unauthorized,
} from '@/test/msw/handlers'
import { server } from '@/test/msw/server'

const BARBER_ID = testBarberProfile.id
const OTHER_BARBER: BarberProfile = {
  ...testBarberProfile,
  userId: '44444444-4444-4444-8444-444444444444',
}

const signedInSession: SessionContextValue = {
  status: 'authenticated',
  user: testUser,
  signIn: async () => testUser,
  signOut: async () => {},
  retrySession: () => {},
}

const anonymousSession: SessionContextValue = {
  status: 'anonymous',
  user: null,
  signIn: async () => testUser,
  signOut: async () => {},
  retrySession: () => {},
}

function renderButton(
  profile: BarberProfile,
  session: SessionContextValue = signedInSession
) {
  return render(
    <SessionContext.Provider value={session}>
      <FavoriteButton profile={profile} />
    </SessionContext.Provider>
  )
}

function serveEmptyFavorites(): void {
  server.use(
    http.get('/api/v1/users/me/favorites', () =>
      HttpResponse.json({ items: [] })
    )
  )
}

beforeEach(() => {
  resetFavoritesStore()
  window.history.replaceState(null, '', '/barbers')
})

describe('FavoriteButton: подписанный пользователь', () => {
  it('переключает aria-pressed и шлёт POST/DELETE с CSRF', async () => {
    const user = userEvent.setup()
    const writes: { method: string; csrfToken: string | null }[] = []

    serveEmptyFavorites()
    server.use(
      http.post('/api/v1/users/:userId/favorites/:barberProfileId', ({ request }) => {
        writes.push({
          method: request.method,
          csrfToken: request.headers.get('X-CSRF-TOKEN'),
        })

        return new HttpResponse(null, { status: 204 })
      }),
      http.delete(
        '/api/v1/users/:userId/favorites/:barberProfileId',
        ({ request }) => {
          writes.push({
            method: request.method,
            csrfToken: request.headers.get('X-CSRF-TOKEN'),
          })

          return new HttpResponse(null, { status: 204 })
        }
      )
    )

    renderButton(OTHER_BARBER)

    const button = await screen.findByRole('button', { name: 'В избранное' })

    expect(button).toHaveAttribute('aria-pressed', 'false')
    await waitFor(() => expect(button).not.toBeDisabled())

    await user.click(button)

    await waitFor(() => {
      expect(
        screen.getByRole('button', { name: 'В избранном' })
      ).toHaveAttribute('aria-pressed', 'true')
    })

    await user.click(screen.getByRole('button', { name: 'В избранном' }))

    await waitFor(() => {
      expect(
        screen.getByRole('button', { name: 'В избранное' })
      ).toHaveAttribute('aria-pressed', 'false')
    })

    expect(writes.map((write) => write.method)).toStrictEqual([
      'POST',
      'DELETE',
    ])
    expect(writes[0].csrfToken).toBe('csrf-token')
  })

  it('на своей карточке кнопки нет', () => {
    serveEmptyFavorites()

    renderButton({ ...testBarberProfile, userId: testUser.id })

    expect(
      screen.queryByRole('button', { name: /избранн/i })
    ).not.toBeInTheDocument()
  })

  it('ошибку сервера показывает role="alert" по-русски', async () => {
    const user = userEvent.setup()

    serveEmptyFavorites()
    server.use(
      http.post('/api/v1/users/:userId/favorites/:barberProfileId', () =>
        HttpResponse.json(problemDetails(429), { status: 429 })
      )
    )

    renderButton(OTHER_BARBER)

    const button = await screen.findByRole('button', { name: 'В избранное' })
    await waitFor(() => expect(button).not.toBeDisabled())

    await user.click(button)

    expect(await screen.findByRole('alert')).toHaveTextContent(
      'Слишком много запросов. Подождите минуту и повторите.'
    )
    expect(button).toHaveAttribute('aria-pressed', 'false')
  })

  it('пока запрос идёт, кнопка busy и disabled', async () => {
    const user = userEvent.setup()
    let release: () => void = () => {}
    const gate = new Promise<void>((resolve) => {
      release = resolve
    })

    serveEmptyFavorites()
    server.use(
      http.post('/api/v1/users/:userId/favorites/:barberProfileId', async () => {
        await gate
        return new HttpResponse(null, { status: 204 })
      })
    )

    renderButton(OTHER_BARBER)

    const button = await screen.findByRole('button', { name: 'В избранное' })
    await waitFor(() => expect(button).not.toBeDisabled())

    await user.click(button)

    await waitFor(() => {
      expect(button).toHaveAttribute('aria-busy', 'true')
      expect(button).toBeDisabled()
    })

    release()

    await waitFor(() => {
      expect(button).toHaveAttribute('aria-busy', 'false')
      expect(button).toHaveAccessibleName('В избранном')
    })
  })
})

describe('FavoriteButton: гость', () => {
  it('клик открывает существующий диалог входа', async () => {
    const user = userEvent.setup()

    renderButton(OTHER_BARBER, anonymousSession)

    await user.click(screen.getByRole('button', { name: 'В избранное' }))

    expect(
      await screen.findByRole('dialog', { name: 'Вход в Hairo' })
    ).toBeInTheDocument()
  })

  it('после входа отложенное добавление выполняется само', async () => {
    const user = userEvent.setup()
    const posts: string[] = []
    let signedIn = false

    server.use(
      http.post('/api/v1/auth/login/cookie', () => {
        signedIn = true
        return noContent()
      }),
      http.get('/api/v1/auth/me', () =>
        signedIn ? HttpResponse.json(testUser) : unauthorized()
      ),
      http.get('/api/v1/users/me/favorites', () =>
        HttpResponse.json({ items: [] })
      ),
      http.post(
        '/api/v1/users/:userId/favorites/:barberProfileId',
        ({ params }) => {
          posts.push(String(params.barberProfileId))
          return new HttpResponse(null, { status: 204 })
        }
      )
    )

    render(
      <SessionProvider>
        <FavoriteButton profile={OTHER_BARBER} />
      </SessionProvider>
    )

    const button = await screen.findByRole('button', { name: 'В избранное' })
    await waitFor(() => expect(button).not.toBeDisabled())

    await user.click(button)

    const dialog = await screen.findByRole('dialog', {
      name: 'Вход в Hairo',
    })

    await user.type(within(dialog).getByLabelText('Email'), testUser.email)
    await user.type(within(dialog).getByLabelText('Пароль'), 'secret-pass')
    await user.click(within(dialog).getByRole('button', { name: 'Войти' }))

    await waitFor(() => {
      expect(posts).toStrictEqual([BARBER_ID])
    })
    expect(
      await screen.findByRole('button', { name: 'В избранном' })
    ).toHaveAttribute('aria-pressed', 'true')
  })
})
