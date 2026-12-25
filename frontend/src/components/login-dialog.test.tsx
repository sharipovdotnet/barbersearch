import { render, screen, waitFor, within } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import { http, HttpResponse } from 'msw'
import { beforeEach, describe, expect, it, vi } from 'vitest'

import { LoginDialog } from '@/components/login-dialog'
import { SessionProvider } from '@/components/session-provider'
import type { SessionUser } from '@/lib/auth'
import type { AuthIntent } from '@/lib/register-path'
import {
  noContent,
  problemDetails,
  testUser,
  unauthorized,
} from '@/test/msw/handlers'
import { recordRequests } from '@/test/msw/requests'
import { server } from '@/test/msw/server'

const BARBER: SessionUser = {
  ...testUser,
  role: 'Barber',
  barberProfileId: '22222222-2222-4222-8222-222222222222',
}

const ADMIN: SessionUser = { ...testUser, role: 'Admin' }

/** Диалог живёт внутри настоящей сессии: вход — это `signIn` из `SessionProvider`. */
function renderDialog(
  props: {
    redirectTo?: string | null
    onSignedIn?: () => void
    intent?: AuthIntent
  } = {}
) {
  render(
    <SessionProvider>
      <LoginDialog redirectTo={null} {...props} />
    </SessionProvider>
  )
}

/** Вход тем же путём, что и у пользователя: открыть диалог, ввести данные, отправить. */
async function signInAs(
  user: ReturnType<typeof userEvent.setup>,
  email: string,
  options: { redirectTo?: string | null } = {}
) {
  renderDialog(options)

  const dialog = await openDialog(user)
  await user.type(within(dialog).getByLabelText('Email'), email)
  await user.type(within(dialog).getByLabelText('Пароль'), 'secret-pass')
  await user.click(submitButton(dialog))
}

/** `/auth/me` отдаёт пользователя только после успешного `POST /login/cookie`. */
function mockSignedInUser(signedInUser: SessionUser) {
  let signedIn = false

  server.use(
    http.post('/api/v1/auth/login/cookie', () => {
      signedIn = true
      return noContent()
    }),
    http.get('/api/v1/auth/me', () =>
      signedIn ? HttpResponse.json(signedInUser) : unauthorized()
    )
  )
}

beforeEach(() => {
  window.history.replaceState(null, '', '/')
})

/** Открытие — кликом по триггеру в шапке, как это делает пользователь. */
async function openDialog(user: ReturnType<typeof userEvent.setup>) {
  await user.click(screen.getByRole('button', { name: 'Войти' }))

  return await screen.findByRole('dialog')
}

function submitButton(dialog: HTMLElement): HTMLElement {
  return within(dialog).getByRole('button', { name: 'Войти' })
}

function loginFailure(status: number, errorCodes: string[]) {
  return HttpResponse.json(
    problemDetails(status, {
      detail: 'Server diagnostic text.',
      errorCodes,
    }),
    { status }
  )
}

