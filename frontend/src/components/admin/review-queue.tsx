import type { RefObject } from 'react'
import { Star } from 'lucide-react'

import { ListPager } from '@/components/list-pager'
import { useI18n } from '@/i18n'
import type { AdminReview } from '@/lib/admin-reviews'
import { reviewsPath, type AdminTab } from '@/lib/admin-path'
import { formatShortDay, formatShortName, formatWaitingSince } from '@/lib/format'
import { formatPageRange } from '@/lib/paging'
import { isPlainClick } from '@/lib/router'
import { cn } from '@/lib/utils'

const WARNING_AFTER_MS = 48 * 60 * 60 * 1000

/**
 * Строка очереди: оценка, имя клиента и сколько отзыв ждёт решения.
 *
 * Строка — настоящая ссылка на адрес отзыва: средний клик и «открыть в новой
 * вкладке» работают, а обычный клик перехватывается для перехода без перезагрузки.
 */
export function ReviewQueue({
  items,
  selectedId,
  tab,
  now,
  offset,
  pageIndex,
  hasPrev,
  hasNext,
  isLoadingPage,
  pageError,
  focusTargetRef,
  onSelect,
  onPrev,
  onNext,
}: {
  items: AdminReview[]
  selectedId: string | null
  tab: AdminTab
  now: number
  /** Сколько строк в предыдущих страницах — для подписи диапазона. */
  offset: number
  pageIndex: number
  hasPrev: boolean
  hasNext: boolean
  isLoadingPage: boolean
  pageError: string | null
  /** Заголовок списка: туда возвращается фокус после смены страницы. */
  focusTargetRef: RefObject<HTMLElement | null>
  onSelect: (reviewId: string) => void
  onPrev: () => void
  onNext: () => void
}) {
  const { t } = useI18n()

  return (
    <section
      id="reviews-list"
      aria-label={t('Очередь отзывов')}
      className="space-y-2"
    >
      <div className="flex items-center justify-between gap-2 px-1 text-xs text-muted-foreground">
        <span>
          {items.length > 0
            ? t('Показано {count}', { count: items.length })
            : t('Список пуст')}
        </span>
        <span>{tab === 'pending' ? t('Сначала старые') : t('Сначала новые')}</span>
      </div>

      <ul className="overflow-hidden rounded-xl bg-card ring-1 ring-foreground/10">
        {items.map((review) => {
          const isSelected = review.id === selectedId
          const isOverdue =
            tab === 'pending' &&
            now - Date.parse(review.createdAt) > WARNING_AFTER_MS
          const secondaryText =
            tab === 'pending'
              ? formatWaitingSince(review.createdAt, now)
              : t('опубликован {date}', {
                  date: formatShortDay(review.createdAt),
                })

          // Имя строки собирается из тех же спанов, что видит пользователь:
          // полное ФИО здесь недопустимо, на экране стоит сокращённое (2.5.3).
          const rowId = `review-${review.id}`

          return (
            <li key={review.id}>
              <a
                href={reviewsPath(tab, review.id)}
                aria-current={isSelected ? 'true' : undefined}
                aria-labelledby={`${rowId}-rating ${rowId}-name ${rowId}-meta`}
                onClick={(event) => {
                  if (!isPlainClick(event)) {
                    return
                  }

                  event.preventDefault()
                  // Safari и тач не фокусируют ссылку кликом: ставим фокус
                  // сами, чтобы экран запомнил строку-триггер для возврата.
                  event.currentTarget.focus({ preventScroll: true })
                  onSelect(review.id)
                }}
                className={cn(
                  'flex min-h-16 w-full items-center gap-3 border-l-2 px-3 py-2.5 text-left transition-colors outline-none focus-visible:ring-3 focus-visible:ring-ring/50',
                  isSelected
                    ? 'border-foreground bg-muted/50'
                    : 'border-transparent hover:bg-muted/30'
                )}
              >
                <span
                  id={`${rowId}-rating`}
                  className="flex w-10 shrink-0 items-baseline gap-0.5 text-sm font-medium tabular-nums"
                >
                  {review.rating}
                  <Star className="size-3 fill-current text-muted-foreground" aria-hidden />
                </span>{' '}
                <span className="min-w-0 flex-1">
                  <span
                    id={`${rowId}-name`}
                    className="block truncate text-sm font-medium"
                  >
                    {formatShortName(review.customer.fullName)}
                  </span>{' '}
                  <span
                    id={`${rowId}-meta`}
                    className={cn(
                      'flex items-center gap-1.5 text-xs',
                      isOverdue ? 'text-foreground' : 'text-muted-foreground'
                    )}
                  >
                    {isOverdue && (
                      <span
                        className="size-1.5 shrink-0 rounded-full bg-warning"
                        aria-hidden
                      />
                    )}
                    {secondaryText}
                  </span>
                </span>
              </a>
            </li>
          )
        })}
      </ul>

      <ListPager
        label={t('Страницы отзывов')}
        rangeLabel={
          items.length === 0 ? '' : formatPageRange(offset, items.length)
        }
        hasPrev={hasPrev}
        hasNext={hasNext}
        isLoading={isLoadingPage}
        error={pageError}
        onPrev={onPrev}
        onNext={onNext}
        pageIndex={pageIndex}
        focusTargetRef={focusTargetRef}
      />
    </section>
  )
}
