import { useCallback, useEffect, useLayoutEffect, useRef, useState } from 'react'

import { refreshSupportUnread } from '@/hooks/use-support-unread'
import { ApiError } from '@/lib/api'
import {
  DEFAULT_SUPPORT_TOPIC,
  createSupportRequest,
  describeSupportFailure,
  fetchActiveSupportRequest,
  fetchSupportHistory,
  fetchSupportRequest,
  generateClientMessageId,
  markSupportRequestRead,
  sendSupportMessage,
  type SupportRequestDetail,
  type SupportRequestSummary,
  type SupportTopic,
} from '@/lib/support'

/**
 * Состояние чата поддержки: загрузка, опрос, отправка и прочтение.
 *
 * Опрос идёт только пока открыт активный чат и вкладка видима; при просмотре
 * истории или закрытого обращения активный не опрашивается. Тихая ошибка опроса
 * не стирает ленту и не показывает ошибку — следующий тик попробует снова.
 * Черновик живёт в состоянии хука и не сбрасывается опросом.
 *
 * `clientMessageId` генерируется один раз на попытку: повтор после ошибки шлёт
 * тот же id, пока текст и адресат не изменились, и сервер не создаёт дубль.
 */

/** Интервал опроса открытого активного чата: 7 секунд, в пределах 5–10 с. */
export const SUPPORT_CHAT_POLL_INTERVAL_MS = 7_000

export type SupportChatOptions = {
  /** Период опроса в миллисекундах; в тестах его уменьшают. */
  pollIntervalMs?: number
}

export type SupportSelectedStatus = 'idle' | 'loading' | 'ready' | 'error'

export type SupportChatController = {
  /** Активное обращение (не `Closed`); `null`, если его нет. */
  active: SupportRequestDetail | null
  /** Последнее активное обращение, которое оператор закрыл: показываем только для чтения. */
  closedRequest: SupportRequestDetail | null
  /** Выбранное в истории закрытое обращение. */
  selected: SupportRequestDetail | null
  selectedId: string | null
  selectedStatus: SupportSelectedStatus
  selectedError: string | null
  selectedIsNotFound: boolean
  history: readonly SupportRequestSummary[]
  historyNextCursor: string | null
  /** Идёт первая загрузка активного обращения. */
  isLoading: boolean
  activeError: string | null
  isHistoryLoading: boolean
  historyError: string | null
  isHistoryLoadingMore: boolean
  historyMoreError: string | null
  draft: string
  setDraft: (value: string) => void
  topic: SupportTopic
  setTopic: (topic: SupportTopic) => void
  isSubmitting: boolean
  messageError: string | null
  canRetryMessage: boolean
  /** Пояснение после конфликта (`409`): что произошло и что показано. */
  notice: string | null
  /** Отправляет сообщение в активное обращение или создаёт новое. */
  submitMessage: () => Promise<boolean>
  retryActive: () => void
  retryHistory: () => void
  retrySelected: () => void
  loadMoreHistory: () => void
  selectRequest: (id: string) => void
  /** Возврат к активному чату или к форме нового обращения. */
  showChat: () => void
}

type CreateAttempt = {
  topic: SupportTopic
  message: string
  clientMessageId: string
}

type SendAttempt = {
  requestId: string
  body: string
  clientMessageId: string
}

function isAbortError(error: unknown): boolean {
  return (
    typeof error === 'object' &&
    error !== null &&
    'name' in error &&
    (error as { name?: unknown }).name === 'AbortError'
  )
}

