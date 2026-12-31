import {
  useEffect,
  useId,
  useRef,
  useState,
  type FormEvent,
  type KeyboardEvent,
  type RefObject,
} from 'react'
import {
  ChevronDown,
  LifeBuoy,
  Loader2,
  Send,
  ShieldAlert,
  TriangleAlert,
} from 'lucide-react'

import { Badge } from '@/components/ui/badge'
import { Button } from '@/components/ui/button'
import { Label } from '@/components/ui/label'
import { Skeleton } from '@/components/ui/skeleton'
import { Textarea } from '@/components/ui/textarea'
import {
  useSupportChat,
  type SupportChatController,
} from '@/hooks/use-support-chat'
import { useI18n } from '@/i18n'
import { formatClockTime, formatShortDateTime } from '@/lib/format'
import {
  SUPPORT_MESSAGE_MAX_LENGTH,
  SUPPORT_REQUESTER_STATUS_LABELS,
  SUPPORT_TOPIC_LABELS,
  SUPPORT_TOPICS,
  type SupportMessage,
  type SupportRequestDetail,
  type SupportRequestSummary,
  type SupportTopic,
} from '@/lib/support'
import { cn } from '@/lib/utils'

/**
 * Чат поддержки в кабинетах клиента и мастера.
 *
 * Переписка живёт только на сервере: экран читает активное обращение и историю
 * закрытых, отправляет сообщения с CSRF и отмечает прочитанное. Ни `localStorage`,
 * ни `sessionStorage`, ни выдуманных ответов/таймеров здесь нет; черновик — это
 * состояние формы, которое опрос не трогает.
 *
 * Опрос активного чата идёт из хука (`useSupportChat`): 7 секунд, только пока
 * открыт активный чат и вкладка видима. Пользователь видит подпись «Поддержка» и
 * статусы из API, а не имя администратора.
 */

const TOPIC_CHIP_CLASSES = cn(
  'flex h-11 cursor-pointer items-center rounded-full border border-input px-3 text-sm whitespace-nowrap transition-colors select-none hover:bg-muted',
  'has-[:checked]:border-foreground has-[:checked]:bg-foreground has-[:checked]:text-background',
  'has-[:focus-visible]:ring-3 has-[:focus-visible]:ring-ring/50',
  'has-[:disabled]:cursor-not-allowed has-[:disabled]:opacity-50',
  'sm:h-9'
)

const HISTORY_ROW_CLASSES =
  'flex w-full flex-col gap-1.5 rounded-lg border px-3 py-3 text-left transition-colors outline-none hover:bg-muted/50 focus-visible:ring-3 focus-visible:ring-ring/50'

