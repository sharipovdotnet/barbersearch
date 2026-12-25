import { expect, type Locator, type Page } from '@playwright/test'

import { pageSize } from '../fixtures/accounts'
import { ListPagerComponent } from './list-pager-component'

/**
 * `/admin/users` — список пользователей: фильтры, поиск и модальная карточка.
 *
 * Строка списка — настоящая ссылка `/admin/users/{id}`; выбранный аккаунт
 * открывается поверх списка диалогом «Пользователь». Пока диалог открыт, фон
 * инертен, поэтому фильтры, поиск и пейджер доступны только после закрытия.
 */
export class AdminUsersPage {
  readonly page: Page
  readonly pager: ListPagerComponent

  constructor(page: Page) {
    this.page = page
    this.pager = new ListPagerComponent(page, 'Страницы пользователей')
  }

  async goto(): Promise<void> {
    await this.page.goto('/admin/users')
  }

  get heading(): Locator {
    return this.page.getByRole('heading', { name: 'Пользователи', level: 1 })
  }

  get list(): Locator {
    return this.page.locator('section[aria-label="Пользователи"]')
  }

  get rows(): Locator {
    return this.list.locator('li > a')
  }

  /** Выбранная строка: `aria-current="page"` у ссылки открытого аккаунта. */
  get selectedRow(): Locator {
    return this.list.locator('a[aria-current="page"]')
  }

  /** Модальный диалог карточки: Base UI `role="dialog"` с именем «Пользователь». */
  get dialog(): Locator {
    return this.page.getByRole('dialog', { name: 'Пользователь' })
  }

  /** Содержимое карточки внутри диалога. */
  get detail(): Locator {
    return this.page.locator('#user-detail')
  }

  /** Крестик диалога: закрывает карточку и возвращает фокус строке-триггеру. */
  get closeButton(): Locator {
    return this.dialog.getByRole('button', { name: 'Закрыть', exact: true })
  }

  get statusFilter(): Locator {
    return this.page.getByRole('group', { name: 'Статус пользователей' })
  }

  get roleFilter(): Locator {
    return this.page.getByRole('group', { name: 'Роль пользователей' })
  }

  get search(): Locator {
    return this.page.getByLabel('Поиск по имени или email')
  }

  get refresh(): Locator {
    return this.page.getByRole('button', { name: 'Обновить' })
  }

  async waitForFirstPage(): Promise<void> {
    await expect(this.rows).toHaveCount(pageSize.admin)
  }

  /** Закрывает карточку крестиком и ждёт, пока диалог исчезнет из DOM. */
  async closeDialog(): Promise<void> {
    await this.closeButton.click()
    await expect(this.dialog).toHaveCount(0)
  }

  async selectStatus(name: string): Promise<void> {
    await this.statusFilter.getByRole('button', { name }).click()
  }

  async selectRole(name: string): Promise<void> {
    await this.roleFilter.getByRole('button', { name }).click()
  }
}
