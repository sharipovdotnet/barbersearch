import { Loader2, Search, TriangleAlert } from 'lucide-react'

import { BarberCard } from '@/components/home/barber-card'
import { Button } from '@/components/ui/button'
import { Separator } from '@/components/ui/separator'
import { Skeleton } from '@/components/ui/skeleton'
import type { BarberSearchStatus } from '@/hooks/use-barber-search'
import { tp, useI18n } from '@/i18n'
import type { BarberSearchFilters, BarberSearchItem } from '@/lib/barber-search'

type BarberResultsProps = {
  items: BarberSearchItem[]
  status: BarberSearchStatus
  error: string | null
  loadMoreError: string | null
  hasMore: boolean
  isLoadingMore: boolean
  /** Последние отправленные фильтры: по ним выбирается подсказка пустой выдачи. */
  filters: BarberSearchFilters
  onRetry: () => void
  onLoadMore: () => void
}

const SKELETON_KEYS = Array.from(
  { length: 6 },
  (_, index) => `skeleton-${index}`
)

/** «Показан 1 барбер», «Показаны 2 барбера», «Показаны 5 барберов». */
function shownLabel(count: number): string {
  return tp('shownBarbers', count)
}

/**
 * Секция результатов: заголовок, счётчик, сетка и состояния загрузки.
 *
 * Живой регион объявляет загрузку и число карточек; ошибка первой страницы —
 * `role="alert"`. Ошибка дозагрузки показывается у кнопки и не стирает список.
 */
export function BarberResults({
  items,
  status,
  error,
  loadMoreError,
  hasMore,
  isLoadingMore,
  filters,
  onRetry,
  onLoadMore,
}: BarberResultsProps) {
  const { t } = useI18n()
  const isEmpty = status === 'ready' && items.length === 0
  const liveMessage =
    status === 'loading'
      ? t('Загружаем мастеров…')
      : status === 'error'
        ? ''
        : items.length === 0
          ? t('Мастера не найдены.')
          : shownLabel(items.length)

  return (
    <section
      id="barbers"
      aria-labelledby="barbers-heading"
      className="mx-auto max-w-5xl scroll-mt-14 px-4 py-14"
    >
      <h2
        id="barbers-heading"
        className="font-heading text-2xl font-semibold tracking-tight sm:text-3xl"
      >
        {t('Мастера рядом')}
      </h2>
      <p className="mt-1 text-sm text-muted-foreground">
        {t('Подтверждённые мастера с рейтингом, стажем, языками и салоном.')}
      </p>

      <Separator className="my-6 bg-brand/10" />

      <p aria-live="polite" className="sr-only">
        {liveMessage}
      </p>

      {status === 'loading' && <BarberResultsSkeleton />}

      {status === 'error' && (
        <BarberResultsError
          message={error ?? t('Не удалось загрузить мастеров.')}
          onRetry={onRetry}
        />
      )}

      {isEmpty && <BarberResultsEmpty filters={filters} />}

      {status === 'ready' && items.length > 0 && (
        <>
          <p className="mb-4 text-sm text-muted-foreground">
            {shownLabel(items.length)}
          </p>

          <ul className="grid gap-5 sm:grid-cols-2 lg:grid-cols-3">
            {items.map((barber) => (
              <li key={barber.id}>
                <BarberCard barber={barber} filters={filters} />
              </li>
            ))}
          </ul>

          {hasMore && (
            <div className="mt-8 flex flex-col items-center gap-3">
              {loadMoreError !== null && (
                <p role="alert" className="text-center text-sm text-destructive">
                  {loadMoreError}
                </p>
              )}
              <Button
                variant="outline"
                className="h-11 hover:border-brand/40 hover:text-brand-ink sm:h-10"
                aria-busy={isLoadingMore}
                onClick={onLoadMore}
              >
                {isLoadingMore && (
                  <Loader2
                    data-icon="inline-start"
                    aria-hidden
                    className="animate-spin"
                  />
                )}
                {isLoadingMore ? t('Загружаем…') : t('Показать ещё')}
              </Button>
            </div>
          )}
        </>
      )}
    </section>
  )
}

function BarberResultsSkeleton() {
  return (
    <div aria-busy="true">
      <ul
        aria-hidden="true"
        className="grid gap-5 sm:grid-cols-2 lg:grid-cols-3"
      >
        {SKELETON_KEYS.map((key) => (
          <li key={key} className="rounded-2xl p-4 ring-1 ring-foreground/10">
            <div className="flex items-start gap-3">
              <Skeleton className="size-10 shrink-0 rounded-full" />
              <div className="flex-1 space-y-2">
                <Skeleton className="h-4 w-3/4" />
                <Skeleton className="h-3 w-1/2" />
              </div>
            </div>
            <Skeleton className="mt-4 h-4 w-2/3" />
            <Skeleton className="mt-2 h-3 w-1/3" />
          </li>
        ))}
      </ul>
    </div>
  )
}

function BarberResultsError({
  message,
  onRetry,
}: {
  message: string
  onRetry: () => void
}) {
  const { t } = useI18n()

  return (
    <div className="flex flex-col items-center gap-3 rounded-2xl border border-dashed px-6 py-10 text-center">
      <div className="flex size-10 items-center justify-center rounded-full bg-destructive/10">
        <TriangleAlert className="size-4 text-destructive" aria-hidden />
      </div>
      <div className="space-y-1">
        <p className="font-medium">{t('Не удалось загрузить мастеров.')}</p>
        <p
          role="alert"
          className="mx-auto max-w-sm text-sm text-muted-foreground"
        >
          {message}
        </p>
      </div>
      <Button variant="outline" className="h-11 sm:h-10" onClick={onRetry}>
        {t('Повторить')}
      </Button>
    </div>
  )
}

function BarberResultsEmpty({ filters }: { filters: BarberSearchFilters }) {
  const { t } = useI18n()
  const city = filters.city.trim()
  const hasNewFilters =
    filters.time !== '' ||
    filters.specializationId !== '' ||
    filters.hairServiceId !== '' ||
    filters.additionalService.trim() !== '' ||
    filters.salonType !== ''

  let title = t('Мастеров пока нет')
  let text = t('Пока никто не подтверждён. Загляните позже.')

  // Город и дата понятнее пользователю, поэтому подсказка про них приоритетнее.
  if (city !== '') {
    title = t('В этом городе никого не нашли')
    text = t('Проверьте написание — город учитывается точно, например «Москва».')
  } else if (filters.date !== '') {
    title = t('На выбранную дату никого не нашли')
    text =
      filters.time !== ''
        ? t(
            'Фильтр оставляет мастеров, свободных в это время. Попробуйте другое время или дату.'
          )
        : t(
            'Фильтр оставляет мастеров с рабочим днём в этот день недели. Попробуйте другую дату.'
          )
  } else if (hasNewFilters) {
    title = t('С такими фильтрами никого не нашли')
    text = t(
      'Попробуйте другое время, специализацию, услугу, дополнительную услугу или тип заведения.'
    )
  }

  return (
    <div className="flex flex-col items-center gap-3 rounded-2xl border border-dashed border-brand/25 bg-brand-soft/40 px-6 py-10 text-center">
      <div className="flex size-10 items-center justify-center rounded-full bg-brand-soft text-brand-ink">
        <Search className="size-4" aria-hidden />
      </div>
      <div className="space-y-1">
        <p className="font-medium">{title}</p>
        <p className="mx-auto max-w-sm text-sm text-foreground/70">
          {text}
        </p>
      </div>
    </div>
  )
}
