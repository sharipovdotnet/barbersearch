import { useI18n } from '@/i18n'
import {
  weekdayLabel,
  type BarberStatisticsWeekday,
} from '@/lib/barber-statistics'
import { formatCount, formatNumber } from '@/lib/format'

/**
 * Лучший день недели: наибольшее среднее, при равенстве — более ранний день.
 *
 * Дни с `average: null` (короткий период, где день не встретился) и с нулевым
 * средним не участвуют: «лучший» не должен доставаться дню без визитов.
 */
function bestWeekday(
  weekdays: readonly BarberStatisticsWeekday[]
): BarberStatisticsWeekday | null {
  let best: BarberStatisticsWeekday | null = null
  let bestAverage = 0

  for (const row of weekdays) {
    if (row.average === null || row.average <= 0) {
      continue
    }

    const isBetter =
      best === null
      || row.average > bestAverage
      || (row.average === bestAverage && row.weekday < best.weekday)

    if (isBetter) {
      best = row
      bestAverage = row.average
    }
  }

  return best
}

/** Среднее за день периода: визиты делятся на число вхождений дней недели. */
function averagePerDay(
  weekdays: readonly BarberStatisticsWeekday[]
): number | null {
  const visits = weekdays.reduce((sum, row) => sum + row.visits, 0)
  const occurrences = weekdays.reduce(
    (sum, row) => sum + row.occurrences,
    0
  )

  return occurrences === 0 ? null : visits / occurrences
}

/**
 * «Когда вы работаете»: визиты по дням недели, среднее за день и лучший день.
 *
 * Бар — только оформление (`aria-hidden`): значение всегда стоит рядом текстом,
 * поэтому цвет и длина полосы не являются единственным носителем смысла. У блока
 * есть `aria-label` со сводкой, чтобы диктор не читал семь строк без контекста.
 */
export function WeekdayBars({
  weekdays,
}: {
  weekdays: BarberStatisticsWeekday[]
}) {
  const { t } = useI18n()

  const totalVisits = weekdays.reduce((sum, row) => sum + row.visits, 0)
  const maxAverage = Math.max(
    0,
    ...weekdays.map((row) => row.average ?? 0)
  )
  const average = averagePerDay(weekdays)
  const averageText = average === null ? '—' : formatNumber(average, 1)
  const best = bestWeekday(weekdays)
  const visitsText = formatCount(totalVisits, [
    'визит',
    'визита',
    'визитов',
  ])
  const summary =
    best === null
      ? t(
          'Визиты по дням недели: {visits}. В среднем за день — {average}.',
          { visits: visitsText, average: averageText }
        )
      : t(
          'Визиты по дням недели: {visits}. В среднем за день — {average}. Лучший день — {day}.',
          {
            visits: visitsText,
            average: averageText,
            day: weekdayLabel(best.weekday),
          }
        )

  return (
    <div role="group" aria-label={summary} className="space-y-3">
      <ul className="space-y-1.5">
        {weekdays.map((row) => {
          const width =
            row.average === null || maxAverage === 0
              ? 0
              : Math.round((row.average / maxAverage) * 100)

          return (
            <li
              key={row.weekday}
              className="flex items-center gap-2 sm:gap-3"
            >
              <span className="w-7 shrink-0 text-sm text-muted-foreground">
                {weekdayLabel(row.weekday)}
              </span>
              <span
                aria-hidden
                className="h-2 min-w-0 flex-1 overflow-hidden rounded-full bg-muted"
              >
                <span
                  className="block h-full rounded-full bg-chart-2"
                  style={{ width: `${width}%` }}
                />
              </span>
              <span className="w-9 shrink-0 text-right text-sm tabular-nums">
                {row.average === null ? '—' : formatNumber(row.average, 1)}
              </span>
              <span className="sr-only">{t('в среднем за день')}</span>
            </li>
          )
        })}
      </ul>

      <dl className="border-t pt-3 text-sm">
        <div className="flex flex-wrap items-baseline justify-between gap-x-4 gap-y-1">
          <dt className="text-muted-foreground">{t('В среднем за день')}</dt>
          <dd className="tabular-nums">{averageText}</dd>
        </div>
      </dl>

      {best !== null && (
        <p className="text-sm">
          {t('Лучший день — {day}', { day: weekdayLabel(best.weekday) })}
        </p>
      )}
    </div>
  )
}
