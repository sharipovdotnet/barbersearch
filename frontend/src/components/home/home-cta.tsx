import { Scissors } from 'lucide-react'

import { buttonVariants } from '@/components/ui/button'
import { useI18n } from '@/i18n'
import { isPlainClick, navigate } from '@/lib/router'
import { cn } from '@/lib/utils'

/** Нижний блок витрины: возврат в кабинет к своим записям. */
export function HomeCta() {
  const { t } = useI18n()

  return (
    <section className="mx-auto max-w-5xl px-4 pb-16 sm:pb-20">
      <div className="relative overflow-hidden rounded-3xl bg-brand px-6 py-12 text-brand-foreground sm:px-10 sm:py-16">
        <div
          aria-hidden
          className="pointer-events-none absolute inset-0 overflow-hidden"
        >
          <span className="absolute -top-24 -right-20 size-64 rounded-full border border-brand-foreground/10 sm:size-96" />
          <span className="absolute top-8 -right-8 size-40 rounded-full border border-brand-foreground/15 sm:size-56" />
          <span className="absolute -bottom-24 -left-16 size-52 rounded-full border border-brand-foreground/10 sm:size-72" />
          <span className="absolute right-16 bottom-10 size-2.5 rounded-full bg-brand-accent" />
          <span className="absolute right-24 bottom-16 size-1.5 rounded-full bg-brand-foreground/30" />
        </div>

        <div className="relative flex flex-col gap-8 sm:flex-row sm:items-end sm:justify-between sm:gap-10">
          <div className="max-w-xl">
            <div className="flex size-12 items-center justify-center rounded-full border border-brand-foreground/20 bg-brand-foreground/10 text-brand-foreground backdrop-blur-sm">
              <Scissors className="size-5" aria-hidden />
            </div>
            <h2 className="mt-6 font-heading text-2xl font-semibold tracking-tight text-balance sm:text-3xl">
              {t('Уже записывались?')}
            </h2>
            <p className="mt-3 max-w-md text-sm leading-relaxed text-brand-foreground/90 sm:text-base">
              {t(
                'Все визиты, их статус и отмена собраны в кабинете — там же можно оставить отзыв после стрижки.'
              )}
            </p>
          </div>
          <a
            href="/account"
            className={cn(
              buttonVariants({ variant: 'default' }),
              'h-11 w-full shrink-0 justify-center bg-brand-foreground px-6 text-brand hover:bg-brand-foreground/90 focus-visible:border-brand-foreground focus-visible:ring-brand-foreground focus-visible:ring-offset-2 focus-visible:ring-offset-brand sm:w-auto'
            )}
            onClick={(event) => {
              if (!isPlainClick(event)) {
                return
              }

              event.preventDefault()
              navigate('/account')
            }}
          >
            {t('Перейти в мои записи')}
          </a>
        </div>
      </div>
    </section>
  )
}
