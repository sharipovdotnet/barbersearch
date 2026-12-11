import { Skeleton } from '@/components/ui/skeleton'
import { useI18n } from '@/i18n'

/**
 * Скелетон статистики мастера: плитки, график и две колонки блоков.
 *
 * Повторяет силуэт готового экрана, чтобы смена периода не прыгала по высоте.
 * `aria-busy` на контейнере и `role="status"` с текстом «Загрузка статистики»
 * сообщают о загрузке, а сами заглушки скрыты от диктора: перечислять пустые
 * прямоугольники незачем.
 */
export function StatisticsSkeleton() {
  const { t } = useI18n()

  return (
    <div className="space-y-6" aria-busy="true">
      <p role="status" className="sr-only">
        {t('Загрузка статистики')}
      </p>

      <div className="grid gap-4 sm:grid-cols-2 lg:grid-cols-4" aria-hidden>
        {[0, 1, 2, 3].map((index) => (
          <Skeleton key={index} className="h-24 rounded-xl" />
        ))}
      </div>

      <Skeleton className="h-64 rounded-xl" aria-hidden />

      <div className="grid gap-6 lg:grid-cols-2" aria-hidden>
        <Skeleton className="h-56 rounded-xl" />
        <Skeleton className="h-56 rounded-xl" />
      </div>
    </div>
  )
}
