import {
  Combobox as ComboboxPrimitive,
  type ComboboxRootChangeEventDetails,
} from '@base-ui/react/combobox'
import { useState, type Ref } from 'react'

import {
  Field,
  FieldDescription,
  FieldError,
  FieldLabel,
} from '@/components/ui/field'
import { Input } from '@/components/ui/input'
import { useAddressSuggestions } from '@/hooks/use-address-suggestions'
import { useI18n } from '@/i18n'
import { cn } from '@/lib/utils'

export type SuggestionComboboxProps<T> = {
  /** id поля и основа для id ошибки и подсказки: на него опираются тесты формы. */
  id: string
  label: string
  /**
   * Подпись только для скринридера: текст живёт в `placeholder`, а `label`
   * остаётся доступным именем. В панели поиска на витрине подпись видимая.
   */
  labelHidden?: boolean
  /**
   * Классы видимой подписи. Нужны, чтобы поле с подсказками не выбивалось из
   * ряда подписей фильтров: сама форма задаёт им один размер и цвет.
   */
  labelClassName?: string
  value: string
  /** Ручной ввод: каждая правка сбрасывает выбор, сделанный подсказкой. */
  onValueChange: (value: string) => void
  /** Явный выбор из списка: клик, Enter или Space. */
  onSelect: (suggestion: T) => void
  getKey: (suggestion: T) => string
  getLabel: (suggestion: T) => string
  fetchSuggestions: (query: string, signal: AbortSignal) => Promise<T[]>
  minLength: number
  /** Верхняя граница ввода: подсказка не должна обходить серверный лимит поля. */
  maxLength?: number
  /** `aria-label` выпадающего списка: у него нет видимой подписи. */
  listLabel: string
  placeholder?: string
  /** Подсказка под полем; её id входит в `aria-describedby`. */
  hint?: string
  disabled?: boolean
  error?: string
  describedBy?: string
  autoFocus?: boolean
  /**
   * Сам `<input>` примитива: форма заявки ставит на него фокус при ошибке поля,
   * а рисует поле Base UI, поэтому ссылку нужно прокинуть внутрь.
   */
  inputRef?: Ref<HTMLInputElement>
  /** Пока `false`, в сеть не ходим: например, адрес без выбранного города. */
  enabled?: boolean
  className?: string
  /**
   * Классы самого `<input>`. Форма поиска держит все контролы одной высоты (`h-10`),
   * а форма салона оставляет базовую высоту `Input`.
   */
  inputClassName?: string
}

/**
 * Поле с серверными подсказками на Base UI Combobox.
 *
 * Одинаково работает в форме салона (город и адрес) и в фильтре города на витрине:
 * поиск идёт на сервере, поэтому примитив не фильтрует выдачу повторно
 * (`filter={null}`) — клиентская фильтрация только спрятала бы часть ответа. Поле
 * остаётся обычным `<input>` с ролью combobox — существующие `getByLabel('Город')`
 * и `.fill(...)` продолжают работать.
 *
 * Недоступность подсказок — тихая: список просто не открывается, а поле остаётся
 * редактируемым. Пустой ответ — не ошибка, а «Ничего не найдено.» внутри списка.
 * Это важно и на витрине: эндпоинт подсказок требует входа, поэтому гость просто
 * печатает город руками и поиск работает как раньше.
 */
