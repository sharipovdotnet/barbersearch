import { act, render, screen, waitFor, within } from '@testing-library/react'
import { http, HttpResponse } from 'msw'
import { describe, expect, it } from 'vitest'

import { AccountShell } from '@/components/account/account-shell'
import { ProfileProvider } from '@/components/profile-provider'
import { SessionContext, type SessionContextValue } from '@/hooks/use-session'
import type { AccountSection } from '@/lib/account-path'
import type { SessionUser } from '@/lib/auth'
import type { MyProfile } from '@/lib/my-profile'
import type { PhotoModerationStatus } from '@/lib/photo-moderation'
import { server } from '@/test/msw/server'
import { stubImageLoading } from '@/test/image'
import { problemDetails } from '@/test/msw/handlers'

function profile(
  id: string,
  isEmailVerified: boolean,
  avatarUrl: string | null = null,
  moderationStatus: PhotoModerationStatus = 'Approved',
  rejectionReason: string | null = null
): MyProfile {
  return {
    id,
    email: 'client@barbersearch.test',
    firstName: 'Мария',
    lastName: 'Кузнецова',
    phoneNumber: null,
    avatarUrl,
    isAvatarBlocked: false,
    avatarModerationStatus: moderationStatus,
    avatarRejectionReason: rejectionReason,
    telegramUsername: null,
    isTelegramUsernameVerified: false,
    maxUsername: null,
    role: 'Customer',
    barberProfileId: null,
    isEmailVerified,
    isPhoneVerified: false,
    createdAt: '2026-09-01T10:00:00Z',
    lastLoginAt: null,
  }
}

function renderShell(value: MyProfile, section: AccountSection = 'security') {
  const user: SessionUser = {
    id: value.id,
    email: value.email,
    role: value.role,
    barberProfileId: value.barberProfileId,
    isEmailVerified: value.isEmailVerified,
  }
  const session: SessionContextValue = {
    status: 'authenticated',
    user,
    signIn: async () => user,
    signOut: async () => {},
    retrySession: () => {},
  }

  return render(
    <SessionContext.Provider value={session}>
      <ProfileProvider>
        <AccountShell
          user={user}
          section={section}
          title="Безопасность"
          description="Пароль и вход"
        >
          <p>Содержимое раздела</p>
        </AccountShell>
      </ProfileProvider>
    </SessionContext.Provider>
  )
}

describe('AccountShell: неподтверждённый email', () => {
  it('ведёт ссылкой в раздел безопасности, а не кнопкой', async () => {
    const value = profile('88888888-8888-4888-8888-888888888888', false)

    server.use(http.get('/api/v1/users/me', () => HttpResponse.json(value)))

    renderShell(value)

    const link = await screen.findByRole('link', {
      name: 'Email не подтверждён',
    })
    expect(link).toHaveAttribute('href', '/account/security')
    expect(
      screen.queryByRole('button', { name: 'Email не подтверждён' })
    ).not.toBeInTheDocument()
  })

  it('подтверждённому адресу строку не показывает', async () => {
    const value = profile('99999999-9999-4999-8999-999999999999', true)

    server.use(http.get('/api/v1/users/me', () => HttpResponse.json(value)))

    renderShell(value)

    expect(await screen.findByText('Мария Кузнецова')).toBeInTheDocument()
    expect(
      screen.queryByRole('link', { name: 'Email не подтверждён' })
    ).not.toBeInTheDocument()
  })

  it('скрытое администратором фото не рендерит, оставляя инициалы', async () => {
    const avatarUrl =
      '/api/media/avatars/88888888-8888-4888-8888-888888888888/0192f0c4e5b67c8d9a0b1c2d3e4f5a6b.jpg'
    const value = {
      ...profile('88888888-8888-4888-8888-888888888888', true),
      avatarUrl,
      isAvatarBlocked: true,
    }

    stubImageLoading()
    server.use(http.get('/api/v1/users/me', () => HttpResponse.json(value)))

    renderShell(value)

    await screen.findByText('Мария Кузнецова')

    expect(document.querySelector('aside [data-slot="avatar-image"]')).toBeNull()
    expect(screen.getByText('МК')).toBeInTheDocument()
  })

  it('показывает загруженный аватар вместо инициалов', async () => {
    const avatarUrl =
      '/api/media/avatars/88888888-8888-4888-8888-888888888888/0192f0c4e5b67c8d9a0b1c2d3e4f5a6b.jpg'
    const value = profile(
      '88888888-8888-4888-8888-888888888888',
      true,
      avatarUrl
    )

    stubImageLoading()
    server.use(http.get('/api/v1/users/me', () => HttpResponse.json(value)))

    renderShell(value)

    await screen.findByText('Мария Кузнецова')

    await waitFor(() => {
      const image = document.querySelector(
        'aside [data-slot="avatar-image"]'
      )

      expect(image).toHaveAttribute('src', avatarUrl)
      expect(image).toHaveAttribute(
        'srcset',
        `${avatarUrl}?size=sm 1x, ${avatarUrl}?size=md 2x, ${avatarUrl}?size=lg 3x`
      )
    })

    expect(screen.queryByText('МК')).not.toBeInTheDocument()
  })

  it('кадр «На проверке» показывается владельцу в каркасе кабинета', async () => {
    const avatarUrl =
      '/api/media/avatars/88888888-8888-4888-8888-888888888888/0192f0c4e5b67c8d9a0b1c2d3e4f5a6b.jpg'
    const value = profile(
      '88888888-8888-4888-8888-888888888888',
      true,
      avatarUrl,
      'Pending'
    )

    stubImageLoading()
    server.use(http.get('/api/v1/users/me', () => HttpResponse.json(value)))

    renderShell(value)

    await screen.findByText('Мария Кузнецова')

    await waitFor(() => {
      const image = document.querySelector(
        'aside [data-slot="avatar-image"]'
      )

      expect(image).toHaveAttribute('src', avatarUrl)
    })
  })

  it('отклонённый кадр в каркасе заменяется инициалами', async () => {
    const avatarUrl =
      '/api/media/avatars/88888888-8888-4888-8888-888888888888/0192f0c4e5b67c8d9a0b1c2d3e4f5a6b.jpg'
    const value = profile(
      '88888888-8888-4888-8888-888888888888',
      true,
      avatarUrl,
      'Rejected',
      'Кадр размыт.'
    )

    stubImageLoading()
    server.use(http.get('/api/v1/users/me', () => HttpResponse.json(value)))

    renderShell(value)

    await screen.findByText('Мария Кузнецова')

    expect(document.querySelector('aside [data-slot="avatar-image"]')).toBeNull()
    expect(screen.getByText('МК')).toBeInTheDocument()
  })
})

