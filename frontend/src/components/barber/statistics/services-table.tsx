import { useI18n } from '@/i18n'
import type { BarberStatisticsServices } from '@/lib/barber-statistics'
import { formatNumber, formatPrice } from '@/lib/format'

/**
 * Услуги периода: топ-5 по визитам и итоговая строка «Остальные».
 *
 * `other === null` значит, что строки покрывают все услуги, — тогда итоговой
 * строки нет. Пустой список — не «ноль визитов», а отсутствие завершённых
 * визитов по услугам: об этом говорит отдельное сообщение, а не пустая таблица.
 */
export function ServicesTable({
  services,
}: {
  services: BarberStatisticsServices
}) {
  const { t } = useI18n()
  const other = services.other

  if (services.rows.length === 0) {
    return (
      <p className="rounded-xl border border-dashed px-4 py-6 text-sm text-muted-foreground">
        {t('За этот период нет завершённых визитов по услугам.')}
      </p>
    )
  }

  return (
    <div className="overflow-x-auto rounded-xl border">
      <table className="w-full text-sm">
        <caption className="sr-only">
          {t('Услуги за период: визиты и оборот')}
        </caption>
        <thead className="border-b text-left text-muted-foreground">
          <tr>
            <th scope="col" className="px-3 py-2 font-medium">
              {t('Услуга')}
            </th>
            <th scope="col" className="px-3 py-2 text-right font-medium">
              {t('Визиты')}
            </th>
            <th scope="col" className="px-3 py-2 text-right font-medium">
              {t('Оборот')}
            </th>
          </tr>
        </thead>
        <tbody>
          {services.rows.map((row) => (
            <tr key={row.barberServiceId} className="border-b last:border-b-0">
              <th
                scope="row"
                className="px-3 py-2 text-left font-normal break-words"
              >
                {row.name}
              </th>
              <td className="px-3 py-2 text-right tabular-nums">
                {formatNumber(row.visits)}
              </td>
              <td className="px-3 py-2 text-right tabular-nums">
                {formatPrice(row.turnover)}
              </td>
            </tr>
          ))}
          {other !== null && (
            <tr className="text-muted-foreground">
              <th scope="row" className="px-3 py-2 text-left font-normal">
                {t('Остальные')}
              </th>
              <td className="px-3 py-2 text-right tabular-nums">
                {formatNumber(other.visits)}
              </td>
              <td className="px-3 py-2 text-right tabular-nums">
                {formatPrice(other.turnover)}
              </td>
            </tr>
          )}
        </tbody>
      </table>
    </div>
  )
}
