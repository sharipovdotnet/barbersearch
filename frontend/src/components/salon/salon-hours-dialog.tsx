import { useState, type FormEvent } from 'react'
import { Loader2 } from 'lucide-react'

import { Button } from '@/components/ui/button'
import { Checkbox } from '@/components/ui/checkbox'
import {
  Dialog,
  DialogContent,
  DialogDescription,
  DialogFooter,
  DialogHeader,
  DialogTitle,
} from '@/components/ui/dialog'
import { Input } from '@/components/ui/input'
import { Label } from '@/components/ui/label'
import { useI18n } from '@/i18n'
import { ApiError } from '@/lib/api'
import {
  replaceSalonWorkingHours,
  type BarberSalonSummary,
  type SalonHoursAffected,
} from '@/lib/barber-salons'
import {
  DAY_LABELS,
  fromTimeInputValue,
  type BarberScheduleDay,
} from '@/lib/barber-schedule'
import { describeApiFailure } from '@/lib/errors'
import {
  formatSalonDayList,
  salonHoursFromApi,
  validateSalonHours,
  type SalonHoursFormValues,
} from '@/lib/salon-hours'

/**
 * Часы работы салона глазами владельца.
 *
 * Семь строк: выходной и два `time`-инпута. Сохранение отправляет всю неделю одним
 * `PUT`, поэтому частично сохранённых часов не бывает. Сервер не отказывает графику
 * мастеров, вышедшему за новую рамку: он возвращает список таких мастеров, и диалог
 * передаёт родителю готовый текст объявления. Часы салона — локальное время салона,
 * а не браузера, поэтому поля не пересчитываются в пояс пользователя.
 */
