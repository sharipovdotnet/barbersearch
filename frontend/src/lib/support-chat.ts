/**
 * Чат поддержки: типы сообщений и выбор темы автоответа.
 *
 * Модуль сознательно без сети и без стора: экран сам хранит сообщения, а сюда
 * приходит только текст пользователя. Автоответ — заглушка до подключения
 * операторов, поэтому тема подбирается по ключевым словам, а не по смыслу.
 */

/** Кто написал сообщение: клиент или поддержка. */
export type SupportSender = 'user' | 'support'

/** Сообщение чата: текст и момент отправки в миллисекундах эпохи. */
export interface SupportMessage {
  id: string
  sender: SupportSender
  text: string
  createdAt: number
}

/** Тема заготовленного ответа поддержки. */
export type SupportReplyTopic =
  | 'greeting'
  | 'booking'
  | 'payment'
  | 'account'
  | 'thanks'
  | 'general'

/** Предел длины сообщения: длиннее в поле ввода не набрать. */
export const SUPPORT_MESSAGE_MAX_LENGTH = 2000

/**
 * Ключевые слова темы.
 *
 * Проверка идёт по началу слова, а не по подстроке: «hi» не должен срабатывать
 * на «this», а «запис-» — на середину чужого слова. Поэтому «цен-» ловит «цена»
 * и «цену», а «ответ» не притворяется приветствием.
 */
type TopicKeywords = readonly string[]

/** Слова тем в порядке приоритета: от самого частного к общему. */
const TOPIC_KEYWORDS: readonly (readonly [SupportReplyTopic, TopicKeywords])[] = [
  [
    'thanks',
    ['спасибо', 'благодар', 'thanks', 'thank you'],
  ],
  [
    'booking',
    [
      'запис',
      'брон',
      'перенес',
      'отмен',
      'booking',
      'appointment',
      'reschedul',
      'cancel',
    ],
  ],
  [
    'payment',
    [
      'оплат',
      'платеж',
      'платёж',
      'цен',
      'стоим',
      'стоит',
      'деньг',
      'денег',
      'price',
      'cost',
      'payment',
      'pay',
    ],
  ],
  [
    'account',
    [
      'парол',
      'вход',
      'войт',
      'email',
      'почт',
      'регистрац',
      'аккаунт',
      'логин',
      'password',
      'sign in',
      'login',
      'account',
      'verif',
      'подтверд',
      'подтвержд',
    ],
  ],
  [
    'greeting',
    ['привет', 'здравств', 'добрый', 'hello', 'hi'],
  ],
]

/** Экранирует спецсимволы regex, чтобы ключевые слова оставались буквами. */
function escapeRegExp(value: string): string {
  return value.replace(/[.*+?^${}()|[\]\\]/g, '\\$&')
}

/**
 * Ключевое слово стоит в начале слова.
 *
 * Граница — не буква и не цифра: знаки препинания и пробелы подходят, а
 * продолжение слова допускается («записаться», «payments»).
 */
function startsWord(text: string, keyword: string): boolean {
  return new RegExp(`(?<![\\p{L}\\p{N}])${escapeRegExp(keyword)}`, 'iu').test(
    text
  )
}

/**
 * Тема автоответа по сообщению пользователя.
 *
 * Текст обрезается по краям и приводится к нижнему регистру, поэтому регистр и
 * лишние пробелы на результат не влияют. Пустое сообщение — всегда `general`.
 * Приоритет тем: `thanks` > `booking` > `payment` > `account` > `greeting` >
 * `general`. Поэтому «сколько стоит запись» — вопрос о записи, а не о цене.
 */
export function supportReplyTopic(text: string): SupportReplyTopic {
  const normalized = text.trim().toLowerCase()

  if (normalized === '') {
    return 'general'
  }

  for (const [topic, keywords] of TOPIC_KEYWORDS) {
    if (keywords.some((keyword) => startsWord(normalized, keyword))) {
      return topic
    }
  }

  return 'general'
}
