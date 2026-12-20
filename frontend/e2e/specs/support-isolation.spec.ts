import { randomUUID } from 'node:crypto'

import { expect, test } from '../fixtures/test'

import { baseURL, storageStatePath } from '../fixtures/accounts'

/**
 * Поддержка: границы доступа без создания данных.
 *
 * Клиентские чтения закрыты только аутентификацией, админские — политикой
 * `AdminOnly`: аноним получает `401`, клиент/барбер — `403`, а раздел
 * `/admin/support` для них показывает существующий `AdminForbidden`.
 * Сценарии с созданием обращения (чужое `404` и его невидимость в кабинете)
 * живут в `support-chat-mutations.spec.ts`: активное обращение не должно
 * попасть в читающие проекты.
 */

test.describe('поддержка: API и роли', () => {
  test('аноним получает 401 на клиентском и админском API', async ({
    playwright,
  }) => {
    const anonymous = await playwright.request.newContext({
      baseURL,
      storageState: { cookies: [], origins: [] },
    })

    try {
      for (const path of [
        '/api/v1/support/active',
        '/api/v1/support/requests',
        '/api/v1/support/unread-count',
        '/api/v1/admin/support/requests',
      ]) {
        const response = await anonymous.get(path)

        expect(response.status(), `GET ${path}`).toBe(401)
      }
    } finally {
      await anonymous.dispose()
    }
  })

  test('клиент и барбер получают 403 на админском API поддержки', async ({
    playwright,
  }) => {
    for (const role of ['customer', 'barber'] as const) {
      const context = await playwright.request.newContext({
        baseURL,
        storageState: storageStatePath(role),
      })

      try {
        const response = await context.get('/api/v1/admin/support/requests')

        expect(
          response.status(),
          `GET /api/v1/admin/support/requests (${role})`
        ).toBe(403)
      } finally {
        await context.dispose()
      }
    }
  })

  test('клиентский API доступен любой аутентифицированной роли', async ({
    playwright,
  }) => {
    for (const role of ['barber', 'admin'] as const) {
      const context = await playwright.request.newContext({
        baseURL,
        storageState: storageStatePath(role),
      })

      try {
        const response = await context.get('/api/v1/support/active')

        expect(response.status(), `GET /api/v1/support/active (${role})`).toBe(
          200
        )
      } finally {
        await context.dispose()
      }
    }
  })
})

test.describe('поддержка: админский раздел недоступен клиенту', () => {
  test.use({ storageState: storageStatePath('customer') })

  test('клиент видит отказ вместо очереди обращений', async ({ page }) => {
    await page.goto('/admin/support')

    await expect(
      page.getByText('Раздел доступен только администратору')
    ).toBeVisible()
    await expect(
      page.getByRole('heading', { name: 'Обращения', level: 1 })
    ).toHaveCount(0)
    await expect(page.getByText('Нет обращений, ждущих ответа')).toHaveCount(0)
  })
})

test.describe('поддержка: админский раздел недоступен барберу', () => {
  test.use({ storageState: storageStatePath('barber') })

  test('барбер видит отказ вместо очереди обращений', async ({ page }) => {
    await page.goto('/admin/support')

    await expect(
      page.getByText('Раздел доступен только администратору')
    ).toBeVisible()
    await expect(
      page.getByRole('heading', { name: 'Обращения', level: 1 })
    ).toHaveCount(0)
  })
})

test.describe('поддержка: несуществующее обращение', () => {
  test.use({ storageState: storageStatePath('admin') })

  test('админ видит «Обращение не найдено.», а API отвечает 404', async ({
    page,
  }) => {
    const requestId = randomUUID()
    const detailResponse = page.waitForResponse(
      (response) =>
        new URL(response.url()).pathname ===
        `/api/v1/admin/support/requests/${requestId}`
    )

    await page.goto(`/admin/support/${requestId}`)

    expect(
      (await detailResponse).status(),
      `GET /api/v1/admin/support/requests/${requestId}`
    ).toBe(404)
    await expect(
      page.getByText('Обращение не найдено.', { exact: true })
    ).toBeVisible()
    await expect(
      page.getByRole('button', { name: 'К списку', exact: true })
    ).toBeVisible()
  })
})
