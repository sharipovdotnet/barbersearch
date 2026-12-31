import { render, screen, waitFor } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import { http, HttpResponse } from 'msw'
import { beforeEach, describe, expect, it, vi } from 'vitest'

import { ProfileProvider } from '@/components/profile-provider'
import { SessionContext, type SessionContextValue } from '@/hooks/use-session'
import type { SessionUser } from '@/lib/auth'
import type { MyProfile } from '@/lib/my-profile'
import { AccountSupportPage } from '@/pages/account-support-page'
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

const CLIENT_MESSAGE = {
  id: 'bbbbbbbb-bbbb-4bbb-8bbb-bbbbbbbbbbbb',
  sender: 'Customer',
  body: 'Не могу отменить запись',
  createdAt: '2026-12-10T10:05:00Z',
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
        <AccountSupportPage />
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
  window.history.replaceState(null, '', '/account/messages/support')
})

describe('AccountSupportPage', () => {
  it('показывает поддержку с честным экраном и заголовком вкладки', async () => {
    await renderSignedInPage()

    expect(
      await screen.findByRole('radio', { name: 'Оплата' })
    ).toBeInTheDocument()
    expect(
      screen.getByRole('heading', { name: 'Поддержка', level: 1 })
    ).toBeInTheDocument()
    expect(
      screen.getByText(
        'Обращения в поддержку: опишите вопрос — переписка сохранится здесь.'
      )
    ).toBeInTheDocument()
    expect(
      screen.getByRole('heading', { name: 'Чат с поддержкой', level: 2 })
    ).toBeInTheDocument()
    expect(
      screen.getByText('Опишите вопрос — ответ появится здесь.')
    ).toBeInTheDocument()
    expect(
      screen.getByText(
        'Поддержка никогда не просит пароль или код из письма. Не отправляйте их в чат.'
      )
    ).toBeInTheDocument()
    expect(
      screen.getByRole('textbox', { name: 'Ваше сообщение' })
    ).toBeInTheDocument()
    expect(screen.getByRole('button', { name: 'Отправить' })).toBeDisabled()

    expect(screen.queryByText(/Я поддержка Klipp/)).not.toBeInTheDocument()
    expect(screen.queryByText(/печатает/)).not.toBeInTheDocument()

    await waitFor(() => {
      expect(document.title).toBe('Поддержка — Klipp')
    })
  })

  it('показывает переписку активного обращения из API', async () => {
    server.use(
      http.get('/api/v1/support/active', () =>
        HttpResponse.json({
          request: {
            id: 'aaaaaaaa-aaaa-4aaa-8aaa-aaaaaaaaaaaa',
            topic: 'Booking',
            status: 'AwaitingSupport',
            hasUnread: false,
            createdAt: '2026-12-10T10:00:00Z',
            lastMessageAt: '2026-12-10T10:05:00Z',
            closedAt: null,
            messages: [CLIENT_MESSAGE],
          },
        })
      )
    )

    await renderSignedInPage()

    const log = await screen.findByRole('log', {
      name: 'Переписка с поддержкой',
    })

    expect(log).toHaveTextContent('Не могу отменить запись')
    expect(screen.getByText('Ожидает ответа поддержки')).toBeInTheDocument()
    expect(
      screen.getByRole('textbox', { name: 'Ваше сообщение' })
    ).toBeInTheDocument()
  })

  it('показывает ссылку назад к хабу «Сообщений» и переходит по ней без перезагрузки', async () => {
    const userEvents = userEvent.setup()
    const pushState = vi.spyOn(window.history, 'pushState')

    await renderSignedInPage()

    const backLink = screen.getByRole('link', { name: 'Назад к сообщениям' })

    expect(backLink).toHaveAttribute('href', '/account/messages')

    await userEvents.click(backLink)

    // pushState вместо перезагрузки: SPA-переход по настоящей ссылке.
    expect(pushState).toHaveBeenCalledWith(null, '', '/account/messages')
    expect(window.location.pathname).toBe('/account/messages')
  })

  it('аноним видит гейт входа и не видит чат', () => {
    renderPage('anonymous', null)

    expect(
      screen.getByText('Войдите, чтобы открыть поддержку')
    ).toBeInTheDocument()
    expect(
      screen.getByText(
        'Чат с поддержкой доступен после входа. Вход по email и паролю.'
      )
    ).toBeInTheDocument()
    expect(screen.getByRole('button', { name: 'Войти' })).toBeInTheDocument()
    expect(
      screen.queryByRole('heading', { name: 'Чат с поддержкой' })
    ).not.toBeInTheDocument()
    expect(
      screen.queryByRole('textbox', { name: 'Ваше сообщение' })
    ).not.toBeInTheDocument()
  })
})
