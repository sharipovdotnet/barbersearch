import { useState, type FormEvent } from 'react'
import { render, screen } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import { describe, expect, it, vi } from 'vitest'

import { PasswordInput } from '@/components/password-input'

function ControlledPasswordInput() {
  const [value, setValue] = useState('')

  return (
    <PasswordInput
      aria-label="Пароль"
      value={value}
      onChange={(event) => setValue(event.target.value)}
    />
  )
}

describe('PasswordInput', () => {
  it('по умолчанию скрывает значение и показывает кнопку «Показать пароль»', () => {
    render(<PasswordInput aria-label="Пароль" defaultValue="secret" />)

    const input = screen.getByLabelText('Пароль')
    const button = screen.getByRole('button', { name: 'Показать пароль' })

    expect(input).toHaveAttribute('type', 'password')
    expect(input).toHaveValue('secret')
    expect(button).toHaveAttribute('type', 'button')
    expect(button).toHaveAttribute('aria-pressed', 'false')
    expect(button).toHaveAttribute('title', 'Показать пароль')
  })

  it('клик показывает текст, а повторный клик снова скрывает', async () => {
    const user = userEvent.setup()

    render(<PasswordInput aria-label="Пароль" defaultValue="secret" />)
    const input = screen.getByLabelText('Пароль')

    await user.click(screen.getByRole('button', { name: 'Показать пароль' }))

    expect(input).toHaveAttribute('type', 'text')
    expect(input).toHaveValue('secret')
    expect(
      screen.getByRole('button', { name: 'Скрыть пароль' })
    ).toHaveAttribute('aria-pressed', 'true')

    await user.click(screen.getByRole('button', { name: 'Скрыть пароль' }))

    expect(input).toHaveAttribute('type', 'password')
    expect(
      screen.getByRole('button', { name: 'Показать пароль' })
    ).toHaveAttribute('aria-pressed', 'false')
  })

  it('переключается с клавиатуры: Tab до кнопки, затем Enter или Space', async () => {
    const user = userEvent.setup()

    render(<PasswordInput aria-label="Пароль" defaultValue="secret" />)
    const input = screen.getByLabelText('Пароль')
    const button = screen.getByRole('button', { name: 'Показать пароль' })

    await user.tab()
    expect(input).toHaveFocus()

    await user.tab()
    expect(button).toHaveFocus()

    await user.keyboard('{Enter}')
    expect(input).toHaveAttribute('type', 'text')
    expect(button).toHaveFocus()

    await user.keyboard(' ')
    expect(input).toHaveAttribute('type', 'password')
    expect(button).toHaveFocus()
  })

  it('disabled блокирует и поле, и кнопку', async () => {
    const user = userEvent.setup()

    render(<PasswordInput aria-label="Пароль" defaultValue="secret" disabled />)
    const button = screen.getByRole('button', { name: 'Показать пароль' })

    expect(screen.getByLabelText('Пароль')).toBeDisabled()
    expect(button).toBeDisabled()

    await user.click(button)

    expect(screen.getByLabelText('Пароль')).toHaveAttribute('type', 'password')
  })

  it('пробрасывает value, onChange и остальные атрибуты без изменений', async () => {
    const user = userEvent.setup()

    render(<ControlledPasswordInput />)

    const input = screen.getByLabelText('Пароль')

    await user.type(input, 'correct-horse-1')

    expect(input).toHaveValue('correct-horse-1')
    expect(input).toHaveAttribute('type', 'password')
  })

  it('сохраняет name, id, placeholder, autoComplete и aria-describedby', () => {
    render(
      <PasswordInput
        id="account-password"
        name="password"
        placeholder="Введите пароль"
        autoComplete="current-password"
        aria-label="Пароль"
        aria-describedby="password-hint"
      />
    )

    const input = screen.getByLabelText('Пароль')

    expect(input).toHaveAttribute('id', 'account-password')
    expect(input).toHaveAttribute('name', 'password')
    expect(input).toHaveAttribute('placeholder', 'Введите пароль')
    expect(input).toHaveAttribute('autocomplete', 'current-password')
    expect(input).toHaveAttribute('aria-describedby', 'password-hint')
    expect(input).toHaveAttribute('type', 'password')
  })

  it('не отправляет форму по клику на глаз', async () => {
    const user = userEvent.setup()
    const handleSubmit = vi.fn((event: FormEvent) => {
      event.preventDefault()
    })

    render(
      <form onSubmit={handleSubmit}>
        <PasswordInput aria-label="Пароль" defaultValue="secret" />
        <button type="submit">Отправить</button>
      </form>
    )

    await user.click(screen.getByRole('button', { name: 'Показать пароль' }))

    expect(handleSubmit).not.toHaveBeenCalled()
  })

  it('клик мышью не уводит фокус из поля и сохраняет каретку', async () => {
    const user = userEvent.setup()

    render(<PasswordInput aria-label="Пароль" />)
    const input = screen.getByLabelText<HTMLInputElement>('Пароль')

    await user.type(input, 'secret')
    input.setSelectionRange(2, 4)

    await user.click(screen.getByRole('button', { name: 'Показать пароль' }))

    expect(input).toHaveFocus()
    expect(input).toHaveAttribute('type', 'text')
    expect(input).toHaveValue('secret')
    expect(input.selectionStart).toBe(2)
    expect(input.selectionEnd).toBe(4)
  })
})
