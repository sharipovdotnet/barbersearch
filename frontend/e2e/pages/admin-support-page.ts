import { expect, type Locator, type Page } from '@playwright/test'

/**
 * `/admin/support` — очередь обращений в поддержку и карточка обращения.
 *
 * Список — `<section aria-label="Обращения">` со ссылками `/admin/support/{id}`;
 * карточка — `#support-detail`, контекст клиента — вложенный `region «Клиент»`.
 * Широкий экран открывает первую строку сам, поэтому сценарий ждёт id в адресе.
 */
export class AdminSupportPage {
  readonly page: Page

  constructor(page: Page) {
    this.page = page
  }

  async goto(requestId: string | null = null): Promise<void> {
    await this.page.goto(
      requestId === null ? '/admin/support' : `/admin/support/${requestId}`
    )
  }

  get heading(): Locator {
    return this.page.getByRole('heading', { name: 'Обращения', level: 1 })
  }

  get rail(): Locator {
    return this.page.getByRole('navigation', {
      name: 'Разделы администрирования',
    })
  }

  /** Фильтры очереди: `?status=` в адресе, по умолчанию «Ждут ответа». */
  get filters(): Locator {
    return this.page.getByRole('group', { name: 'Какие обращения показать' })
  }

  filter(name: 'Ждут ответа' | 'Ждёт клиента' | 'Закрыто' | 'Все'): Locator {
    return this.filters.getByRole('button', { name, exact: true })
  }

  get list(): Locator {
    return this.page.locator('section[aria-label="Обращения"]')
  }

  get rows(): Locator {
    return this.list.locator('a[href^="/admin/support/"]')
  }

  row(customerName: string): Locator {
    return this.rows.filter({ hasText: customerName })
  }

  /** Строка по email: имя клиента может параллельно менять `account-profile-mutations`. */
  rowByEmail(email: string): Locator {
    return this.rows.filter({ hasText: email })
  }

  get detail(): Locator {
    return this.page.locator('#support-detail')
  }

  get detailHeading(): Locator {
    return this.detail.locator('#support-detail-title')
  }

  get thread(): Locator {
    return this.detail.getByRole('log', { name: 'Переписка с поддержкой' })
  }

  get customerContext(): Locator {
    // `exact`: «Клиент» — подстрока «Ответ клиенту», и без точного имени
    // локатор ловит ещё и секцию формы ответа.
    return this.detail.getByRole('region', { name: 'Клиент', exact: true })
  }

  get replyField(): Locator {
    return this.detail.getByLabel('Ваш ответ')
  }

  get sendButton(): Locator {
    return this.detail.getByRole('button', { name: 'Отправить', exact: true })
  }

  get closeButton(): Locator {
    return this.detail.getByRole('button', {
      name: 'Закрыть обращение',
      exact: true,
    })
  }

  get reopenButton(): Locator {
    return this.detail.getByRole('button', { name: 'Переоткрыть', exact: true })
  }

  /** Пустое состояние очереди «Ждут ответа» на чистом сиде. */
  get emptyAwaiting(): Locator {
    return this.page.getByText('Нет обращений, ждущих ответа', {
      exact: true,
    })
  }

  async waitForDetail(): Promise<void> {
    await expect(this.detail).toBeVisible()
  }
}
