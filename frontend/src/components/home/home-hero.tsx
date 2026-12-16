import { Badge } from '@/components/ui/badge'
import { SearchForm } from '@/components/home/search-form'
import { useI18n } from '@/i18n'
import type { BarberSearchFilters } from '@/lib/barber-search'

type HomeHeroProps = {
  isSearching: boolean
  onSearch: (filters: BarberSearchFilters) => void
}

/**
 * Первый экран витрины: тёмная «сцена» с заголовком и формой поиска.
 *
 * Фон уходит во всю ширину, а содержимое и декоративная композиция выровнены
 * по общей колонке `max-w-5xl`: круг и полосатая «колонна» не должны
 * прилипать к краю широкого окна. Украшение скрыто до `lg`, чтобы на планшете
 * и телефоне не спорить с текстом.
 */
export function HomeHero({ isSearching, onSearch }: HomeHeroProps) {
  const { t } = useI18n()

  return (
    <section className="relative isolate overflow-hidden bg-stage text-stage-foreground">
      <div className="relative mx-auto h-full max-w-5xl px-4 pt-14 pb-12 sm:pt-20 sm:pb-16 lg:pt-24 lg:pb-20">
        {/* Круг и «колонна» — только фон: убраны из дерева доступности,
            не перехватывают клики и не несут текст на узоре. */}
        <div
          aria-hidden
          className="pointer-events-none absolute inset-y-0 right-0 -z-10 hidden w-80 lg:block"
        >
          <div className="absolute top-8 -right-16 size-96 rounded-full border border-stage-border" />
          <div className="brand-pole absolute top-16 right-6 h-80 w-16 rounded-full border border-stage-border shadow-2xl" />
        </div>

        <Badge
          variant="outline"
          className="mb-5 gap-1.5 border-stage-border bg-stage-foreground/10 text-stage-foreground backdrop-blur-sm"
        >
          <span
            aria-hidden
            className="size-1.5 rounded-full bg-brand-accent"
          />
          {t('Бета')}
        </Badge>
        <h1 className="max-w-2xl font-heading text-4xl font-semibold tracking-tight text-balance text-stage-foreground sm:text-5xl lg:text-6xl">
          {t('Найди мастера и запишись за минуту')}
        </h1>
        <p className="mt-5 max-w-xl text-pretty text-base leading-relaxed text-stage-muted sm:text-lg">
          {t(
            'Город, дата и услуга — подберём подтверждённых мастеров под ваш запрос. Запись онлайн, без звонков и переписок.'
          )}
        </p>

        <SearchForm isSearching={isSearching} onSearch={onSearch} />
      </div>
    </section>
  )
}
