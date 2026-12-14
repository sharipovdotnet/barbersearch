import { Clock } from 'lucide-react'

import { Button } from '@/components/ui/button'
import { useI18n } from '@/i18n'
import type { DayGap } from '@/lib/barber-day'
import { formatTime } from '@/lib/format'

/**
 * Окно между визитами в ленте записей: время на рельсе, длительность и «Занять».
 *
 * Общий для «Сегодня» и «Ближайших». Время окна — в поясе салона следующей записи:
 * именно туда придёт новая бронь. Доступное имя кнопки уточняет время и начинается
 * с видимого слова (WCAG 2.5.3).
 */
export function CabinetGapRow({
  gap,
  timeZoneId,
  onFill,
}: {
  gap: DayGap
  timeZoneId: string
  onFill: (gap: DayGap) => void
}) {
  const { t } = useI18n()
  const from = formatTime(gap.startAt, timeZoneId)
  const to = formatTime(gap.endAt, timeZoneId)

  return (
    <li data-gap-row>
      <div className="flex gap-3 sm:gap-4">
        {/* Рельс декоративный: время уже есть в доступном имени кнопки. */}
        <div
          aria-hidden
          className="relative w-14 shrink-0 border-r pr-2 pt-2.5 text-right sm:w-16"
        >
          <p className="text-base leading-5 font-semibold tabular-nums">{from}</p>
          <p className="mt-1 text-xs leading-4 text-muted-foreground tabular-nums">
            – {to}
          </p>
        </div>
        <div className="min-w-0 flex-1 rounded-xl border border-dashed bg-muted/30 p-3 sm:p-4">
          <div className="flex flex-wrap items-center justify-between gap-2">
            <p className="flex items-center gap-2 text-sm text-muted-foreground">
              <Clock className="size-4 shrink-0" aria-hidden />
              {t('свободно {minutes} мин', { minutes: gap.minutes })}
            </p>
            <Button
              variant="outline"
              size="sm"
              className="h-11 sm:h-8"
              aria-label={t('Занять время с {from} до {to}', { from, to })}
              onClick={() => onFill(gap)}
            >
              {t('Занять')}
            </Button>
          </div>
        </div>
      </div>
    </li>
  )
}
