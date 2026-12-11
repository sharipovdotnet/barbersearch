import { useState } from 'react'

import { RefreshStatus } from '@/components/refresh-status'
import { Button } from '@/components/ui/button'
import { Checkbox } from '@/components/ui/checkbox'
import { Input } from '@/components/ui/input'
import { Label } from '@/components/ui/label'
import { useI18n } from '@/i18n'
import {
  barberStatisticsPresetPeriod,
  resolveBarberStatisticsPeriod,
  type BarberStatisticsPeriod,
} from '@/lib/barber-statistics'
import {
  isStatisticsDay,
  statisticsDays,
  STATISTICS_PRESETS,
} from '@/lib/statistics-period'

/** Черновик полей дат: то, что видит пользователь, а не обязательно период экрана. */
type PeriodDraft = { from: string; to: string }

/**
 * Период статистики мастера: пресеты, свои даты, сравнение и тихое обновление.
 *
 * Пресеты — общие `STATISTICS_PRESETS` и не сбрасывают сравнение: флажок живёт
 * отдельно и сохраняется при смене периода. Поля дат держат черновик: без него
 * нельзя ни стереть, ни набрать дату вручную, потому что каждый символ возвращал бы
 * нормализованное значение. Внешний период (пресет, «назад» в браузере, ответ
 * сервера) приходит пропом и синхронизирует черновик.
 *
 * Кривые даты, обратный порядок и период длиннее 366 дней нормализуются через
 * `resolveBarberStatisticsPeriod` до `onChange`, поэтому экран не отправляет
 * заведомо неверных границ. Неполная дата (поле очищено) не отправляется вовсе:
 * пользователь ещё выбирает. Дата — локальные сутки салона, обе границы включены.
 *
 * На 320 px панель встаёт в стопку, контролы — 44 px, горизонтального скролла нет.
 */
export function PeriodPanel({
  period,
  onChange,
  updatedAt,
  isRefreshing,
  refreshError,
  onRefresh,
}: {
  period: BarberStatisticsPeriod
  onChange: (next: BarberStatisticsPeriod) => void
  /** Когда данные последний раз пришли с сервера, UNIX-ms; `null` — ещё ни разу. */
  updatedAt: number | null
  isRefreshing: boolean
  refreshError: string | null
  onRefresh: () => void
}) {
  const { t } = useI18n()
  const [draft, setDraft] = useState<PeriodDraft>({
    from: period.from,
    to: period.to,
  })
  const [shownPeriod, setShownPeriod] = useState<PeriodDraft>({
    from: period.from,
    to: period.to,
  })

  // Период может измениться снаружи: пресет, кнопка «назад» или нормализация.
  // Синхронизируем черновик на рендере, а не эффектом: эффект дал бы второй проход
  // и мигание значений, а сравнение по строкам не зацикливает обновление.
  if (period.from !== shownPeriod.from || period.to !== shownPeriod.to) {
    setShownPeriod({ from: period.from, to: period.to })
    setDraft({ from: period.from, to: period.to })
  }

  const from = draft.from
  const to = draft.to
  const days = statisticsDays(period.from, period.to)
  const isRangeComplete = isStatisticsDay(from) && isStatisticsDay(to)

  function emit(nextFrom: string, nextTo: string) {
    if (!isStatisticsDay(nextFrom) || !isStatisticsDay(nextTo)) {
      return
    }

    onChange(resolveBarberStatisticsPeriod(nextFrom, nextTo, period.compare))
  }

  function applyPreset(presetDays: number) {
    // Сравнение — отдельный флажок: пресет его сохраняет, а не сбрасывает.
    onChange(barberStatisticsPresetPeriod(presetDays, period.compare))
  }

  function applyCompare(compare: boolean) {
    if (isRangeComplete) {
      onChange(resolveBarberStatisticsPeriod(from, to, compare))

      return
    }

    // Черновик неполный: период не трогаем, меняем только режим сравнения.
    onChange({ ...period, compare })
  }

  return (
    <div className="space-y-3 rounded-xl border bg-card p-3 sm:p-4">
      <div
        role="group"
        aria-label={t('Пресеты периода')}
        className="flex flex-wrap gap-1"
      >
        {STATISTICS_PRESETS.map((preset) => {
          const isActive = days === preset.days

          return (
            <Button
              key={preset.days}
              type="button"
              variant={isActive ? 'default' : 'outline'}
              size="sm"
              aria-pressed={isActive}
              className="h-11 sm:h-8"
              onClick={() => applyPreset(preset.days)}
            >
              {t(preset.label)}
            </Button>
          )
        })}
      </div>

      <div className="grid gap-3 sm:grid-cols-2 lg:grid-cols-[10rem_10rem_minmax(0,1fr)] lg:items-end">
        <div className="flex min-w-0 flex-col gap-1">
          <Label htmlFor="statistics-period-from">{t('С даты')}</Label>
          <Input
            id="statistics-period-from"
            type="date"
            value={from}
            aria-describedby="statistics-period-hint"
            className="h-11 sm:h-8"
            onChange={(event) => {
              const value = event.target.value

              setDraft((current) => ({ ...current, from: value }))
              emit(value, to)
            }}
          />
        </div>

        <div className="flex min-w-0 flex-col gap-1">
          <Label htmlFor="statistics-period-to">{t('По дату')}</Label>
          <Input
            id="statistics-period-to"
            type="date"
            value={to}
            aria-describedby="statistics-period-hint"
            className="h-11 sm:h-8"
            onChange={(event) => {
              const value = event.target.value

              setDraft((current) => ({ ...current, to: value }))
              emit(from, value)
            }}
          />
        </div>

        <div className="flex min-h-11 items-center gap-2 sm:min-h-8">
          <Checkbox
            id="statistics-period-compare"
            checked={period.compare}
            onCheckedChange={(checked) => applyCompare(checked)}
          />
          <Label htmlFor="statistics-period-compare" className="font-normal">
            {t('Сравнить с прошлым периодом')}
          </Label>
        </div>
      </div>

      <div className="flex flex-wrap items-start justify-between gap-x-4 gap-y-2">
        <p
          id="statistics-period-hint"
          className="max-w-md text-xs text-muted-foreground"
        >
          {t(
            'Даты — по времени салона, границы включают обе даты. Максимум — 366 дней.'
          )}
        </p>

        <RefreshStatus
          updatedAt={updatedAt}
          isRefreshing={isRefreshing}
          onRefresh={onRefresh}
        />
      </div>

      {refreshError !== null && (
        <p role="alert" className="text-sm text-destructive">
          {refreshError}
        </p>
      )}
    </div>
  )
}
