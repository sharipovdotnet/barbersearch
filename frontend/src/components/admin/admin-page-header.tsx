import type { ReactNode, RefObject } from 'react'
import { Loader2, RefreshCw } from 'lucide-react'

import { Button } from '@/components/ui/button'
import { useI18n } from '@/i18n'
import { formatClockTime } from '@/lib/format'

/**
 * Шапка экрана администрирования: заголовок слева, управление справа.
 *
 * Место кнопки «Обновить» и отметки «Обновлено в HH:MM» задано здесь один раз,
 * поэтому все экраны администрирования показывают их в правом верхнем углу —
 * рядом с подзаголовком, а не под ним. Причина прошлых расхождений — перенос
 * строки: длинная подпись заполняла flex-строку, и `flex-wrap` сбрасывал
 * управление вниз. Теперь шапка не переносится начиная с sm, а на телефоне
 * складывается в колонку: там подпись занимает всю ширину экрана.
 */
export function AdminPageHeader({
  title,
  description,
  headingRef,
  updatedAt,
  isRefreshing,
  refreshDisabled = false,
  onRefresh,
  actions,
}: {
  title: ReactNode
  description?: ReactNode
  headingRef?: RefObject<HTMLHeadingElement | null>
  updatedAt: number | null
  isRefreshing: boolean
  refreshDisabled?: boolean
  onRefresh: () => void
  actions?: ReactNode
}) {
  const { t } = useI18n()

  return (
    <header className="flex flex-col gap-3 sm:flex-row sm:items-start sm:justify-between">
      <div className="min-w-0">
        <h1
          ref={headingRef}
          tabIndex={-1}
          className="scroll-mt-20 font-heading text-2xl font-semibold tracking-tight sm:text-3xl"
        >
          {title}
        </h1>
        {description && (
          <p className="mt-1 max-w-2xl text-sm text-muted-foreground">
            {description}
          </p>
        )}
      </div>

      <div className="flex shrink-0 flex-wrap items-center gap-2 sm:flex-nowrap sm:justify-end">
        {updatedAt !== null && (
          <span className="text-xs text-muted-foreground tabular-nums">
            {t('Обновлено в {time}', {
              time: formatClockTime(new Date(updatedAt)),
            })}
          </span>
        )}
        <Button
          variant="outline"
          size="sm"
          className="h-11 sm:h-7"
          disabled={refreshDisabled || isRefreshing}
          onClick={onRefresh}
        >
          {isRefreshing ? (
            <Loader2
              data-icon="inline-start"
              aria-hidden
              className="animate-spin"
            />
          ) : (
            <RefreshCw data-icon="inline-start" aria-hidden />
          )}
          {isRefreshing ? t('Обновляем…') : t('Обновить')}
        </Button>
        {actions}
      </div>
    </header>
  )
}