export function SuggestionCombobox<T>({
  id,
  label,
  labelHidden,
  labelClassName,
  value,
  onValueChange,
  onSelect,
  getKey,
  getLabel,
  fetchSuggestions,
  minLength,
  maxLength,
  listLabel,
  placeholder,
  hint,
  disabled,
  error,
  describedBy,
  autoFocus,
  inputRef,
  enabled = true,
  className,
  inputClassName,
}: SuggestionComboboxProps<T>) {
  const { t } = useI18n()
  const { items, status } = useAddressSuggestions(
    enabled ? value : '',
    minLength,
    fetchSuggestions
  )
  const [isOpen, setIsOpen] = useState(false)

  const errorId = `${id}-error`
  const hintId = `${id}-hint`
  const describedByIds = [
    error ? errorId : null,
    hint ? hintId : null,
    describedBy,
  ]
    .filter(Boolean)
    .join(' ')
  // Скрытое состояние — тихий отказ подсказок или слишком короткая строка. Popup тогда
  // не открывается, но поле продолжает принимать текст.
  const isSuppressed = status === 'idle' || status === 'hidden'

  function handleInputValueChange(
    next: string,
    details: ComboboxRootChangeEventDetails
  ) {
    // Примитив зовёт этот обработчик и тогда, когда сам сбрасывает текст: при закрытии
    // списка, выборе пункта, потере фокуса или после очистки. Настоящий ввод приходит
    // только с причиной `input-change`, иначе Esc, Tab или подсказка стирали бы набранное.
    if (details.reason !== 'input-change') {
      return
    }

    onValueChange(next)
  }

  function handleValueChange(
    next: T | null,
    details: ComboboxRootChangeEventDetails
  ) {
    if (next === null || details.reason !== 'item-press') {
      return
    }

    onSelect(next)
  }

  return (
    <Field className={className} data-invalid={Boolean(error)}>
      <FieldLabel
        htmlFor={id}
        // `sr-only` не снимает `w-fit` у FieldLabel: ширина остаётся по тексту, но
        // элемент обрезан. `pointer-events-none` гарантирует, что невидимая подпись
        // не перехватит клик по верхней кромке поля.
        className={
          labelHidden ? 'sr-only pointer-events-none' : labelClassName
        }
      >
        {label}
      </FieldLabel>
      <ComboboxPrimitive.Root
        items={items}
        filter={null}
        inputValue={value}
        onInputValueChange={handleInputValueChange}
        onValueChange={handleValueChange}
        itemToStringLabel={getLabel}
        isItemEqualToValue={(item, other) => getKey(item) === getKey(other)}
        open={isSuppressed ? false : isOpen}
        onOpenChange={setIsOpen}
      >
        <ComboboxPrimitive.Input
          ref={inputRef}
          id={id}
          render={<Input className={inputClassName} />}
          maxLength={maxLength}
          placeholder={placeholder}
          disabled={disabled}
          autoFocus={autoFocus}
          autoComplete="off"
          spellCheck={false}
          aria-invalid={Boolean(error)}
          aria-describedby={describedByIds === '' ? undefined : describedByIds}
          onBlur={() => setIsOpen(false)}
        />
        <ComboboxPrimitive.Portal>
          <ComboboxPrimitive.Positioner sideOffset={4} className="z-50">
            <ComboboxPrimitive.Popup className="max-h-64 w-(--anchor-width) overflow-y-auto rounded-lg border bg-popover p-1 text-popover-foreground shadow-md">
              <ComboboxPrimitive.List aria-label={listLabel}>
                {(item: T, index: number) => (
                  <ComboboxPrimitive.Item
                    // Ключ `getKey` уникален не всегда: провайдер может вернуть `null`
                    // `providerId` и две подсказки с одинаковой подписью. Индекс в ключе
                    // разводит такие пары, не меняя сравнение элементов по значению.
                    key={`${getKey(item)}#${index}`}
                    value={item}
                    className={cn(
                      'cursor-default rounded-md px-2 py-1.5 text-sm select-none',
                      'data-highlighted:bg-accent data-highlighted:text-accent-foreground'
                    )}
                  >
                    {getLabel(item)}
                  </ComboboxPrimitive.Item>
                )}
              </ComboboxPrimitive.List>
              {status === 'empty' && (
                <p
                  role="status"
                  className="px-2 py-1.5 text-sm text-muted-foreground"
                >
                  {t('Ничего не найдено.')}
                </p>
              )}
            </ComboboxPrimitive.Popup>
          </ComboboxPrimitive.Positioner>
        </ComboboxPrimitive.Portal>
      </ComboboxPrimitive.Root>
      {hint && <FieldDescription id={hintId}>{hint}</FieldDescription>}
      {status === 'loading' && (
        <span role="status" className="sr-only">
          {t('Загрузка подсказок…')}
        </span>
      )}
      <FieldError id={errorId}>{error}</FieldError>
    </Field>
  )
}
