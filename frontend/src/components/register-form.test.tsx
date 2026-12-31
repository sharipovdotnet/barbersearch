import {
  fireEvent,
  render,
  screen,
  waitFor,
  within,
} from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import { http, HttpResponse } from 'msw'
import { beforeEach, describe, expect, it } from 'vitest'

import { RegisterForm } from '@/components/register-form'
import { SessionProvider } from '@/components/session-provider'
import { FIELD_LIMITS } from '@/lib/field-limits'
import { PRIVACY_POLICY_VERSION } from '@/lib/legal'
import {
  MAX_USERNAME_HINT,
  MAX_USERNAME_INVALID_MESSAGE,
} from '@/lib/max-username'
import type { AuthIntent } from '@/lib/register-path'
import {
  TELEGRAM_USERNAME_HINT,
  TELEGRAM_USERNAME_INVALID_MESSAGE,
} from '@/lib/telegram-username'
import { noContent, problemDetails, testUser } from '@/test/msw/handlers'
import { countRequests } from '@/test/msw/requests'
import { server } from '@/test/msw/server'

// Литерал, ожидаемый на сервере (PrivacyPolicy.Version): тест падает, если клиент
// отправит другую редакцию, — иначе живые регистрации начали бы получать 400.
const EXPECTED_CONSENT_VERSION = '2026-12-14'

// Поля с серверным пределом длины: подпись, предел и id ошибки своего поля.
const LENGTH_LIMIT_FIELDS = [
  ['Имя', FIELD_LIMITS.userFirstName, 'register-first-name-error'],
  ['Фамилия', FIELD_LIMITS.userLastName, 'register-last-name-error'],
] as const

// Публичные коды домена `User.ValidateNameLengths` (400).
const SERVER_TOO_LONG_CODES = [
  ['user.firstName.tooLong', FIELD_LIMITS.userFirstName, 'register-first-name-error'],
  ['user.lastName.tooLong', FIELD_LIMITS.userLastName, 'register-last-name-error'],
] as const

/** Форма живёт внутри настоящей сессии: успех регистрации — это `signIn` из провайдера. */
function renderForm(intent?: AuthIntent) {
  render(
    <SessionProvider>
      <RegisterForm intent={intent} />
    </SessionProvider>
  )
}

async function fillValidForm(user: ReturnType<typeof userEvent.setup>) {
  await user.type(screen.getByLabelText('Имя'), 'Анна')
  await user.type(screen.getByLabelText('Фамилия'), 'Иванова')
  await user.type(screen.getByLabelText('Email'), 'anna@example.com')
  await user.type(screen.getByLabelText('Пароль'), 'correct-horse-1')
  await user.type(screen.getByLabelText('Повтор пароля'), 'correct-horse-1')
}

beforeEach(() => {
  window.history.replaceState(null, '', '/register')
})

