import { render, screen, waitFor, within } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'

import { BarberIdentity, BarberList } from '@/components/admin/barber-list'
import type { AdminBarber } from '@/lib/admin-barbers'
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
 * Строка барбера: фото владельца профиля, инициалы без фото и бейдж
 * «Фото скрыто». Аватар принадлежит пользователю, но показывается в админской
 * строке барбера, потому что карточка профиля ведёт к тому же владельцу.
 */

const AVATAR_URL =
  '/api/media/avatars/9e000000-0000-4000-8000-000000000001/0192f0c4e5b67c8d9a0b1c2d3e4f5a6b.jpg'

const BARBER: AdminBarber = {
  id: '9e800000-0000-4000-8000-000000000001',
  displayName: 'Артём Соколов',
  email: 'artem@barbersearch.test',
  avatarUrl: null,
  isAvatarBlocked: false,
  avatarModerationStatus: 'Approved',
  grade: 'ArtDirector',
  rating: 4.5,
  reviewsCount: 29,
  isActive: true,
  isVerified: true,
  createdAt: '2026-09-28T15:12:00+00:00',
  updatedAt: '2026-11-02T10:53:00+00:00',
}

function renderBarberList(onSelect: (barberId: string) => void) {
  return render(
    <BarberList
      items={[BARBER]}
      status="all"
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
}

describe('BarberList: строки-ссылки', () => {
  it('ссылка строки таблицы выбирает один раз, а клик с модификатором — нет', async () => {
    const user = userEvent.setup()
    const onSelect = vi.fn()

    renderBarberList(onSelect)

    const table = screen.getByRole('table')
    const rowLink = within(table).getByRole('link', {
      name: /Артём Соколов/,
    })

    await user.keyboard('{Control>}')
    await user.click(rowLink)
    await user.keyboard('{/Control}')
    await user.keyboard('{Meta>}')
    await user.click(rowLink)
    await user.keyboard('{/Meta}')

    expect(onSelect).not.toHaveBeenCalled()

    await user.click(rowLink)

    expect(onSelect).toHaveBeenCalledTimes(1)
    expect(onSelect).toHaveBeenCalledWith(BARBER.id)
    expect(rowLink).toHaveFocus()
  })

  it('клик по ячейке вне ссылки выбирает строку один раз и фокусирует её ссылку', async () => {
    const user = userEvent.setup()
    const onSelect = vi.fn()

    renderBarberList(onSelect)

    const table = screen.getByRole('table')
    const rowLink = within(table).getByRole('link', {
      name: /Артём Соколов/,
    })
    const grade = within(table).getByText('Арт-директор')

    await user.keyboard('{Control>}')
    await user.click(grade)
    await user.keyboard('{/Control}')

    expect(onSelect).not.toHaveBeenCalled()

    await user.click(grade)

    expect(onSelect).toHaveBeenCalledTimes(1)
    expect(onSelect).toHaveBeenCalledWith(BARBER.id)
    expect(rowLink).toHaveFocus()
  })

  it('ссылка мобильной карточки: модификатор не выбирает, обычный клик выбирает', async () => {
    const user = userEvent.setup()
    const onSelect = vi.fn()

    renderBarberList(onSelect)

    const cardLink = within(screen.getByRole('list')).getByRole('link', {
      name: /Артём Соколов/,
    })

    await user.keyboard('{Control>}')
    await user.click(cardLink)
    await user.keyboard('{/Control}')

    expect(onSelect).not.toHaveBeenCalled()

    await user.click(cardLink)

    expect(onSelect).toHaveBeenCalledTimes(1)
    expect(onSelect).toHaveBeenCalledWith(BARBER.id)
    expect(cardLink).toHaveFocus()
  })
})

describe('BarberIdentity: аватар', () => {
  it('показывает изображение, когда у владельца есть фото', async () => {
    stubImageLoading()

    const { container } = render(
      <BarberIdentity barber={{ ...BARBER, avatarUrl: AVATAR_URL }} />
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
    expect(container.querySelector('[data-slot="avatar-image"]')).toHaveAttribute(
      'alt',
      ''
    )
    expect(screen.getByText('Артём Соколов')).toBeInTheDocument()
  })

  it('без фото показывает инициалы', () => {
    const { container } = render(<BarberIdentity barber={BARBER} />)

    expect(screen.getByText('АС')).toBeInTheDocument()
    expect(container.querySelector('[data-slot="avatar-image"]')).toBeNull()
  })

  it('при скрытом фото показывает бейдж «Фото скрыто»', async () => {
    stubImageLoading()

    render(
      <BarberIdentity
        barber={{ ...BARBER, avatarUrl: AVATAR_URL, isAvatarBlocked: true }}
      />
    )

    expect(screen.getByText('Фото скрыто')).toBeInTheDocument()
  })

  it('у кадра «На проверке» показывает бейдж рядом с именем', () => {
    render(
      <BarberIdentity barber={{ ...BARBER, avatarModerationStatus: 'Pending' }} />
    )

    expect(screen.getByText('На проверке')).toBeInTheDocument()
    expect(screen.queryByText('Фото скрыто')).not.toBeInTheDocument()
  })

  it('у отклонённого кадра показывает «Отклонено»', () => {
    render(
      <BarberIdentity
        barber={{ ...BARBER, avatarModerationStatus: 'Rejected' }}
      />
    )

    expect(screen.getByText('Отклонено')).toBeInTheDocument()
  })

  it('приоритет бейджей: скрыто важнее отклонения и проверки', () => {
    render(
      <BarberIdentity
        barber={{
          ...BARBER,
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
