import { useI18n } from '@/i18n'
import type { BarberStatisticsClients } from '@/lib/barber-statistics'
import { formatNumber, formatPercent } from '@/lib/format'

/**
 * Клиенты периода: с визитом, новые, повторные и гости без аккаунта.
 *
 * Доля повторных — `returning / withVisit`; `null` значит «знаменатель нулевой»,
 * поэтому подпись честно показывает «—», а не ноль. Подсказка объясняет, почему
 * гость считается клиентом: у него нет аккаунта, но есть номер телефона.
 */
export function ClientsBlock({
  clients,
}: {
  clients: BarberStatisticsClients
}) {
  const { t } = useI18n()

  return (
    <div className="space-y-3">
      <dl className="divide-y divide-border rounded-xl border">
        <ClientsRow
          label={t('С визитом')}
          value={formatNumber(clients.withVisit)}
        />
        <ClientsRow label={t('Новые')} value={formatNumber(clients.new)} />
        <ClientsRow
          label={t('Повторные')}
          value={formatNumber(clients.returning)}
          hint={`${t('Доля повторных')}: ${formatPercent(clients.returnRate)}`}
        />
        <ClientsRow
          label={t('Без аккаунта')}
          value={formatNumber(clients.guestVisits)}
        />
      </dl>
      <p className="text-xs text-muted-foreground">
        {t('Клиенты без аккаунта считаются по номеру телефона.')}
      </p>
    </div>
  )
}

/** Строка определения: подпись слева, значение и необязательная подсказка справа. */
function ClientsRow({
  label,
  value,
  hint,
}: {
  label: string
  value: string
  hint?: string
}) {
  return (
    <div className="flex flex-wrap items-baseline justify-between gap-x-4 gap-y-1 px-4 py-3">
      <dt className="text-sm text-muted-foreground">{label}</dt>
      <dd className="min-w-0 text-right text-sm font-medium tabular-nums">
        {value}
        {hint && (
          <span className="mt-0.5 block text-xs font-normal text-muted-foreground">
            {hint}
          </span>
        )}
      </dd>
    </div>
  )
}
