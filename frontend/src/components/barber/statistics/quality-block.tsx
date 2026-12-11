import { useI18n } from '@/i18n'
import { barberPath } from '@/lib/barber-path'
import type { BarberStatisticsQuality } from '@/lib/barber-statistics'
import { formatRating, formatReviewsCount } from '@/lib/format'
import { isPlainClick, navigate } from '@/lib/router'

/**
 * Репутация мастера: текущий рейтинг, отзывы и модерация.
 *
 * Рейтинг и число отзывов — снимок публичной карточки, а не пересчёт за период;
 * «новые за период» и «на модерации» отвечают на разные вопросы, поэтому стоят
 * отдельными строками. Без отзывов показывается «Пока нет отзывов», а не «0,0»:
 * отсутствие оценки — не нулевая оценка.
 */
export function QualityBlock({
  quality,
  barberProfileId,
}: {
  quality: BarberStatisticsQuality
  barberProfileId: string
}) {
  const { t } = useI18n()
  const hasRating = quality.rating !== null
  const href = barberPath(barberProfileId)

  return (
    <div className="space-y-3">
      {hasRating ? (
        <p className="flex flex-wrap items-baseline gap-x-2 gap-y-1 text-sm">
          <span className="text-muted-foreground">{t('Рейтинг')}</span>
          <span className="font-heading text-xl font-semibold tabular-nums">
            {formatRating(quality.rating)}
          </span>
          <span className="text-muted-foreground">
            · {formatReviewsCount(quality.reviewsCount)}
          </span>
        </p>
      ) : (
        <p className="text-sm text-muted-foreground">{t('Пока нет отзывов')}</p>
      )}

      <dl className="divide-y divide-border rounded-xl border">
        <QualityRow
          label={t('Новые за период')}
          value={formatReviewsCount(quality.newReviews)}
        />
        <QualityRow
          label={t('На модерации')}
          value={formatReviewsCount(quality.pendingReviews)}
        />
      </dl>

      <a
        href={href}
        className="inline-flex min-h-11 items-center text-sm font-medium underline underline-offset-4 transition-colors outline-none hover:no-underline focus-visible:ring-3 focus-visible:ring-ring/50 sm:min-h-8"
        onClick={(event) => {
          if (isPlainClick(event)) {
            event.preventDefault()
            navigate(href)
          }
        }}
      >
        {t('Открыть карточку')}
      </a>
    </div>
  )
}

/** Строка определения в блоке репутации. */
function QualityRow({ label, value }: { label: string; value: string }) {
  return (
    <div className="flex flex-wrap items-baseline justify-between gap-x-4 gap-y-1 px-4 py-3">
      <dt className="text-sm text-muted-foreground">{label}</dt>
      <dd className="text-sm font-medium tabular-nums">{value}</dd>
    </div>
  )
}