export function useSupportChat(
  userId: string,
  options: SupportChatOptions = {}
): SupportChatController {
  const { pollIntervalMs = SUPPORT_CHAT_POLL_INTERVAL_MS } = options

  const [activeState, setActiveState] =
    useState<SupportRequestDetail | null>(null)
  const [closedRequest, setClosedRequest] =
    useState<SupportRequestDetail | null>(null)
  const [selectedId, setSelectedId] = useState<string | null>(null)
  const [selected, setSelected] = useState<SupportRequestDetail | null>(null)
  const [selectedStatus, setSelectedStatus] =
    useState<SupportSelectedStatus>('idle')
  const [selectedError, setSelectedError] = useState<string | null>(null)
  const [selectedIsNotFound, setSelectedIsNotFound] = useState(false)
  const [history, setHistory] = useState<readonly SupportRequestSummary[]>([])
  const [historyNextCursor, setHistoryNextCursor] = useState<string | null>(
    null
  )
  const [isLoading, setIsLoading] = useState(true)
  const [activeError, setActiveError] = useState<string | null>(null)
  const [isHistoryLoading, setIsHistoryLoading] = useState(true)
  const [historyError, setHistoryError] = useState<string | null>(null)
  const [isHistoryLoadingMore, setIsHistoryLoadingMore] = useState(false)
  const [historyMoreError, setHistoryMoreError] = useState<string | null>(null)
  const [draft, setDraftState] = useState('')
  const [topic, setTopicState] = useState<SupportTopic>(DEFAULT_SUPPORT_TOPIC)
  const [isSubmitting, setIsSubmitting] = useState(false)
  const [messageError, setMessageError] = useState<string | null>(null)
  const [canRetryMessage, setCanRetryMessage] = useState(false)
  const [notice, setNotice] = useState<string | null>(null)

  const mountedRef = useRef(true)
  const activeRef = useRef<SupportRequestDetail | null>(null)
  const controllersRef = useRef<Set<AbortController>>(new Set())
  const activeSeqRef = useRef(0)
  const historySeqRef = useRef(0)
  const selectedSeqRef = useRef(0)
  const selectedControllerRef = useRef<AbortController | null>(null)
  const historyLoadingMoreRef = useRef(false)
  const pollInFlightRef = useRef(false)
  const submitRef = useRef(false)
  const readInFlightRef = useRef<Set<string>>(new Set())
  const createAttemptRef = useRef<CreateAttempt | null>(null)
  const sendAttemptRef = useRef<SendAttempt | null>(null)

  const trackController = useCallback((): AbortController => {
    const controller = new AbortController()
    controllersRef.current.add(controller)
    return controller
  }, [])

  const releaseController = useCallback(
    (controller: AbortController): void => {
      controllersRef.current.delete(controller)
    },
    []
  )

  const setActive = useCallback(
    (next: SupportRequestDetail | null): void => {
      activeRef.current = next
      setActiveState(next)
    },
    []
  )

  /**
   * Первая страница истории. `quiet` не показывает скелетон и не затирает
   * показанный список ошибкой: так история догоняется после закрытия обращения.
   */
  const loadHistory = useCallback(
    async (quiet: boolean): Promise<void> => {
      const seq = ++historySeqRef.current
      const controller = trackController()

      if (!quiet) {
        setIsHistoryLoading(true)
        setHistoryError(null)
      }

      try {
        const page = await fetchSupportHistory(null, controller.signal)

        if (!mountedRef.current || seq !== historySeqRef.current) {
          return
        }

        setHistory(page.items)
        setHistoryNextCursor(page.nextCursor)
        setHistoryError(null)
        setHistoryMoreError(null)
      } catch (error) {
        if (
          isAbortError(error) ||
          controller.signal.aborted ||
          !mountedRef.current ||
          seq !== historySeqRef.current
        ) {
          return
        }

        if (!quiet) {
          setHistoryError(
            describeSupportFailure(
              error,
              'Не удалось загрузить историю обращений.'
            ).message
          )
        }
      } finally {
        releaseController(controller)

        if (mountedRef.current && seq === historySeqRef.current) {
          setIsHistoryLoading(false)
        }
      }
    },
    [releaseController, trackController]
  )

  /**
   * Активное обращение. Если его не стало, а до этого оно было, читаем деталь:
   * `GET /active` отдаёт только активное, поэтому закрытое обращение оператора
   * находится именно так — клиент должен увидеть «Закрыто», а не пустоту.
   */
  const loadActive = useCallback(
    async (quiet: boolean): Promise<void> => {
      const seq = ++activeSeqRef.current
      const controller = trackController()

      if (!quiet) {
        setIsLoading(true)
        setActiveError(null)
      }

      try {
        const request = await fetchActiveSupportRequest(controller.signal)

        if (!mountedRef.current || seq !== activeSeqRef.current) {
          return
        }

        if (request !== null) {
          if (request.status === 'Closed') {
            setActive(null)
            setClosedRequest(request)
            void loadHistory(true)
          } else {
            setClosedRequest(null)
            setActive(request)
          }

          return
        }

        const previous = activeRef.current

        if (previous === null || previous.status === 'Closed') {
          setActive(null)
          return
        }

        try {
          const detail = await fetchSupportRequest(
            previous.id,
            controller.signal
          )

          if (!mountedRef.current || seq !== activeSeqRef.current) {
            return
          }

          if (detail.status === 'Closed') {
            setActive(null)
            setClosedRequest(detail)
            void loadHistory(true)
          } else {
            setActive(detail)
          }
        } catch (error) {
          if (
            isAbortError(error) ||
            controller.signal.aborted ||
            !mountedRef.current ||
            seq !== activeSeqRef.current
          ) {
            return
          }

          if (error instanceof ApiError && error.status === 404) {
            setActive(null)
            setClosedRequest(null)
          }
          // Сеть или 5xx: ленту не трогаем, следующий тик опроса повторит.
        }
      } catch (error) {
        if (
          isAbortError(error) ||
          controller.signal.aborted ||
          !mountedRef.current ||
          seq !== activeSeqRef.current
        ) {
          return
        }

        if (!quiet) {
          setActiveError(
            describeSupportFailure(error, 'Не удалось загрузить обращения.')
              .message
          )
        }
      } finally {
        releaseController(controller)

        if (mountedRef.current && seq === activeSeqRef.current) {
          setIsLoading(false)
        }
      }
    },
    [loadHistory, releaseController, setActive, trackController]
  )

  /** Отметка прочтения: только при `hasUnread` и видимой вкладке. */
  const markRead = useCallback(
    async (detail: SupportRequestDetail): Promise<void> => {
      if (!detail.hasUnread || document.visibilityState !== 'visible') {
        return
      }

      if (readInFlightRef.current.has(detail.id)) {
        return
      }

      readInFlightRef.current.add(detail.id)
      const controller = trackController()

      try {
        await markSupportRequestRead(detail.id, controller.signal)

        if (!mountedRef.current) {
          return
        }

        const current = activeRef.current

        if (
          current !== null &&
          current.id === detail.id &&
          current.hasUnread
        ) {
          const next = { ...current, hasUnread: false }
          activeRef.current = next
          setActiveState(next)
        }

        setClosedRequest((currentClosed) =>
          currentClosed !== null &&
          currentClosed.id === detail.id &&
          currentClosed.hasUnread
            ? { ...currentClosed, hasUnread: false }
            : currentClosed
        )
        setSelected((currentSelected) =>
          currentSelected !== null &&
          currentSelected.id === detail.id &&
          currentSelected.hasUnread
            ? { ...currentSelected, hasUnread: false }
            : currentSelected
        )

        refreshSupportUnread(userId)
      } catch {
        // Тихо: следующий опрос или возврат на вкладку попробует снова.
      } finally {
        releaseController(controller)
        readInFlightRef.current.delete(detail.id)
      }
    },
    [releaseController, trackController, userId]
  )

  // Отправка: либо сообщение в активное обращение, либо создание нового.
  const submitMessage = useCallback(async (): Promise<boolean> => {
    if (submitRef.current) {
      return false
    }

    const text = draft.trim()

    if (text === '') {
      return false
    }

    const currentActive = activeRef.current

    submitRef.current = true
    setIsSubmitting(true)
    setMessageError(null)
    setCanRetryMessage(false)
    setNotice(null)

    // Опрос, начатый до мутации, не должен вернуть состояние «до».
    activeSeqRef.current += 1
    const controller = trackController()

    try {
      if (currentActive !== null) {
        let attempt = sendAttemptRef.current

        if (
          attempt === null ||
          attempt.requestId !== currentActive.id ||
          attempt.body !== text
        ) {
          attempt = {
            requestId: currentActive.id,
            body: text,
            clientMessageId: generateClientMessageId(),
          }
          sendAttemptRef.current = attempt
        }

        try {
          const message = await sendSupportMessage(
            currentActive.id,
            { body: attempt.body, clientMessageId: attempt.clientMessageId },
            controller.signal
          )

          if (!mountedRef.current) {
            return false
          }

          sendAttemptRef.current = null

          const live = activeRef.current

          if (live !== null && live.id === currentActive.id) {
            const alreadyThere = live.messages.some(
              (item) => item.id === message.id
            )
            const next: SupportRequestDetail = {
              ...live,
              status: 'AwaitingSupport',
              lastMessageAt: message.createdAt,
              messages: alreadyThere
                ? live.messages
                : [...live.messages, message],
            }
            setActive(next)
          }

          setDraftState('')
          return true
        } catch (error) {
          if (
            isAbortError(error) ||
            controller.signal.aborted ||
            !mountedRef.current
          ) {
            return false
          }

          const failure = describeSupportFailure(
            error,
            'Не удалось отправить сообщение.'
          )

          if (failure.isClosed) {
            sendAttemptRef.current = null
            setNotice(failure.message)
            void loadActive(true)
            return false
          }

          if (failure.isNotFound) {
            sendAttemptRef.current = null
            setMessageError(failure.message)
            setCanRetryMessage(false)
            void loadActive(true)
            return false
          }

          setMessageError(failure.message)
          setCanRetryMessage(failure.canRetry)
          return false
        }
      }

      let attempt = createAttemptRef.current

      if (
        attempt === null ||
        attempt.topic !== topic ||
        attempt.message !== text
      ) {
        attempt = {
          topic,
          message: text,
          clientMessageId: generateClientMessageId(),
        }
        createAttemptRef.current = attempt
      }

      try {
        const detail = await createSupportRequest(
          {
            topic: attempt.topic,
            message: attempt.message,
            clientMessageId: attempt.clientMessageId,
          },
          controller.signal
        )

        if (!mountedRef.current) {
          return false
        }

        createAttemptRef.current = null
        sendAttemptRef.current = null
        setSelectedId(null)
        setSelected(null)
        setSelectedStatus('idle')
        setSelectedError(null)
        setSelectedIsNotFound(false)
        setClosedRequest(null)
        setActive(detail)
        setDraftState('')
        return true
      } catch (error) {
        if (
          isAbortError(error) ||
          controller.signal.aborted ||
          !mountedRef.current
        ) {
          return false
        }

        const failure = describeSupportFailure(
          error,
          'Не удалось отправить обращение.'
        )

        if (failure.alreadyActive) {
          createAttemptRef.current = null
          setNotice(failure.message)
          setMessageError(null)
          setCanRetryMessage(false)
          void loadActive(true)
          return false
        }

        if (failure.isClosed) {
          createAttemptRef.current = null
          setNotice(failure.message)
          void loadActive(true)
          return false
        }

        setMessageError(failure.message)
        setCanRetryMessage(failure.canRetry)
        return false
      }
    } finally {
      releaseController(controller)
      submitRef.current = false

      if (mountedRef.current) {
        setIsSubmitting(false)
      }
    }
  }, [draft, loadActive, releaseController, setActive, topic, trackController])

  const selectRequest = useCallback(
    (id: string): void => {
      selectedControllerRef.current?.abort()
      setSelectedId(id)
      setSelected(null)
      setSelectedStatus('loading')
      setSelectedError(null)
      setSelectedIsNotFound(false)

      const seq = ++selectedSeqRef.current
      const controller = trackController()
      selectedControllerRef.current = controller

      void fetchSupportRequest(id, controller.signal)
        .then((detail) => {
          if (!mountedRef.current || seq !== selectedSeqRef.current) {
            return
          }

          setSelected(detail)
          setSelectedStatus('ready')
        })
        .catch((error) => {
          if (
            isAbortError(error) ||
            controller.signal.aborted ||
            !mountedRef.current ||
            seq !== selectedSeqRef.current
          ) {
            return
          }

          setSelectedStatus('error')
          const failure = describeSupportFailure(
            error,
            'Не удалось загрузить обращение.'
          )
          setSelectedError(failure.message)
          setSelectedIsNotFound(failure.isNotFound)
        })
        .finally(() => {
          releaseController(controller)

          if (selectedControllerRef.current === controller) {
            selectedControllerRef.current = null
          }
        })
    },
    [releaseController, trackController]
  )

  const retrySelected = useCallback((): void => {
    if (selectedId !== null) {
      selectRequest(selectedId)
    }
  }, [selectRequest, selectedId])

  const showChat = useCallback((): void => {
    selectedControllerRef.current?.abort()
    selectedSeqRef.current += 1
    setSelectedId(null)
    setSelected(null)
    setSelectedStatus('idle')
    setSelectedError(null)
    setSelectedIsNotFound(false)
    setClosedRequest(null)
    setNotice(null)

    if (activeRef.current !== null) {
      void loadActive(true)
    }
  }, [loadActive])

  const loadMoreHistory = useCallback((): void => {
    if (historyLoadingMoreRef.current || historyNextCursor === null) {
      return
    }

    historyLoadingMoreRef.current = true
    const seq = historySeqRef.current
    const controller = trackController()

    setIsHistoryLoadingMore(true)
    setHistoryMoreError(null)

    void fetchSupportHistory(historyNextCursor, controller.signal)
      .then((page) => {
        if (!mountedRef.current || seq !== historySeqRef.current) {
          return
        }

        setHistory((current) => [...current, ...page.items])
        setHistoryNextCursor(page.nextCursor)
      })
      .catch((error) => {
        if (
          isAbortError(error) ||
          controller.signal.aborted ||
          !mountedRef.current ||
          seq !== historySeqRef.current
        ) {
          return
        }

        setHistoryMoreError(
          describeSupportFailure(
            error,
            'Не удалось загрузить историю обращений.'
          ).message
        )
      })
      .finally(() => {
        releaseController(controller)
        historyLoadingMoreRef.current = false

        if (mountedRef.current) {
          setIsHistoryLoadingMore(false)
        }
      })
  }, [
    historyNextCursor,
    releaseController,
    trackController,
  ])

  const retryHistory = useCallback((): void => {
    void loadHistory(false)
  }, [loadHistory])

  const retryActive = useCallback((): void => {
    void loadActive(false)
  }, [loadActive])

  const setDraft = useCallback((value: string): void => {
    setDraftState(value)
    setMessageError(null)
    setCanRetryMessage(false)
  }, [])

  const setTopic = useCallback((value: SupportTopic): void => {
    setTopicState(value)
    setMessageError(null)
    setCanRetryMessage(false)
  }, [])

  // Первая загрузка и отмена всего при размонтировании.
  useEffect(() => {
    mountedRef.current = true
    const controllers = controllersRef.current
    let isCancelled = false

    // Микрозадача отделяет синхронный setState загрузки от тела эффекта:
    // первый рендер уже показывает скелетоны, а StrictMode успевает отменить
    // запуск до запроса.
    void Promise.resolve().then(() => {
      if (isCancelled) {
        return
      }

      void loadActive(false)
      void loadHistory(false)
    })

    return () => {
      isCancelled = true
      mountedRef.current = false
      activeSeqRef.current += 1
      historySeqRef.current += 1
      selectedSeqRef.current += 1

      for (const controller of controllers) {
        controller.abort()
      }

      controllers.clear()
    }
  }, [loadActive, loadHistory])

  // Прочтение: при появлении непрочитанного и при возврате на вкладку.
  //
  // Пока открыта история, активное обращение не показывается и прочитанным не
  // отмечается: пользователь его сейчас не видит. Подписка на `visibilitychange`
  // стабильна, а само обращение читается из ref, чтобы порядок обработчиков не
  // зависел от перерисовок: чтение должно стартовать раньше опроса, иначе ответ
  // опроса, отправленный до отметки, вернёт «непрочитано» и вызовет второй read.
  const visibleDetail =
    selectedId !== null ? selected : (closedRequest ?? activeState)
  const visibleDetailRef = useRef(visibleDetail)
  useLayoutEffect(() => {
    visibleDetailRef.current = visibleDetail
  }, [visibleDetail])

  const checkVisibleUnread = useCallback((): void => {
    const detail = visibleDetailRef.current

    if (detail !== null && detail.hasUnread) {
      void markRead(detail)
    }
  }, [markRead])

  useEffect(() => {
    checkVisibleUnread()
  }, [checkVisibleUnread, visibleDetail])

  useEffect(() => {
    document.addEventListener('visibilitychange', checkVisibleUnread)

    return () => {
      document.removeEventListener('visibilitychange', checkVisibleUnread)
    }
  }, [checkVisibleUnread])

  // Опрос активного чата: только пока он открыт и вкладка видима.
  //
  // Таймер и подписка на `visibilitychange` живут с монтирования, а допустимость
  // опроса проверяется по ref на каждом тике. Иначе смена состояния ленты
  // пересоздавала бы подписку, и событие, пришедшее в окне между коммитом и
  // запуском эффекта (или между очисткой и новой подпиской), терялось бы.
  const canPollActive =
    activeState !== null && selectedId === null && closedRequest === null
  const canPollActiveRef = useRef(canPollActive)
  useLayoutEffect(() => {
    canPollActiveRef.current = canPollActive
  }, [canPollActive])

  const pollActive = useCallback((): void => {
    if (
      document.visibilityState !== 'visible' ||
      !canPollActiveRef.current ||
      submitRef.current ||
      pollInFlightRef.current
    ) {
      return
    }

    pollInFlightRef.current = true
    void loadActive(true).finally(() => {
      pollInFlightRef.current = false
    })
  }, [loadActive])

  useEffect(() => {
    const timer = window.setInterval(pollActive, pollIntervalMs)
    const handleVisibility = () => {
      if (document.visibilityState === 'visible') {
        pollActive()
      }
    }

    document.addEventListener('visibilitychange', handleVisibility)

    return () => {
      window.clearInterval(timer)
      document.removeEventListener('visibilitychange', handleVisibility)
    }
  }, [pollActive, pollIntervalMs])

  return {
    active: activeState,
    closedRequest,
    selected,
    selectedId,
    selectedStatus,
    selectedError,
    selectedIsNotFound,
    history,
    historyNextCursor,
    isLoading,
    activeError,
    isHistoryLoading,
    historyError,
    isHistoryLoadingMore,
    historyMoreError,
    draft,
    setDraft,
    topic,
    setTopic,
    isSubmitting,
    messageError,
    canRetryMessage,
    notice,
    submitMessage,
    retryActive,
    retryHistory,
    retrySelected,
    loadMoreHistory,
    selectRequest,
    showChat,
  }
}
