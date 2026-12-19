import { render, screen, waitFor } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import { http, HttpResponse } from 'msw'
import { beforeEach, describe, expect, it, vi } from 'vitest'

import { ProfileProvider } from '@/components/profile-provider'
import { SessionContext, type SessionContextValue } from '@/hooks/use-session'
import type { SessionUser } from '@/lib/auth'
import type { MyProfile } from '@/lib/my-profile'
import { AccountMessagesPage } from '@/pages/account-messages-page'
import { server } from '@/test/msw/server'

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
        <AccountMessagesPage />
      </ProfileProvider>
    </SessionContext.Provider>
  )
}

beforeEach(() => {
  document.title = ''
  window.history.replaceState(null, '', '/account/messages')
})

describe('AccountMessagesPage', () => {
  it('показывает пустой ящик, заголовок вкладки и ссылку на записи', async () => {
    server.use(http.get('/api/v1/users/me', () => HttpResponse.json(profile)))

    renderPage()

    expect(await screen.findByText('Мария Кузнецова')).toBeInTheDocument()
    expect(
      screen.getByRole('heading', { name: 'Сообщения', level: 1 })
    ).toBeInTheDocument()
    expect(
      screen.getByRole('heading', { name: 'Сообщений пока нет', level: 2 })
    ).toBeInTheDocument()
    expect(screen.getByRole('link', { name: 'Открыть записи' })).toHaveAttribute(
      'href',
      '/account'
    )
    expect(
      screen.getByText(
        'Личной переписки в Klipp пока нет. Уведомления о записях и их изменениях остаются в «Записях».'
      )
    ).toBeInTheDocument()

    await waitFor(() => {
      expect(document.title).toBe('Сообщения — Klipp')
    })
  })

  it('аноним видит гейт входа и не видит пустой ящик', () => {
    renderPage('anonymous', null)

    expect(
      screen.getByText('Войдите, чтобы открыть сообщения')
    ).toBeInTheDocument()
    expect(screen.getByRole('button', { name: 'Войти' })).toBeInTheDocument()
    expect(
      screen.queryByRole('heading', { name: 'Сообщений пока нет' })
    ).not.toBeInTheDocument()
    expect(
      screen.queryByRole('link', { name: 'Открыть записи' })
    ).not.toBeInTheDocument()
  })

  it('кнопка «Открыть записи» переходит на /account без перезагрузки', async () => {
    const userEvents = userEvent.setup()
    const pushState = vi.spyOn(window.history, 'pushState')

    server.use(http.get('/api/v1/users/me', () => HttpResponse.json(profile)))

    renderPage()

    const link = await screen.findByRole('link', { name: 'Открыть записи' })

    await userEvents.click(link)

    expect(window.location.pathname).toBe('/account')
    expect(window.location.search).toBe('')
    expect(pushState).toHaveBeenCalled()
  })
})
