import { ArrowRight } from 'lucide-react'

import { buttonVariants } from '@/components/ui/button'
import { useI18n } from '@/i18n'
import { BECOME_A_BARBER_PATH } from '@/lib/barber-request-path'
import { isPlainClick, navigate } from '@/lib/router'
import { cn } from '@/lib/utils'

/**
 * Витрина для практикующих мастеров.
 *
 * Заголовок — вопрос, поэтому клиент, который просто ищет мастера, спокойно
 * пропускает блок. Ведёт на публичную заявку: в кабинете клиента ссылок на роль
 * мастера нет, а витрина остаётся публичной точкой входа для мастеров.
 */
export function HomeMastersCta() {
  const { t } = useI18n()

  return (
    <section
      aria-labelledby="home-masters-heading"
      className="mx-auto max-w-5xl px-4 py-10"
    >
      <div className="flex flex-col gap-4 rounded-xl bg-muted/30 p-5 ring-1 ring-foreground/10 sm:flex-row sm:items-center sm:justify-between sm:gap-8 sm:p-6">
        <div>
          <h2
            id="home-masters-heading"
            className="font-heading text-xl font-semibold tracking-tight sm:text-2xl"
          >
            {t('Вы мастер? Принимайте клиентов')}
          </h2>
          <p className="mt-2 max-w-2xl text-sm text-muted-foreground">
            {t(
              'Публичный профиль, онлайн-записи и расписание — в кабинете мастера. Заявку проверит администратор.'
            )}
          </p>
        </div>
        <a
          href={BECOME_A_BARBER_PATH}
          className={cn(
            buttonVariants({ size: 'lg' }),
            'h-11 w-full shrink-0 sm:h-10 sm:w-auto'
          )}
          onClick={(event) => {
            if (!isPlainClick(event)) {
              return
            }

            event.preventDefault()
            navigate(BECOME_A_BARBER_PATH)
          }}
        >
          {t('Подать заявку')}
          <ArrowRight data-icon="inline-end" aria-hidden />
        </a>
      </div>
    </section>
  )
}