describe('AccountShell: навигация кабинета', () => {
  it('показывает шесть разделов по порядку и подсвечивает «Избранное»', async () => {
    const value = profile('88888888-8888-4888-8888-888888888888', true)

    server.use(http.get('/api/v1/users/me', () => HttpResponse.json(value)))

    renderShell(value, 'favorites')

    expect(await screen.findByText('Мария Кузнецова')).toBeInTheDocument()

    const nav = screen.getByRole('navigation', { name: 'Разделы кабинета' })
    const links = within(nav).getAllByRole('link')

    expect(links.map((link) => link.textContent)).toStrictEqual([
      'Записи',
      'Избранное',
      'Отзывы',
      'Профиль',
      'Сообщения',
      'Безопасность',
    ])
    expect(links.map((link) => link.getAttribute('href'))).toStrictEqual([
      '/account',
      '/account/favorites',
      '/account/reviews',
      '/account/profile',
      '/account/messages',
      '/account/security',
    ])

    expect(links[1]).toHaveAttribute('aria-current', 'page')

    for (const [index, link] of links.entries()) {
      if (index !== 1) {
        expect(link).not.toHaveAttribute('aria-current')
      }
    }
  })
})

describe('AccountShell: бейдж непрочитанных в «Сообщениях»', () => {
  function prepareProfile() {
    const value = profile('88888888-8888-4888-8888-888888888888', true)

    server.use(http.get('/api/v1/users/me', () => HttpResponse.json(value)))

    renderShell(value, 'messages')
  }

  it('при нуле не показывает бейдж, имя ссылки остаётся «Сообщения»', async () => {
    prepareProfile()

    expect(await screen.findByText('Мария Кузнецова')).toBeInTheDocument()

    const link = await screen.findByRole('link', { name: 'Сообщения' })

    expect(link).toHaveAccessibleName('Сообщения')
    expect(link.textContent).toBe('Сообщения')
  })

  it('показывает число и доступное имя со счётчиком', async () => {
    server.use(
      http.get('/api/v1/support/unread-count', () =>
        HttpResponse.json({ unreadCount: 3 })
      )
    )

    prepareProfile()

    const link = await screen.findByRole('link', {
      name: 'Сообщения, непрочитанных: 3',
    })

    expect(within(link).getByText('3')).toBeInTheDocument()
  })

  it('при числе больше 99 показывает «99+», а имя хранит точное число', async () => {
    server.use(
      http.get('/api/v1/support/unread-count', () =>
        HttpResponse.json({ unreadCount: 150 })
      )
    )

    prepareProfile()

    const link = await screen.findByRole('link', {
      name: 'Сообщения, непрочитанных: 150',
    })

    expect(within(link).getByText('99+')).toBeInTheDocument()
  })

  it('при ошибке счётчика молча скрывает бейдж и не ломает каркас', async () => {
    server.use(
      http.get('/api/v1/support/unread-count', () =>
        HttpResponse.json(problemDetails(500), { status: 500 })
      )
    )

    prepareProfile()

    expect(await screen.findByText('Мария Кузнецова')).toBeInTheDocument()

    const link = await screen.findByRole('link', { name: 'Сообщения' })

    expect(link).toHaveAccessibleName('Сообщения')
    expect(within(link).queryByText('99+')).not.toBeInTheDocument()
  })

  it('при 401 счётчика молча скрывает бейдж', async () => {
    server.use(
      http.get('/api/v1/support/unread-count', () =>
        HttpResponse.json(
          problemDetails(401, { errorCodes: ['auth.required'] }),
          { status: 401 }
        )
      )
    )

    prepareProfile()

    expect(await screen.findByText('Мария Кузнецова')).toBeInTheDocument()

    const link = await screen.findByRole('link', { name: 'Сообщения' })

    expect(link).toHaveAccessibleName('Сообщения')
  })

  it('обновляет бейдж при возврате фокуса в окно', async () => {
    let count = 2

    server.use(
      http.get('/api/v1/support/unread-count', () =>
        HttpResponse.json({ unreadCount: count })
      )
    )

    prepareProfile()

    await screen.findByRole('link', {
      name: 'Сообщения, непрочитанных: 2',
    })

    count = 5

    act(() => {
      window.dispatchEvent(new Event('focus'))
    })

    expect(
      await screen.findByRole('link', {
        name: 'Сообщения, непрочитанных: 5',
      })
    ).toBeInTheDocument()
  })
})
