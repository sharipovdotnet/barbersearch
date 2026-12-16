import { useI18n } from '@/i18n'

const steps = [
  {
    title: 'Найдите мастера',
    text: 'По городу и дате: подтверждённые мастера с рейтингом, стажем и салоном.',
  },
  {
    title: 'Выберите время',
    text: 'Свободные слоты строятся по рабочему расписанию мастера в салоне.',
  },
  {
    title: 'Подтвердите запись',
    text: 'Бронь приходит в статусе Pending и подтверждается мастером.',
  },
]

/** Короткое объяснение того, как устроена запись. */
export function HowItWorks() {
  const { t } = useI18n()

  return (
    <section
      id="how"
      aria-labelledby="how-heading"
      className="scroll-mt-14 border-y border-brand/10 bg-brand-soft/60"
    >
      <div className="mx-auto max-w-5xl px-4 py-14 sm:py-20">
        <div className="flex items-center gap-4">
          <h2
            id="how-heading"
            className="font-heading text-2xl font-semibold tracking-tight text-balance sm:text-3xl"
          >
            {t('Как это работает')}
          </h2>
          <span
            aria-hidden
            className="h-px w-10 shrink-0 bg-brand-accent sm:w-16"
          />
        </div>

        <ol
          role="list"
          className="mt-10 grid list-none sm:grid-cols-3 sm:divide-x sm:divide-brand/15"
        >
          {steps.map((step, index) => (
            <li
              key={step.title}
              className="flex gap-4 border-b border-brand/15 py-6 first:pt-0 last:border-b-0 last:pb-0 sm:border-b-0 sm:px-6 sm:py-0 sm:first:pl-0 sm:last:pr-0"
            >
              {/* Номер уже объявляет `<ol>`; визуальный дубль прячем от скринридера. */}
              <span
                aria-hidden
                className="flex size-9 shrink-0 items-center justify-center rounded-full bg-brand text-sm font-semibold text-brand-foreground tabular-nums"
              >
                {index + 1}
              </span>
              <div className="min-w-0">
                <h3 className="font-heading text-base font-semibold tracking-tight">
                  {t(step.title)}
                </h3>
                <p className="mt-2 text-sm leading-relaxed text-foreground/70">
                  {t(step.text)}
                </p>
              </div>
            </li>
          ))}
        </ol>
      </div>
    </section>
  )
}
