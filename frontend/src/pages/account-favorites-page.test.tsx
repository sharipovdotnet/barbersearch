import { render, screen, waitFor } from '@testing-library/react'
import { http, HttpResponse } from 'msw'
import { beforeEach, describe, expect, it } from 'vitest'

import { ProfileProvider } from '@/components/profile-provider'
import { resetFavoritesStore } from '@/hooks/use-favorites'
import { SessionContext, type SessionContextValue } from '@/hooks/use-session'
import type { SessionUser } from '@/lib/auth'
import type { MyProfile } from '@/lib/my-profile'
import { AccountFavoritesPage } from '@/pages/account-favorites-page'
import { countRequests } from '@/test/msw/requests'
import { server } from '@/test/msw/server'

const FAVORITES_URL = '/api/v1/users/me/favorites'

const profile: MyProfile = {
  id: '11111111-1111-4111-8111-111111111111',
  email: 'client@barbersearch.test',
  firstName: 'Мария',
  lastName: 'Кузнецова',
  phoneNumber: null,
  avatarUrl: null,
  isAvatarBlocked: false,
  avatarModerationStatus: 'Approved',
  avatarRejectionReason: null,
  telegramUsername: null,
  isTelegramUsernameVerified: false,
  maxUsername: null,
  role: 'Customer',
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

function sessionValue(
  status: SessionContextValue['status'],
  currentUser: SessionContextValue['user']
): SessionContextValue {
  return {
    status,
    user: currentUser,
    signIn: async () => user,
    signOut: async () => {},
    retrySession: () => {},
  }
}

function renderPage(
  status: SessionContextValue['status'] = 'authenticated',
  currentUser: SessionContextValue['user'] = user
) {
  return render(
    <SessionContext.Provider value={sessionValue(status, currentUser)}>
      <ProfileProvider>
        <AccountFavoritesPage />
      </ProfileProvider>
    </SessionContext.Provider>
  )
}

beforeEach(() => {
  resetFavoritesStore()
  document.title = ''
  window.history.replaceState(null, '', '/account/favorites')
})

describe('AccountFavoritesPage', () => {
  it('ставит заголовок вкладки и показывает раздел избранного', async () => {
    server.use(
      http.get('/api/v1/users/me', () => HttpResponse.json(profile)),
      http.get(FAVORITES_URL, () => HttpResponse.json({ items: [] }))
    )

    renderPage()

    expect(await screen.findByText('Мария Кузнецова')).toBeInTheDocument()
    expect(
      screen.getByRole('heading', { name: 'Избранное', level: 1 })
    ).toBeInTheDocument()

    await waitFor(() => {
      expect(document.title).toBe('Избранное — Klipp')
    })
  })

  it('аноним видит гейт входа и не запрашивает избранное', () => {
    const requests = countRequests(FAVORITES_URL)

    renderPage('anonymous', null)

    expect(
      screen.getByText('Войдите, чтобы увидеть избранное')
    ).toBeInTheDocument()
    expect(screen.getByRole('button', { name: 'Войти' })).toBeInTheDocument()
    expect(requests()).toBe(0)
  })
})
