import {
  useEffect,
  useRef,
  useState,
  type FormEvent,
  type KeyboardEvent,
} from 'react'
import { LifeBuoy, Send } from 'lucide-react'

import { Button, buttonVariants } from '@/components/ui/button'
import { Label } from '@/components/ui/label'
import { Textarea } from '@/components/ui/textarea'
import { useI18n, type I18nContextValue } from '@/i18n'
import { formatClockTime } from '@/lib/format'
import {
  SUPPORT_MESSAGE_MAX_LENGTH,
  supportReplyTopic,
  type SupportMessage,
  type SupportReplyTopic,
  type SupportSender,
} from '@/lib/support-chat'
import { cn } from '@/lib/utils'

/**
 * Чат с поддержкой в кабинете.
 *
 * Это заготовка до подключения операторов: переписка живёт только в состоянии
 * компонента (ни `localStorage`, ни сеть — сообщения могут содержать личные данные),
 * а ответ подбирается по теме ключевых слов через `supportReplyTopic`. Каждое
 * сообщение получает свой таймер, поэтому быстрые отправки не теряют ответы, а
 * таймеры чистятся при размонтировании — иначе состояние обновилось бы после
 * ухода со страницы.
 */

/** Задержка автоответа: «Поддержка печатает…» успевает появиться и исчезнуть. */
const SUPPORT_REPLY_DELAY_MS = 650

/** Частые вопросы: нажатие отправляет фразу сразу, без набора вручную. */
const QUICK_REPLIES = [
  'Не могу отменить запись',
  'Не приходит письмо',
  'Как изменить пароль',
] as const

/** Счётчик id сообщений: ключи списка стабильны на протяжении жизни экрана. */
let messageSequence = 0

function createMessage(sender: SupportSender, text: string): SupportMessage {
  messageSequence += 1

  return {
    id: `support-message-${messageSequence}`,
    sender,
    text,
    createdAt: Date.now(),
  }
}

/**
 * Текст автоответа по теме.
 *
 * Ключи — русские исходные строки, поэтому `t()` вызывается здесь, в момент
 * ответа: переключение языка на открытом экране меняет и новые ответы. Старые
 * сообщения остаются на языке отправки: это уже история переписки.
 */
function supportReplyText(
  topic: SupportReplyTopic,
  t: I18nContextValue['t']
): string {
  switch (topic) {
    case 'greeting':
      return t(
        'Здравствуйте! Чем помочь? Могу подсказать по записям, оплате и входу в аккаунт.'
      )
    case 'booking':
      return t(
        'Записи, перенос и отмена доступны в разделе «Записи». Откройте нужный визит и выберите действие; если кнопки отмены нет, до визита осталось слишком мало времени.'
      )
    case 'payment':
      return t(
        'Оплата проходит в салоне после визита. Цена и длительность услуги видны в карточке мастера и в «Записях».'
      )
    case 'account':
      return t(
        'Для входа нужны email и пароль. Если пароль забыт, восстановите его на странице входа, а подтверждение адреса — в разделе «Безопасность».'
      )
    case 'thanks':
      return t('Пожалуйста! Если появятся ещё вопросы — напишите здесь.')
    default:
      return t(
        'Спасибо, сообщение принято. Опишите ситуацию подробнее — например, что вы делали и что пошло не так, — и я помогу разобраться.'
      )
  }
}

/** Одно сообщение: поддержка слева в приглушённом пузыре, пользователь справа в основном. */
function SupportBubble({ message }: { message: SupportMessage }) {
  const { t } = useI18n()
  const isUser = message.sender === 'user'
  const createdAt = new Date(message.createdAt)

  return (
    <li className={cn('flex min-w-0', isUser ? 'justify-end' : 'justify-start')}>
      <div
        className={cn(
          'flex max-w-[85%] min-w-0 flex-col gap-1 rounded-xl px-3 py-2 text-sm',
          isUser
            ? 'bg-primary text-primary-foreground'
            : 'bg-muted text-foreground'
        )}
      >
        <span className="sr-only">{isUser ? t('Вы') : t('Поддержка')}</span>
        <p className="break-words whitespace-pre-wrap">{message.text}</p>
        <time
          dateTime={createdAt.toISOString()}
          className={cn(
            'text-xs',
            isUser ? 'text-primary-foreground/80' : 'text-muted-foreground'
          )}
        >
          {formatClockTime(createdAt)}
        </time>
      </div>
    </li>
  )
}

