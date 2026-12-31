import { render, screen, waitFor } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import { http, HttpResponse } from 'msw'
import { beforeEach, describe, expect, it } from 'vitest'

import { ProfileProvider } from '@/components/profile-provider'
import { SessionContext, type SessionContextValue } from '@/hooks/use-session'
import type { SessionUser } from '@/lib/auth'
import type { MyProfile } from '@/lib/my-profile'
import { AccountPage } from '@/pages/account-page'
import { server } from '@/test/msw/server'

/**
 * Кабинет администратора — это «мои записи», а не админская выдача.
 *
 * Сервер без `userId` возвращает администратору все брони системы, поэтому обе
 * вкладки обязаны передавать id вошедшего пользователя.
 */

const ADMIN_ID = '55555555-5555-4555-8555-555555555555'

const profile: MyProfile = {
  id: ADMIN_ID,
  email: 'admin@barbersearch.test',
  firstName: 'Арина',
  lastName: 'Админова',
  phoneNumber: null,
  avatarUrl: null,
  isAvatarBlocked: false,
  avatarModerationStatus: 'Approved',
  avatarRejectionReason: null,
  telegramUsername: null,
  isTelegramUsernameVerified: false,
  maxUsername: null,
  role: 'Admin',
  barberProfileId: null,
  isEmailVerified: true,
  isPhoneVerified: false,
  createdAt: '2026-09-01T10:00:00Z',
  lastLoginAt: null,
}

const user: SessionUser = {
  id: profile.id,
  email: profile.email,
  role: profile.role,
  barberProfileId: profile.barberProfileId,
  isEmailVerified: profile.isEmailVerified,
}

const session: SessionContextValue = {
  status: 'authenticated',
  user,
  signIn: async () => user,
  signOut: async () => {},
  retrySession: () => {},
}

beforeEach(() => {
  window.history.replaceState(null, '', '/account')
})

describe('AccountPage: только свои записи', () => {
  it('передаёт id администратора в «Предстоящие» и «Историю»', async () => {
    const userEvents = userEvent.setup()
    const requests: URL[] = []

    server.use(
      http.get('/api/v1/users/me', () => HttpResponse.json(profile)),
      http.get('/api/v1/bookings', ({ request }) => {
        requests.push(new URL(request.url))

        return HttpResponse.json({ items: [], nextCursor: null })
      })
    )

    render(
      <SessionContext.Provider value={session}>
        <ProfileProvider>
          <AccountPage />
        </ProfileProvider>
      </SessionContext.Provider>
    )

    await userEvents.click(
      await screen.findByRole('tab', { name: 'История' })
    )

    await waitFor(() => {
      const scopes = requests.map((url) => url.searchParams.get('scope'))

      expect(scopes).toContain('upcoming')
      expect(scopes).toContain('past')
    })

    for (const scope of ['upcoming', 'past']) {
      const request = requests.find(
        (url) => url.searchParams.get('scope') === scope
      )

      expect(request?.searchParams.get('userId')).toBe(ADMIN_ID)
    }
  })
})

describe('AccountPage: без блока избранного', () => {
  it('не рисует «Избранные» и не запрашивает список', async () => {
    const favoriteReads: string[] = []

    server.use(
      http.get('/api/v1/users/me', () => HttpResponse.json(profile)),
      http.get('/api/v1/bookings', () =>
        HttpResponse.json({ items: [], nextCursor: null })
      ),
      http.get('/api/v1/users/me/favorites', ({ request }) => {
        favoriteReads.push(request.url)

        return HttpResponse.json({ items: [] })
      })
    )

    render(
      <SessionContext.Provider value={session}>
        <ProfileProvider>
          <AccountPage />
        </ProfileProvider>
      </SessionContext.Provider>
    )

    await screen.findByRole('tab', { name: 'История' })

    // Избранное живёт только на своём экране: страница записей про визиты.
    expect(screen.queryByText(/Избранные/)).not.toBeInTheDocument()
    expect(favoriteReads).toHaveLength(0)
  })
})

describe('AccountPage: без заявки на роль мастера', () => {
  it('не читает /barber-requests/mine и не показывает «Стать мастером»', async () => {
    const requestReads: string[] = []
    const customerProfile: MyProfile = {
      ...profile,
      id: '66666666-6666-4666-8666-666666666666',
      email: 'client@barbersearch.test',
      role: 'Customer',
    }
    const customerUser: SessionUser = {
      id: customerProfile.id,
      email: customerProfile.email,
      role: customerProfile.role,
      barberProfileId: customerProfile.barberProfileId,
      isEmailVerified: customerProfile.isEmailVerified,
    }

    server.use(
      http.get('/api/v1/users/me', () => HttpResponse.json(customerProfile)),
      http.get('/api/v1/bookings', () =>
        HttpResponse.json({ items: [], nextCursor: null })
      ),
      http.get('/api/v1/barber-requests/mine', ({ request }) => {
        requestReads.push(request.url)

        return HttpResponse.json({ request: null })
      })
    )

    render(
      <SessionContext.Provider value={{ ...session, user: customerUser }}>
        <ProfileProvider>
          <AccountPage />
        </ProfileProvider>
      </SessionContext.Provider>
    )

    await screen.findByRole('tab', { name: 'История' })

    // Заявка читается только на публичной странице и в онбординге мастера.
    expect(requestReads).toHaveLength(0)
    expect(screen.queryByText('Стать мастером')).not.toBeInTheDocument()
    expect(
      screen.queryByRole('link', { name: /Стать мастером/ })
    ).not.toBeInTheDocument()
    expect(
      screen.queryByRole('button', { name: /Стать мастером/ })
    ).not.toBeInTheDocument()
  })
})
