import { useEffect, useState } from 'react'

import { BarberResults } from '@/components/home/barber-results'
import { HomeCta } from '@/components/home/home-cta'
import { HomeHero } from '@/components/home/home-hero'
import { HomeMastersCta } from '@/components/home/home-masters-cta'
import { HowItWorks } from '@/components/home/how-it-works'
import { useBarberSearch } from '@/hooks/use-barber-search'
import { useSession } from '@/hooks/use-session'
import { useI18n } from '@/i18n'
import {
  emptyBarberSearchFilters,
  excludeOwnBarberProfile,
  normalizeBarberSearchFilters,
  type BarberSearchFilters,
} from '@/lib/barber-search'
import { scrollToSection } from '@/lib/router'

const INITIAL_FILTERS: BarberSearchFilters = emptyBarberSearchFilters()

/**
 * Витрина: поиск барбера и объяснение того, как устроена запись.
 *
 * Ссылки вида `/#barbers` ведут сюда и с кабинета: после монтирования страница
 * доскролливает до секции из адреса, потому что `pushState` сам этого не делает.
 * Фильтры живут в состоянии, а не в URL: шаринг ссылки на поиск — отдельная задача.
 *
 * Свою карточку барбер не видит: список фильтруется по профилю из сессии прямо
 * на рендере, поэтому карточка исчезает, как только сессия подтвердила роль,
 * и возвращается после выхода. Счётчик и пустое состояние считаются по
 * отфильтрованному списку — «Показан 1 мастер» не врёт.
 */
export function HomePage() {
  const { t, locale } = useI18n()
  const { user } = useSession()
  const search = useBarberSearch()
  const [filters, setFilters] = useState<BarberSearchFilters>(INITIAL_FILTERS)

  const visibleItems = excludeOwnBarberProfile(
    search.items,
    user?.barberProfileId ?? null
  )

  useEffect(() => {
    document.title = t('Klipp — онлайн-запись к мастерам по волосам')
  }, [t, locale])

  useEffect(() => {
    const target = window.location.hash.replace('#', '')
    if (target) {
      scrollToSection(target)
    }
  }, [])

  function handleSearch(next: BarberSearchFilters) {
    const applied = normalizeBarberSearchFilters(next)

    setFilters(applied)
    search.submit(applied)
  }

  return (
    <>
      <HomeHero
        isSearching={search.status === 'loading'}
        onSearch={handleSearch}
      />
      <HowItWorks />
      <HomeMastersCta />
      <BarberResults
        items={visibleItems}
        status={search.status}
        error={search.error}
        loadMoreError={search.loadMoreError}
        hasMore={search.hasMore}
        isLoadingMore={search.isLoadingMore}
        filters={filters}
        onRetry={search.retry}
        onLoadMore={search.loadMore}
      />
      <HomeCta />
    </>
  )
}
