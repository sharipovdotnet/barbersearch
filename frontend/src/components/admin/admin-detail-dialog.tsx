import { useRef, type ReactNode } from 'react'

import { Dialog, DialogContent, DialogTitle } from '@/components/ui/dialog'
import { cn } from '@/lib/utils'

/**
 * Кнопка закрытия из `ui/dialog` — общий `icon-sm` (28 px). Ниже `sm` её цель
 * увеличивается до 44 px, а сама кнопка встаёт отдельной строкой над
 * прокручиваемым содержимым: так увеличенная цель не перекрывает карточку на
 * 320 px. От `sm` возвращается прежняя абсолютная позиция в углу.
 */
const CLOSE_BUTTON_CLASS = [
  '[&>[data-slot=dialog-close]]:static',
  '[&>[data-slot=dialog-close]]:order-first',
  '[&>[data-slot=dialog-close]]:mt-2',
  '[&>[data-slot=dialog-close]]:mr-2',
  '[&>[data-slot=dialog-close]]:size-11',
  '[&>[data-slot=dialog-close]]:self-end',
  'sm:[&>[data-slot=dialog-close]]:absolute',
  'sm:[&>[data-slot=dialog-close]]:top-2',
  'sm:[&>[data-slot=dialog-close]]:right-2',
  'sm:[&>[data-slot=dialog-close]]:order-none',
  'sm:[&>[data-slot=dialog-close]]:m-0',
  'sm:[&>[data-slot=dialog-close]]:size-7',
  'sm:[&>[data-slot=dialog-close]]:self-auto',
].join(' ')

type AdminDetailDialogProps = {
  /** Локализованное название карточки: доступное имя модального диалога. */
  title: string
  /** Закрытие по Escape, кнопке «Закрыть» и клику по подложке. */
  onClose: () => void
  /**
   * Куда вернуть фокус после закрытия. Base UI сам возвращает его на элемент,
   * открывший диалог, но после перехода по URL этот элемент может быть уже
   * недоступен — тогда экран передаёт сюда строку списка или заголовок страницы.
   */
  finalFocus?: () => HTMLElement | null
  className?: string
  children: ReactNode
}

/**
 * Модальная оболочка карточки админского раздела.
 *
 * Карточка открывается поверх списка и на любой ширине, поэтому на мобильном
 * рейл и список остаются на месте. Диалог всегда открыт, пока он смонтирован:
 * закрытие снимает id из пути, и экран размонтирует оболочку. Заголовок скрыт
 * визуально — он нужен только как доступное имя диалога; видимый заголовок
 * рисует сама карточка.
 *
 * Начальный фокус — на самом диалоге, а не на первом tabbable внутри: таким
 * первым часто оказывается кнопка решения («Опубликовать», «Скрыть»), и
 * случайное нажатие Enter/Space сразу выполнило бы действие. Фокус на диалоге
 * заодно объявляет его доступное имя; Tab переводит фокус дальше.
 *
 * Внутренний контейнер прокручивается сам, а внешний ограничен высотой
 * вьюпорта: длинная карточка не растягивает модалку за пределы экрана.
 */
export function AdminDetailDialog({
  title,
  onClose,
  finalFocus,
  className,
  children,
}: AdminDetailDialogProps) {
  // Сам popup: на нём Base UI держит `tabIndex={-1}`, поэтому его можно
  // сфокусировать программно, не добавляя в содержимое лишних tabbable.
  const popupRef = useRef<HTMLDivElement | null>(null)

  return (
    <Dialog
      open
      onOpenChange={(open) => {
        if (!open) {
          onClose()
        }
      }}
    >
      <DialogContent
        ref={popupRef}
        initialFocus={popupRef}
        finalFocus={finalFocus}
        className={cn(
          'flex max-h-[calc(100svh-2rem)] w-[calc(100%-2rem)] max-w-[calc(100%-2rem)] flex-col gap-0 overflow-hidden p-0 sm:max-w-2xl lg:max-w-3xl',
          CLOSE_BUTTON_CLASS,
          className
        )}
      >
        <DialogTitle className="sr-only">{title}</DialogTitle>
        <div className="min-h-0 flex-1 overflow-y-auto overscroll-contain">
          {children}
        </div>
      </DialogContent>
    </Dialog>
  )
}
