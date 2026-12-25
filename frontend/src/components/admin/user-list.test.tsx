import { render, screen, waitFor } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'

import { UserIdentity, UserList } from '@/components/admin/user-list'
import type { AdminUserRow } from '@/lib/admin-users'
import type { PhotoModerationStatus } from '@/lib/photo-moderation'
import { stubImageLoading } from '@/test/image'

/**
 * jsdom не умеет открывать новую вкладку и печатает «Not implemented: navigation»
 * на непрехваченный Ctrl/Cmd-клик по ссылке. Гасим только такой переход:
 * проверяем обработчик строки, а не браузерную навигацию.
 */
function preventModifiedClickNavigation(event: MouseEvent) {
  if (event.ctrlKey || event.metaKey) {
    event.preventDefault()
  }
}

beforeEach(() => {
  document.addEventListener('click', preventModifiedClickNavigation)
})

afterEach(() => {
  document.removeEventListener('click', preventModifiedClickNavigation)
})

/**
 * Строка пользователя: фото владельца, инициалы без фото и текстовый бейдж
 * «Фото скрыто». Админ видит сырой URL и при блокировке — иначе он не смог бы
 * решить, возвращать кадр или нет.
 */

const AVATAR_URL =
  '/api/media/avatars/9e000000-0000-4000-8000-000000000003/0192f0c4e5b67c8d9a0b1c2d3e4f5a6b.jpg'

const USER = {
  firstName: 'Анна',
  lastName: 'Иванова',
  email: 'anna@barbersearch.test',
  avatarUrl: null as string | null,
  isAvatarBlocked: false,
  avatarModerationStatus: 'Approved' as PhotoModerationStatus,
}

const ROW: AdminUserRow = {
  id: '9e000000-0000-4000-8000-000000000101',
  email: USER.email,
  firstName: USER.firstName,
  lastName: USER.lastName,
  avatarUrl: null,
  isAvatarBlocked: false,
  avatarModerationStatus: 'Approved',
  role: 'Customer',
  isActive: true,
  isEmailVerified: true,
  isPhoneVerified: false,
  barberProfileId: null,
  lastLoginAt: null,
  createdAt: '2026-10-01T10:00:00Z',
}

const OTHER_ROW: AdminUserRow = {
  ...ROW,
  id: '9e000000-0000-4000-8000-000000000102',
  email: 'boris@barbersearch.test',
  firstName: 'Борис',
  lastName: 'Петров',
  role: 'Barber',
}

describe('UserList: строки-ссылки', () => {
  it('каждая строка — настоящая ссылка с именем из видимого текста', async () => {
    const user = userEvent.setup()
    const onSelect = vi.fn()
    const before = window.location.pathname

    render(
      <UserList
        items={[ROW, OTHER_ROW]}
        selectedId={OTHER_ROW.id}
        offset={0}
        pageIndex={0}
        hasPrev={false}
        hasNext={false}
        isLoadingPage={false}
        pageError={null}
        focusTargetRef={{ current: null }}
        onSelect={onSelect}
        onPrev={() => {}}
        onNext={() => {}}
      />
    )

    const anna = screen.getByRole('link', { name: /Анна Иванова/ })

    expect(anna).toHaveAttribute('href', `/admin/users/${ROW.id}`)
    expect(anna).not.toHaveAttribute('aria-label')
    expect(anna).not.toHaveAttribute('aria-current')

    const boris = screen.getByRole('link', { name: /Борис Петров/ })

    expect(boris).toHaveAttribute('href', `/admin/users/${OTHER_ROW.id}`)
    expect(boris).toHaveAttribute('aria-current', 'page')
    expect(
      screen.queryByRole('button', { name: /Анна Иванова/ })
    ).not.toBeInTheDocument()

    await user.click(anna)

    expect(onSelect).toHaveBeenCalledWith(ROW.id)
    // Клик по ссылке остаётся внутри SPA: браузерный переход не происходит.
    expect(window.location.pathname).toBe(before)
  })

  it('клик с модификатором не выбирает строку, а обычный выбирает и фокусирует ссылку', async () => {
    const user = userEvent.setup()
    const onSelect = vi.fn()
    const before = window.location.pathname

    render(
      <UserList
        items={[ROW, OTHER_ROW]}
        selectedId={null}
        offset={0}
        pageIndex={0}
        hasPrev={false}
        hasNext={false}
        isLoadingPage={false}
        pageError={null}
        focusTargetRef={{ current: null }}
        onSelect={onSelect}
        onPrev={() => {}}
        onNext={() => {}}
      />
    )

    const anna = screen.getByRole('link', { name: /Анна Иванова/ })

    await user.keyboard('{Control>}')
    await user.click(anna)
    await user.keyboard('{/Control}')
    await user.keyboard('{Meta>}')
    await user.click(anna)
    await user.keyboard('{/Meta}')

    expect(onSelect).not.toHaveBeenCalled()
    expect(window.location.pathname).toBe(before)

    await user.click(anna)

    expect(onSelect).toHaveBeenCalledTimes(1)
    expect(onSelect).toHaveBeenCalledWith(ROW.id)
    expect(anna).toHaveFocus()
  })
})

