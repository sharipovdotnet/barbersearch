import {
  MetricStrip,
  type StatisticsMetric,
} from '@/components/statistics/metric-strip'
import { useI18n } from '@/i18n'
import type { BarberStatisticsOverview } from '@/lib/barber-statistics'
import {
  formatCount,
  formatDelta,
  formatNumber,
  formatPercent,
  formatPrice,
} from '@/lib/format'

/**
 * Четыре плитки обзора: визиты, оборот, средний чек и неявки.
 *
 * Разметку `<dl>` даёт общий `MetricStrip` — здесь только значения, поэтому плитки
 * совпадают с админскими по ритму и семантике. Дельты считает `formatDelta`:
 * `null` (сравнение выключено, база нулевая) не показывается вовсе, а «—» не
 * подменяется нулём. Знак дельты виден текстом, поэтому цвет не единственный
 * носитель направления.
 *
 * Малые выборки: при `noShow.sample < 10` процент не показывается — он врёт на
 * трёх неявках. Вместо него честные абсолютные числа («3 из 8»).
 */
export function OverviewTiles({
  overview,
}: {
  overview: BarberStatisticsOverview
}) {
  const { t } = useI18n()
  const previous = overview.previous

  /** Дельта к прошлому периоду; `null` — сравнивать не с чем или база нулевая. */
  function delta(
    current: number | null,
    past: number | null,
    kind: 'percent' | 'points' = 'percent'
  ): string | null {
    if (previous === null) {
      return null
    }

    const value = formatDelta(current, past, kind)

    return value === '—' ? null : value
  }

  const noShow = overview.noShow
  const hasSample = noShow.sample > 0
  const isSmallSample = hasSample && noShow.sample < 10

  const noShowValue = !hasSample
    ? '—'
    : isSmallSample
      ? t('{count} из {sample}', {
          count: formatNumber(noShow.count),
          sample: formatNumber(noShow.sample),
        })
      : `${formatNumber(noShow.count)} · ${formatPercent(noShow.rate)}`

  const noShowHint = !hasSample
    ? t('визитов не было')
    : isSmallSample
      ? undefined
      : t('из {value}', { value: formatNumber(noShow.sample) })

  const metrics: StatisticsMetric[] = [
    {
      key: 'visits',
      label: t('Визиты'),
      value: formatCount(overview.visits, ['визит', 'визита', 'визитов']),
      delta: delta(overview.visits, previous?.visits ?? null),
    },
    {
      key: 'turnover',
      label: t('Оборот'),
      value: formatPrice(overview.turnover),
      hint: t('по завершённым визитам'),
      delta: delta(overview.turnover, previous?.turnover ?? null),
    },
    {
      key: 'averageCheck',
      label: t('Средний чек'),
      value:
        overview.averageCheck === null
          ? '—'
          : formatPrice(overview.averageCheck),
      delta: delta(overview.averageCheck, previous?.averageCheck ?? null),
    },
    {
      key: 'noShow',
      label: t('Неявки'),
      value: noShowValue,
      hint: noShowHint,
      // Доля неявок сравнивается в процентных пунктах: процент от процента путал бы.
      delta:
        previous !== null && hasSample && !isSmallSample
          ? delta(noShow.rate, previous.noShow.rate, 'points')
          : null,
    },
  ]

  return (
    // MetricStrip рассчитан на шесть плиток админского обзора. У мастера плиток
    // четыре, поэтому на широком экране выравниваем сетку по их числу: иначе две
    // пустые ячейки показывали бы цвет разделителей.
    <div className="lg:[&>dl]:grid-cols-4">
      <MetricStrip metrics={metrics} />
    </div>
  )
}