export function SupportChat({ userId }: { userId: string }) {
  const { t } = useI18n()
  const chat = useSupportChat(userId)
  const textareaRef = useRef<HTMLTextAreaElement>(null)

  const selectedOpen = chat.selectedId !== null
  const mainDetail = selectedOpen
    ? chat.selected
    : (chat.closedRequest ?? chat.active)
  const isClosedView = selectedOpen
    ? chat.selected !== null
    : chat.closedRequest !== null
  const isBlockedByError = selectedOpen
    ? chat.selectedStatus === 'error'
    : chat.activeError !== null
  const isThreadLoading = selectedOpen
    ? chat.selected === null && chat.selectedStatus !== 'error'
    : chat.isLoading
  const showForm = !isClosedView && !isBlockedByError && !isThreadLoading
  const showTopicPicker = showForm && chat.active === null

  return (
    <div className="flex flex-col gap-4">
      <section
        aria-labelledby="support-chat-title"
        className="rounded-xl border bg-card text-card-foreground"
      >
        <header className="flex flex-col gap-2 border-b px-4 py-3 sm:px-5">
          <div className="flex flex-wrap items-center justify-between gap-2">
            <h2
              id="support-chat-title"
              className="flex items-center gap-2 font-heading text-base font-semibold tracking-tight"
            >
              <LifeBuoy
                className="size-4 shrink-0 text-muted-foreground"
                aria-hidden
              />
              {t('Чат с поддержкой')}
            </h2>
            {mainDetail !== null && (
              <div className="flex flex-wrap items-center gap-1.5">
                <Badge variant="secondary">
                  {t(SUPPORT_TOPIC_LABELS[mainDetail.topic])}
                </Badge>
                <Badge
                  variant={
                    mainDetail.status === 'Closed' ? 'outline' : 'secondary'
                  }
                >
                  {t(SUPPORT_REQUESTER_STATUS_LABELS[mainDetail.status])}
                </Badge>
              </div>
            )}
          </div>
          {mainDetail !== null && (
            <p className="text-sm text-muted-foreground">
              {t('Опишите вопрос — ответ появится здесь.')}
            </p>
          )}
          <p className="flex items-start gap-2 rounded-lg border bg-muted/40 px-3 py-2 text-xs text-muted-foreground">
            <ShieldAlert className="mt-0.5 size-3.5 shrink-0" aria-hidden />
            <span>
              {t(
                'Поддержка никогда не просит пароль или код из письма. Не отправляйте их в чат.'
              )}
            </span>
          </p>
        </header>

        <div className="min-w-0">
          {selectedOpen ? (
            chat.selected !== null ? (
              <SupportThread detail={chat.selected} />
            ) : chat.selectedStatus === 'error' ? (
              <SupportErrorPanel
                message={
                  chat.selectedError ?? t('Не удалось загрузить обращение.')
                }
                onRetry={
                  chat.selectedIsNotFound ? undefined : chat.retrySelected
                }
                onBack={chat.showChat}
              />
            ) : (
              <ThreadSkeleton />
            )
          ) : chat.closedRequest !== null ? (
            <SupportThread detail={chat.closedRequest} />
          ) : chat.isLoading ? (
            <ThreadSkeleton />
          ) : chat.activeError !== null ? (
            <SupportErrorPanel
              message={chat.activeError}
              onRetry={chat.retryActive}
            />
          ) : chat.active !== null ? (
            <SupportThread detail={chat.active} />
          ) : (
            <ComposerIntro />
          )}
        </div>

        <footer className="border-t px-4 py-3 sm:px-5">
          {chat.notice !== null && (
            <p
              role="status"
              className="mb-3 rounded-lg border bg-muted/50 px-3 py-2 text-sm"
            >
              {chat.notice}
            </p>
          )}

          {isClosedView ? (
            <Button
              type="button"
              className="h-11 w-full sm:h-9 sm:w-auto"
              onClick={chat.showChat}
            >
              {chat.active !== null
                ? t('Вернуться к текущему обращению')
                : t('Начать новое обращение')}
            </Button>
          ) : showForm ? (
            <>
              {showTopicPicker && (
                <TopicPicker
                  topic={chat.topic}
                  onChange={chat.setTopic}
                  disabled={chat.isSubmitting}
                />
              )}
              <MessageForm chat={chat} textareaRef={textareaRef} />
            </>
          ) : null}
        </footer>
      </section>

      <SupportHistory chat={chat} />
    </div>
  )
}

/** Вводный экран, когда активного обращения нет. */
function ComposerIntro() {
  const { t } = useI18n()

  return (
    <div className="flex flex-col items-center gap-2 px-4 py-8 text-center sm:py-10">
      <span className="flex size-10 items-center justify-center rounded-full bg-muted">
        <LifeBuoy className="size-4 text-muted-foreground" aria-hidden />
      </span>
      <p className="max-w-sm text-sm text-muted-foreground">
        {t('Опишите вопрос — ответ появится здесь.')}
      </p>
    </div>
  )
}

/** Скелетон ленты: высота не прыгает, пока идёт первое чтение. */
function ThreadSkeleton() {
  const { t } = useI18n()

  return (
    <div
      aria-busy="true"
      className="flex flex-col gap-3 px-4 py-4 sm:px-5"
    >
      <p role="status" className="sr-only">
        {t('Загружаем переписку…')}
      </p>
      <Skeleton className="h-4 w-32" aria-hidden />
      <Skeleton className="h-14 w-2/3" aria-hidden />
      <Skeleton className="h-14 w-1/2 self-end" aria-hidden />
    </div>
  )
}

