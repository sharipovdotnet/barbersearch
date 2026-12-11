import { TriangleAlert } from 'lucide-react'
import { useEffect, useMemo, useState } from 'react'

import { SignInGate } from '@/components/account/account-gates'
import { AttentionBanner } from '@/components/barber/statistics/attention-banner'
import { ClientsBlock } from '@/components/barber/statistics/clients-block'
import { HowWeCount } from '@/components/barber/statistics/how-we-count'
import { OverviewTiles } from '@/components/barber/statistics/overview-tiles'
import { PeriodPanel } from '@/components/barber/statistics/period-panel'
import { QualityBlock } from '@/components/barber/statistics/quality-block'
import { SalonsBlock } from '@/components/barber/statistics/salons-block'
import { ServicesTable } from '@/components/barber/statistics/services-table'
import { StatisticsEmpty } from '@/components/barber/statistics/statistics-empty'
import { StatisticsSkeleton } from '@/components/barber/statistics/statistics-skeleton'
import { VisitsChart } from '@/components/barber/statistics/visits-chart'
import { WeekdayBars } from '@/components/barber/statistics/weekday-bars'
import { StatSection } from '@/components/statistics/stat-section'
import { Button } from '@/components/ui/button'
import { useBarberStatistics } from '@/hooks/use-barber-statistics'
import { useI18n } from '@/i18n'
import {
  barberStatisticsPath,
  isEmptyBarberStatistics,
  parseBarberStatisticsPeriod,
  resolveBarberStatisticsPeriod,
  type BarberStatisticsPeriod,
} from '@/lib/barber-statistics'
import { navigate, useLocation } from '@/lib/router'

/**
 * `/barber/statistics` — статистика мастера за период.
 *
 * Числа считает сервер (`GET api/v1/barber/statistics`); экран не пересчитывает
 * статистику из списка броней и не выдумывает пропуски. Период живёт в URL
 * (`?from=&to=&compare=1|0`), поэтому перезагрузка и кнопка «назад» возвращают те же
 * даты: `period` выводится из адреса, а смена периода пишется в историю. Неверная
 * или слишком длинная ссылка один раз заменяется канонической без ошибки — сервер
 * всё равно валидирует период.
 *
 * Один запрос на период, без автообновления: числа не должны меняться под руками.
 * «Обновить» — тихое обновление: секции остаются, ошибка показывается строкой
 * в панели периода. `401` — гейт входа, а не ошибка экрана.
 */
