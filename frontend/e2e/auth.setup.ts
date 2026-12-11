import { existsSync } from 'node:fs'

import { expect, test as setup } from '@playwright/test'

import { accounts, baseURL, roles, storageStatePath } from './fixtures/accounts'

/**
 * Вход через API, а не через UI: `storageState` на роль готовится один раз,
 * UI-вход проверяется отдельным сценарием (§3.5).
 *
 * Порядок как у клиента: анонимный `GET /api/v1/auth/csrf` → antiforgery-cookie,
 * затем `POST /api/v1/auth/login/cookie` с заголовком `X-CSRF-TOKEN` (§9.4).
 *
 * Живой storageState переиспользуется: вход ограничен 10 запросами в минуту
 * (`AuthPermitLimit`), а прогон подряд не должен упираться в 429.
 */
for (const role of roles) {
  setup(`вход через API: ${role}`, async ({ playwright }) => {
    const account = accounts[role]
    const storageState = storageStatePath(role)

    if (existsSync(storageState)) {
      const existing = await playwright.request.newContext({ baseURL, storageState })

      try {
        const me = await existing.get('/api/v1/auth/me')

        if (me.status() === 200) {
          return
        }
      } finally {
        await existing.dispose()
      }
    }

    const context = await playwright.request.newContext({ baseURL })

    const csrfResponse = await context.get('/api/v1/auth/csrf')
    expect(csrfResponse.status(), 'GET /api/v1/auth/csrf').toBe(200)

    const { token } = (await csrfResponse.json()) as { token: string }

    const loginResponse = await context.post('/api/v1/auth/login/cookie', {
      headers: { 'X-CSRF-TOKEN': token },
      data: {
        email: account.email,
        password: account.password,
        rememberMe: false,
      },
    })

    expect(
      loginResponse.status(),
      `POST /api/v1/auth/login/cookie для ${account.email}. ` +
        'Проверь, что база засеяна: npm run test:e2e:seed'
    ).toBe(204)

    const me = await context.get('/api/v1/auth/me')
    expect(me.status(), 'GET /api/v1/auth/me после входа').toBe(200)

    await context.storageState({ path: storageState })
    await context.dispose()
  })
}