/** Ошибка загрузки с повтором и, если нужно, возвратом к переписке. */
function SupportErrorPanel({
  message,
  onRetry,
  onBack,
}: {
  message: string
  onRetry?: () => void
  onBack?: () => void
}) {
  const { t } = useI18n()

  return (
    <div className="flex flex-col items-center gap-3 px-4 py-8 text-center">
      <div className="flex size-10 items-center justify-center rounded-full bg-destructive/10">
        <TriangleAlert className="size-4 text-destructive" aria-hidden />
      </div>
      <p role="alert" className="max-w-sm text-sm text-muted-foreground">
        {message}
      </p>
      <div className="flex flex-wrap justify-center gap-2">
        {onRetry !== undefined && (
          <Button
            size="sm"
            variant="outline"
            className="h-11 sm:h-9"
            onClick={onRetry}
          >
            {t('Повторить')}
          </Button>
        )}
        {onBack !== undefined && (
          <Button
            size="sm"
            variant="ghost"
            className="h-11 sm:h-9"
            onClick={onBack}
          >
            {t('Вернуться к переписке')}
          </Button>
        )}
      </div>
    </div>
  )
}

/**
 * Лента сообщений. `role="log"` с `aria-live="polite"` объявляет новые ответы
 * поддержки; после появления сообщения лента прокручивается вниз.
 */
function SupportThread({ detail }: { detail: SupportRequestDetail }) {
  const { t } = useI18n()
  const logRef = useRef<HTMLDivElement>(null)
  const lastMessageId = detail.messages.at(-1)?.id ?? null

  useEffect(() => {
    const log = logRef.current

    if (log !== null) {
      log.scrollTop = log.scrollHeight
    }
  }, [detail.id, lastMessageId])

  return (
    <div
      ref={logRef}
      role="log"
      aria-live="polite"
      aria-label={t('Переписка с поддержкой')}
      tabIndex={0}
      className="flex h-80 flex-col gap-3 overflow-y-auto px-4 py-4 outline-none focus-visible:ring-3 focus-visible:ring-ring/50 sm:h-96 sm:px-5"
    >
      {detail.messages.length === 0 ? (
        <p className="text-sm text-muted-foreground">
          {t('Сообщений пока нет.')}
        </p>
      ) : (
        <ol className="flex flex-col gap-3">
          {detail.messages.map((message) => (
            <MessageBubble key={message.id} message={message} />
          ))}
        </ol>
      )}
    </div>
  )
}

/** Сообщение: клиент справа в основном цвете, поддержка слева в приглушённом. */
function MessageBubble({ message }: { message: SupportMessage }) {
  const { t } = useI18n()
  const isCustomer = message.sender === 'Customer'

  return (
    <li
      className={cn(
        'flex min-w-0',
        isCustomer ? 'justify-end' : 'justify-start'
      )}
    >
      <div
        className={cn(
          'flex max-w-[85%] min-w-0 flex-col gap-1 rounded-xl px-3 py-2 text-sm',
          isCustomer
            ? 'bg-primary text-primary-foreground'
            : 'bg-muted text-foreground'
        )}
      >
        <span
          className={cn(
            'text-xs font-medium',
            isCustomer ? 'text-primary-foreground' : 'text-muted-foreground'
          )}
        >
          {isCustomer ? t('Вы') : t('Поддержка')}
        </span>
        <p className="break-words whitespace-pre-wrap">{message.body}</p>
        <time
          dateTime={message.createdAt}
          className={cn(
            'text-xs',
            isCustomer ? 'text-primary-foreground' : 'text-muted-foreground'
          )}
        >
          {formatClockTime(message.createdAt)}
        </time>
      </div>
    </li>
  )
}

/** Чипы темы: нативный radio внутри label, поэтому работает клавиатура. */
function TopicPicker({
  topic,
  onChange,
  disabled,
}: {
  topic: SupportTopic
  onChange: (topic: SupportTopic) => void
  disabled: boolean
}) {
  const { t } = useI18n()

  return (
    <fieldset className="mb-3 min-w-0" disabled={disabled}>
      <legend className="mb-1.5 text-xs leading-none font-medium text-muted-foreground">
        {t('Тема обращения')}
      </legend>
      <div className="flex flex-wrap gap-1.5">
        {SUPPORT_TOPICS.map((value) => (
          <label key={value} className={TOPIC_CHIP_CLASSES}>
            <input
              type="radio"
              name="support-topic"
              value={value}
              checked={topic === value}
              className="sr-only"
              onChange={() => {
                onChange(value)
              }}
            />
            <span>{t(SUPPORT_TOPIC_LABELS[value])}</span>
          </label>
        ))}
      </div>
    </fieldset>
  )
}