describe('RegisterForm', () => {
  it('без согласия на обработку данных показывает ошибку и не создаёт аккаунт', async () => {
    const user = userEvent.setup()
    const registerCalls = countRequests('/api/v1/auth/register')

    renderForm()
    await fillValidForm(user)
    await user.click(screen.getByRole('button', { name: 'Зарегистрироваться' }))

    expect(
      screen.getByText('Отметьте согласие на обработку персональных данных.')
    ).toBeInTheDocument()
    expect(registerCalls()).toBe(0)
  })

  it('согласие снимает ошибку и открывает Политику отдельной ссылкой', async () => {
    const user = userEvent.setup()

    renderForm()
    await fillValidForm(user)
    await user.click(screen.getByRole('button', { name: 'Зарегистрироваться' }))
    expect(
      screen.getByText('Отметьте согласие на обработку персональных данных.')
    ).toBeInTheDocument()

    await user.click(screen.getByRole('checkbox', { name: /Я согласен/ }))

    expect(
      screen.queryByText('Отметьте согласие на обработку персональных данных.')
    ).not.toBeInTheDocument()
    expect(
      screen.getByRole('link', { name: 'Политике обработки персональных данных' })
    ).toHaveAttribute('href', '/privacy')
  })

  it('называет редакцию Политики в отметке согласия', () => {
    renderForm()

    expect(screen.getByText(/редакция от/)).toBeInTheDocument()
    expect(
      screen.getByText(
        new RegExp(
          `редакция от ${new Intl.DateTimeFormat('ru-RU', {
            day: 'numeric',
            month: 'long',
            year: 'numeric',
          }).format(new Date(`${EXPECTED_CONSENT_VERSION}T00:00:00Z`))}`
        )
      )
    ).toBeInTheDocument()
  })

  it('отправляет редакцию Политики вместе с регистрацией', async () => {
    const user = userEvent.setup()
    let requestBody: unknown = null

    server.use(
      http.post('/api/v1/auth/register', async ({ request }) => {
        requestBody = await request.json()

        return HttpResponse.json(
          { id: '22222222-2222-4222-8222-222222222222' },
          { status: 201 }
        )
      }),
      http.get('/api/v1/auth/me', () => HttpResponse.json(testUser))
    )

    renderForm()
    await fillValidForm(user)
    await user.click(screen.getByRole('checkbox', { name: /Я согласен/ }))
    await user.click(screen.getByRole('button', { name: 'Зарегистрироваться' }))

    await waitFor(() => {
      expect(requestBody).not.toBeNull()
    })

    expect(requestBody).toMatchObject({
      email: 'anna@example.com',
      telegramUsername: null,
      maxUsername: null,
      consentVersion: PRIVACY_POLICY_VERSION,
    })
    expect(PRIVACY_POLICY_VERSION).toBe(EXPECTED_CONSENT_VERSION)
  })

  it('поле Telegram необязательно и объясняет, зачем оно нужно', () => {
    renderForm()

    expect(screen.getByLabelText('Telegram')).toHaveValue('')
    expect(screen.getByText(TELEGRAM_USERNAME_HINT)).toBeInTheDocument()
  })

  it('отправляет имя Telegram в каноническом виде', async () => {
    const user = userEvent.setup()
    let requestBody: unknown = null

    server.use(
      http.post('/api/v1/auth/register', async ({ request }) => {
        requestBody = await request.json()

        return HttpResponse.json(
          { id: '22222222-2222-4222-8222-222222222222' },
          { status: 201 }
        )
      }),
      http.get('/api/v1/auth/me', () => HttpResponse.json(testUser))
    )

    renderForm()
    await fillValidForm(user)
    await user.type(screen.getByLabelText('Telegram'), '  @Ivan_Barber ')
    await user.click(screen.getByRole('checkbox', { name: /Я согласен/ }))
    await user.click(screen.getByRole('button', { name: 'Зарегистрироваться' }))

    await waitFor(() => {
      expect(requestBody).not.toBeNull()
    })

    expect(requestBody).toMatchObject({
      telegramUsername: 'ivan_barber',
    })
  })

  it('неверное имя Telegram: ошибка у поля, запрос не отправляется', async () => {
    const user = userEvent.setup()
    const registerCalls = countRequests('/api/v1/auth/register')

    renderForm()
    await fillValidForm(user)
    await user.type(screen.getByLabelText('Telegram'), 'тим')
    await user.click(screen.getByRole('checkbox', { name: /Я согласен/ }))
    await user.click(screen.getByRole('button', { name: 'Зарегистрироваться' }))

    expect(screen.getByText(TELEGRAM_USERNAME_INVALID_MESSAGE)).toHaveAttribute(
      'id',
      'register-telegram-username-error'
    )
    expect(screen.getByLabelText('Telegram')).toHaveAttribute(
      'aria-invalid',
      'true'
    )
    expect(registerCalls()).toBe(0)
  })

  it('серверный код user.telegramUsername показывается у поля Telegram', async () => {
    const user = userEvent.setup()

    server.use(
      http.post('/api/v1/auth/register', () =>
        HttpResponse.json(
          problemDetails(400, { errorCodes: ['user.telegramUsername'] }),
          { status: 400 }
        )
      )
    )

    renderForm()
    await fillValidForm(user)
    await user.type(screen.getByLabelText('Telegram'), 'anna_barber')
    await user.click(screen.getByRole('checkbox', { name: /Я согласен/ }))
    await user.click(screen.getByRole('button', { name: 'Зарегистрироваться' }))

    const error = await screen.findByText(TELEGRAM_USERNAME_INVALID_MESSAGE)

    expect(error).toHaveAttribute('id', 'register-telegram-username-error')
    expect(
      screen.queryByText('Не удалось создать аккаунт. Попробуйте ещё раз.')
    ).not.toBeInTheDocument()
    expect(
      screen.getByRole('button', { name: 'Зарегистрироваться' })
    ).toBeEnabled()
  })

  it('поле Max необязательно и объясняет, зачем оно нужно', () => {
    renderForm()

    expect(screen.getByLabelText('Max')).toHaveValue('')
    expect(screen.getByText(MAX_USERNAME_HINT)).toBeInTheDocument()
  })

  it('отправляет имя Max в каноническом виде', async () => {
    const user = userEvent.setup()
    let requestBody: unknown = null

    server.use(
      http.post('/api/v1/auth/register', async ({ request }) => {
        requestBody = await request.json()

        return HttpResponse.json(
          { id: '22222222-2222-4222-8222-222222222222' },
          { status: 201 }
        )
      }),
      http.get('/api/v1/auth/me', () => HttpResponse.json(testUser))
    )

    renderForm()
    await fillValidForm(user)
    await user.type(screen.getByLabelText('Max'), '  @Ivan_Max ')
    await user.click(screen.getByRole('checkbox', { name: /Я согласен/ }))
    await user.click(screen.getByRole('button', { name: 'Зарегистрироваться' }))

    await waitFor(() => {
      expect(requestBody).not.toBeNull()
    })

    expect(requestBody).toMatchObject({
      maxUsername: 'ivan_max',
    })
  })

  it('неверное имя Max: ошибка у поля, запрос не отправляется', async () => {
    const user = userEvent.setup()
    const registerCalls = countRequests('/api/v1/auth/register')

    renderForm()
    await fillValidForm(user)
    await user.type(screen.getByLabelText('Max'), 'макс')
    await user.click(screen.getByRole('checkbox', { name: /Я согласен/ }))
    await user.click(screen.getByRole('button', { name: 'Зарегистрироваться' }))

    expect(screen.getByText(MAX_USERNAME_INVALID_MESSAGE)).toHaveAttribute(
      'id',
      'register-max-username-error'
    )
    expect(screen.getByLabelText('Max')).toHaveAttribute(
      'aria-invalid',
      'true'
    )
    expect(registerCalls()).toBe(0)
  })

  it('серверный код user.maxUsername показывается у поля Max', async () => {
    const user = userEvent.setup()

    server.use(
      http.post('/api/v1/auth/register', () =>
        HttpResponse.json(
          problemDetails(400, { errorCodes: ['user.maxUsername'] }),
          { status: 400 }
        )
      )
    )

    renderForm()
    await fillValidForm(user)
    await user.type(screen.getByLabelText('Max'), 'anna_max')
    await user.click(screen.getByRole('checkbox', { name: /Я согласен/ }))
    await user.click(screen.getByRole('button', { name: 'Зарегистрироваться' }))

    const error = await screen.findByText(MAX_USERNAME_INVALID_MESSAGE)

    expect(error).toHaveAttribute('id', 'register-max-username-error')
    expect(
      screen.queryByText('Не удалось создать аккаунт. Попробуйте ещё раз.')
    ).not.toBeInTheDocument()
    expect(
      screen.getByRole('button', { name: 'Зарегистрироваться' })
    ).toBeEnabled()
  })

  it('устаревшая редакция Политики показывается общей ошибкой и не создаёт аккаунт', async () => {
    const user = userEvent.setup()
    const registerCalls = countRequests('/api/v1/auth/register')

    server.use(
      http.post('/api/v1/auth/register', () =>
        HttpResponse.json(
          {
            title: 'Conflict',
            status: 400,
            errorCodes: ['auth.register.consentVersion'],
          },
          { status: 400 }
        )
      )
    )

    renderForm()
    await fillValidForm(user)
    await user.click(screen.getByRole('checkbox', { name: /Я согласен/ }))
    await user.click(screen.getByRole('button', { name: 'Зарегистрироваться' }))

    const alert = await screen.findByRole('alert')
    expect(alert).toHaveTextContent(
      'Политика обработки данных обновилась. Обновите страницу и подтвердите согласие снова.'
    )
    expect(registerCalls()).toBe(1)
    expect(
      screen.getByRole('button', { name: 'Зарегистрироваться' })
    ).toBeEnabled()
  })

  it('серверный отказ «согласие не передано» показывается у отметки', async () => {
    const user = userEvent.setup()

    server.use(
      http.post('/api/v1/auth/register', () =>
        HttpResponse.json(
          {
            title: 'Bad Request',
            status: 400,
            errorCodes: ['auth.register.consentRequired'],
          },
          { status: 400 }
        )
      )
    )

    renderForm()
    await fillValidForm(user)
    await user.click(screen.getByRole('checkbox', { name: /Я согласен/ }))
    await user.click(screen.getByRole('button', { name: 'Зарегистрироваться' }))

    expect(
      await screen.findByText('Отметьте согласие на обработку персональных данных.')
    ).toBeInTheDocument()
  })

  it('после 201 и авто-входа ведёт в безопасность с отметкой об отправке письма', async () => {
    const user = userEvent.setup()

    server.use(
      http.post('/api/v1/auth/register', () =>
        HttpResponse.json(
          { id: '33333333-3333-4333-8333-333333333333' },
          { status: 201 }
        )
      ),
      http.get('/api/v1/auth/me', () => HttpResponse.json(testUser))
    )

    renderForm()
    await fillValidForm(user)
    await user.click(screen.getByRole('checkbox', { name: /Я согласен/ }))
    await user.click(screen.getByRole('button', { name: 'Зарегистрироваться' }))

    await waitFor(() =>
      expect(window.location.pathname).toBe('/account/security')
    )
    expect(window.location.search).toBe('?verification=sent')
  })

  it('в мастер-режиме после 201 и авто-входа ведёт на страницу заявки мастера', async () => {
    const user = userEvent.setup()

    server.use(
      http.post('/api/v1/auth/register', () =>
        HttpResponse.json(
          { id: '33333333-3333-4333-8333-333333333333' },
          { status: 201 }
        )
      ),
      http.get('/api/v1/auth/me', () => HttpResponse.json(testUser))
    )

    renderForm('master')
    await fillValidForm(user)
    await user.click(screen.getByRole('checkbox', { name: /Я согласен/ }))
    await user.click(screen.getByRole('button', { name: 'Зарегистрироваться' }))

    await waitFor(() =>
      expect(window.location.pathname).toBe('/become-a-barber')
    )
    expect(window.location.search).toBe('')
  })

  it('в мастер-режиме при сбое авто-входа карточка успеха ведёт вход к заявке мастера', async () => {
    const user = userEvent.setup()
    let loginAttempts = 0

    server.use(
      http.post('/api/v1/auth/register', () =>
        HttpResponse.json(
          { id: '44444444-4444-4444-8444-444444444444' },
          { status: 201 }
        )
      ),
      http.post('/api/v1/auth/login/cookie', () => {
        loginAttempts += 1

        return loginAttempts === 1
          ? HttpResponse.json(
              problemDetails(500, {
                errorCodes: ['auth.login.failed'],
              }),
              { status: 500 }
            )
          : noContent()
      }),
      http.get('/api/v1/auth/me', () => HttpResponse.json(testUser))
    )

    renderForm('master')
    await fillValidForm(user)
    await user.click(screen.getByRole('checkbox', { name: /Я согласен/ }))
    await user.click(screen.getByRole('button', { name: 'Зарегистрироваться' }))

    expect(
      await screen.findByText(
        'Автоматический вход не удался, но аккаунт уже существует — повторно регистрироваться не нужно. Войдите с тем же email и паролем.'
      )
    ).toBeInTheDocument()

    await user.click(screen.getByRole('button', { name: 'Войти' }))

    const dialog = await screen.findByRole('dialog')
    expect(
      within(dialog).getByText('Войдите, чтобы подать заявку мастера.')
    ).toBeInTheDocument()

    await user.type(within(dialog).getByLabelText('Email'), 'anna@example.com')
    await user.type(within(dialog).getByLabelText('Пароль'), 'correct-horse-1')
    await user.click(within(dialog).getByRole('button', { name: 'Войти' }))

    await waitFor(() =>
      expect(window.location.pathname).toBe('/become-a-barber')
    )
  })

  it('ограничивает имя и фамилию пределом домена', () => {
    renderForm()

    expect(screen.getByLabelText('Имя')).toHaveAttribute(
      'maxlength',
      String(FIELD_LIMITS.userFirstName)
    )
    expect(screen.getByLabelText('Фамилия')).toHaveAttribute(
      'maxlength',
      String(FIELD_LIMITS.userLastName)
    )
  })
})

