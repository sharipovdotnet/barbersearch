import { expect, type Locator, type Page } from '@playwright/test'

import { pageSize } from '../fixtures/accounts'
import { ListPagerComponent } from './list-pager-component'

/**
 * `/admin/reviews` — очередь модерации: вкладки, строки-ссылки и модальная карточка.
 *
 * Строка списка — настоящая ссылка `/admin/reviews/{id}`, а выбранный отзыв
 * открывается поверх списка диалогом «Отзыв». Пока диалог открыт, фон инертен,
 * поэтому вкладки и пейджер доступны только после закрытия.
 */
export class AdminReviewsPage {
  readonly page: Page
  readonly pager: ListPagerComponent

  constructor(page: Page) {
    this.page = page
    this.pager = new ListPagerComponent(page, 'Страницы отзывов')
  }

  async goto(tab?: 'published'): Promise<void> {
    await this.page.goto(tab === 'published' ? '/admin/reviews?tab=published' : '/admin/reviews')
  }

  get heading(): Locator {
    return this.page.getByRole('heading', { name: 'Отзывы', level: 1 })
  }

  get tablist(): Locator {
    return this.page.getByRole('tablist', { name: 'Какие отзывы показать' })
  }

  tab(name: 'На модерации' | 'Опубликованные'): Locator {
    return this.tablist.getByRole('tab', { name })
  }

  /** Очередь: `section#reviews-list`, строки — ссылки с именем из видимых спанов. */
  get list(): Locator {
    return this.page.locator('section#reviews-list')
  }

  get rows(): Locator {
    return this.list.locator('li > a')
  }

  /** Выбранная строка: `aria-current="true"` есть только у ссылки открытого отзыва. */
  get selectedRow(): Locator {
    return this.list.locator('a[aria-current="true"]')
  }

  /** Модальный диалог карточки: Base UI `role="dialog"` с именем «Отзыв». */
  get dialog(): Locator {
    return this.page.getByRole('dialog', { name: 'Отзыв' })
  }

  /** Содержимое карточки внутри диалога. */
  get detail(): Locator {
    return this.page.locator('#review-detail')
  }

  /** Крестик диалога: закрывает карточку и возвращает фокус строке-триггеру. */
  get closeButton(): Locator {
    return this.dialog.getByRole('button', { name: 'Закрыть', exact: true })
  }

  get refresh(): Locator {
    return this.page.getByRole('button', { name: 'Обновить' })
  }

  /** Рейл «Разделы» слева: ссылки с числом очереди в `aria-label`. */
  get rail(): Locator {
    return this.page.getByRole('navigation', {
      name: 'Разделы администрирования',
    })
  }

  /**
   * Бейдж очереди отзывов в рейле.
   *
   * Цифра живёт внутри круга (`span[aria-hidden]`), а сам круг — сосед ссылки
   * внутри пункта `<li>`, а не её ребёнок: иначе видимый текст ссылки («Отзывы14»)
   * не совпадал бы с её доступным именем и axe валил бы проверку. При `count = 0`
   * бейджа нет, и локатор не найдёт ничего.
   */
  get reviewsBadge(): Locator {
    return this.rail
      .locator('li')
      .filter({ has: this.page.getByRole('link', { name: /^Отзывы/ }) })
      .locator('span[aria-hidden="true"]')
  }

  async openTab(name: 'На модерации' | 'Опубликованные'): Promise<void> {
    await this.tab(name).click()
  }

  /** Закрывает карточку крестиком и ждёт, пока диалог исчезнет из DOM. */
  async closeDialog(): Promise<void> {
    await this.closeButton.click()
    await expect(this.dialog).toHaveCount(0)
  }

  async waitForFirstPage(): Promise<void> {
    await expect(this.rows).toHaveCount(pageSize.admin)
  }

  /**
   * id отзыва из `href` строки-ссылки: `/admin/reviews/{id}?tab=...`.
   *
   * `aria-labelledby` у ссылки остался, но он собирает видимые спаны строки;
   * адрес несёт тот же id и не зависит от состава подписей.
   */
  async reviewId(row: Locator): Promise<string> {
    const href = await row.getAttribute('href')
    const match = href?.match(/\/admin\/reviews\/([0-9a-f-]{36})(?:\?|$)/)

    expect(
      match,
      `строка ведёт на отзыв, получено «${href}»`
    ).not.toBeNull()

    return (match as RegExpExecArray)[1]
  }
}