/** Поле сообщения и кнопка отправки; Enter отправляет, Shift+Enter — перенос. */
function MessageForm({
  chat,
  textareaRef,
}: {
  chat: SupportChatController
  textareaRef: RefObject<HTMLTextAreaElement | null>
}) {
  const { t } = useI18n()
  const canSubmit = chat.draft.trim() !== '' && !chat.isSubmitting

  async function submit(): Promise<void> {
    const ok = await chat.submitMessage()

    if (ok) {
      textareaRef.current?.focus()
    }
  }

  function handleSubmit(event: FormEvent<HTMLFormElement>): void {
    event.preventDefault()

    if (!canSubmit) {
      return
    }

    void submit()
  }

  function handleKeyDown(event: KeyboardEvent<HTMLTextAreaElement>): void {
    if (event.key !== 'Enter' || event.shiftKey) {
      return
    }

    // Сначала гасим перенос строки, затем проверяем IME: подтверждение состава
    // не должно отправлять недописанное сообщение (и Safari с keyCode 229).
    event.preventDefault()

    if (event.nativeEvent.isComposing || event.nativeEvent.keyCode === 229) {
      return
    }

    if (!canSubmit) {
      return
    }

    void submit()
  }

  return (
    <form className="flex flex-col gap-2" noValidate onSubmit={handleSubmit}>
      <Label htmlFor="support-message">{t('Ваше сообщение')}</Label>
      <Textarea
        ref={textareaRef}
        id="support-message"
        name="message"
        rows={2}
        value={chat.draft}
        maxLength={SUPPORT_MESSAGE_MAX_LENGTH}
        placeholder={t('Напишите сообщение…')}
        aria-invalid={chat.messageError !== null ? true : undefined}
        aria-describedby={
          chat.messageError !== null ? 'support-message-error' : undefined
        }
        onChange={(event) => {
          chat.setDraft(event.target.value)
        }}
        onKeyDown={handleKeyDown}
      />
      {chat.messageError !== null && (
        <p
          id="support-message-error"
          role="alert"
          className="flex items-start gap-2 text-sm text-destructive"
        >
          <TriangleAlert className="mt-0.5 size-4 shrink-0" aria-hidden />
          {chat.messageError}
        </p>
      )}
      <div className="flex flex-wrap items-center justify-end gap-2">
        {chat.messageError !== null && chat.canRetryMessage && (
          <Button
            type="button"
            variant="outline"
            className="h-11 sm:h-9"
            disabled={chat.isSubmitting}
            onClick={() => {
              void submit()
            }}
          >
            {t('Повторить')}
          </Button>
        )}
        <Button
          type="submit"
          disabled={!canSubmit}
          aria-busy={chat.isSubmitting}
          className="h-11 w-full sm:h-9 sm:w-auto"
        >
          {chat.isSubmitting ? (
            <Loader2
              data-icon="inline-end"
              aria-hidden
              className="animate-spin"
            />
          ) : (
            <Send data-icon="inline-end" aria-hidden />
          )}
          {t('Отправить')}
        </Button>
      </div>
    </form>
  )
}