/**
 * Пределы длины повторяют домен: поле не принимает длиннее, а вставленное в обход
 * `maxLength` значение ловит валидация до запроса.
 */
describe('RegisterForm: пределы длины', () => {
  it.each(LENGTH_LIMIT_FIELDS)(
    '%s: 101 символ показывает ошибку у поля и не отправляет запрос',
    async (label, max, errorId) => {
      const user = userEvent.setup()
      const registerCalls = countRequests('/api/v1/auth/register')

      renderForm()
      await fillValidForm(user)
      // Вставка в обход `maxLength`: так проверяется клиентская валидация до запроса.
      fireEvent.change(screen.getByLabelText(label), {
        target: { value: 'Я'.repeat(max + 1) },
      })
      await user.click(screen.getByRole('checkbox', { name: /Я согласен/ }))
      await user.click(screen.getByRole('button', { name: 'Зарегистрироваться' }))

      expect(screen.getByText(`Не длиннее ${max} символов.`)).toHaveAttribute(
        'id',
        errorId
      )
      expect(registerCalls()).toBe(0)
    }
  )

  it.each(SERVER_TOO_LONG_CODES)(
    '%s показывается у своего поля, а не общей ошибкой',
    async (code, max, errorId) => {
      const user = userEvent.setup()

      server.use(
        http.post('/api/v1/auth/register', () =>
          HttpResponse.json(problemDetails(400, { errorCodes: [code] }), {
            status: 400,
          })
        )
      )

      renderForm()
      await fillValidForm(user)
      await user.click(screen.getByRole('checkbox', { name: /Я согласен/ }))
      await user.click(screen.getByRole('button', { name: 'Зарегистрироваться' }))

      const error = await screen.findByText(`Не длиннее ${max} символов.`)
      expect(error).toHaveAttribute('id', errorId)
      // Общий текст формы — признак того, что код не разложен по полю.
      expect(
        screen.queryByText('Не удалось создать аккаунт. Попробуйте ещё раз.')
      ).not.toBeInTheDocument()
      expect(
        screen.getByRole('button', { name: 'Зарегистрироваться' })
      ).toBeEnabled()
    }
  )
})
