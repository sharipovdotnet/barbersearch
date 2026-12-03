import { useRef, useState } from 'react'
import { Loader2, TriangleAlert } from 'lucide-react'

import { ScheduleConflictsDialog } from '@/components/barber/schedule-conflicts-dialog'
import { Button } from '@/components/ui/button'
import {
  Card,
  CardContent,
  CardDescription,
  CardHeader,
  CardTitle,
} from '@/components/ui/card'
import { Checkbox } from '@/components/ui/checkbox'
import { Input } from '@/components/ui/input'
import { Label } from '@/components/ui/label'
import { useScheduleWrite } from '@/hooks/use-schedule-write'
import { useI18n } from '@/i18n'
import {
  DAY_LABELS,
  fromTimeInputValue,
  isSameWeek,
  replaceWorkingSchedules,
  toTimeInputValue,
  weekdayTemplate,
  weeklyDaysToInput,
  type BarberScheduleDay,
  type BarberScheduleSalon,
  type WorkingDayInput,
} from '@/lib/barber-schedule'
import { formatSalonHours } from '@/lib/salon-hours'
import { cn } from '@/lib/utils'

type Props = {
  barberProfileId: string
  salon: BarberScheduleSalon
  /** Вызывается после `204`; родитель перечитывает расписание. */
  onSaved: (message: string) => void
}

/** Нарушения рамки часов салона для одного дня мастера. */
type SalonHoursViolation = 'dayOff' | 'opensEarlier' | 'closesLater'

/**
 * Сравнение рабочего дня мастера с тем же днём салона.
 *
 * Выходной салона важнее времён: если салон в этот день закрыт, показывать
 * «открывается» и «закрывается» нечего. Неполные или отсутствующие часы салона
 * ограничений не дают — рамки просто нет.
 */
function salonHoursViolations(
  day: WorkingDayInput,
  salonDay: BarberScheduleDay | undefined
): SalonHoursViolation[] {
  if (day.isDayOff || salonDay === undefined) {
    return []
  }

  if (salonDay.isDayOff) {
    return ['dayOff']
  }

  const violations: SalonHoursViolation[] = []

  if (toTimeInputValue(day.startTime) < toTimeInputValue(salonDay.startTime)) {
    violations.push('opensEarlier')
  }

  if (toTimeInputValue(day.endTime) > toTimeInputValue(salonDay.endTime)) {
    violations.push('closesLater')
  }

  return violations
}

/**
 * Редактор недельного шаблона одного салона.
 *
 * Семь строк, у каждой — «рабочий/выходной» и два времени. Сохранение отправляет
 * всю неделю одним `PUT`: сервер проверяет семь дней, дубликаты и границы, поэтому
 * частично сохранённого графика не бывает. Уже созданные записи не отменяются —
 * об этом честно сказано в карточке.
 */
