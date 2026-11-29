import { Button } from '@/components/ui/button'
import type { BarberSlot } from '@/lib/barber-slots'
import { formatTime } from '@/lib/format'
import { useI18n } from '@/i18n'

/**
 * Подсказка после смены услуги: прежнее время не попало в новую сетку.
 *
 * Сообщение живёт в своём `role="status"`/`aria-live` и не смешивается с ошибкой
 * отправки формы. Фокус не перехватывается: он остаётся на селекте услуги, а кнопка
 * выбирает ближайший свободный старт обычным путём поверхности.
 */
export function BarberSlotChangeNotice({
  targetStartAt,
  serviceName,
  durationMinutes,
  timeZoneId,
  nearest,
  onPick,
}: {
  /** Время, которое было выбрано до смены услуги. */
  targetStartAt: string
  serviceName: string
  durationMinutes: number
  timeZoneId: string
  nearest: BarberSlot
  onPick: (slot: BarberSlot) => void
}) {
  const { t } = useI18n()
  const target = formatTime(targetStartAt, timeZoneId)
  const nearestTime = formatTime(nearest.startAt, timeZoneId)

  return (
    <div
      role="status"
      aria-live="polite"
      className="space-y-2 rounded-lg border border-border bg-muted/30 p-3 text-sm"
    >
      <p>
        {t(
          'Время {time} не подходит для услуги „{name}“ ({minutes} мин). Ближайшее свободное — {nearest}.',
          {
            time: target,
            name: serviceName,
            minutes: durationMinutes,
            nearest: nearestTime,
          }
        )}
      </p>
      <Button
        type="button"
        variant="outline"
        className="h-11 w-full sm:h-9 sm:w-auto"
        onClick={() => onPick(nearest)}
      >
        {t('Выбрать {time}', { time: nearestTime })}
      </Button>
    </div>
  )
}
