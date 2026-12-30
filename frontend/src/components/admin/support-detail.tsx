import {
  useEffect,
  useRef,
  useState,
  type FormEvent,
  type KeyboardEvent,
  type RefObject,
} from 'react'
import { Circle, Loader2, Send, TriangleAlert } from 'lucide-react'

import { SupportCustomerContext } from '@/components/admin/support-customer-context'
import { SupportStatusBadge } from '@/components/admin/support-list'
import { Button } from '@/components/ui/button'
import { DialogTitle } from '@/components/ui/dialog'
import { Label } from '@/components/ui/label'
import { Skeleton } from '@/components/ui/skeleton'
import { Textarea } from '@/components/ui/textarea'
import type { AdminSupportRequestDetailStatus } from '@/hooks/use-admin-support-request'
import { useI18n } from '@/i18n'
import {
  ADMIN_SUPPORT_MESSAGE_MAX_LENGTH,
  ADMIN_SUPPORT_REPLY_TEMPLATES,
  closeAdminSupportRequest,
  describeAdminSupportActionError,
  generateClientMessageId,
  getAdminSupportCustomerName,
  isAdminSupportUnauthorized,
  reopenAdminSupportRequest,
  sendAdminSupportReply,
  shouldReloadAdminSupportAfterError,
  canRetryAdminSupportReply,
  type AdminSupportMessage,
  type AdminSupportReplyTemplate,
  type AdminSupportRequestDetail,
} from '@/lib/admin-support'
import { notifyAdminQueuesChanged } from '@/lib/admin-queues'
import { SUPPORT_TOPIC_LABELS } from '@/lib/admin-support'
import { formatShortDateTime } from '@/lib/format'
import { cn } from '@/lib/utils'

/**
 * Карточка обращения: шапка, лента, контекст клиента, ответ и закрытие.
 *
 * Черновик ответа — локальное состояние формы: тихий опрос меняет только проп
 * `request`, поэтому введённый текст, фокус и позиция курсора сохраняются.
 * `clientMessageId` генерируется один раз на попытку и переиспользуется при
 * повторе после сети/429; успешная отправка очищает поле и даёт новый id.
 *
 * Закрытие и переоткрытие — обратимые операции оператора (без диалога): после
 * успеха объявляем результат через `role="status"` и возвращаем фокус на
 * заголовок, а `409`/`404` заставляют перечитать карточку.
 */
