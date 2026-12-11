import { Inbox } from 'lucide-react'

import { useI18n } from '@/i18n'

/**
 * Пустое состояние статистики: данных за период нет или ещё нет завершённых визитов.
 *
 * Два разных случая не смешиваются: пустой период предлагает расширить даты, а
 * first-run объясняет, когда статистика появится. Тон нейтральный, без похвалы и
 * давления; иконка декоративная, текст читается сам по себе.
 */
export function StatisticsEmpty({
  variant,
}: {
  variant: 'no-data' | 'no-visits'
}) {
  const { t } = useI18n()

  const message =
    variant === 'no-data'
      ? t('За этот период данных нет. Попробуйте расширить период.')
      : t(
          'Завершённых визитов пока нет. Статистика появится после первого визита.'
        )

  return (
    <div className="flex flex-col items-center gap-3 rounded-xl border border-dashed px-6 py-10 text-center">
      <div className="flex size-10 items-center justify-center rounded-full bg-muted">
        <Inbox className="size-4 text-muted-foreground" aria-hidden />
      </div>
      <p className="max-w-md text-sm font-medium break-words">{message}</p>
    </div>
  )
}
