import { Badge } from '@/components/ui/badge'
import { SearchForm } from '@/components/home/search-form'
import { useI18n } from '@/i18n'
import type { BarberSearchFilters } from '@/lib/barber-search'

type HomeHeroProps = {
  isSearching: boolean
  onSearch: (filters: BarberSearchFilters) => void
}

/** Первый экран витрины: заголовок и форма поиска по городу, дате и фильтрам. */
export function HomeHero({ isSearching, onSearch }: HomeHeroProps) {
  const { t } = useI18n()

  return (
    <section className="mx-auto max-w-5xl px-4 pt-14 pb-10 sm:pt-20">
      <Badge variant="secondary" className="mb-4 gap-1.5">
        <span
          aria-hidden
          className="size-1.5 rounded-full bg-destructive-solid"
        />
        {t('Бета')}
      </Badge>
      <h1 className="max-w-2xl font-heading text-4xl font-semibold tracking-tight text-balance sm:text-5xl">
        {t('Найдите мастера по волосам и запишитесь онлайн')}
      </h1>
      <p className="mt-4 max-w-xl text-muted-foreground">
        {t(
          'Барберы, парикмахеры и колористы в барбершопах, парикмахерских и салонах красоты. Выберите город, дату и время — мастер подтвердит запись. Без звонков и переписок.'
        )}
      </p>

      <SearchForm isSearching={isSearching} onSearch={onSearch} />
    </section>
  )
}
