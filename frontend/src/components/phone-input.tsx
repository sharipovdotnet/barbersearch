import {
  useCallback,
  useLayoutEffect,
  useRef,
  useState,
  type ChangeEvent,
  type ComponentProps,
  type FocusEvent,
  type Ref,
  type SyntheticEvent,
} from 'react'

import { Input } from '@/components/ui/input'
import {
  hasNationalPhoneDigits,
  normalizePhoneInput,
  PHONE_MOBILE_PREFIX,
  PHONE_MOBILE_PREFIX_LENGTH,
} from '@/lib/phone'

type PhoneInputProps = Omit<
  ComponentProps<'input'>,
  'type' | 'value' | 'defaultValue' | 'onChange' | 'ref'
> & {
  /** Текущее значение поля; пустая строка — номера ещё нет. */
  value: string
  /** Вызывается нормализованным значением: `+7` и цифры национальной части. */
  onValueChange: (value: string) => void
  /** Ссылка на настоящее поле ввода: по ней форма ставит фокус после ошибки. */
  ref?: Ref<HTMLInputElement>
}

/**
 * Поле телефона с нестираемым началом `+7`.
 *
 * Поведение то же, что в мобильном приложении и профиле: пустое поле показывает
 * подсказку `+7 900 000-00-00`, в фокусе получает начало `+7`, разделители
 * отбрасываются, а без национальных цифр снова становится пустым. Нормализация и
 * пересчёт курсора — в `@/lib/phone`, здесь только DOM-часть.
 */
export function PhoneInput({
  value,
  onValueChange,
  placeholder = '+7 900 000-00-00',
  onFocus,
  onBlur,
  onSelect,
  ref,
  ...props
}: PhoneInputProps) {
  const input = useRef<HTMLInputElement>(null)
  const [caretRequest, setCaretRequest] = useState<{ position: number } | null>(
    null
  )

  /**
   * Внутренний ref и ref вызывающего живут вместе: компоненту нужен узел для
   * возврата каретки, а форме — чтобы поставить фокус в поле.
   */
  const setInputRef = useCallback(
    (element: HTMLInputElement | null) => {
      input.current = element

      if (typeof ref === 'function') {
        ref(element)
      } else if (ref) {
        ref.current = element
      }
    },
    [ref]
  )

  /**
   * Курсор ставится после того, как React применил нормализованное значение. Без
   * этого он прыгал бы в начало строки: длина текста меняется при отбрасывании
   * разделителей и подстановке префикса.
   */
  useLayoutEffect(() => {
    const element = input.current

    if (caretRequest === null || element === null) {
      return
    }

    const position = Math.min(
      Math.max(caretRequest.position, PHONE_MOBILE_PREFIX_LENGTH),
      element.value.length
    )

    element.setSelectionRange(position, position)
  }, [caretRequest])

  function handleFocus(event: FocusEvent<HTMLInputElement>) {
    onFocus?.(event)

    if (value !== '') {
      return
    }

    onValueChange(PHONE_MOBILE_PREFIX)
    setCaretRequest({ position: PHONE_MOBILE_PREFIX_LENGTH })
  }

  /**
   * Без единой цифры после `+7` номер не начат: поле снова пустое и показывает
   * подсказку с примером, как до появления начала.
   */
  function handleBlur(event: FocusEvent<HTMLInputElement>) {
    onBlur?.(event)

    if (hasNationalPhoneDigits(value)) {
      return
    }

    if (value !== '') {
      onValueChange('')
    }
  }

  function handleChange(event: ChangeEvent<HTMLInputElement>) {
    const element = event.currentTarget
    const edit = normalizePhoneInput(
      element.value,
      element.selectionStart ?? element.value.length
    )

    onValueChange(edit.text)
    setCaretRequest({ position: edit.caret })
  }

  /** Позиции внутри `+7` запрещены: цифра иначе попала бы между «+» и «7». */
  function handleSelect(event: SyntheticEvent<HTMLInputElement>) {
    onSelect?.(event)

    const element = event.currentTarget

    if (
      element.selectionStart !== null &&
      element.selectionStart === element.selectionEnd &&
      element.selectionStart < PHONE_MOBILE_PREFIX_LENGTH
    ) {
      element.setSelectionRange(
        PHONE_MOBILE_PREFIX_LENGTH,
        PHONE_MOBILE_PREFIX_LENGTH
      )
    }
  }

  return (
    <Input
      {...props}
      ref={setInputRef}
      type="tel"
      autoComplete="tel"
      inputMode="tel"
      placeholder={placeholder}
      value={value}
      onFocus={handleFocus}
      onBlur={handleBlur}
      onChange={handleChange}
      onSelect={handleSelect}
    />
  )
}
