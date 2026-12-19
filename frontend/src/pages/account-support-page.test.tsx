import { render, screen, waitFor, within } from '@testing-library/react'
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

const GREETING =
  'Здравствуйте! Я поддержка Klipp. Расскажите, что случилось: помогу с записями, оплатой и входом в аккаунт.'
const BOOKING_REPLY =
  'Записи, перенос и отмена доступны в разделе «Записи». Откройте нужный визит и выберите действие; если кнопки отмены нет, до визита осталось слишком мало времени.'
const ACCOUNT_REPLY =
  'Для входа нужны email и пароль. Если пароль забыт, восстановите его на странице входа, а подтверждение адреса — в разделе «Безопасность».'
const THANKS_REPLY =
  'Пожалуйста! Если появятся ещё вопросы — напишите здесь.'
const GENERAL_REPLY =
  'Спасибо, сообщение принято. Опишите ситуацию подробнее — например, что вы делали и что пошло не так, — и я помогу разобраться.'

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
  it('показывает поддержку с чатом, приветствием и заголовком вкладки', async () => {
    await renderSignedInPage()

    expect(
      screen.getByRole('heading', { name: 'Поддержка', level: 1 })
    ).toBeInTheDocument()
    expect(
      screen.getByRole('heading', { name: 'Чат с поддержкой', level: 2 })
    ).toBeInTheDocument()

    const log = screen.getByRole('log', { name: 'Переписка с поддержкой' })

    expect(within(log).getByText(GREETING)).toBeInTheDocument()
    expect(
      screen.getByRole('textbox', { name: 'Ваше сообщение' })
    ).toBeInTheDocument()
    expect(screen.getByRole('button', { name: 'Отправить' })).toBeInTheDocument()
    expect(screen.getByText('Опишите вопрос — ответ появится здесь.')).toBeInTheDocument()

    await waitFor(() => {
      expect(document.title).toBe('Поддержка — Klipp')
    })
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

  it('отправляет сообщение, очищает поле и получает ответ по теме записи', async () => {
    const userEvents = userEvent.setup()

    await renderSignedInPage()

    const textarea = screen.getByRole('textbox', { name: 'Ваше сообщение' })
    const log = screen.getByRole('log', { name: 'Переписка с поддержкой' })

    await userEvents.type(textarea, 'Не могу отменить запись')
    await userEvents.click(screen.getByRole('button', { name: 'Отправить' }))

    expect(textarea).toHaveValue('')
    expect(within(log).getByText('Не могу отменить запись')).toBeInTheDocument()
    expect(screen.getByText('Поддержка печатает…')).toBeInTheDocument()

    await waitFor(
      () => {
        expect(within(log).getByText(BOOKING_REPLY)).toBeInTheDocument()
      },
      { timeout: 4000 }
    )

    expect(screen.queryByText('Поддержка печатает…')).not.toBeInTheDocument()
  })

  it('не отправляет пустое и пробельное сообщение', async () => {
    const userEvents = userEvent.setup()

    await renderSignedInPage()

    const textarea = screen.getByRole('textbox', { name: 'Ваше сообщение' })
    const log = screen.getByRole('log', { name: 'Переписка с поддержкой' })
    const sendButton = screen.getByRole('button', { name: 'Отправить' })

    expect(sendButton).toBeDisabled()

    await userEvents.type(textarea, '   ')

    expect(sendButton).toBeDisabled()

    await userEvents.keyboard('{Enter}')

    expect(textarea).toHaveValue('   ')
    expect(within(log).getAllByRole('listitem')).toHaveLength(1)
    expect(screen.queryByText('Поддержка печатает…')).not.toBeInTheDocument()
  })

  it('Shift+Enter добавляет перенос строки и не отправляет сообщение', async () => {
    const userEvents = userEvent.setup()

    await renderSignedInPage()

    const textarea = screen.getByRole('textbox', { name: 'Ваше сообщение' })
    const log = screen.getByRole('log', { name: 'Переписка с поддержкой' })

    await userEvents.type(textarea, 'Привет')
    await userEvents.keyboard('{Shift>}{Enter}{/Shift}')

    expect(textarea).toHaveValue('Привет\n')
    expect(within(log).getAllByRole('listitem')).toHaveLength(1)
    expect(within(log).queryByText('Привет')).not.toBeInTheDocument()
  })

  it('быстрая подсказка отправляет сообщение и получает ответ по теме аккаунта', async () => {
    const userEvents = userEvent.setup()

    await renderSignedInPage()

    const log = screen.getByRole('log', { name: 'Переписка с поддержкой' })

    await userEvents.click(
      screen.getByRole('button', { name: 'Как изменить пароль' })
    )

    expect(within(log).getByText('Как изменить пароль')).toBeInTheDocument()

    await waitFor(
      () => {
        expect(within(log).getByText(ACCOUNT_REPLY)).toBeInTheDocument()
      },
      { timeout: 4000 }
    )
  })

  it('на два сообщения подряд приходят оба ответа: благодарность и общий', async () => {
    const userEvents = userEvent.setup()

    await renderSignedInPage()

    const textarea = screen.getByRole('textbox', { name: 'Ваше сообщение' })
    const log = screen.getByRole('log', { name: 'Переписка с поддержкой' })

    await userEvents.type(textarea, 'Спасибо!')
    await userEvents.keyboard('{Enter}')
    await userEvents.type(textarea, 'У меня проблема')
    await userEvents.keyboard('{Enter}')

    expect(within(log).getAllByRole('listitem')).toHaveLength(3)

    await waitFor(
      () => {
        expect(within(log).getByText(THANKS_REPLY)).toBeInTheDocument()
        expect(within(log).getByText(GENERAL_REPLY)).toBeInTheDocument()
      },
      { timeout: 4000 }
    )

    expect(within(log).getAllByRole('listitem')).toHaveLength(5)
    expect(screen.queryByText('Поддержка печатает…')).not.toBeInTheDocument()
  })
})
