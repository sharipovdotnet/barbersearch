import { randomUUID } from 'node:crypto'

import type { BrowserContext, Route } from '@playwright/test'

import { expect, test } from '../fixtures/test'

import {
  accounts,
  baseURL,
  fixtures,
  storageStatePath,
} from '../fixtures/accounts'
import {
  closeActiveSupportRequest,
  createSupportRequestViaApi,
  csrfToken,
} from '../fixtures/api'
import { expectNoBlockingViolations } from '../fixtures/axe'
import { AccountSupportPage } from '../pages/account-support-page'
import { AdminSupportPage } from '../pages/admin-support-page'

/**
 * Поддержка: клиент пишет, админ отвечает и закрывает, клиент начинает новое
 * обращение. Второе активное не создаётся.
 *
 * Сцена создаёт активные обращения, поэтому живёт в `mutations-chromium`
 * (`-mutations.spec.ts`, последний проект после всех читающих): иначе
 * `/admin/summary` увидел бы `awaitingCount > 0`, а кабинет клиента — чужую
 * переписку. Файл `serial`: оба сценария работают с одним аккаунтом
 * `e2e-mutations`. В `finally` активное обращение закрывается админским API,
 * чтобы даже упавший прогон не оставил «ждущего ответа»; сид дополнительно
 * удаляет обращения фикстур.
 */
test.use({ storageState: storageStatePath('mutations') })

const ADMIN_NAME = 'Арина Админова'

/** Метка прогона: сообщения не путаются с историей прошлых запусков без пересева. */
const RUN = String(Date.now())
const FIRST_MESSAGE = `E2E поддержка: вопрос по оплате ${RUN}`
const REPLY_LINE_1 = `E2E ответ поддержки ${RUN}`
const REPLY_LINE_2 = 'Уточните, пожалуйста, номер брони.'
const SECOND_MESSAGE = `E2E поддержка: вопрос по аккаунту ${RUN}`

const ADMIN_PATH = '/api/v1/admin/support/requests'
const CLIENT_PATH = '/api/v1/support'