/** История закрытых обращений с догрузкой по курсору. */
function SupportHistory({ chat }: { chat: SupportChatController }) {
  const { t } = useI18n()
  const [isExpanded, setIsExpanded] = useState(false)
  const historyId = useId()
  const hasHistory =
    !chat.isHistoryLoading &&
    chat.historyError === null &&
    chat.history.length > 0

  return (
    <section
      aria-labelledby="support-history-title"
      className="overflow-hidden rounded-xl border bg-card text-card-foreground"
    >
      <h2
        id="support-history-title"
        className="min-w-0 font-heading text-base font-semibold tracking-tight"
      >
        <button
          type="button"
          aria-expanded={isExpanded}
          aria-controls={historyId}
          className="flex min-h-11 w-full items-center gap-2 px-4 py-3 text-left transition-colors outline-none hover:bg-muted/50 focus-visible:ring-3 focus-visible:ring-inset focus-visible:ring-ring/50 sm:px-5"
          onClick={() => {
            setIsExpanded((previous) => !previous)
          }}
        >
          <span className="min-w-0 truncate">{t('История обращений')}</span>
          {hasHistory && (
            <Badge variant="secondary" aria-hidden>
              {chat.history.length}
              {chat.historyNextCursor !== null ? '+' : ''}
            </Badge>
          )}
          <span
            aria-hidden
            className="ml-auto flex size-8 shrink-0 items-center justify-center rounded-lg border bg-muted/40 text-muted-foreground"
          >
            <ChevronDown
              aria-hidden
              className={cn(
                'size-4 transition-transform duration-200 motion-reduce:transition-none',
                isExpanded && 'rotate-180'
              )}
            />
          </span>
        </button>
      </h2>

      {/* Панель остаётся в DOM и скрыта атрибутом `hidden`: `aria-controls`
          всегда ссылается на существующий элемент, а `aria-expanded` сообщает
          состояние (тот же приём, что в `AuditEntry`). */}
      <div
        id={historyId}
        hidden={!isExpanded}
        className="flex flex-col gap-3 border-t px-4 py-4 sm:px-5"
      >
        {chat.isHistoryLoading ? (
          <div aria-busy="true" className="flex flex-col gap-2">
            <p role="status" className="sr-only">
              {t('Загружаем историю обращений…')}
            </p>
            <Skeleton className="h-20 rounded-lg" aria-hidden />
            <Skeleton className="h-20 rounded-lg" aria-hidden />
          </div>
        ) : chat.historyError !== null ? (
          <div className="flex flex-col items-center gap-3 py-4 text-center">
            <p role="alert" className="text-sm text-muted-foreground">
              {chat.historyError}
            </p>
            <Button
              size="sm"
              variant="outline"
              className="h-11 sm:h-9"
              onClick={chat.retryHistory}
            >
              {t('Повторить')}
            </Button>
          </div>
        ) : chat.history.length === 0 ? (
          <p className="text-sm text-muted-foreground">
            {t('Закрытых обращений пока нет.')}
          </p>
        ) : (
          <>
            <ul className="flex flex-col gap-2">
              {chat.history.map((item) => (
                <li key={item.id}>
                  <HistoryRow
                    item={item}
                    isSelected={chat.selectedId === item.id}
                    onSelect={chat.selectRequest}
                  />
                </li>
              ))}
            </ul>

            {chat.historyMoreError !== null && (
              <p role="alert" className="text-sm text-destructive">
                {chat.historyMoreError}
              </p>
            )}

            {chat.historyNextCursor !== null && (
              <div className="flex justify-center">
                <Button
                  type="button"
                  variant="outline"
                  className="h-11 sm:h-9"
                  disabled={chat.isHistoryLoadingMore}
                  aria-busy={chat.isHistoryLoadingMore}
                  onClick={chat.loadMoreHistory}
                >
                  {chat.isHistoryLoadingMore && (
                    <Loader2
                      data-icon="inline-start"
                      aria-hidden
                      className="animate-spin"
                    />
                  )}
                  {chat.historyMoreError !== null
                    ? t('Повторить')
                    : t('Показать ещё')}
                </Button>
              </div>
            )}
          </>
        )}
      </div>
    </section>
  )
}

/** Одна строка истории: кнопка открывает закрытое обращение для чтения. */
function HistoryRow({
  item,
  isSelected,
  onSelect,
}: {
  item: SupportRequestSummary
  isSelected: boolean
  onSelect: (id: string) => void
}) {
  const { t } = useI18n()

  return (
    <button
      type="button"
      aria-current={isSelected ? 'true' : undefined}
      className={cn(
        HISTORY_ROW_CLASSES,
        isSelected
          ? 'border-foreground bg-muted/40'
          : 'border-border'
      )}
      onClick={() => {
        onSelect(item.id)
      }}
    >
      <span className="flex flex-wrap items-center gap-1.5">
        <Badge variant="secondary">{t(SUPPORT_TOPIC_LABELS[item.topic])}</Badge>
        <Badge variant="outline">
          {t(SUPPORT_REQUESTER_STATUS_LABELS[item.status])}
        </Badge>
      </span>
      <span className="flex flex-wrap gap-x-3 gap-y-0.5 text-xs text-muted-foreground">
        <span>
          {t('Создано {date}', {
            date: formatShortDateTime(item.createdAt),
          })}
        </span>
        <span>
          {t('Обновлено {date}', {
            date: formatShortDateTime(item.lastMessageAt),
          })}
        </span>
      </span>
      <span className="line-clamp-2 text-sm break-words text-foreground">
        <span className="text-muted-foreground">
          {item.lastMessageSender === 'Operator'
            ? t('Поддержка')
            : t('Вы')}
          {': '}
        </span>
        {item.lastMessagePreview}
      </span>
    </button>
  )
}
