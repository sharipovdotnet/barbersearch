import { describe, expect, it } from 'vitest'

import {
  hasNationalPhoneDigits,
  isValidRussianMobilePhone,
  normalizePhoneInput,
  PHONE_MOBILE_PREFIX,
} from '@/lib/phone'

/**
 * Правила поля «Телефон»: начало `+7`, нормализация любой привычной записи и
 * проверка российского мобильного. Те же значения ожидает мобильный клиент, поэтому
 * кейсы повторяют `PhoneInputTests`.
 */

describe('normalizePhoneInput', () => {
  it.each([
    ['', 0, PHONE_MOBILE_PREFIX, 2],
    ['+7', 2, PHONE_MOBILE_PREFIX, 2],
    ['7', 1, PHONE_MOBILE_PREFIX, 2],
    ['9991234567', 10, '+79991234567', 12],
    ['89991234567', 11, '+79991234567', 12],
    ['8 (999) 123-45-67', 18, '+79991234567', 12],
    ['+7 (999) 123-45-67', 18, '+79991234567', 12],
    ['+799', 4, '+799', 4],
    ['+79a', 4, '+79', 3],
    ['+799912345678', 13, '+79991234567', 12],
    // Вставка полного номера после подставленного начала: код страны повторяется.
    ['+7+79991234555', 16, '+79991234555', 12],
    // Человек уже набрал девятку, а затем вставил полный номер.
    ['+7979991234555', 14, '+79991234555', 12],
    ['   ', 3, PHONE_MOBILE_PREFIX, 2],
  ])(
    'нормализует %j и ставит курсор в %i',
    (input, caret, expectedText, expectedCaret) => {
      expect(normalizePhoneInput(input, caret)).toStrictEqual({
        text: expectedText,
        caret: expectedCaret,
      })
    }
  )

  it('не двигает курсор, если значение уже нормализовано', () => {
    expect(normalizePhoneInput('+7999123', 5)).toStrictEqual({
      text: '+7999123',
      caret: 5,
    })
  })

  it('повторный вызов ничего не меняет', () => {
    const edit = normalizePhoneInput('8 (999) 123-45-67', 18)

    expect(
      normalizePhoneInput(edit.text, edit.caret)
    ).toStrictEqual(edit)
  })
})

describe('hasNationalPhoneDigits', () => {
  it.each([
    '+79991234567',
    '9991234567',
    '89991234567',
    '+7 (999) 123-45-67',
    '+79',
  ])('видит национальные цифры в %j', (value) => {
    expect(hasNationalPhoneDigits(value)).toBe(true)
  })

  it.each([null, undefined, '', '   ', '+7', '7', '8'])(
    'не считает номером %j',
    (value) => {
      expect(hasNationalPhoneDigits(value)).toBe(false)
    }
  )
})

describe('isValidRussianMobilePhone', () => {
  it.each([
    '+79991234567',
    '9991234567',
    '89991234567',
    '8 (999) 123-45-67',
    '+7 (999) 123-45-67',
    '7 999 123-45-67',
    '  +7 999 123-45-67  ',
  ])('принимает %j', (value) => {
    expect(isValidRussianMobilePhone(value)).toBe(true)
  })

  it.each([
    null,
    undefined,
    '',
    '   ',
    '+7',
    '+7999123456',
    '+799912345678',
    '99912345',
    '4951234567',
    '+7 495 123-45-67',
    '+8 999 123-45-67',
    '8-999-123-45-67 доб. 1',
    'тел. +7 999 123-45-67',
    '++79991234567',
  ])('отклоняет %j', (value) => {
    expect(isValidRussianMobilePhone(value)).toBe(false)
  })
})
