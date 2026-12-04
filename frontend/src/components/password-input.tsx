import {
  useCallback,
  useEffect,
  useRef,
  useState,
  type ComponentProps,
} from 'react'
import { Eye, EyeOff } from 'lucide-react'

import { Button } from '@/components/ui/button'
import { Input } from '@/components/ui/input'
import { useI18n } from '@/i18n'
import { cn } from '@/lib/utils'

type PasswordInputProps = Omit<ComponentProps<'input'>, 'type'>

type Selection = {
  start: number | null
  end: number | null
  direction: 'forward' | 'backward' | 'none' | null
}

/**
 * Поле пароля с кнопкой-глазом: значение можно показать, чтобы проверить опечатки.
 *
 * Кнопка не забирает фокус у поля при клике мышью (`mousedown` отменяется), но
 * остаётся обычной кнопкой для клавиатуры. Каретка восстанавливается после смены
 * `type`, потому что браузер не обязан сохранять выделение при такой правке.
 */
function PasswordInput({ ref, className, disabled, ...props }: PasswordInputProps) {
  const { t } = useI18n()
  const [isVisible, setIsVisible] = useState(false)
  const inputRef = useRef<HTMLInputElement | null>(null)
  const selectionRef = useRef<Selection | null>(null)

  // Внешний ref и внутренний живут вместе: вызывающий код по-прежнему может
  // сфокусировать поле после ошибки, а компонент — вернуть каретку.
  const setInputRef = useCallback(
    (node: HTMLInputElement | null) => {
      inputRef.current = node

      if (typeof ref === 'function') {
        ref(node)
      } else if (ref) {
        ref.current = node
      }
    },
    [ref]
  )

  useEffect(() => {
    const input = inputRef.current
    const selection = selectionRef.current

    if (!input || !selection) {
      return
    }

    selectionRef.current = null

    if (
      document.activeElement === input &&
      selection.start !== null &&
      selection.end !== null
    ) {
      input.setSelectionRange(
        selection.start,
        selection.end,
        selection.direction ?? undefined
      )
    }
  }, [isVisible])

  function handleToggle() {
    const input = inputRef.current

    if (input) {
      selectionRef.current = {
        start: input.selectionStart,
        end: input.selectionEnd,
        direction: input.selectionDirection,
      }
    }

    setIsVisible((current) => !current)
  }

  const label = isVisible ? t('Скрыть пароль') : t('Показать пароль')

  return (
    <div className="relative w-full">
      <Input
        {...props}
        ref={setInputRef}
        type={isVisible ? 'text' : 'password'}
        disabled={disabled}
        className={cn('pr-10', className)}
      />
      <Button
        type="button"
        variant="ghost"
        size="icon"
        className="absolute top-1/2 right-0.5 size-8 -translate-y-1/2 text-muted-foreground hover:text-foreground"
        aria-label={label}
        aria-pressed={isVisible}
        title={label}
        disabled={disabled}
        onMouseDown={(event) => {
          // Левая кнопка: фокус и каретка остаются в поле, как при обычном вводе.
          if (event.button === 0) {
            event.preventDefault()
          }
        }}
        onClick={handleToggle}
      >
        {isVisible ? (
          <EyeOff aria-hidden />
        ) : (
          <Eye aria-hidden />
        )}
      </Button>
    </div>
  )
}

export { PasswordInput }