describe('LoginDialog', () => {
  it('по умолчанию сохраняет клиентское описание и ссылку на /register', async () => {
    const user = userEvent.setup()

    renderDialog()
    const dialog = await openDialog(user)

    expect(
      within(dialog).getByText(
        'Войдите, чтобы записываться к мастерам и управлять бронированиями.'
      )
    ).toBeInTheDocument()
    expect(
      within(dialog).getByRole('link', { name: 'Зарегистрироваться' })
    ).toHaveAttribute('href', '/register')
  })

  it('в мастер-намерении объясняет заявку и ведёт регистрацию на /register?master=1', async () => {
    const user = userEvent.setup()

    renderDialog({ intent: 'master' })
    const dialog = await openDialog(user)

    expect(
      within(dialog).getByText('Войдите, чтобы подать заявку мастера.')
    ).toBeInTheDocument()
    expect(
      within(dialog).queryByText(
        'Войдите, чтобы записываться к мастерам и управлять бронированиями.'
      )
    ).not.toBeInTheDocument()

    const registerLink = within(dialog).getByRole('link', {
      name: 'Зарегистрироваться',
    })
    expect(registerLink).toHaveAttribute('href', '/register?master=1')

    await user.click(registerLink)

    await waitFor(() => {
      expect(screen.queryByRole('dialog')).not.toBeInTheDocument()
    })
    expect(window.location.pathname).toBe('/register')
    expect(window.location.search).toBe('?master=1')
  })

  it('на пустой сабмит показывает обе ошибки и не делает запросов', async () => {
    const user = userEvent.setup()
    const requests = recordRequests()

    renderDialog()
    const dialog = await openDialog(user)

    await user.click(submitButton(dialog))

    expect(within(dialog).getByText('Введите email.')).toBeInTheDocument()
    expect(within(dialog).getByText('Введите пароль.')).toBeInTheDocument()
    expect(
      requests.filter((path) => !path.startsWith('/api/v1/auth/me'))
    ).toStrictEqual([])
  })

  it('на кривой email показывает подсказку про опечатку — русская копия', async () => {
    const user = userEvent.setup()

    renderDialog()
    const dialog = await openDialog(user)

    await user.type(within(dialog).getByLabelText('Email'), 'not-an-email')
    await user.type(within(dialog).getByLabelText('Пароль'), 'secret-pass')
    await user.click(submitButton(dialog))

    expect(
      within(dialog).getByText('Похоже, в адресе опечатка.')
    ).toBeInTheDocument()
  })

  it('на пароль длиннее 128 символов показывает верхнюю границу', async () => {
    const user = userEvent.setup()

    renderDialog()
    const dialog = await openDialog(user)

    await user.type(
      within(dialog).getByLabelText('Email'),
      'client@barbersearch.test'
    )
    // Вставка вместо 129 нажатий: onChange срабатывает один раз, тест не ждёт ввода.
    await user.click(within(dialog).getByLabelText('Пароль'))
    await user.paste('a'.repeat(129))
    await user.click(submitButton(dialog))

    expect(within(dialog).getByText('Максимум 128 символов.')).toBeInTheDocument()
  })

  it('сбрасывает ошибку поля при вводе', async () => {
    const user = userEvent.setup()

    renderDialog()
    const dialog = await openDialog(user)

    await user.click(submitButton(dialog))
    expect(within(dialog).getByText('Введите email.')).toBeInTheDocument()

    await user.type(within(dialog).getByLabelText('Email'), 'c')

    expect(within(dialog).queryByText('Введите email.')).not.toBeInTheDocument()
  })

  it('показывает pending: поля и кнопка disabled, форма aria-busy, спиннер aria-hidden', async () => {
    const user = userEvent.setup()
    let release: (() => void) | undefined
    const gate = new Promise<void>((resolve) => {
      release = resolve
    })

    server.use(
      http.post('/api/v1/auth/login/cookie', async () => {
        await gate
        return noContent()
      }),
      http.get('/api/v1/auth/me', () => HttpResponse.json(testUser))
    )

    renderDialog()
    const dialog = await openDialog(user)

    await user.type(
      within(dialog).getByLabelText('Email'),
      'client@barbersearch.test'
    )
    await user.type(within(dialog).getByLabelText('Пароль'), 'secret-pass')
    await user.click(submitButton(dialog))

    const pendingButton = await within(dialog).findByRole('button', {
      name: 'Входим…',
    })

    expect(pendingButton).toBeDisabled()
    expect(within(dialog).getByLabelText('Email')).toBeDisabled()
    expect(within(dialog).getByLabelText('Пароль')).toBeDisabled()
    expect(dialog.querySelector('form')).toHaveAttribute('aria-busy', 'true')
    expect(pendingButton.querySelector('svg')).toHaveAttribute(
      'aria-hidden',
      'true'
    )

    release?.()
    await waitFor(() => {
      expect(screen.queryByRole('dialog')).not.toBeInTheDocument()
    })
  })

  it('на успешный вход закрывает диалог и зовёт onSignedIn один раз', async () => {
    const user = userEvent.setup()
    const onSignedIn = vi.fn()
    const payloads: unknown[] = []
    let signedIn = false

    server.use(
      http.post('/api/v1/auth/login/cookie', async ({ request }) => {
        payloads.push(await request.json())
        signedIn = true
        return noContent()
      }),
      http.get('/api/v1/auth/me', () =>
        signedIn ? HttpResponse.json(testUser) : unauthorized()
      )
    )

    renderDialog({ onSignedIn })
    const dialog = await openDialog(user)

    await user.type(
      within(dialog).getByLabelText('Email'),
      'client@barbersearch.test'
    )
    await user.type(within(dialog).getByLabelText('Пароль'), 'secret-pass')
    await user.click(submitButton(dialog))

    await waitFor(() => {
      expect(screen.queryByRole('dialog')).not.toBeInTheDocument()
    })
    expect(onSignedIn).toHaveBeenCalledTimes(1)
    expect(payloads).toStrictEqual([
      {
        email: 'client@barbersearch.test',
        password: 'secret-pass',
        rememberMe: false,
      },
    ])
  })

  it('барбер после входа попадает в кабинет барбера, а не в «Мой кабинет»', async () => {
    const user = userEvent.setup()
    mockSignedInUser(BARBER)

    await signInAs(user, BARBER.email, { redirectTo: undefined })

    await waitFor(() => {
      expect(window.location.pathname).toBe('/barber')
    })
  })

  it('администратор после входа попадает в администрирование', async () => {
    const user = userEvent.setup()
    mockSignedInUser(ADMIN)

    await signInAs(user, ADMIN.email, { redirectTo: undefined })

    await waitFor(() => {
      expect(window.location.pathname).toBe('/admin')
    })
  })

  it('клиент после входа попадает в «Мой кабинет»', async () => {
    const user = userEvent.setup()
    mockSignedInUser(testUser)

    await signInAs(user, testUser.email, { redirectTo: undefined })

    await waitFor(() => {
      expect(window.location.pathname).toBe('/account')
    })
  })

  it('барбер, вошедший из гейта «Мой кабинет», не остаётся в нём', async () => {
    const user = userEvent.setup()
    mockSignedInUser(BARBER)

    await signInAs(user, BARBER.email, { redirectTo: '/account' })

    await waitFor(() => {
      expect(window.location.pathname).toBe('/barber')
    })
  })

  it('явный возврат сохраняется: барбер возвращается в расписание', async () => {
    const user = userEvent.setup()
    mockSignedInUser(BARBER)

    await signInAs(user, BARBER.email, { redirectTo: '/barber/schedule' })

    await waitFor(() => {
      expect(window.location.pathname).toBe('/barber/schedule')
    })
  })

  it('на 401 auth.login.invalidCredentials показывает текст про неверные данные', async () => {
    const user = userEvent.setup()

    server.use(
      http.post('/api/v1/auth/login/cookie', () =>
        loginFailure(401, ['auth.login.invalidCredentials'])
      )
    )

    renderDialog()
    const dialog = await openDialog(user)

    await user.type(
      within(dialog).getByLabelText('Email'),
      'client@barbersearch.test'
    )
    await user.type(within(dialog).getByLabelText('Пароль'), 'wrong-pass')
    await user.click(submitButton(dialog))

    expect(
      await within(dialog).findByRole('alert')
    ).toHaveTextContent('Неверный email или пароль.')
  })

  it('на 429 показывает текст про лимит попыток — русская копия', async () => {
    const user = userEvent.setup()

    server.use(
      http.post('/api/v1/auth/login/cookie', () =>
        loginFailure(429, ['auth.login.rateLimited'])
      )
    )

    renderDialog()
    const dialog = await openDialog(user)

    await user.type(
      within(dialog).getByLabelText('Email'),
      'client@barbersearch.test'
    )
    await user.type(within(dialog).getByLabelText('Пароль'), 'secret-pass')
    await user.click(submitButton(dialog))

    expect(await within(dialog).findByRole('alert')).toHaveTextContent(
      'Слишком много попыток входа. Подождите минуту и повторите.'
    )
  })

  it('на код auth.login.lockedOut показывает текст про блокировку — русская копия', async () => {
    const user = userEvent.setup()

    server.use(
      http.post('/api/v1/auth/login/cookie', () =>
        loginFailure(401, ['auth.login.lockedOut'])
      )
    )

    renderDialog()
    const dialog = await openDialog(user)

    await user.type(
      within(dialog).getByLabelText('Email'),
      'client@barbersearch.test'
    )
    await user.type(within(dialog).getByLabelText('Пароль'), 'secret-pass')
    await user.click(submitButton(dialog))

    expect(await within(dialog).findByRole('alert')).toHaveTextContent(
      'Слишком много неудачных попыток. Вход временно заблокирован — попробуйте позже.'
    )
  })

  it('на код auth.csrf.invalid показывает текст про устаревшую сессию — русская копия', async () => {
    const user = userEvent.setup()

    server.use(
      http.post('/api/v1/auth/login/cookie', () =>
        loginFailure(400, ['auth.csrf.invalid'])
      )
    )

    renderDialog()
    const dialog = await openDialog(user)

    await user.type(
      within(dialog).getByLabelText('Email'),
      'client@barbersearch.test'
    )
    await user.type(within(dialog).getByLabelText('Пароль'), 'secret-pass')
    await user.click(submitButton(dialog))

    expect(await within(dialog).findByRole('alert')).toHaveTextContent(
      'Сессия устарела. Закройте окно и попробуйте снова.'
    )
  })

  it('ссылка «Забыли пароль?» закрывает диалог и ведёт на /forgot-password', async () => {
    const user = userEvent.setup()

    renderDialog()
    const dialog = await openDialog(user)

    const link = within(dialog).getByRole('link', {
      name: 'Забыли пароль?',
    })
    expect(link).toHaveAttribute('href', '/forgot-password')

    await user.click(link)

    await waitFor(() => {
      expect(screen.queryByRole('dialog')).not.toBeInTheDocument()
    })
    expect(window.location.pathname).toBe('/forgot-password')
  })

  it('связывает ошибку с полем через aria-invalid и aria-describedby', async () => {
    const user = userEvent.setup()

    renderDialog()
    const dialog = await openDialog(user)

    const email = within(dialog).getByLabelText('Email')
    expect(within(dialog).getByLabelText('Пароль')).toBeInTheDocument()

    await user.click(submitButton(dialog))

    expect(email).toHaveAttribute('aria-invalid', 'true')
    expect(email).toHaveAttribute('aria-describedby', 'login-email-error')
    expect(within(dialog).getByText('Введите email.')).toHaveAttribute(
      'id',
      'login-email-error'
    )
    // Ошибка не выкидывает фокус из диалога: пользователь продолжает ввод.
    expect(dialog.contains(document.activeElement)).toBe(true)
  })

  it('кнопка «Показать пароль» переключает тип поля, не сбрасывая значение', async () => {
    const user = userEvent.setup()

    renderDialog()
    const dialog = await openDialog(user)

    await user.type(
      within(dialog).getByLabelText('Email'),
      'client@barbersearch.test'
    )
    await user.type(within(dialog).getByLabelText('Пароль'), 'secret-pass')

    const password = within(dialog).getByLabelText('Пароль')
    expect(password).toHaveAttribute('type', 'password')

    await user.click(
      within(dialog).getByRole('button', { name: 'Показать пароль' })
    )

    expect(password).toHaveAttribute('type', 'text')
    expect(password).toHaveValue('secret-pass')
    expect(
      within(dialog).getByRole('button', { name: 'Скрыть пароль' })
    ).toHaveAttribute('aria-pressed', 'true')
  })
})
