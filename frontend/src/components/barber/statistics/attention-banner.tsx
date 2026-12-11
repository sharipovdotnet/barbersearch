import { TriangleAlert } from 'lucide-react'

import { useI18n } from '@/i18n'
import type { BarberStatisticsAttention } from '@/lib/barber-statistics'
import { BARBER_CABINET_PATH } from '@/lib/barber-cabinet-path'
import { formatCount } from '@/lib/format'
import { isPlainClick, navigate } from '@/lib/router'

/**
 * «Требуют внимания»: прошедшие, но не закрытые визиты.
 *
 * Это снимок, а не показатель периода, поэтому блок не зависит от выбранных дат
 * и рендерится только когда действительно есть что закрывать. Текст и иконка
 * сообщают смысл; `role="status"` не нужен — блок статичный, а не объявление.
 */
export function AttentionBanner({
  attention,
}: {
  attention: BarberStatisticsAttention
}) {
  const { t } = useI18n()

  if (attention.unclosedVisits <= 0) {
    return null
  }

  const count = formatCount(attention.unclosedVisits, [
    'визит',
    'визита',
    'визитов',
  ])

  return (
    <div className="flex flex-col gap-3 rounded-xl border border-warning/40 bg-warning/10 p-4 sm:flex-row sm:items-start">
      <TriangleAlert className="size-5 shrink-0 text-warning" aria-hidden />
      <div className="min-w-0 flex-1 space-y-1">
        <p className="font-medium">{t('Требуют внимания')}</p>
        <p className="text-sm text-muted-foreground">
          {t(
            'Прошедшие визиты не закрыты: {count}. Завершите их, чтобы они попали в статистику.',
            { count }
          )}
        </p>
      </div>
      <a
        href={BARBER_CABINET_PATH}
        className="inline-flex min-h-11 shrink-0 items-center self-start text-sm font-medium underline underline-offset-4 transition-colors outline-none hover:no-underline focus-visible:ring-3 focus-visible:ring-ring/50 sm:min-h-8"
        onClick={(event) => {
          if (isPlainClick(event)) {
            event.preventDefault()
            navigate(BARBER_CABINET_PATH)
          }
        }}
      >
        {t('Открыть записи')}
      </a>
    </div>
  )
}
