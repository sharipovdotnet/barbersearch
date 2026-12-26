import { useState } from 'react'
import { render, screen, waitFor, within } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import { describe, expect, it, vi } from 'vitest'

import { AdminDetailDialog } from '@/components/admin/admin-detail-dialog'

/**
 * Общая оболочка карточки: доступное имя, Escape/«Закрыть» и возврат фокуса.
 *
 * Содержимое здесь — произвольная разметка: оболочка не знает о карточке и
 * обязана прокручивать её внутри ограниченной высоты модалки.
 */
describe('AdminDetailDialog', () => {
  it('открывает модальный диалог с скрытым заголовком и содержимым', () => {
    render(
      <AdminDetailDialog title="Карточка мастера" onClose={() => {}}>
        <p>Содержимое карточки</p>
      </AdminDetailDialog>
    )

    const dialog = screen.getByRole('dialog', { name: 'Карточка мастера' })

    expect(
      within(dialog).getByText('Содержимое карточки')
    ).toBeInTheDocument()
    // Заголовок — только доступное имя: визуально его не показываем.
    expect(
      within(dialog).getByText('Карточка мастера')
    ).toHaveClass('sr-only')
    // Селектор мобильной цели закрытия в оболочке цепляется за этот слот.
    expect(
      within(dialog).getByRole('button', { name: 'Закрыть' })
    ).toHaveAttribute('data-slot', 'dialog-close')
  })

  it('на открытии фокусирует диалог, а не кнопку действия', async () => {
    render(
      <AdminDetailDialog title="Карточка мастера" onClose={() => {}}>
        <button type="button">Опубликовать</button>
      </AdminDetailDialog>
    )

    const dialog = screen.getByRole('dialog', { name: 'Карточка мастера' })
    const action = within(dialog).getByRole('button', {
      name: 'Опубликовать',
    })

    await waitFor(() => {
      expect(dialog).toHaveFocus()
    })
    expect(action).not.toHaveFocus()
  })

  it('Escape и кнопка «Закрыть» вызывают onClose', async () => {
    const user = userEvent.setup()
    const onClose = vi.fn()

    render(
      <AdminDetailDialog title="Карточка мастера" onClose={onClose}>
        <p>Содержимое карточки</p>
      </AdminDetailDialog>
    )

    const dialog = screen.getByRole('dialog', { name: 'Карточка мастера' })

    await user.click(within(dialog).getByRole('button', { name: 'Закрыть' }))
    expect(onClose).toHaveBeenCalledTimes(1)

    await user.keyboard('{Escape}')
    expect(onClose).toHaveBeenCalledTimes(2)
  })

  it('возвращает фокус на элемент из finalFocus после закрытия', async () => {
    const user = userEvent.setup()
    const triggerRef = { current: null as HTMLButtonElement | null }

    function Harness() {
      const [open, setOpen] = useState(true)

      return (
        <>
          <button
            ref={(node) => {
              triggerRef.current = node
            }}
            type="button"
          >
            Открыть карточку
          </button>
          {open && (
            <AdminDetailDialog
              title="Карточка мастера"
              onClose={() => setOpen(false)}
              finalFocus={() => triggerRef.current}
            >
              <p>Содержимое карточки</p>
            </AdminDetailDialog>
          )}
        </>
      )
    }

    render(<Harness />)

    const dialog = screen.getByRole('dialog', { name: 'Карточка мастера' })

    await user.click(within(dialog).getByRole('button', { name: 'Закрыть' }))

    await waitFor(() => {
      expect(screen.queryByRole('dialog')).not.toBeInTheDocument()
    })
    await waitFor(() => {
      expect(triggerRef.current).toHaveFocus()
    })
  })
})
