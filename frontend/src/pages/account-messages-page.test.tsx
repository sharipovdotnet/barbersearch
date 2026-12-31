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
        <AccountMessagesPage />
      </ProfileProvider>
    </SessionContext.Provider>
  )
}

/** Поднимает кабинет с профилем из MSW и ждёт, пока каркас его подтянет. */
async function renderSignedInPage() {
  server.use(http.get('/api/v1/users/me', () => HttpResponse.json(profile)))

  const view = renderPage()

  await screen.findByText('Мария Кузнецова')

  return view
}

beforeEach(() => {
  document.title = ''
  window.history.replaceState(null, '', '/account/messages')
})

describe('AccountMessagesPage', () => {
  it('показывает хаб «Сообщений»: раздел «Поддержка» и заголовок вкладки', async () => {
    await renderSignedInPage()

    expect(
      screen.getByRole('heading', { name: 'Сообщения', level: 1 })
    ).toBeInTheDocument()

    const supportLink = screen.getByRole('link', { name: /Поддержка/ })

    expect(supportLink).toHaveAttribute('href', '/account/messages/support')
    expect(supportLink).toHaveAccessibleName(/Поддержка/)
    expect(
      screen.getByText(
        'Обращения в поддержку: напишите о записи, оплате или аккаунте.'
      )
    ).toBeInTheDocument()
    expect(
      screen.getByText(
        'Обращения в поддержку: переписка и история. Выберите раздел, чтобы открыть его.'
      )
    ).toBeInTheDocument()
    expect(screen.queryByText(/Личные сообщения/)).not.toBeInTheDocument()
    expect(
      screen.getByRole('navigation', { name: 'Разделы сообщений' })
    ).toBeInTheDocument()

    // Чат — отдельная вложенная страница, на хабе его нет.
    expect(
      screen.queryByRole('heading', { name: 'Чат с поддержкой' })
    ).not.toBeInTheDocument()
    expect(
      screen.queryByRole('textbox', { name: 'Ваше сообщение' })
    ).not.toBeInTheDocument()

    await waitFor(() => {
      expect(document.title).toBe('Сообщения — Klipp')
    })
  })

  it('аноним видит гейт входа и не видит ссылку на поддержку', () => {
    renderPage('anonymous', null)

    expect(
      screen.getByText('Войдите, чтобы открыть сообщения')
    ).toBeInTheDocument()
    expect(
      screen.getByText(
        'Обращения в поддержку. Выберите раздел, чтобы открыть его. Вход по email и паролю.'
      )
    ).toBeInTheDocument()
    expect(screen.getByRole('button', { name: 'Войти' })).toBeInTheDocument()
    expect(
      screen.queryByRole('link', { name: /Поддержка/ })
    ).not.toBeInTheDocument()
  })

  it('ссылка на поддержку переводит внутри приложения без перезагрузки', async () => {
    const userEvents = userEvent.setup()
    const pushState = vi.spyOn(window.history, 'pushState')

    await renderSignedInPage()

    await userEvents.click(screen.getByRole('link', { name: /Поддержка/ }))

    // pushState вместо перезагрузки: SPA-переход по настоящей ссылке.
    expect(pushState).toHaveBeenCalledWith(
      null,
      '',
      '/account/messages/support'
    )
    expect(window.location.pathname).toBe('/account/messages/support')
  })
})
