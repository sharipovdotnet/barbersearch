import { describe, expect, it } from 'vitest'

import {
  SUPPORT_MESSAGE_MAX_LENGTH,
  supportReplyTopic,
  type SupportReplyTopic,
} from '@/lib/support-chat'

/**
 * Чат поддержки — выбор темы автоответа.
 *
 * Проверяем оба языка, приоритет тем и границы слов: «hi» не должен ловиться
 * внутри «this», а «цен-» — внутри чужого слова.
 */

describe('support-chat', () => {
  it('держит предел длины сообщения', () => {
    expect(SUPPORT_MESSAGE_MAX_LENGTH).toBe(2000)
  })

  it('узнаёт благодарность по-русски и по-английски', () => {
    expect(supportReplyTopic('Спасибо!')).toBe('thanks')
    expect(supportReplyTopic('Благодарю за помощь')).toBe('thanks')
    expect(supportReplyTopic('thanks a lot')).toBe('thanks')
    expect(supportReplyTopic('Thank you so much')).toBe('thanks')
  })

  it('узнаёт вопросы о записи по-русски и по-английски', () => {
    expect(supportReplyTopic('Как записаться к мастеру?')).toBe('booking')
    expect(supportReplyTopic('Нужна бронь на завтра')).toBe('booking')
    expect(supportReplyTopic('Можно перенести визит?')).toBe('booking')
    expect(supportReplyTopic('Хочу отменить запись')).toBe('booking')
    expect(supportReplyTopic('I need a booking')).toBe('booking')
    expect(supportReplyTopic('Change my appointment')).toBe('booking')
    expect(supportReplyTopic('Please reschedule me')).toBe('booking')
    expect(supportReplyTopic('I want to cancel')).toBe('booking')
  })

  it('узнаёт вопросы об оплате по-русски и по-английски', () => {
    expect(supportReplyTopic('Как оплатить визит?')).toBe('payment')
    expect(supportReplyTopic('Платёж не прошёл')).toBe('payment')
    expect(supportReplyTopic('Платеж завис')).toBe('payment')
    expect(supportReplyTopic('Какая цена стрижки?')).toBe('payment')
    expect(supportReplyTopic('Сколько стоит услуга?')).toBe('payment')
    expect(supportReplyTopic('Не хватает денег')).toBe('payment')
    expect(supportReplyTopic('What is the price?')).toBe('payment')
    expect(supportReplyTopic('What is the cost?')).toBe('payment')
    expect(supportReplyTopic('Payment failed')).toBe('payment')
    expect(supportReplyTopic('I cannot pay')).toBe('payment')
  })

  it('узнаёт вопросы об аккаунте по-русски и по-английски', () => {
    expect(supportReplyTopic('Забыл пароль')).toBe('account')
    expect(supportReplyTopic('Вход не работает')).toBe('account')
    expect(supportReplyTopic('Не получается войти')).toBe('account')
    expect(supportReplyTopic('Не приходит email для входа')).toBe('account')
    expect(supportReplyTopic('Письмо на почту не пришло')).toBe('account')
    expect(supportReplyTopic('Как пройти регистрацию?')).toBe('account')
    expect(supportReplyTopic('Не могу зайти в аккаунт')).toBe('account')
    expect(supportReplyTopic('Забыл логин')).toBe('account')
    expect(supportReplyTopic('I forgot my password')).toBe('account')
    expect(supportReplyTopic('I cannot sign in')).toBe('account')
    expect(supportReplyTopic('Login does not work')).toBe('account')
    expect(supportReplyTopic('My account is blocked')).toBe('account')
    expect(supportReplyTopic('Code verification failed')).toBe('account')
    expect(supportReplyTopic('Не пришло подтверждение')).toBe('account')
  })

  it('узнаёт приветствие по-русски и по-английски', () => {
    expect(supportReplyTopic('Привет')).toBe('greeting')
    expect(supportReplyTopic('Здравствуйте!')).toBe('greeting')
    expect(supportReplyTopic('Добрый день')).toBe('greeting')
    expect(supportReplyTopic('hello')).toBe('greeting')
    expect(supportReplyTopic('Hi there')).toBe('greeting')
  })

  it('возвращает general для прочих сообщений', () => {
    expect(supportReplyTopic('Можно к вам с собакой?')).toBe('general')
    expect(supportReplyTopic('Do you have parking?')).toBe('general')
    const topics: SupportReplyTopic[] = [supportReplyTopic('Расскажите о салоне')]
    expect(topics).toStrictEqual(['general'])
  })

  it('соблюдает приоритет: благодарность важнее отмены', () => {
    expect(supportReplyTopic('спасибо, не могу отменить запись')).toBe('thanks')
  })

  it('соблюдает приоритет: запись важнее оплаты', () => {
    expect(supportReplyTopic('сколько стоит запись')).toBe('booking')
    expect(supportReplyTopic('How much is the cost of booking?')).toBe('booking')
  })

  it('соблюдает приоритет: оплата важнее аккаунта', () => {
    expect(supportReplyTopic('Не могу войти, не проходит оплата')).toBe(
      'payment'
    )
  })

  it('соблюдает приоритет: аккаунт важнее приветствия', () => {
    expect(supportReplyTopic('Привет, забыл пароль')).toBe('account')
  })

  it('не учитывает регистр и пробелы по краям', () => {
    expect(supportReplyTopic('   СПАСИБО   ')).toBe('thanks')
    expect(supportReplyTopic('\tThAnK YoU\n')).toBe('thanks')
    expect(supportReplyTopic('  HELLO  ')).toBe('greeting')
  })

  it('возвращает general для пустого и пробельного ввода', () => {
    expect(supportReplyTopic('')).toBe('general')
    expect(supportReplyTopic('   ')).toBe('general')
    expect(supportReplyTopic('\n\t ')).toBe('general')
  })

  it('не ловит ключевое слово внутри чужого слова', () => {
    // «hi» внутри «this» — не приветствие.
    expect(supportReplyTopic('this is not a greeting')).toBe('general')
    // «pay» внутри «repay» стоит не в начале слова.
    expect(supportReplyTopic('I will repay later')).toBe('general')
  })
})
