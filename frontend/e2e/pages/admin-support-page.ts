import { expect, type Locator, type Page } from '@playwright/test'

/**
 * `/admin/support` — очередь обращений в поддержку и карточка обращения.
 *
 * Список — `<section aria-label="Обращения">` со ссылками `/admin/support/{id}`;
 * карточка открывается кликом по строке в модальном диалоге (`role="dialog"`)
 * и остаётся `#support-detail` внутри него; контекст клиента — вложенный
 * `region «Клиент»`. Адрес хранит id (`/admin/support/{id}`), поэтому прямой
 * заход и перезагрузка открывают тот же диалог поверх списка, а закрытие
 * возвращает к `/admin/support` (с `?status=...` для не-дефолтного фильтра).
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

  /** Модальный диалог карточки обращения (Base UI Popup). */
  get dialog(): Locator {
    return this.page.getByRole('dialog')
  }

  get detail(): Locator {
    // `#support-detail` и `#support-detail-title` — стабильные id карточки;
    // любой из них внутри dialog отличает карточку от прочих диалогов.
    return this.dialog.filter({
      has: this.page.locator('#support-detail, #support-detail-title'),
    })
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

  /** Крестик диалога: закрывает карточку, не меняя статус обращения. */
  get dialogCloseButton(): Locator {
    return this.dialog.getByRole('button', { name: 'Закрыть', exact: true })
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

  /** Закрывает диалог Escape и ждёт, пока он исчезнет из DOM. */
  async closeDetail(): Promise<void> {
    await this.page.keyboard.press('Escape')
    await expect(this.dialog).toHaveCount(0)
  }
}
