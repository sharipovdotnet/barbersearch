import { expect, type Locator, type Page } from '@playwright/test'

/**
 * `/account/messages/support` — чат с поддержкой клиента.
 *
 * Основная карточка и история — две `<section aria-labelledby>`, поэтому
 * опознаются ролью `region` по заголовку. Лента — `role="log"` с доступным
 * именем «Переписка с поддержкой»; тема — нативные radio в `<fieldset>`.
 * История по умолчанию свёрнута: заголовок — кнопка с `aria-expanded` и
 * `aria-controls`, содержимое панели остаётся в DOM с `hidden`.
 * Страница не принимает id обращения в адресе, поэтому чужие обращения
 * проверяются через API, а не через URL.
 */
export class AccountSupportPage {
  readonly page: Page

  constructor(page: Page) {
    this.page = page
  }

  async goto(): Promise<void> {
    await this.page.goto('/account/messages/support')
  }

  get heading(): Locator {
    return this.page.getByRole('heading', { name: 'Поддержка', level: 1 })
  }

  get chat(): Locator {
    return this.page.getByRole('region', { name: 'Чат с поддержкой' })
  }

  get thread(): Locator {
    return this.chat.getByRole('log', { name: 'Переписка с поддержкой' })
  }

  /** Чипы темы: `<fieldset>` с легендой «Тема обращения». */
  get topicGroup(): Locator {
    return this.page.getByRole('group', { name: 'Тема обращения' })
  }

  topic(name: 'Запись' | 'Оплата' | 'Аккаунт' | 'Другое'): Locator {
    return this.topicGroup.getByRole('radio', { name, exact: true })
  }

  /**
   * Видимый чип темы — `label` вокруг `sr-only` radio.
   *
   * Кликать по самому input нельзя: он 1×1 и перекрыт подписью, поэтому
   * `.check()` не проходит проверку перехвата. Пользователь нажимает чип.
   */
  topicChip(name: 'Запись' | 'Оплата' | 'Аккаунт' | 'Другое'): Locator {
    return this.topicGroup.locator('label').filter({ hasText: name })
  }

  get messageField(): Locator {
    return this.chat.getByRole('textbox', { name: 'Ваше сообщение' })
  }

  get sendButton(): Locator {
    return this.chat.getByRole('button', { name: 'Отправить', exact: true })
  }

  /** Кнопка закрытого обращения: возвращает форму нового обращения. */
  get newRequestButton(): Locator {
    return this.chat.getByRole('button', {
      name: 'Начать новое обращение',
      exact: true,
    })
  }

  /**
   * Кнопка-заголовок истории: нативная кнопка внутри `h2`, раскрывает панель
   * закрытых обращений.
   */
  get historyToggle(): Locator {
    return this.page.getByRole('button', { name: 'История обращений' })
  }

  /**
   * Раскрывает историю. Повторный вызов безопасен: уже открытую панель не
   * сворачивает, а лишь проверяет `aria-expanded="true"`.
   */
  async openHistory(): Promise<void> {
    if ((await this.historyToggle.getAttribute('aria-expanded')) !== 'true') {
      await this.historyToggle.click()
    }

    await expect(this.historyToggle).toHaveAttribute('aria-expanded', 'true')
  }

  get history(): Locator {
    return this.page.getByRole('region', { name: 'История обращений' })
  }

  /** Строка истории — кнопка с превью последнего сообщения. */
  historyRow(text: string): Locator {
    return this.history.getByRole('button').filter({ hasText: text })
  }

  async expectEmptyHistory(): Promise<void> {
    await this.openHistory()
    await expect(
      this.history.getByText('Закрытых обращений пока нет.', { exact: true })
    ).toBeVisible()
  }
}