test.describe.serial('чат с поддержкой', () => {
  test('клиент создаёт обращение, админ отвечает и закрывает, клиент начинает новое', async ({
    page,
    browser,
    playwright,
    request,
  }, testInfo) => {
    // API-фикстуры, ожидание двух опросов клиента (7 с), четыре axe-скана и
    // две ширины матрицы не укладываются в штатные тридцать секунд.
    test.slow()

    const client = new AccountSupportPage(page)
    let adminContext: BrowserContext | null = null

    await closeActiveSupportRequest(playwright, 'mutations')

    try {
      // 1. Клиент открывает пустой чат и создаёт обращение с темой.
      await client.goto()
      await expect(client.heading).toBeVisible()
      await expect(client.topicGroup).toBeVisible()
      await expect(client.messageField).toBeVisible()
      await expect(
        client.chat.getByText(
          'Поддержка никогда не просит пароль или код из письма. Не отправляйте их в чат.'
        )
      ).toBeVisible()

      await client.topicChip('Оплата').click()
      await expect(client.topic('Оплата')).toBeChecked()

      await client.messageField.fill(FIRST_MESSAGE)
      // Shift+Enter — перенос строки, а не отправка; Enter отправляет.
      await client.messageField.press('Shift+Enter')
      await expect(client.messageField).toHaveValue(`${FIRST_MESSAGE}\n`)
      await client.messageField.press('Backspace')
      await expect(client.messageField).toHaveValue(FIRST_MESSAGE)

      const created = page.waitForResponse(
        (response) =>
          new URL(response.url()).pathname === '/api/v1/support/requests' &&
          response.request().method() === 'POST' &&
          response.status() === 201
      )

      await client.messageField.press('Enter')

      const requestId = ((await (await created).json()) as { id: string }).id

      await expect(client.thread).toContainText(FIRST_MESSAGE)
      await expect(
        client.chat.getByText('Ожидает ответа поддержки', { exact: true })
      ).toBeVisible()
      await expect(
        client.chat.getByText('Оплата', { exact: true })
      ).toBeVisible()
      // Пока обращение активно, формы нового обращения нет.
      await expect(client.topicGroup).toHaveCount(0)
      await expect(client.messageField).toHaveValue('')
      await expect(client.messageField).toBeFocused()

      // 2. Переписка хранится на сервере и переживает reload.
      await page.reload()
      await expect(client.thread).toContainText(FIRST_MESSAGE)
      await expect(
        client.chat.getByText('Ожидает ответа поддержки', { exact: true })
      ).toBeVisible()
      await expect(
        client.chat.getByText('Оплата', { exact: true })
      ).toBeVisible()

      // Заполненное обращение — ветка разметки, которую не видит пустой скан.
      await expectNoBlockingViolations(
        page,
        '/account/messages/support (активное обращение)',
        testInfo
      )

      await page.setViewportSize({ width: 320, height: 800 })

      const clientOverflow = await page.evaluate(
        () =>
          document.documentElement.scrollWidth -
          document.documentElement.clientWidth
      )

      expect(
        clientOverflow,
        'активный чат на 320 px не даёт горизонтального скролла'
      ).toBeLessThanOrEqual(0)
      await expectNoBlockingViolations(
        page,
        '/account/messages/support (активное обращение) @320',
        testInfo
      )
      await page.setViewportSize({ width: 1280, height: 900 })

      // 3. Уходим с чата: пока клиент на хабе, ответ админа не опрашивается,
      // поэтому непрочитанное можно увидеть бейджем после reload.
      await page.goto('/account/messages')
      await expect(
        page.getByRole('heading', { name: 'Сообщения', level: 1 })
      ).toBeVisible()
      await expect(
        page
          .getByRole('navigation', { name: 'Разделы сообщений' })
          .getByRole('link', { name: /Поддержка/ })
      ).toBeVisible()
      // Хаб не обещает личных сообщений, которых нет.
      await expect(page.getByText('Личные сообщения')).toHaveCount(0)

      // 4. Админ видит бейдж рейла, строку и контекст, отмечает прочитанным.
      adminContext = await browser.newContext({
        baseURL,
        storageState: storageStatePath('admin'),
      })
      const adminPage = await adminContext.newPage()
      const admin = new AdminSupportPage(adminPage)

      await adminPage.goto('/admin/support')
      await expect(admin.heading).toBeVisible()

      const rail = admin.rail

      await expect(
        rail.getByRole('link', {
          name: 'Обращения, ждут ответа: 1',
          exact: true,
        })
      ).toBeVisible()

      // Имя клиента мутирует соседний `account-profile-mutations`, поэтому
      // строку и контекст опознаём по стабильному email, а не по ФИО.
      const row = admin.rowByEmail(accounts.mutations.email)

      await expect(row).toBeVisible()
      await expect(row).toContainText(accounts.mutations.email)
      await expect(row).toContainText('Оплата')
      await expect(row).toContainText(FIRST_MESSAGE)

      // Список занимает всю ширину: первая строка сама не открывается,
      // диалога и заглушки «Выберите обращение» на странице нет.
      await expect(adminPage).toHaveURL(/\/admin\/support$/)
      await expect(admin.dialog).toHaveCount(0)
      await expect(admin.detail).toHaveCount(0)
      await expect(adminPage.getByText('Выберите обращение')).toHaveCount(0)

      const readMarked = adminPage.waitForResponse(
        (response) =>
          new URL(response.url()).pathname ===
            `${ADMIN_PATH}/${requestId}/read` &&
          response.status() === 204
      )

      // Открытие карточки — клик по строке: диалог поверх списка, id в адресе.
      await row.click()
      await expect(admin.dialog).toBeVisible()
      await expect(admin.detail).toBeVisible()
      await expect(adminPage).toHaveURL(
        new RegExp(`/admin/support/${requestId}(\\?status=awaiting)?$`)
      )
      await readMarked
      await expect(row).not.toContainText('Есть непрочитанные сообщения.')

      const detailResponse = await adminPage.request.get(
        `${ADMIN_PATH}/${requestId}`
      )

      expect(detailResponse.status()).toBe(200)
      expect(
        ((await detailResponse.json()) as { hasUnread: boolean }).hasUnread,
        'открытие карточки снимает непрочитанное'
      ).toBe(false)

      await expect(admin.detailHeading).toBeVisible()
      await expect(admin.detail).toContainText(accounts.mutations.email)
      await expect(
        admin.detail.getByText('Оплата', { exact: true })
      ).toBeVisible()
      await expect(
        admin.detail.getByText('Ожидает ответа поддержки', { exact: true })
      ).toBeVisible()
      await expect(admin.thread).toContainText(FIRST_MESSAGE)
      await expect(admin.thread.getByText(/^Клиент: .+/)).toBeVisible()

      // Контекст клиента и последние брони: у e2e-mutations их больше трёх,
      // сервер отдаёт ровно три свежие (витринный барбер B1).
      const customerContext = admin.customerContext

      await expect(customerContext).toBeVisible()
      await expect(customerContext).toContainText(accounts.mutations.email)
      await expect(
        customerContext.getByRole('heading', { name: 'Последние брони' })
      ).toBeVisible()
      await expect(
        customerContext.getByText('E2E Стрижка').first()
      ).toBeVisible()
      await expect(
        customerContext.getByText('Тимур Барберов · E2E Studio').first()
      ).toBeVisible()
      await expect(
        customerContext.getByRole('link', { name: 'Открыть бронь' })
      ).toHaveCount(3)
      // Переходы в пользователя и общий список броней из контекста убраны:
      // карточка поддержки не должна уводить из обращения.
      await expect(
        customerContext.getByRole('link', { name: 'Открыть пользователя' })
      ).toHaveCount(0)
      await expect(
        customerContext.getByRole('link', { name: 'Открыть брони' })
      ).toHaveCount(0)
      await expect(
        customerContext.locator(
          `a[href="/admin/users/${fixtures.mutationsUserId}"]`
        )
      ).toHaveCount(0)
      await expect(
        customerContext.locator('a[href="/admin/bookings"]')
      ).toHaveCount(0)

      // Заполненный диалог поверх списка — отдельная ветка разметки для axe
      // в двух ширинах; на 320 px диалог не даёт горизонтального скролла.
      // Скан ограничен диалогом: фон под затемнением — намеренное состояние
      // модального окна, а не текст, который читают (см. `e2e/fixtures/axe.ts`).
      await expectNoBlockingViolations(
        adminPage,
        '/admin/support (диалог обращения)',
        testInfo,
        '[role="dialog"]'
      )

      await adminPage.setViewportSize({ width: 320, height: 800 })
      await expect(admin.dialog).toBeVisible()
      await expect(admin.list).toBeVisible()

      const adminOverflow = await adminPage.evaluate(
        () =>
          document.documentElement.scrollWidth -
          document.documentElement.clientWidth
      )

      expect(
        adminOverflow,
        'карточка обращения на 320 px не даёт горизонтального скролла'
      ).toBeLessThanOrEqual(0)
      await expectNoBlockingViolations(
        adminPage,
        '/admin/support (диалог обращения) @320',
        testInfo,
        '[role="dialog"]'
      )
      await adminPage.setViewportSize({ width: 1280, height: 900 })

      // Перезагрузка сохраняет id в адресе и снова открывает диалог поверх
      // списка; закрытие возвращает к очереди без id.
      await adminPage.reload()
      await expect(admin.detail).toBeVisible()
      await expect(adminPage).toHaveURL(
        new RegExp(`/admin/support/${requestId}$`)
      )
      await expect(admin.list).toBeVisible()

      await admin.closeDetail()
      await expect(adminPage).toHaveURL(/\/admin\/support$/)
      await expect(admin.list).toBeVisible()
      await expect(admin.detail).toHaveCount(0)

      // Возвращаемся в ту же карточку, чтобы продолжить ответ.
      await row.click()
      await expect(admin.detail).toBeVisible()
      await expect(adminPage).toHaveURL(
        new RegExp(`/admin/support/${requestId}$`)
      )

      // 5. Ответ с переносом строки: Shift+Enter, затем Enter отправляет.
      const replyField = admin.replyField

      await expect(replyField).toBeEnabled()
      await replyField.fill(REPLY_LINE_1)
      await replyField.press('Shift+Enter')
      await adminPage.keyboard.insertText(REPLY_LINE_2)
      await expect(replyField).toHaveValue(`${REPLY_LINE_1}\n${REPLY_LINE_2}`)

      const replied = adminPage.waitForResponse(
        (response) =>
          new URL(response.url()).pathname ===
            `${ADMIN_PATH}/${requestId}/messages` &&
          response.request().method() === 'POST' &&
          response.status() === 201
      )

      await replyField.press('Enter')
      await replied

      await expect(
        admin.detail
          .getByRole('status')
          .filter({ hasText: 'Ответ отправлен.' })
      ).toBeVisible()
      await expect(admin.thread).toContainText(REPLY_LINE_1)
      await expect(admin.thread).toContainText(REPLY_LINE_2)
      await expect(
        admin.thread.getByText(`Оператор: ${ADMIN_NAME}`)
      ).toBeVisible()
      await expect(
        admin.detail.getByText('Ожидает ответа клиента', { exact: true })
      ).toBeVisible()
      await expect(replyField).toHaveValue('')
      await expect(replyField).toBeFocused()

      // Ответ перевёл обращение в «ждёт клиента»: очередь «ждут ответа»
      // опустела, бейдж рейла исчез без перезагрузки.
      // Модальный диалог делает фон inert для дерева доступности, поэтому
      // сначала закрываем карточку и проверяем рейл, затем возвращаемся к ней
      // прямой ссылкой, чтобы продолжить сценарий закрытия.
      await admin.closeDetail()
      await expect(
        rail.getByRole('link', { name: 'Обращения', exact: true })
      ).toBeVisible()

      await adminPage.goto(`/admin/support/${requestId}`)
      await expect(admin.detail).toBeVisible()

      // 6. Клиент видит непрочитанный ответ бейджем, открывает чат и читает его.
      await page.reload()
      await expect(
        page
          .getByRole('navigation', { name: 'Разделы кабинета' })
          .getByRole('link', {
            name: 'Сообщения, непрочитанных: 1',
            exact: true,
          })
      ).toBeVisible()

      await page
        .getByRole('navigation', { name: 'Разделы сообщений' })
        .getByRole('link', { name: /Поддержка/ })
        .click()

      await expect(page).toHaveURL(/\/account\/messages\/support$/)
      await expect(client.thread).toContainText(REPLY_LINE_1)
      await expect(client.thread).toContainText(REPLY_LINE_2)
      await expect(
        client.thread.getByText('Поддержка', { exact: true })
      ).toBeVisible()
      await expect(
        client.chat.getByText('Ожидает ответа клиента', { exact: true })
      ).toBeVisible()

      // `read` снял непрочитанное: бейдж кабинета исчез и сервер отдаёт ноль.
      await expect(
        page
          .getByRole('navigation', { name: 'Разделы кабинета' })
          .getByRole('link', { name: 'Сообщения', exact: true })
      ).toBeVisible()

      const unread = await request.get(`${CLIENT_PATH}/unread-count`)

      expect(unread.status()).toBe(200)
      expect(
        ((await unread.json()) as { unreadCount: number }).unreadCount,
        'после прочтения непрочитанных нет'
      ).toBe(0)

      // 7. Админ закрывает обращение, клиент видит «Закрыто» по опросу (7 с).
      const closed = adminPage.waitForResponse(
        (response) =>
          new URL(response.url()).pathname === `${ADMIN_PATH}/${requestId}/close` &&
          response.status() === 200
      )

      await admin.closeButton.click()
      await closed

      await expect(
        admin.detail
          .getByRole('status')
          .filter({ hasText: 'Обращение закрыто.' })
      ).toBeVisible()
      await expect(
        admin.detail.getByText('Закрыто', { exact: true })
      ).toBeVisible()
      await expect(admin.replyField).toBeDisabled()
      await expect(
        admin.detail.getByText(
          'Обращение закрыто. Переоткройте, чтобы ответить.'
        )
      ).toBeVisible()
      await expect(admin.detailHeading).toBeFocused()

      await expect(
        client.chat.getByText('Закрыто', { exact: true })
      ).toBeVisible({ timeout: 15_000 })
      await expect(client.messageField).toHaveCount(0)
      await expect(client.newRequestButton).toBeVisible()
      // История по умолчанию свёрнута: раскрываем её кнопкой-заголовком,
      // и строка закрытого обращения становится видимой.
      await expect(client.historyToggle).toHaveAttribute(
        'aria-expanded',
        'false'
      )
      await client.openHistory()
      await expect(client.historyToggle).toHaveAttribute(
        'aria-expanded',
        'true'
      )
      await expect(client.historyRow(REPLY_LINE_1)).toBeVisible()

      // 8. Клиент начинает новое обращение. Сначала доказываем ветку 404:
      // закрытая строка истории запрашивает деталь, а сервер отвечает «нет».
      await client.newRequestButton.click()
      await expect(client.topicGroup).toBeVisible()
      await expect(client.messageField).toBeVisible()

      const notFoundDetail = async (route: Route): Promise<void> => {
        await route.fulfill({
          status: 404,
          contentType: 'application/problem+json',
          body: JSON.stringify({
            type: 'about:blank',
            title: 'Not Found',
            status: 404,
            errorCodes: ['support.request.notFound'],
          }),
        })
      }
      const detailPattern = (url: URL): boolean =>
        url.pathname === `/api/v1/support/requests/${requestId}`

      // Внедрение сбоя: доказательство ветки «Обращение не найдено» в экране.
      await page.route(detailPattern, notFoundDetail)
      await client.openHistory()
      await client.historyRow(REPLY_LINE_1).click()
      await expect(
        client.chat.getByText('Обращение не найдено.')
      ).toBeVisible()
      await expect(
        client.chat.getByRole('button', { name: 'Вернуться к переписке' })
      ).toBeVisible()
      await expectNoBlockingViolations(
        page,
        '/account/messages/support (обращение не найдено)',
        testInfo
      )
      await page.unroute(detailPattern, notFoundDetail)
      await client.chat
        .getByRole('button', { name: 'Вернуться к переписке' })
        .click()
      await expect(client.topicGroup).toBeVisible()

      await client.topicChip('Аккаунт').click()
      await expect(client.topic('Аккаунт')).toBeChecked()
      await client.messageField.fill(SECOND_MESSAGE)

      const secondCreated = page.waitForResponse(
        (response) =>
          new URL(response.url()).pathname === '/api/v1/support/requests' &&
          response.request().method() === 'POST' &&
          response.status() === 201
      )

      await client.sendButton.click()
      await secondCreated

      await expect(client.thread).toContainText(SECOND_MESSAGE)
      await expect(
        client.chat.getByText('Аккаунт', { exact: true })
      ).toBeVisible()
      await expect(
        client.chat.getByText('Ожидает ответа поддержки', { exact: true })
      ).toBeVisible()

      // Второе активное нельзя создать: формы нового обращения нет, а API
      // отвечает 409 `support.request.alreadyActive`.
      await expect(client.topicGroup).toHaveCount(0)
      await expect(client.newRequestButton).toHaveCount(0)
      await expect(page.getByRole('log')).toHaveCount(1)

      const conflict = await request.post('/api/v1/support/requests', {
        headers: { 'X-CSRF-TOKEN': await csrfToken(request) },
        data: {
          topic: 'Other',
          message: SECOND_MESSAGE,
          clientMessageId: randomUUID(),
        },
      })

      expect(conflict.status(), 'второе активное обращение запрещено').toBe(409)
      expect(
        ((await conflict.json()) as { errorCodes?: string[] }).errorCodes
      ).toContain('support.request.alreadyActive')
    } finally {
      await adminContext?.close()
      await closeActiveSupportRequest(playwright, 'mutations')
    }
  })

  test('чужое обращение не видно другому клиенту: API и кабинет закрыты', async ({
    browser,
    playwright,
    request,
  }) => {
    await closeActiveSupportRequest(playwright, 'mutations')

    const otherClient = await playwright.request.newContext({
      baseURL,
      storageState: storageStatePath('customer'),
    })
    const ownMessage = `E2E поддержка: чужое обращение ${RUN}`

    try {
      const requestId = await createSupportRequestViaApi(request, {
        topic: 'Booking',
        message: ownMessage,
      })

      const own = await request.get(`${CLIENT_PATH}/requests/${requestId}`)

      expect(own.status(), 'своё обращение читается').toBe(200)

      const foreign = await otherClient.get(
        `${CLIENT_PATH}/requests/${requestId}`
      )

      expect(foreign.status(), 'чужое обращение — 404, а не 403').toBe(404)
      expect(
        ((await foreign.json()) as { errorCodes?: string[] }).errorCodes
      ).toContain('support.request.notFound')

      const foreignSend = await otherClient.post(
        `${CLIENT_PATH}/requests/${requestId}/messages`,
        {
          headers: { 'X-CSRF-TOKEN': await csrfToken(otherClient) },
          data: {
            body: 'E2E чужое сообщение',
            clientMessageId: randomUUID(),
          },
        }
      )

      expect(foreignSend.status(), 'чужое сообщение — 404').toBe(404)

      const active = await otherClient.get(`${CLIENT_PATH}/active`)

      expect(active.status()).toBe(200)
      expect(
        ((await active.json()) as { request: { id: string } | null }).request
          ?.id,
        'чужое активное не отдаётся'
      ).not.toBe(requestId)

      const customerContext = await browser.newContext({
        baseURL,
        storageState: storageStatePath('customer'),
      })

      try {
        const customerPage = await customerContext.newPage()

        await customerPage.goto('/account/messages/support')
        await expect(
          customerPage.getByRole('heading', { name: 'Поддержка', level: 1 })
        ).toBeVisible()
        await expect(customerPage.getByText(ownMessage)).toHaveCount(0)
        await expect(
          customerPage.getByText('E2E чужое сообщение')
        ).toHaveCount(0)
      } finally {
        await customerContext.close()
      }
    } finally {
      await otherClient.dispose()
      await closeActiveSupportRequest(playwright, 'mutations')
    }
  })
})
