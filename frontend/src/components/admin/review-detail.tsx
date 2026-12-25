import { useState, type ReactNode, type RefObject } from 'react'
import { Loader2, Star } from 'lucide-react'

import { Badge } from '@/components/ui/badge'
import { Button } from '@/components/ui/button'
import {
  Dialog,
  DialogContent,
  DialogDescription,
  DialogFooter,
  DialogHeader,
  DialogTitle,
} from '@/components/ui/dialog'
import { useI18n } from '@/i18n'
import type { AdminReview } from '@/lib/admin-reviews'
import type { AdminTab } from '@/lib/admin-path'
import {
  formatDateTime,
  formatPrice,
  formatRating,
  formatReviewsCount,
} from '@/lib/format'
import { cn } from '@/lib/utils'

const STARS = [1, 2, 3, 4, 5] as const

/**
 * Деталь отзыва: место, где админ читает контекст и принимает решение.
 *
 * Текст клиента выводится как текст: React экранирует его, `dangerouslySetInnerHTML`
 * здесь не нужен и запрещён правилами проекта.
 *
 * Карточка живёт внутри общей модальной оболочки: закрывает её крестик или
 * Escape, поэтому собственной кнопки «Назад» здесь нет.
 */
export function ReviewDetail({
  review,
  tab,
  pendingAction,
  actionError,
  detailRef,
  onPublish,
  onSkip,
  onHide,
}: {
  review: AdminReview
  tab: AdminTab
  pendingAction: 'publish' | 'hide' | null
  actionError: string | null
  /** Контейнер карточки: в него возвращается фокус после действия. */
  detailRef: RefObject<HTMLElement | null>
  onPublish: () => void
  onSkip: () => void
  onHide: () => void
}) {
  const { t } = useI18n()
  const [isConfirmOpen, setIsConfirmOpen] = useState(false)
  const isPending = pendingAction !== null
  const summary =
    review.barber.rating === null
      ? t('У мастера пока нет опубликованных отзывов.')
      : t('Сейчас у мастера {rating}, {reviews}.', {
          rating: formatRating(review.barber.rating),
          reviews: formatReviewsCount(review.barber.reviewsCount),
        })

  return (
    <section
      ref={detailRef}
      id="review-detail"
      aria-labelledby="review-detail-title"
      aria-busy={isPending}
      tabIndex={-1}
      className="min-w-0"
    >
      <h2 id="review-detail-title" className="sr-only">
        {t('Отзыв')}
      </h2>

      <div className="space-y-5 p-4 sm:p-5">
        {/* Справа место под крестик диалога: он лежит поверх содержимого. */}
        <div className="flex justify-end pr-8">
          <span className="text-xs text-muted-foreground">
            {tab === 'pending' ? t('На модерации') : t('Опубликован')}
          </span>
        </div>

        <div className="flex items-baseline gap-3">
          <span className="font-heading text-5xl leading-none font-medium tracking-tight tabular-nums sm:text-6xl">
            {review.rating}
          </span>
          <div className="space-y-1">
            <div className="flex items-center gap-0.5" aria-hidden>
              {STARS.map((value) => (
                <Star
                  key={value}
                  className={cn(
                    'size-3.5',
                    value <= review.rating
                      ? 'fill-current text-foreground'
                      : 'text-muted-foreground/30'
                  )}
                />
              ))}
            </div>
            <p className="text-xs text-muted-foreground tabular-nums">
              {t('{rating} из 5', { rating: review.rating })}
            </p>
          </div>
        </div>

        {review.text ? (
          <p className="max-w-prose text-lg leading-relaxed break-words whitespace-pre-line">
            {review.text}
          </p>
        ) : (
          <p className="text-sm text-muted-foreground">
            {t('Клиент поставил оценку без комментария.')}
          </p>
        )}

        <dl className="grid gap-4 border-t pt-4 sm:grid-cols-2">
          <ContextItem label={t('Мастер')}>
            <span className="flex flex-wrap items-center gap-1.5">
              {review.barber.displayName}
              {!review.barber.isVerified && (
                <Badge variant="outline">{t('Не подтверждён')}</Badge>
              )}
              {!review.barber.isActive && (
                <Badge variant="outline">{t('Скрыт из поиска')}</Badge>
              )}
            </span>
          </ContextItem>

          <ContextItem label={t('Клиент')}>
            <span className="block">{review.customer.fullName}</span>
            <span className="block break-all text-xs text-muted-foreground">
              {review.customer.email}
            </span>
          </ContextItem>

          <ContextItem label={t('Визит')}>
            <span className="block">
              {review.visit.serviceName} · {review.visit.salonName}
            </span>
            <span className="block text-xs text-muted-foreground">
              {formatDateTime(review.visit.startAt, review.visit.timeZoneId)} ·{' '}
              {formatPrice(review.visit.price)}
            </span>
          </ContextItem>

          <ContextItem label={t('Отзыв оставлен')}>
            <span className="block">{formatDateTime(review.createdAt)}</span>
          </ContextItem>
        </dl>

        <div className="rounded-lg border bg-muted/40 p-3 text-sm text-muted-foreground">
          {summary}{' '}
          {tab === 'pending'
            ? t('После публикации рейтинг пересчитается.')
            : t('После скрытия рейтинг пересчитается.')}
        </div>
      </div>

      <div className="sticky bottom-0 z-10 border-t bg-popover/95 p-4 backdrop-blur">
        {actionError && (
          <p role="alert" className="mb-3 text-sm text-destructive">
            {actionError}
          </p>
        )}

        {tab === 'pending' ? (
          <div className="flex flex-col gap-2 sm:flex-row">
            <Button
              className="h-11 flex-1 sm:h-9"
              disabled={isPending}
              onClick={onPublish}
            >
              {pendingAction === 'publish' ? (
                <>
                  <Loader2
                    data-icon="inline-start"
                    aria-hidden
                    className="animate-spin"
                  />
                  {t('Публикуем…')}
                </>
              ) : (
                t('Опубликовать')
              )}
            </Button>
            <Button
              variant="ghost"
              className="h-11 sm:h-9"
              disabled={isPending}
              onClick={onSkip}
            >
              {t('Пропустить')}
            </Button>
          </div>
        ) : (
          <Button
            variant="destructive"
            className="h-11 w-full sm:h-9 sm:w-auto"
            disabled={isPending}
            onClick={() => setIsConfirmOpen(true)}
          >
            {pendingAction === 'hide' ? (
              <>
                <Loader2
                  data-icon="inline-start"
                  aria-hidden
                  className="animate-spin"
                />
                {t('Скрываем…')}
              </>
            ) : (
              t('Скрыть отзыв')
            )}
          </Button>
        )}
      </div>

      <Dialog open={isConfirmOpen} onOpenChange={setIsConfirmOpen}>
        <DialogContent>
          <DialogHeader>
            <DialogTitle>{t('Скрыть отзыв?')}</DialogTitle>
            <DialogDescription>
              {t(
                'Отзыв исчезнет с карточки мастера, рейтинг пересчитается. Вернуть отзыв можно в любой момент — он появится в очереди модерации.'
              )}
            </DialogDescription>
          </DialogHeader>
          <DialogFooter>
            <Button
              variant="outline"
              onClick={() => setIsConfirmOpen(false)}
              disabled={isPending}
            >
              {t('Отмена')}
            </Button>
            <Button
              variant="destructive"
              disabled={isPending}
              onClick={() => {
                setIsConfirmOpen(false)
                onHide()
              }}
            >
              {t('Скрыть отзыв')}
            </Button>
          </DialogFooter>
        </DialogContent>
      </Dialog>
    </section>
  )
}

function ContextItem({
  label,
  children,
}: {
  label: string
  children: ReactNode
}) {
  return (
    <div className="min-w-0">
      <dt className="text-xs font-medium tracking-wide text-muted-foreground uppercase">
        {label}
      </dt>
      <dd className="mt-1 text-sm">{children}</dd>
    </div>
  )
}
