import { useCallback, useEffect, useRef, useState } from 'react'

import { t } from '@/i18n'
import { useAutoRefresh } from '@/hooks/use-auto-refresh'
import { ApiError } from '@/lib/api'
import { isSupportRequestId } from '@/lib/admin-path'
import {
  describeAdminSupportDetailError,
  fetchAdminSupportRequest,
  isAdminSupportUnauthorized,
  type AdminSupportRequestDetail,
} from '@/lib/admin-support'

/**
 * Период опроса открытой карточки обращения: 12 секунд.
 *
 * Клиентский чат опрашивается чаще (7 с), карточке оператора хватает 12 с: она
 * тяжелее (переписка, контекст, брони), а ответ и так приходит сразу после
 * действия. Опрос идёт только пока карточка открыта и вкладка видима.
 */
export const ADMIN_SUPPORT_POLL_INTERVAL_MS = 12_000

export type AdminSupportRequestDetailStatus =
  | 'idle'
  | 'loading'
  | 'ready'
  | 'error'
  | 'notFound'

export type AdminSupportRequestDetailController = {
  request: AdminSupportRequestDetail | null
  status: AdminSupportRequestDetailStatus
  error: string | null
  /** `401` на чтении: экран показывает гейт входа, а не ошибку. */
  requiresSignIn: boolean
  /** Идёт тихое обновление: лента и черновик ответа остаются на месте. */
  isRefreshing: boolean
  /** Ошибка тихого обновления: карточка не стирается, показывается строка. */
  refreshError: string | null
  /** Первая загрузка и «Повторить»: до ответа — скелетон. */
  reload: () => void
  /**
   * Тихое перечитывание: лента, фокус и черновик ответа не сбрасываются.
   * Возвращает промис, чтобы опрос не накладывал тики друг на друга.
   */
  refresh: () => Promise<void>
}

type DetailState = {
  /** Ключ запроса: id + номер попытки. Позволяет отличить свежий ответ от старого. */
  key: string | null
  request: AdminSupportRequestDetail | null
  status: 'ready' | 'error' | 'notFound'
  error: string | null
  requiresSignIn: boolean
}

/**
 * Карточка обращения по прямому адресу.
 *
 * Первое чтение показывает скелетон; тихое обновление (`refresh`) оставляет
 * карточку на экране, поэтому опрос не стирает черновик ответа и не дёргает
 * фокус. `404` — «не найдено», `401` — гейт входа, остальные ошибки — текст с
 * «Повторить». Запросы отменяются при уходе с карточки и при размонтировании.
 *
 * Опрос (`12 с`) идёт только пока карточка открыта, уже прочитана и вкладка
 * видима: `useAutoRefresh` сам проверяет видимость и не накладывает тики.
 */
