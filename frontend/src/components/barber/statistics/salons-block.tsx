import { useI18n } from '@/i18n'
import type { BarberStatisticsSalonRow } from '@/lib/barber-statistics'
import { formatNumber, formatPrice } from '@/lib/format'

/**
 * Салоны периода: визиты и оборот по каждому салону мастера.
 *
 * Блок нужен только мастеру, который работает больше чем в одном салоне: при
 * одной строке он не занимает места. Нулевые строки допустимы — салон привязан
 * к мастеру, но визитов в периоде не было, и это честный ноль, а не пропуск.
 */
export function SalonsBlock({ salons }: { salons: BarberStatisticsSalonRow[] }) {
  const { t } = useI18n()

  if (salons.length <= 1) {
    return null
  }

  return (
    <div className="overflow-x-auto rounded-xl border">
      <table className="w-full text-sm">
        <caption className="sr-only">
          {t('Салоны за период: визиты и оборот')}
        </caption>
        <thead className="border-b text-left text-muted-foreground">
          <tr>
            <th scope="col" className="px-3 py-2 font-medium">
              {t('Салон')}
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
          {salons.map((salon) => (
            <tr key={salon.salonId} className="border-b last:border-b-0">
              <th
                scope="row"
                className="px-3 py-2 text-left font-normal break-words"
              >
                {salon.name}
              </th>
              <td className="px-3 py-2 text-right tabular-nums">
                {formatNumber(salon.visits)}
              </td>
              <td className="px-3 py-2 text-right tabular-nums">
                {formatPrice(salon.turnover)}
              </td>
            </tr>
          ))}
        </tbody>
      </table>
    </div>
  )
}
