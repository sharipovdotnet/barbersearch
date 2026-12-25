import { render, screen } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import { afterEach, describe, expect, it } from 'vitest'

import { HomeMastersCta } from '@/components/home/home-masters-cta'
import { BECOME_A_BARBER_PATH } from '@/lib/barber-request-path'

/**
 * Блок для практикующих мастеров: заголовок-вопрос, описание рабочей зоны и
 * единственное действие — публичная заявка.
 */
describe('HomeMastersCta', () => {
  afterEach(() => {
    window.history.replaceState(null, '', '/')
  })

  it('задаёт вопрос мастеру и ведёт на публичную заявку', () => {
    render(<HomeMastersCta />)

    expect(
      screen.getByRole('heading', {
        name: 'Вы мастер? Принимайте клиентов',
        level: 2,
      })
    ).toBeInTheDocument()
    expect(
      screen.getByText(
        'Публичный профиль, онлайн-записи и расписание — в кабинете мастера. Заявку проверит администратор.'
      )
    ).toBeInTheDocument()
    expect(
      screen.getByRole('link', { name: 'Подать заявку' })
    ).toHaveAttribute('href', BECOME_A_BARBER_PATH)
  })

  it('ведёт на заявку внутри SPA', async () => {
    const user = userEvent.setup()

    render(<HomeMastersCta />)
    await user.click(screen.getByRole('link', { name: 'Подать заявку' }))

    expect(window.location.pathname).toBe(BECOME_A_BARBER_PATH)
  })
})
