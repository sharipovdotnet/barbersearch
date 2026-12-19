import { useCallback } from 'react'

import { t } from '@/i18n'
import { usePagedList, type PagedList } from '@/hooks/use-paged-list'
import {
  describeAdminSupportListError,
  fetchAdminSupportRequests,
  type AdminSupportFilter,
  type AdminSupportRequestSummary,
} from '@/lib/admin-support'

/** Строка очереди опознаётся по id обращения. */
const getRequestId = (request: AdminSupportRequestSummary): string =>
  request.id

/** Ошибка первой страницы; на ней список пуст. */
const LIST_FALLBACK = 'Не удалось загрузить обращения.'
/** Ошибка следующей страницы; текущая остаётся на экране. */
const PAGE_FALLBACK = 'Не удалось загрузить ещё обращения.'

export type AdminSupportListController =
  PagedList<AdminSupportRequestSummary>

/**
 * Очередь обращений выбранного фильтра.
 *
 * Страницы, кэш, отмена запросов и тихое обновление живут в общем `usePagedList`;
 * здесь только сборка запроса. `fetchPage` меняется вместе с фильтром, поэтому
 * смена `awaiting`/`waiting`/`closed`/`all` сама начинает первую страницу и
 * отсекает ответ прошлого запроса. `401` остаётся гейтом входа.
 */
export function useAdminSupportList(
  status: AdminSupportFilter
): AdminSupportListController {
  const fetchPage = useCallback(
    (cursor: string | null, signal: AbortSignal) =>
      fetchAdminSupportRequests({ status, cursor, signal }),
    [status]
  )

  return usePagedList<AdminSupportRequestSummary>({
    getId: getRequestId,
    fetchPage,
    fallback: t(LIST_FALLBACK),
    pageFallback: t(PAGE_FALLBACK),
    requiresAuth: true,
    mapError: describeAdminSupportListError,
  })
}