export function SalonHoursDialog({
  salon,
  onClose,
  onSaved,
}: {
  salon: BarberSalonSummary
  onClose: () => void
  /** Сообщение уже собрано, включая список вышедших за рамку мастеров. */
  onSaved: (message: string) => void
}) {
  const { t } = useI18n()
  const [values, setValues] = useState<SalonHoursFormValues[]>(() =>
    salonHoursFromApi(salon.workingHours ?? [])
  )
  const [formError, setFormError] = useState<string | null>(null)
  const [isPending, setIsPending] = useState(false)

  const errors = validateSalonHours(values)
  const hasErrors = Object.keys(errors).length > 0

  function updateDay(
    dayOfWeek: SalonHoursFormValues['dayOfWeek'],
    patch: Partial<SalonHoursFormValues>
  ) {
    setFormError(null)
    setValues((current) =>
      current.map((day) =>
        day.dayOfWeek === dayOfWeek ? { ...day, ...patch } : day
      )
    )
  }

  async function handleSubmit(event: FormEvent<HTMLFormElement>) {
    event.preventDefault()

    if (isPending || hasErrors) {
      return
    }

    setIsPending(true)
    setFormError(null)

    try {
      // `HH:mm` из формы → `TimeOnly` контракта. Выходной тоже отправляется:
      // сервер ждёт ровно семь дней и сам решает, что значит `isDayOff`.
      const days: BarberScheduleDay[] = values.map((day) => ({
        dayOfWeek: day.dayOfWeek,
        isDayOff: day.isDayOff,
        startTime: fromTimeInputValue(day.startTime),
        endTime: fromTimeInputValue(day.endTime),
      }))

      const result = await replaceSalonWorkingHours(salon.salonId, days)

      onSaved(savedMessage(result.affected))
    } catch (cause) {
      setFormError(describeSaveFailure(cause))
    } finally {
      setIsPending(false)
    }
  }

  function savedMessage(affected: readonly SalonHoursAffected[]): string {
    if (affected.length === 0) {
      return t('Часы работы сохранены.')
    }

    const barbers = affected
      .map((row) =>
        t('{name} ({days})', {
          name: row.displayName,
          days: formatSalonDayList(row.days),
        })
      )
      .join(', ')

    return t(
      'Часы сохранены. За новую рамку вышли: {barbers}. Попросите их поправить график.',
      { barbers }
    )
  }

  function describeSaveFailure(cause: unknown): string {
    if (
      cause instanceof ApiError &&
      (cause.status === 403 || cause.hasCode('auth.forbidden'))
    ) {
      return t('Нет доступа к салону.')
    }

    return describeApiFailure(cause, t('Не удалось сохранить часы работы.'))
  }

  return (
    <Dialog
      open
      onOpenChange={(open) => {
        if (!open && !isPending) {
          onClose()
        }
      }}
    >
      <DialogContent className="flex max-h-[calc(100dvh-2rem)] flex-col overflow-hidden sm:max-w-lg">
        <form
          className="flex min-h-0 flex-col gap-4"
          noValidate
          aria-busy={isPending}
          onSubmit={handleSubmit}
        >
          <DialogHeader className="shrink-0">
            <DialogTitle>{t('Часы работы')}</DialogTitle>
            <DialogDescription>
              {t(
                'Салон «{name}»: задайте часы, в которые работают мастера. Время — в поясе салона {timeZoneId}.',
                { name: salon.name, timeZoneId: salon.timeZoneId }
              )}
            </DialogDescription>
          </DialogHeader>

          <div className="min-h-0 overflow-y-auto">
            <div className="divide-y rounded-lg border">
              {values.map((value) => {
                const label = t(DAY_LABELS[value.dayOfWeek])
                const error = errors[value.dayOfWeek]
                const checkboxId = `salon-hours-${salon.salonId}-${value.dayOfWeek}-dayoff`
                const startId = `salon-hours-${salon.salonId}-${value.dayOfWeek}-start`
                const endId = `salon-hours-${salon.salonId}-${value.dayOfWeek}-end`
                const errorId = `salon-hours-${salon.salonId}-${value.dayOfWeek}-error`

                return (
                  <div
                    key={value.dayOfWeek}
                    className={
                      error
                        ? 'grid gap-2 bg-destructive/5 p-3 sm:grid-cols-[9rem_minmax(0,1fr)] sm:items-center sm:gap-4'
                        : 'grid gap-2 p-3 sm:grid-cols-[9rem_minmax(0,1fr)] sm:items-center sm:gap-4'
                    }
                  >
                    <div className="flex flex-wrap items-center justify-between gap-x-3 gap-y-2 sm:justify-start">
                      <span className="font-medium">{label}</span>
                      <div className="flex items-center gap-2">
                        <Checkbox
                          id={checkboxId}
                          checked={value.isDayOff}
                          disabled={isPending}
                          onCheckedChange={(checked) => {
                            updateDay(value.dayOfWeek, {
                              isDayOff: checked === true,
                            })
                          }}
                        />
                        <Label
                          htmlFor={checkboxId}
                          // На мобиле подпись — цель нажатия не меньше 44 px:
                          // сам чекбокс 16 px, один он не дотягивает до нормы.
                          className="cursor-pointer py-3 text-muted-foreground sm:py-0"
                        >
                          {t('Выходной')}
                        </Label>
                      </div>
                    </div>

                    <div className="min-w-0 space-y-1">
                      <div className="flex min-w-0 items-center gap-2">
                        <Input
                          id={startId}
                          type="time"
                          step={1800}
                          value={value.startTime}
                          disabled={isPending}
                          aria-label={t('Начало работы, {day}', { day: label })}
                          aria-invalid={Boolean(error)}
                          aria-describedby={error ? errorId : undefined}
                          className="h-11 min-w-0 flex-1 sm:h-8"
                          onChange={(event) => {
                            updateDay(value.dayOfWeek, {
                              startTime: event.target.value,
                            })
                          }}
                        />
                        <span
                          aria-hidden
                          className="text-sm text-muted-foreground"
                        >
                          —
                        </span>
                        <Input
                          id={endId}
                          type="time"
                          step={1800}
                          value={value.endTime}
                          disabled={isPending}
                          aria-label={t('Окончание работы, {day}', {
                            day: label,
                          })}
                          aria-invalid={Boolean(error)}
                          aria-describedby={error ? errorId : undefined}
                          className="h-11 min-w-0 flex-1 sm:h-8"
                          onChange={(event) => {
                            updateDay(value.dayOfWeek, {
                              endTime: event.target.value,
                            })
                          }}
                        />
                      </div>

                      {error && (
                        <p id={errorId} className="text-xs text-destructive">
                          {error}
                        </p>
                      )}
                    </div>
                  </div>
                )
              })}
            </div>
          </div>

          {formError && (
            <p role="alert" className="shrink-0 text-sm text-destructive">
              {formError}
            </p>
          )}

          <DialogFooter className="shrink-0">
            <Button
              type="button"
              variant="outline"
              className="h-11 sm:h-8"
              disabled={isPending}
              onClick={onClose}
            >
              {t('Отмена')}
            </Button>
            <Button
              type="submit"
              className="h-11 sm:h-8"
              disabled={isPending || hasErrors}
              aria-busy={isPending}
            >
              {isPending && (
                <Loader2
                  data-icon="inline-start"
                  aria-hidden
                  className="animate-spin"
                />
              )}
              {t('Сохранить')}
            </Button>
          </DialogFooter>
        </form>
      </DialogContent>
    </Dialog>
  )
}
