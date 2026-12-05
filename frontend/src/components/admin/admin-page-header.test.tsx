import { render, screen } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import { describe, expect, it, vi } from 'vitest'

import { AdminPageHeader } from '@/components/admin/admin-page-header'

/**
 * Шапка администрирования задаёт одно место для «Обновить» и «Обновлено в HH:MM».
 *
 * Тест держит контракт, которым пользуются все экраны: заголовок с фокусом,
 * отметка времени, кнопка, состояние обновления и дополнительные действия.
 */

const UPDATED_AT = new Date('2026-12-06T09:05:00+05:00').getTime()

describe('AdminPageHeader', () => {
  it('показывает заголовок, подпись и отметку времени', () => {
    render(
      <AdminPageHeader
        title="Фотографии"
        description="Очередь премодерации."
        updatedAt={UPDATED_AT}
        isRefreshing={false}
        onRefresh={() => {}}
      />
    )

    expect(
      screen.getByRole('heading', { level: 1, name: 'Фотографии' })
    ).toBeInTheDocument()
    expect(screen.getByText('Очередь премодерации.')).toBeInTheDocument()
    expect(screen.getByText(/Обновлено в \d{2}:\d{2}/)).toBeInTheDocument()
  })

  it('не показывает отметку времени до первой загрузки', () => {
    render(
      <AdminPageHeader
        title="Мастера"
        updatedAt={null}
        isRefreshing={false}
        onRefresh={() => {}}
      />
    )

    expect(screen.queryByText(/Обновлено в/)).not.toBeInTheDocument()
  })

  it('обновляет по кнопке и сообщает о процессе', async () => {
    const user = userEvent.setup()
    const onRefresh = vi.fn()

    const { rerender } = render(
      <AdminPageHeader
        title="Заявки"
        updatedAt={UPDATED_AT}
        isRefreshing={false}
        onRefresh={onRefresh}
      />
    )

    await user.click(screen.getByRole('button', { name: 'Обновить' }))
    expect(onRefresh).toHaveBeenCalledTimes(1)

    rerender(
      <AdminPageHeader
        title="Заявки"
        updatedAt={UPDATED_AT}
        isRefreshing
        onRefresh={onRefresh}
      />
    )

    const button = screen.getByRole('button', { name: 'Обновляем…' })
    expect(button).toBeDisabled()
  })

  it('блокирует кнопку, пока экран не готов', () => {
    render(
      <AdminPageHeader
        title="Пользователи"
        updatedAt={null}
        isRefreshing={false}
        refreshDisabled
        onRefresh={() => {}}
      />
    )

    expect(screen.getByRole('button', { name: 'Обновить' })).toBeDisabled()
  })

  it('ставит дополнительные действия рядом с обновлением', () => {
    render(
      <AdminPageHeader
        title="Пользователи"
        updatedAt={UPDATED_AT}
        isRefreshing={false}
        onRefresh={() => {}}
        actions={<button type="button">Создать</button>}
      />
    )

    const refresh = screen.getByRole('button', { name: 'Обновить' })
    const create = screen.getByRole('button', { name: 'Создать' })
    expect(refresh.parentElement).toBe(create.parentElement)
  })
})
