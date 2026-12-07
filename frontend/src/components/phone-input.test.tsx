import { createRef, useState, type Ref } from 'react'
import { act, fireEvent, render, screen } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import { describe, expect, it } from 'vitest'

import { PhoneInput } from '@/components/phone-input'

/**
 * Поле телефона: начало `+7` при фокусе, очистка без цифр, нормализация ввода и
 * ссылка на настоящее поле ввода для программного фокуса.
 */

function ControlledPhoneInput({
  inputRef,
}: {
  inputRef?: Ref<HTMLInputElement>
}) {
  const [value, setValue] = useState('')

  return (
    <PhoneInput
      ref={inputRef}
      aria-label="Телефон"
      value={value}
      onValueChange={setValue}
    />
  )
}

describe('PhoneInput', () => {
  it('дописывает +7 при фокусе и ставит каретку после начала', async () => {
    const user = userEvent.setup()
    render(<ControlledPhoneInput />)
    const input = screen.getByLabelText<HTMLInputElement>('Телефон')

    await user.click(input)

    expect(input).toHaveValue('+7')
    expect(input.selectionStart).toBe(2)
  })

  it('очищает поле без цифр при потере фокуса и показывает подсказку', async () => {
    const user = userEvent.setup()
    render(<ControlledPhoneInput />)
    const input = screen.getByLabelText<HTMLInputElement>('Телефон')

    await user.click(input)
    expect(input).toHaveValue('+7')

    await user.tab()

    expect(input).toHaveValue('')
    expect(screen.getByPlaceholderText('+7 900 000-00-00')).toBe(input)
  })

  it('приводит привычную запись +7 (999) 123-45-67 к +79991234567', () => {
    render(<ControlledPhoneInput />)
    const input = screen.getByLabelText<HTMLInputElement>('Телефон')

    fireEvent.change(input, { target: { value: '+7 (999) 123-45-67' } })

    expect(input).toHaveValue('+79991234567')
  })

  it('заменяет местную восьмёрку на начало +7', () => {
    render(<ControlledPhoneInput />)
    const input = screen.getByLabelText<HTMLInputElement>('Телефон')

    fireEvent.change(input, { target: { value: '8 (999) 111-22-33' } })

    expect(input).toHaveValue('+79991112233')
  })

  it('дописывает +7 к десяти цифрам без кода страны', () => {
    render(<ControlledPhoneInput />)
    const input = screen.getByLabelText<HTMLInputElement>('Телефон')

    fireEvent.change(input, { target: { value: '4951234567' } })

    expect(input).toHaveValue('+74951234567')
  })

  it('отбрасывает буквы и оставляет только начало +7', () => {
    render(<ControlledPhoneInput />)
    const input = screen.getByLabelText<HTMLInputElement>('Телефон')

    fireEvent.change(input, { target: { value: 'abc' } })

    expect(input).toHaveValue('+7')
  })

  it('отдаёт наружу настоящее поле ввода и фокусирует его через ref', () => {
    const inputRef = createRef<HTMLInputElement>()
    render(<ControlledPhoneInput inputRef={inputRef} />)
    const input = screen.getByLabelText<HTMLInputElement>('Телефон')

    expect(inputRef.current).toBe(input)
    expect(input).toBeInstanceOf(HTMLInputElement)

    // Программный фокус — тот же путь, что и клик: поле получает начало +7.
    act(() => {
      inputRef.current?.focus()
    })

    expect(inputRef.current).toHaveFocus()
    expect(input).toHaveValue('+7')
  })

  it('отвязывает внешний ref при размонтировании', () => {
    const inputRef = createRef<HTMLInputElement>()
    const { unmount } = render(<ControlledPhoneInput inputRef={inputRef} />)

    expect(inputRef.current).not.toBeNull()

    unmount()

    expect(inputRef.current).toBeNull()
  })
})