export function SupportDetail({
  request,
  headingRef,
  onReload,
  onRequiresSignIn,
  onActingChange,
}: {
  request: AdminSupportRequestDetail
  headingRef: RefObject<HTMLHeadingElement | null>
  /** Перечитать карточку и список: статус в строке очереди уже устарел. */
  onReload: () => void
  onRequiresSignIn: () => void
  /** Экран приостанавливает опрос, пока идёт ответ или закрытие. */
  onActingChange?: (isActing: boolean) => void
}) {
  const { t } = useI18n()
  const textareaRef = useRef<HTMLTextAreaElement>(null)
  const clientMessageIdRef = useRef<string | null>(null)
  const [draft, setDraft] = useState('')
  const [sending, setSending] = useState(false)
  const [replyError, setReplyError] = useState<string | null>(null)
  const [actionPending, setActionPending] = useState<'close' | 'reopen' | null>(
    null
  )
  const [actionError, setActionError] = useState<string | null>(null)
  const [announcement, setAnnouncement] = useState<string | null>(null)

  const isClosed = request.status === 'Closed'
  const isBusy = sending || actionPending !== null
  const canSend = !isClosed && draft.trim() !== '' && !isBusy
  const customerName = getAdminSupportCustomerName(request.customer)
  const isBarberRequester = request.customer.role === 'Barber'

  async function submitReply(): Promise<void> {
    if (!canSend) {
      return
    }

    const clientMessageId =
      clientMessageIdRef.current ?? generateClientMessageId()
    clientMessageIdRef.current = clientMessageId

    setSending(true)
    setReplyError(null)
    setAnnouncement(null)
    onActingChange?.(true)

    try {
      await sendAdminSupportReply(request.id, {
        body: draft.trim(),
        clientMessageId,
      })
      clientMessageIdRef.current = null
      setDraft('')
      setAnnouncement(t('Ответ отправлен.'))
      // Ответ меняет статус обращения и счётчик «ждут ответа» в сводке.
      notifyAdminQueuesChanged()
      onReload()
      window.requestAnimationFrame(() => textareaRef.current?.focus())
    } catch (cause) {
      if (isAdminSupportUnauthorized(cause)) {
        onRequiresSignIn()
        return
      }

      if (!canRetryAdminSupportReply(cause)) {
        clientMessageIdRef.current = null
      }

      setReplyError(
        describeAdminSupportActionError(
          cause,
          t('Не удалось отправить ответ. Попробуйте ещё раз.')
        )
      )

      if (shouldReloadAdminSupportAfterError(cause)) {
        onReload()
      }
    } finally {
      setSending(false)
      onActingChange?.(false)
    }
  }

  async function runAction(kind: 'close' | 'reopen'): Promise<void> {
    if (isBusy) {
      return
    }

    setActionPending(kind)
    setActionError(null)
    setAnnouncement(null)
    onActingChange?.(true)

    try {
      if (kind === 'close') {
        await closeAdminSupportRequest(request.id)
      } else {
        await reopenAdminSupportRequest(request.id)
      }

      setAnnouncement(
        kind === 'close'
          ? t('Обращение закрыто.')
          : t('Обращение переоткрыто.')
      )
      notifyAdminQueuesChanged()
      onReload()

      // Кнопка меняет действие и статус: фокус возвращаем на заголовок карточки.
      window.requestAnimationFrame(() => headingRef.current?.focus())
    } catch (cause) {
      if (isAdminSupportUnauthorized(cause)) {
        onRequiresSignIn()
        return
      }

      setActionError(
        describeAdminSupportActionError(
          cause,
          kind === 'close'
            ? t('Не удалось закрыть обращение. Попробуйте ещё раз.')
            : t('Не удалось переоткрыть обращение. Попробуйте ещё раз.')
        )
      )

      if (shouldReloadAdminSupportAfterError(cause)) {
        onReload()
      }
    } finally {
      setActionPending(null)
      onActingChange?.(false)
    }
  }

  /**
   * Вставка шаблона в поле: дописываем к черновику, не отправляя сообщение.
   * Фокус и курсор остаются в конце текста, чтобы оператор дописал детали.
   */
  function insertTemplate(template: AdminSupportReplyTemplate): void {
    if (isClosed || isBusy) {
      return
    }

    setDraft((current) => {
      const base = current.trim() === '' ? '' : `${current}\n`
      const next = `${base}${t(template.text)}`

      return next.length > ADMIN_SUPPORT_MESSAGE_MAX_LENGTH
        ? next.slice(0, ADMIN_SUPPORT_MESSAGE_MAX_LENGTH)
        : next
    })
    setReplyError(null)

    window.requestAnimationFrame(() => {
      const textarea = textareaRef.current

      if (textarea === null) {
        return
      }

      textarea.focus()
      textarea.setSelectionRange(textarea.value.length, textarea.value.length)
    })
  }

  function handleSubmit(event: FormEvent<HTMLFormElement>): void {
    event.preventDefault()

    if (!canSend) {
      return
    }

    void submitReply()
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

    if (!canSend) {
      return
    }

    void submitReply()
  }

  const replyDescribedBy = [
    replyError !== null ? 'support-reply-error' : null,
    isClosed ? 'support-reply-closed' : null,
  ]
    .filter((id): id is string => id !== null)
    .join(' ')

  return (
    <section
      id="support-detail"
      aria-labelledby="support-detail-title"
      aria-busy={isBusy}
      className="min-w-0"
    >
      <div className="flex min-w-0 flex-col gap-5 p-4 sm:p-5">
        {/* Справа место под крестик диалога: он лежит поверх содержимого. */}
        <div className="flex flex-wrap items-start justify-between gap-x-4 gap-y-2 pr-8">
          <div className="min-w-0 grow basis-52 space-y-1.5">
            <DialogTitle
              id="support-detail-title"
              ref={headingRef}
              tabIndex={-1}
              className="scroll-mt-20 font-heading text-xl leading-tight font-semibold tracking-tight break-words"
            >
              {customerName}
            </DialogTitle>
            <div className="flex min-w-0 flex-wrap items-center gap-x-2 gap-y-1 text-sm">
              <p className="min-w-0 break-all text-muted-foreground">
                {request.customer.email}
              </p>
              <span className="inline-flex h-5 items-center rounded-4xl border border-transparent bg-secondary px-2 py-0.5 text-xs font-medium text-secondary-foreground">
                {t(SUPPORT_TOPIC_LABELS[request.topic])}
              </span>
              <span className="text-xs text-muted-foreground">
                {t('Создано {date}', {
                  date: formatShortDateTime(request.createdAt),
                })}
              </span>
            </div>
          </div>

          <SupportStatusBadge status={request.status} />
        </div>

        {announcement !== null && (
          <p
            role="status"
            className="rounded-lg border bg-muted/50 px-3 py-2 text-sm"
          >
            {announcement}
          </p>
        )}

        <div className="grid min-w-0 gap-5 lg:grid-cols-[minmax(0,1fr)_22rem] xl:grid-cols-[minmax(0,1fr)_26rem]">
          <div className="flex min-w-0 flex-col gap-5">
            <Thread
              request={request}
              customerName={customerName}
              isBarberRequester={isBarberRequester}
            />

            <section
              aria-labelledby="support-reply-heading"
              className="min-w-0 space-y-3 border-t pt-4"
            >
              <h3 id="support-reply-heading" className="text-sm font-medium">
                {isBarberRequester
                  ? t('Ответ мастеру')
                  : t('Ответ клиенту')}
              </h3>

              <div
                role="group"
                aria-label={t('Шаблоны ответа')}
                className="flex flex-wrap gap-1.5"
              >
                {ADMIN_SUPPORT_REPLY_TEMPLATES.map((template) => (
                  <Button
                    key={template.id}
                    type="button"
                    variant="outline"
                    size="sm"
                    className="h-11 sm:h-8"
                    disabled={isClosed || isBusy}
                    onClick={() => insertTemplate(template)}
                  >
                    {t(template.label)}
                  </Button>
                ))}
              </div>

              <form className="space-y-2" noValidate onSubmit={handleSubmit}>
                <Label htmlFor="support-reply">{t('Ваш ответ')}</Label>
                <Textarea
                  ref={textareaRef}
                  id="support-reply"
                  name="reply"
                  rows={3}
                  value={draft}
                  maxLength={ADMIN_SUPPORT_MESSAGE_MAX_LENGTH}
                  disabled={isClosed}
                  placeholder={
                    isBarberRequester
                      ? t('Напишите ответ мастеру…')
                      : t('Напишите ответ клиенту…')
                  }
                  aria-invalid={replyError !== null ? true : undefined}
                  aria-describedby={
                    replyDescribedBy === '' ? undefined : replyDescribedBy
                  }
                  onChange={(event) => {
                    setDraft(event.target.value)
                    setReplyError(null)
                  }}
                  onKeyDown={handleKeyDown}
                />

                {replyError !== null && (
                  <p
                    id="support-reply-error"
                    role="alert"
                    className="flex items-start gap-2 text-sm text-destructive"
                  >
                    <TriangleAlert
                      className="mt-0.5 size-4 shrink-0"
                      aria-hidden
                    />
                    {replyError}
                  </p>
                )}

                {isClosed && (
                  <p
                    id="support-reply-closed"
                    className="text-xs text-muted-foreground"
                  >
                    {t('Обращение закрыто. Переоткройте, чтобы ответить.')}
                  </p>
                )}

                <div className="flex flex-wrap items-center justify-end gap-2">
                  {replyError !== null && canSend && (
                    <Button
                      type="button"
                      variant="outline"
                      className="h-11 sm:h-9"
                      onClick={() => {
                        void submitReply()
                      }}
                    >
                      {t('Повторить')}
                    </Button>
                  )}
                  <Button
                    type="submit"
                    disabled={!canSend}
                    aria-busy={sending}
                    className="h-11 w-full sm:h-9 sm:w-auto"
                  >
                    {sending ? (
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
            </section>
          </div>

          <div className="flex min-w-0 flex-col gap-5">
            <SupportCustomerContext
              customer={request.customer}
              recentBookings={request.recentBookings}
            />

            <section
              aria-labelledby="support-actions-heading"
              className="min-w-0 space-y-3 border-t pt-4"
            >
              <div className="flex flex-wrap items-center justify-between gap-2">
                <h3 id="support-actions-heading" className="text-sm font-medium">
                  {t('Действия')}
                </h3>

                {isClosed ? (
                  <Button
                    variant="outline"
                    className="h-11 sm:h-9"
                    disabled={isBusy}
                    aria-busy={actionPending === 'reopen'}
                    onClick={() => {
                      void runAction('reopen')
                    }}
                  >
                    {t('Переоткрыть')}
                  </Button>
                ) : (
                  <Button
                    variant="outline"
                    className="h-11 sm:h-9"
                    disabled={isBusy}
                    aria-busy={actionPending === 'close'}
                    onClick={() => {
                      void runAction('close')
                    }}
                  >
                    {t('Закрыть обращение')}
                  </Button>
                )}
              </div>

              {actionError !== null && (
                <p
                  role="alert"
                  className="flex items-start gap-2 text-sm text-destructive"
                >
                  <TriangleAlert
                    className="mt-0.5 size-4 shrink-0"
                    aria-hidden
                  />
                  {actionError}
                </p>
              )}

              <p className="text-xs text-muted-foreground">
                {isBarberRequester
                  ? t(
                      'Закрытое обращение не принимает сообщения. Переоткройте, чтобы ответить, или мастер начнёт новое.'
                    )
                  : t(
                      'Закрытое обращение не принимает сообщения. Переоткройте, чтобы ответить, или клиент начнёт новое.'
                    )}
              </p>
            </section>
          </div>
        </div>
      </div>
    </section>
  )
}

/**
 * Лента сообщений: клиент слева, оператор справа с именем автора.
 *
 * `role="log"` с `aria-live="polite"` объявляет новые сообщения; после появления
 * сообщения лента прокручивается вниз. Прокрутка не трогает поле ответа.
 */
function Thread({
  request,
  customerName,
  isBarberRequester,
}: {
  request: AdminSupportRequestDetail
  customerName: string
  isBarberRequester: boolean
}) {
  const { t } = useI18n()
  const logRef = useRef<HTMLDivElement>(null)
  const lastMessageId = request.messages.at(-1)?.id ?? null

  useEffect(() => {
    const log = logRef.current

    if (log !== null) {
      log.scrollTop = log.scrollHeight
    }
  }, [request.id, lastMessageId])

  return (
    <div
      ref={logRef}
      role="log"
      aria-live="polite"
      aria-label={t('Переписка с поддержкой')}
      tabIndex={0}
      className="flex h-64 flex-col gap-3 overflow-y-auto rounded-lg border bg-muted/20 px-3 py-3 outline-none focus-visible:ring-3 focus-visible:ring-ring/50 sm:h-72 lg:h-[clamp(12rem,calc(100svh-31rem),34rem)]"
    >
      {request.messages.length === 0 ? (
        <p className="text-sm text-muted-foreground">
          {t('Сообщений пока нет.')}
        </p>
      ) : (
        <ol className="flex flex-col gap-3">
          {request.messages.map((message) => (
            <MessageBubble
              key={message.id}
              message={message}
              customerName={customerName}
              isBarberRequester={isBarberRequester}
            />
          ))}
        </ol>
      )}
    </div>
  )
}

/** Сообщение: клиент слева в приглушённом, оператор справа в основном цвете. */
function MessageBubble({
  message,
  customerName,
  isBarberRequester,
}: {
  message: AdminSupportMessage
  customerName: string
  isBarberRequester: boolean
}) {
  const { t } = useI18n()
  const isCustomer = message.sender === 'Customer'
  const authorName =
    message.author === null
      ? null
      : message.author.fullName.trim() === ''
        ? message.author.email
        : message.author.fullName

  return (
    <li
      className={cn(
        'flex min-w-0',
        isCustomer ? 'justify-start' : 'justify-end'
      )}
    >
      <div
        className={cn(
          'flex max-w-[85%] min-w-0 flex-col gap-1 rounded-xl px-3 py-2 text-sm',
          isCustomer
            ? 'bg-muted text-foreground'
            : 'bg-primary text-primary-foreground'
        )}
      >
        <span
          className={cn(
            'text-xs font-medium break-words',
            isCustomer ? 'text-muted-foreground' : 'text-primary-foreground'
          )}
        >
          {isCustomer
            ? isBarberRequester
              ? t('Мастер: {name}', { name: customerName })
              : t('Клиент: {name}', { name: customerName })
            : authorName === null
              ? t('Оператор')
              : t('Оператор: {name}', { name: authorName })}
        </span>
        <p className="break-words whitespace-pre-wrap">{message.body}</p>
        <time
          dateTime={message.createdAt}
          className={cn(
            'text-xs tabular-nums',
            isCustomer ? 'text-muted-foreground' : 'text-primary-foreground'
          )}
        >
          {formatShortDateTime(message.createdAt)}
        </time>
      </div>
    </li>
  )
}

/** Состояние карточки в диалоге: загрузка, ошибка или потерянное обращение. */
export function SupportDetailState({
  status,
  error,
  onRetry,
  onBack,
}: {
  status: AdminSupportRequestDetailStatus
  error: string | null
  onRetry: () => void
  onBack: () => void
}) {
  const { t } = useI18n()

  if (status === 'notFound') {
    return (
      <div className="flex min-h-64 flex-col items-center justify-center gap-3 rounded-xl border border-dashed px-6 py-10 text-center">
        <div className="flex size-10 items-center justify-center rounded-full bg-muted">
          <Circle className="size-4 text-muted-foreground" aria-hidden />
        </div>
        <div className="space-y-1">
          <p className="font-medium">{t('Обращение не найдено.')}</p>
          <p className="mx-auto max-w-sm text-sm text-muted-foreground">
            {t(
              'Возможно, ссылка устарела. Вернитесь к списку — он покажет актуальные обращения.'
            )}
          </p>
        </div>
        <Button
          size="sm"
          variant="outline"
          className="h-11 sm:h-7"
          onClick={onBack}
        >
          {t('К списку')}
        </Button>
      </div>
    )
  }

  if (status === 'error') {
    return (
      <div className="flex min-h-64 flex-col items-center justify-center gap-3 rounded-xl border border-dashed px-6 py-10 text-center">
        <div className="flex size-10 items-center justify-center rounded-full bg-destructive/10">
          <TriangleAlert className="size-4 text-destructive" aria-hidden />
        </div>
        <div className="space-y-1">
          <p className="font-medium">{t('Не удалось загрузить обращение')}</p>
          <p
            role="alert"
            className="mx-auto max-w-sm text-sm text-muted-foreground"
          >
            {error ?? t('Попробуйте ещё раз.')}
          </p>
        </div>
        <Button
          size="sm"
          variant="outline"
          className="h-11 sm:h-7"
          onClick={onRetry}
        >
          {t('Повторить')}
        </Button>
      </div>
    )
  }

  return (
    <div className="space-y-3" aria-busy="true">
      <p role="status" className="sr-only">
        {t('Загружаем обращение…')}
      </p>
      <Skeleton className="h-12 w-40" aria-hidden />
      <Skeleton className="h-6 w-60" aria-hidden />
      <Skeleton className="h-64 rounded-xl" aria-hidden />
    </div>
  )
}