/** Экран «Поддержка»: переписка, быстрые вопросы и поле ввода. */
export function SupportChat() {
  const { t } = useI18n()
  const [messages, setMessages] = useState<SupportMessage[]>(() => [
    createMessage(
      'support',
      t(
        'Здравствуйте! Я поддержка Klipp. Расскажите, что случилось: помогу с записями, оплатой и входом в аккаунт.'
      )
    ),
  ])
  const [draft, setDraft] = useState('')
  /** Сколько ответов ждёт своего таймера: пока больше нуля, виден статус «печатает…». */
  const [pendingReplies, setPendingReplies] = useState(0)

  const timersRef = useRef<Set<number>>(new Set())
  const logRef = useRef<HTMLDivElement>(null)
  const textareaRef = useRef<HTMLTextAreaElement>(null)

  // Таймеры принадлежат экрану: ушли со страницы — ни один ответ не должен
  // попытаться обновить состояние уже размонтированного компонента.
  useEffect(() => {
    const timers = timersRef.current

    return () => {
      for (const timer of timers) {
        window.clearTimeout(timer)
      }

      timers.clear()
    }
  }, [])

  // Лента растёт снизу: после нового сообщения или статуса прокручиваем к концу.
  useEffect(() => {
    const log = logRef.current

    if (log) {
      log.scrollTop = log.scrollHeight
    }
  }, [messages, pendingReplies])

  function appendMessage(sender: SupportSender, text: string) {
    const message = createMessage(sender, text)

    setMessages((current) => [...current, message])
  }

  /** Каждому сообщению — свой таймер: быстрая серия не склеивается в один ответ. */
  function scheduleReply(text: string) {
    const topic = supportReplyTopic(text)

    setPendingReplies((count) => count + 1)

    const timer = window.setTimeout(() => {
      timersRef.current.delete(timer)
      setPendingReplies((count) => Math.max(0, count - 1))
      appendMessage('support', supportReplyText(topic, t))
    }, SUPPORT_REPLY_DELAY_MS)

    timersRef.current.add(timer)
  }

  function send(rawText: string) {
    const text = rawText.trim()

    if (text === '') {
      return
    }

    appendMessage('user', text)
    scheduleReply(text)
  }

  function submitDraft() {
    if (draft.trim() === '') {
      return
    }

    send(draft)
    setDraft('')
    textareaRef.current?.focus()
  }

  function handleSubmit(event: FormEvent<HTMLFormElement>) {
    event.preventDefault()
    submitDraft()
  }

  function handleKeyDown(event: KeyboardEvent<HTMLTextAreaElement>) {
    // IME-подтверждение состава не должно отправлять сообщение; Shift+Enter
    // оставляем textarea, чтобы вставить перенос строки.
    if (
      event.key !== 'Enter' ||
      event.shiftKey ||
      event.nativeEvent.isComposing
    ) {
      return
    }

    event.preventDefault()
    submitDraft()
  }

  const isSendDisabled = draft.trim() === ''

  return (
    <section
      aria-labelledby="support-chat-title"
      className="rounded-xl border bg-card text-card-foreground"
    >
      <header className="flex flex-col gap-1 border-b px-4 py-3 sm:px-5">
        <h2
          id="support-chat-title"
          className="flex items-center gap-2 font-heading text-base font-semibold tracking-tight"
        >
          <LifeBuoy className="size-4 shrink-0 text-muted-foreground" aria-hidden />
          {t('Чат с поддержкой')}
        </h2>
        <p className="text-sm text-muted-foreground">
          {t('Опишите вопрос — ответ появится здесь.')}
        </p>
      </header>

      <div
        ref={logRef}
        role="log"
        aria-live="polite"
        aria-label={t('Переписка с поддержкой')}
        tabIndex={0}
        className="flex h-80 flex-col gap-3 overflow-y-auto px-4 py-4 outline-none focus-visible:ring-3 focus-visible:ring-ring/50 sm:h-96 sm:px-5"
      >
        <ol className="flex flex-col gap-3">
          {messages.map((message) => (
            <SupportBubble key={message.id} message={message} />
          ))}
        </ol>

        {pendingReplies > 0 && (
          <div className="flex min-w-0 justify-start">
            <div className="flex max-w-[85%] flex-col rounded-xl bg-muted px-3 py-2 text-sm text-muted-foreground">
              <span className="sr-only">{t('Поддержка')}</span>
              <p>{t('Поддержка печатает…')}</p>
            </div>
          </div>
        )}
      </div>

      <div className="border-t px-4 py-3 sm:px-5">
        <div className="flex flex-wrap gap-2">
          {QUICK_REPLIES.map((suggestion) => (
            <button
              key={suggestion}
              type="button"
              className={cn(
                buttonVariants({ variant: 'outline', size: 'sm' }),
                'h-11 max-w-full whitespace-normal px-3 sm:h-9'
              )}
              onClick={() => {
                send(t(suggestion))
              }}
            >
              {t(suggestion)}
            </button>
          ))}
        </div>

        <form
          className="mt-3 flex flex-col gap-2"
          noValidate
          onSubmit={handleSubmit}
        >
          <Label htmlFor="support-message">{t('Ваше сообщение')}</Label>
          <Textarea
            ref={textareaRef}
            id="support-message"
            name="message"
            rows={2}
            value={draft}
            maxLength={SUPPORT_MESSAGE_MAX_LENGTH}
            placeholder={t('Напишите сообщение…')}
            onChange={(event) => {
              setDraft(event.target.value)
            }}
            onKeyDown={handleKeyDown}
          />
          <div className="flex justify-end">
            <Button
              type="submit"
              disabled={isSendDisabled}
              className="h-11 w-full sm:h-9 sm:w-auto"
            >
              <Send data-icon="inline-end" aria-hidden />
              {t('Отправить')}
            </Button>
          </div>
        </form>
      </div>
    </section>
  )
}