export function useAdminSupportRequest(
  requestId: string | null,
  pollEnabled = true
): AdminSupportRequestDetailController {
  const [state, setState] = useState<DetailState>({
    key: null,
    request: null,
    status: 'notFound',
    error: null,
    requiresSignIn: false,
  })
  const [reloadToken, setReloadToken] = useState(0)
  const [refreshError, setRefreshError] = useState<{
    id: string
    message: string
  } | null>(null)
  const [isRefreshing, setIsRefreshing] = useState(false)

  const refreshAbortRef = useRef<AbortController | null>(null)
  const requestKey = requestId ? `${requestId}:${reloadToken}` : null
  const shouldFetch = Boolean(requestId && isSupportRequestId(requestId))

  useEffect(() => {
    if (!requestId || !shouldFetch || !requestKey) {
      return
    }

    const controller = new AbortController()
    let isActive = true

    fetchAdminSupportRequest(requestId, controller.signal)
      .then((result) => {
        if (!isActive) {
          return
        }

        setState({
          key: requestKey,
          request: result,
          status: 'ready',
          error: null,
          requiresSignIn: false,
        })
        setRefreshError(null)
      })
      .catch((cause: unknown) => {
        if (!isActive || controller.signal.aborted) {
          return
        }

        if (cause instanceof ApiError && cause.status === 404) {
          setState({
            key: requestKey,
            request: null,
            status: 'notFound',
            error: null,
            requiresSignIn: false,
          })
          return
        }

        if (isAdminSupportUnauthorized(cause)) {
          setState({
            key: requestKey,
            request: null,
            status: 'error',
            error: t('Сессия истекла — войдите снова.'),
            requiresSignIn: true,
          })
          return
        }

        setState({
          key: requestKey,
          request: null,
          status: 'error',
          error: describeAdminSupportDetailError(cause),
          requiresSignIn: false,
        })
      })

    return () => {
      isActive = false
      controller.abort()
    }
  }, [requestId, shouldFetch, requestKey])

  // Уход с карточки/размонтирование отменяют и тихое обновление: поздний ответ
  // не должен вернуть чужую переписку.
  useEffect(() => {
    return () => {
      refreshAbortRef.current?.abort()
      refreshAbortRef.current = null
    }
  }, [requestId])

  const refresh = useCallback(async (): Promise<void> => {
    if (!requestId || !isSupportRequestId(requestId)) {
      return
    }

    refreshAbortRef.current?.abort()
    const controller = new AbortController()
    refreshAbortRef.current = controller
    setIsRefreshing(true)

    try {
      const result = await fetchAdminSupportRequest(requestId, controller.signal)

      if (controller.signal.aborted) {
        return
      }

      setState((previous) =>
        previous.key?.startsWith(`${requestId}:`) === true
          ? {
              ...previous,
              request: result,
              status: 'ready',
              error: null,
              requiresSignIn: false,
            }
          : previous
      )
      setRefreshError(null)
    } catch (cause) {
      if (controller.signal.aborted) {
        return
      }

      if (cause instanceof ApiError && cause.status === 404) {
        setState((previous) =>
          previous.key?.startsWith(`${requestId}:`) === true
            ? {
                ...previous,
                request: null,
                status: 'notFound',
                error: null,
                requiresSignIn: false,
              }
            : previous
        )
        return
      }

      if (isAdminSupportUnauthorized(cause)) {
        setState((previous) =>
          previous.key?.startsWith(`${requestId}:`) === true
            ? {
                ...previous,
                status: 'error',
                error: t('Сессия истекла — войдите снова.'),
                requiresSignIn: true,
              }
            : previous
        )
        return
      }

      setRefreshError({
        id: requestId,
        message: describeAdminSupportDetailError(cause),
      })
    } finally {
      if (refreshAbortRef.current === controller) {
        refreshAbortRef.current = null
        setIsRefreshing(false)
      }
    }
  }, [requestId])

  const isCurrent = requestKey !== null && state.key === requestKey

  // Перечитывание той же карточки не должно мигать скелетоном: пока приходит
  // свежий ответ, на экране остаются прежние данные.
  const isSameRequest =
    requestId !== null && state.key?.startsWith(`${requestId}:`) === true

  let status: AdminSupportRequestDetailStatus = 'idle'

  if (requestId) {
    status = isSupportRequestId(requestId)
      ? isCurrent
        ? state.status
        : 'loading'
      : 'notFound'
  }

  const requiresSignIn = isCurrent && state.requiresSignIn
  const isReady = isCurrent && state.status === 'ready'

  // Опрос — только открытая карточка, только после первого успешного чтения и
  // не во время действия (экран приостанавливает его на время запроса).
  useAutoRefresh({
    enabled: pollEnabled && isReady && !requiresSignIn,
    intervalMs: ADMIN_SUPPORT_POLL_INTERVAL_MS,
    onRefresh: refresh,
  })

  const reload = useCallback(() => {
    setReloadToken((current) => current + 1)
  }, [])

  return {
    request: isCurrent
      ? state.request
      : isSameRequest
        ? state.request
        : null,
    status,
    error: isCurrent ? state.error : null,
    requiresSignIn,
    isRefreshing,
    refreshError: refreshError?.id === requestId ? refreshError.message : null,
    reload,
    refresh,
  }
}
