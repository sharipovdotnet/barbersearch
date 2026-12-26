import { useEffect, useState } from 'react'

/**
 * `matchMedia` как состояние.
 *
 * Нужен там, где разметка зависит от ширины окна, а не от колонки: графики статистики
 * на узком экране переходят на компактную систему координат, а предпросмотр импорта
 * показывает таблицу на `sm` и карточки ниже. Админские карточки открываются модальным
 * диалогом на любой ширине и от этого хука не зависят.
 */
export function useMediaQuery(query: string): boolean {
  const [matches, setMatches] = useState(() => window.matchMedia(query).matches)

  useEffect(() => {
    const media = window.matchMedia(query)
    const update = () => setMatches(media.matches)

    update()
    media.addEventListener('change', update)

    return () => media.removeEventListener('change', update)
  }, [query])

  return matches
}