export function BarberWeekSchedule({ barberProfileId, salon, onSaved }: Props) {
  const { t } = useI18n()
  const [days, setDays] = useState<WorkingDayInput[]>(() =>
    weeklyDaysToInput(salon.weekly)
  )
  const write = useScheduleWrite('hours', {
    fallback: t('Не удалось сохранить расписание.'),
    onSaved: () => onSaved(t('Расписание сохранено.')),
  })
  const saveRef = useRef<HTMLButtonElement>(null)

  const original = weeklyDaysToInput(salon.weekly)
  const isDirty = !isSameWeek(days, original)
  const hasInvalidHours = days.some(
    (day) => !day.isDayOff && day.endTime <= day.startTime
  )
  const isAllDaysOff = days.every((day) => day.isDayOff)

  // Часы салона приходят полной неделей; пустой список означает «не заданы».
  const salonHoursByDay = new Map(
    salon.workingHours.map((day) => [day.dayOfWeek, day] as const)
  )
  const hasSalonHours = salon.workingHours.length > 0
  const isHardSalonKind =
    salon.kind === 'Salon' || salon.kind === 'RentalStudio'
  const hasSalonViolation = days.some(
    (day) =>
      salonHoursViolations(day, salonHoursByDay.get(day.dayOfWeek)).length > 0
  )
  const isSaveBlocked =
    hasInvalidHours || (isHardSalonKind && hasSalonViolation)

  function salonViolationText(
    violation: SalonHoursViolation,
    salonDay: BarberScheduleDay | undefined
  ): string {
    if (violation === 'dayOff') {
      return t('Салон в этот день не работает')
    }

    if (salonDay === undefined) {
      return ''
    }

    return violation === 'opensEarlier'
      ? t('Салон открывается в {time}', {
          time: toTimeInputValue(salonDay.startTime),
        })
      : t('Салон закрывается в {time}', {
          time: toTimeInputValue(salonDay.endTime),
        })
  }

  function updateDay(dayOfWeek: WorkingDayInput['dayOfWeek'], patch: Partial<WorkingDayInput>) {
    write.clearError()
    setDays((current) =>
      current.map((day) =>
        day.dayOfWeek === dayOfWeek ? { ...day, ...patch } : day
      )
    )
  }

  function handleSave() {
    if (write.isSaving || !isDirty || isSaveBlocked) {
      return
    }

    void write.save((force) =>
      replaceWorkingSchedules(barberProfileId, salon.salonId, days, force)
    )
  }

  return (
    <Card>
      <CardHeader>
        <CardTitle>{t('Недельное расписание')}</CardTitle>
        <CardDescription>
          {t(
            'Ваши часы в салоне «{name}». Время — в поясе салона',
            { name: salon.name }
          )}{' '}
          <span className="whitespace-nowrap">{salon.timeZoneId}</span>.
        </CardDescription>
      </CardHeader>

      <CardContent className="space-y-4">
        <div className="flex flex-wrap gap-2">
          <Button
            type="button"
            variant="outline"
            size="sm"
            className="h-11 sm:h-8"
            onClick={() => {
              write.clearError()
              setDays(weekdayTemplate())
            }}
          >
            {t('Заполнить будни')}
          </Button>
        </div>

        {hasSalonHours ? (
          <p className="text-sm text-muted-foreground">
            {t('Салон «{name}»: {hours}', {
              name: salon.name,
              hours: formatSalonHours(salon.workingHours),
            })}
          </p>
        ) : (
          <p className="text-sm text-muted-foreground">
            {t('Часы салона не заданы. Попросите владельца салона их заполнить.')}
          </p>
        )}

        <div className="divide-y rounded-lg border">
          {days.map((day) => {
            const label = DAY_LABELS[day.dayOfWeek]
            const isInvalid = !day.isDayOff && day.endTime <= day.startTime
            const salonDay = salonHoursByDay.get(day.dayOfWeek)
            const violations = salonHoursViolations(day, salonDay)
            const isOutsideSalon = violations.length > 0

            return (
              <div
                key={day.dayOfWeek}
                className={cn(
                  'grid gap-2 p-3 sm:grid-cols-[9rem_minmax(0,1fr)] sm:gap-4',
                  isOutsideSalon ? 'sm:items-start' : 'sm:items-center',
                  isOutsideSalon
                    && (isHardSalonKind ? 'bg-destructive/5' : 'bg-muted/60')
                )}
              >
                <div className="flex items-center gap-2">
                  <Checkbox
                    id={`schedule-${salon.salonId}-${day.dayOfWeek}`}
                    checked={!day.isDayOff}
                    onCheckedChange={(checked) => {
                      updateDay(day.dayOfWeek, { isDayOff: checked !== true })
                    }}
                  />
                  <Label
                    htmlFor={`schedule-${salon.salonId}-${day.dayOfWeek}`}
                    className="cursor-pointer"
                  >
                    {t(label)}
                  </Label>
                </div>

                {day.isDayOff ? (
                  <p className="text-sm text-muted-foreground sm:pl-1">
                    {t('Выходной')}
                  </p>
                ) : (
                  <div className="flex flex-wrap items-center gap-2">
                    <Input
                      type="time"
                      step={1800}
                      value={toTimeInputValue(day.startTime)}
                      aria-label={t('Начало работы, {day}', { day: t(label) })}
                      aria-invalid={isInvalid || undefined}
                      className="h-11 w-32 sm:h-8"
                      onChange={(event) => {
                        updateDay(day.dayOfWeek, {
                          startTime: fromTimeInputValue(event.target.value),
                        })
                      }}
                    />
                    <span className="text-sm text-muted-foreground">—</span>
                    <Input
                      type="time"
                      step={1800}
                      value={toTimeInputValue(day.endTime)}
                      aria-label={t('Окончание работы, {day}', {
                        day: t(label),
                      })}
                      aria-invalid={isInvalid || undefined}
                      className="h-11 w-32 sm:h-8"
                      onChange={(event) => {
                        updateDay(day.dayOfWeek, {
                          endTime: fromTimeInputValue(event.target.value),
                        })
                      }}
                    />
                    {isInvalid && (
                      <p className="w-full text-xs text-destructive">
                        {t('Конец должен быть позже начала.')}
                      </p>
                    )}
                  </div>
                )}

                {isOutsideSalon && (
                  <div className="space-y-1 text-xs sm:col-span-2">
                    {violations.map((violation) => (
                      <p
                        key={violation}
                        className={
                          isHardSalonKind
                            ? 'text-destructive'
                            : 'text-muted-foreground'
                        }
                      >
                        {salonViolationText(violation, salonDay)}
                      </p>
                    ))}
                  </div>
                )}
              </div>
            )
          })}
        </div>

        {isAllDaysOff && (
          <p className="flex items-start gap-2 text-sm text-muted-foreground">
            <TriangleAlert className="mt-0.5 size-4 shrink-0" aria-hidden />
            <span>
              {t(
                'Все дни отмечены выходными: клиенты не увидят свободное время.'
              )}
            </span>
          </p>
        )}

        <p className="text-xs text-muted-foreground">
          {t(
            'Изменение графика не отменяет записи: если визит выйдет за новые часы, сохранение попросит подтвердить.'
          )}
        </p>

        {write.error && (
          <p role="alert" className="text-sm text-destructive">
            {write.error}
          </p>
        )}

        {isHardSalonKind && hasSalonViolation && (
          <p className="text-sm text-destructive">
            {t(
              'Расписание выходит за часы работы салона. Поправьте отмеченные дни.'
            )}
          </p>
        )}

        <div className="flex flex-wrap items-center gap-2">
          <Button
            ref={saveRef}
            type="button"
            className="h-11 sm:h-8"
            disabled={!isDirty || isSaveBlocked || write.isSaving}
            aria-busy={write.isSaving}
            onClick={handleSave}
          >
            {write.isSaving && (
              <Loader2 className="size-4 animate-spin" aria-hidden />
            )}
            {t('Сохранить расписание')}
          </Button>

          <span
            className={cn(
              'text-xs text-muted-foreground',
              !isDirty && 'invisible'
            )}
            aria-hidden={!isDirty}
          >
            {t('Есть несохранённые изменения')}
          </span>
        </div>
      </CardContent>

      <ScheduleConflictsDialog
        open={write.conflicts !== null}
        kind="hours"
        conflicts={write.conflicts ?? []}
        isSaving={write.isSaving}
        error={write.error}
        finalFocus={saveRef}
        onCancel={write.cancel}
        onConfirm={() => {
          void write.confirm()
        }}
      />
    </Card>
  )
}