export function BarberStatisticsScreen({
  barberProfileId,
}: {
  barberProfileId: string
}) {
  const location = useLocation()
  const { t } = useI18n()

  // Адрес — источник истины: «назад» меняет только query, но экран обязан
  // перечитать период и запросить данные именно за него.
  const period = useMemo(
    () => parseBarberStatisticsPeriod(searchOf(location)),
    [location]
  )

  const [initial] = useState(() => parseBarberStatisticsPeriod(window.location.search))

  // Неполная или неверная ссылка заменяется канонической на месте: `replace`
  // не плодит лишнюю запись в истории, а все дальнейшие смены периода идут push.
  useEffect(() => {
    const canonical = barberStatisticsPath(initial)
    const current = `${window.location.pathname}${window.location.search}`

    if (current !== canonical) {
      navigate(canonical, { replace: true })
    }
  }, [initial])

  // Клик по уже активному пункту «Статистика» приходит без query: возвращаем
  // канонический адрес, чтобы `compare` не терялся. Переходы внутри экрана уже
  // пишут полный `barberStatisticsPath`, поэтому их не трогаем.
  useEffect(() => {
    const params = new URLSearchParams(window.location.search)

    if (params.has('from') || params.has('to')) {
      return
    }

    const canonical = barberStatisticsPath(period)

    if (`${window.location.pathname}${window.location.search}` !== canonical) {
      navigate(canonical, { replace: true })
    }
  }, [location, period])

  const controller = useBarberStatistics(period)

  // Тихая загрузка не заменяет секции, поэтому об успехе сообщает только скрытая
  // строка статуса. Метка ставится в обработчике «Обновить»: «только что
  // обновилось» — это изменение `updatedAt` после явного запроса, а не эффект,
  // который перерисовывал бы экран лишний раз.
  const [refreshMarker, setRefreshMarker] = useState<{
    periodKey: string
    updatedAt: number | null
  } | null>(null)
  const periodKey = periodKeyOf(period)
  const refreshCompleted =
    refreshMarker !== null
    && refreshMarker.periodKey === periodKey
    && !controller.isRefreshing
    && controller.status === 'ready'
    && controller.refreshError === null
    && controller.updatedAt !== refreshMarker.updatedAt

  function handleRefresh() {
    setRefreshMarker({ periodKey, updatedAt: controller.updatedAt })
    controller.refresh()
  }

  function handlePeriodChange(next: BarberStatisticsPeriod) {
    // Панель периода уже нормализует даты, но экран повторяет проверку: в URL
    // не должно попасть то, что `resolveBarberStatisticsPeriod` считает неверным.
    const resolved = resolveBarberStatisticsPeriod(
      next.from,
      next.to,
      next.compare
    )

    navigate(barberStatisticsPath(resolved))
  }

  if (controller.requiresSignIn) {
    return (
      <div className="mx-auto w-full max-w-md py-6">
        <SignInGate
          title={t('Войдите, чтобы увидеть статистику')}
          description={t(
            'Войдите, чтобы видеть визиты, оборот, клиентов и услуги.'
          )}
          redirectTo={barberStatisticsPath(period)}
          onSignedIn={controller.reload}
        />
      </div>
    )
  }

  const data = controller.statistics
  const isFirstLoad = controller.status === 'loading'
  const isReady = controller.status === 'ready' && data !== null
  const isEmpty = data !== null && isEmptyBarberStatistics(data)
  // Записи есть, а завершённых визитов нет: плитки остаются с честными нулями,
  // но подсказка объясняет, почему оборот и средний чек — «—».
  const hasNoVisits = data !== null && data.overview.visits === 0

  return (
    <div className="space-y-5">
      {data !== null && <AttentionBanner attention={data.attention} />}

      <PeriodPanel
        period={period}
        onChange={handlePeriodChange}
        updatedAt={controller.updatedAt}
        isRefreshing={controller.isRefreshing}
        refreshError={controller.refreshError}
        onRefresh={handleRefresh}
      />

      {refreshCompleted && (
        <p role="status" className="sr-only">
          {t('Статистика обновлена')}
        </p>
      )}

      <div
        className="space-y-6"
        aria-busy={isFirstLoad || controller.isRefreshing}
      >
        {isFirstLoad && <StatisticsSkeleton />}

        {controller.status === 'error' && controller.error !== null && (
          <StatisticsErrorState
            message={controller.error}
            onRetry={controller.reload}
          />
        )}

        {isReady && data !== null && (
          <>
            {isEmpty ? (
              <StatisticsEmpty variant="no-data" />
            ) : (
              <>
                <OverviewTiles overview={data.overview} />

                {hasNoVisits && (
                  <StatisticsEmpty variant="no-visits" />
                )}

                <StatSection
                  id="statistics-bookings"
                  title={t('Записи и визиты')}
                >
                  <VisitsChart series={data.series} />
                </StatSection>

                <div className="grid gap-6 lg:grid-cols-2">
                  <StatSection id="statistics-clients" title={t('Клиенты')}>
                    <ClientsBlock clients={data.clients} />
                  </StatSection>

                  <StatSection id="statistics-services" title={t('Услуги')}>
                    <ServicesTable services={data.services} />
                  </StatSection>

                  <StatSection
                    id="statistics-weekdays"
                    title={t('Когда вы работаете')}
                  >
                    <WeekdayBars weekdays={data.weekdays} />
                  </StatSection>

                  <StatSection id="statistics-reviews" title={t('Отзывы')}>
                    <QualityBlock
                      quality={data.quality}
                      barberProfileId={barberProfileId}
                    />
                  </StatSection>

                  {data.salons.length > 1 && (
                    <StatSection
                      id="statistics-salons"
                      title={t('Салоны')}
                      className="lg:col-span-2"
                    >
                      <SalonsBlock salons={data.salons} />
                    </StatSection>
                  )}
                </div>
              </>
            )}

            <HowWeCount period={data.period} />
          </>
        )}
      </div>
    </div>
  )
}

/** Query-строка из `pathname + search`; пусто, если поиска в адресе нет. */
function searchOf(location: string): string {
  const index = location.indexOf('?')

  return index === -1 ? '' : location.slice(index)
}

/** Ключ периода: по нему видно, что метка обновления относится к тем же датам. */
function periodKeyOf(period: BarberStatisticsPeriod): string {
  return `${period.from}|${period.to}|${period.compare ? '1' : '0'}`
}

/** Ошибка первой загрузки: объяснение и «Повторить», данные не подменяются. */
function StatisticsErrorState({
  message,
  onRetry,
}: {
  message: string
  onRetry: () => void
}) {
  const { t } = useI18n()

  return (
    <div className="flex flex-col items-center gap-3 rounded-xl border border-dashed px-6 py-10 text-center">
      <div className="flex size-10 items-center justify-center rounded-full bg-destructive/10">
        <TriangleAlert className="size-4 text-destructive" aria-hidden />
      </div>
      <div className="space-y-1">
        <p className="font-medium">{t('Не удалось загрузить статистику')}</p>
        <p
          role="alert"
          className="mx-auto max-w-sm text-sm text-muted-foreground"
        >
          {message}
        </p>
      </div>
      <Button
        type="button"
        size="sm"
        variant="outline"
        className="h-11 sm:h-8"
        onClick={onRetry}
      >
        {t('Повторить')}
      </Button>
    </div>
  )
}