describe('UserIdentity: аватар', () => {
  it('показывает изображение, когда у пользователя есть фото', async () => {
    stubImageLoading()

    const { container } = render(
      <UserIdentity user={{ ...USER, avatarUrl: AVATAR_URL }} />
    )

    await waitFor(() => {
      expect(
        container.querySelector('[data-slot="avatar-image"]')
      ).toHaveAttribute('src', AVATAR_URL)
    })
    expect(container.querySelector('[data-slot="avatar-image"]')).toHaveAttribute(
      'srcset',
      `${AVATAR_URL}?size=sm 1x, ${AVATAR_URL}?size=md 2x, ${AVATAR_URL}?size=lg 3x`
    )
    // Фото декоративно: имя строки — имя и email, а не картинка.
    expect(container.querySelector('[data-slot="avatar-image"]')).toHaveAttribute(
      'alt',
      ''
    )
    expect(screen.getByText('Анна Иванова')).toBeInTheDocument()
    expect(screen.getByText('anna@barbersearch.test')).toBeInTheDocument()
  })

  it('без фото показывает инициалы', () => {
    const { container } = render(<UserIdentity user={USER} />)

    expect(screen.getByText('АИ')).toBeInTheDocument()
    expect(container.querySelector('[data-slot="avatar-image"]')).toBeNull()
  })

  it('при скрытом фото показывает бейдж «Фото скрыто» и сырое изображение', async () => {
    stubImageLoading()

    const { container } = render(
      <UserIdentity
        user={{ ...USER, avatarUrl: AVATAR_URL, isAvatarBlocked: true }}
      />
    )

    expect(screen.getByText('Фото скрыто')).toBeInTheDocument()
    await waitFor(() => {
      expect(
        container.querySelector('[data-slot="avatar-image"]')
      ).toHaveAttribute('src', AVATAR_URL)
    })
  })

  it('у кадра «На проверке» показывает бейдж рядом с именем', () => {
    render(<UserIdentity user={{ ...USER, avatarModerationStatus: 'Pending' }} />)

    expect(screen.getByText('На проверке')).toBeInTheDocument()
    expect(screen.queryByText('Фото скрыто')).not.toBeInTheDocument()
  })

  it('у отклонённого кадра показывает «Отклонено»', () => {
    render(
      <UserIdentity user={{ ...USER, avatarModerationStatus: 'Rejected' }} />
    )

    expect(screen.getByText('Отклонено')).toBeInTheDocument()
  })

  it('приоритет бейджей: скрыто важнее отклонения и проверки', () => {
    render(
      <UserIdentity
        user={{
          ...USER,
          isAvatarBlocked: true,
          avatarModerationStatus: 'Rejected',
        }}
      />
    )

    expect(screen.getByText('Фото скрыто')).toBeInTheDocument()
    expect(screen.queryByText('Отклонено')).not.toBeInTheDocument()
    expect(screen.queryByText('На проверке')).not.toBeInTheDocument()
  })
})
