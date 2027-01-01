import { describe, expect, it } from 'vitest'

import {
  MESSENGER_USERNAMES_REQUIRED_MESSAGE,
  messengerUsernamesError,
} from '@/lib/messenger-usernames'

/** Общее правило двух имён: обязательно хотя бы одно, пробелы именем не считаются. */
describe('messengerUsernamesError', () => {
  it('оба пустых или пробельных — ошибка формы', () => {
    expect(messengerUsernamesError('', '')).toBe(
      MESSENGER_USERNAMES_REQUIRED_MESSAGE
    )
    expect(messengerUsernamesError('   ', '\t')).toBe(
      MESSENGER_USERNAMES_REQUIRED_MESSAGE
    )
  })

  it('достаточно любого одного имени', () => {
    expect(messengerUsernamesError('ivan_tg', '')).toBeNull()
    expect(messengerUsernamesError('', 'ivan_max')).toBeNull()
    expect(messengerUsernamesError('ivan_tg', 'ivan_max')).toBeNull()
  })
})
