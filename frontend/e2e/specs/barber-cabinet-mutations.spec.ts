import { expect, test } from '../fixtures/test'
import type { Browser, BrowserContext } from '@playwright/test'

import { baseURL, fixtures, storageStatePath } from '../fixtures/accounts'
import {
  auditChange,
  cancelGuestBookings,
  createGuestBookings,
  createUpcomingBooking,
  fetchAdminAuditRows,
  fitsSalonSchedule,
  salonNoon,
  type GuestBooking,
} from '../fixtures/api'
import { expectNoBlockingViolations } from '../fixtures/axe'
import { CabinetPage } from '../pages/cabinet-page'

/**
 * `/barber` — мутирующие сцены кабинета (§4.4, §9.5).
 *
 * Два сценария делят одни и те же предстоящие записи витринного барбера: второй
 * (лента дня) создаёт сегодняшние визиты, первый (пустая страница) считает строки
 * «Ближайших». Поэтому тесты идут `serial`: при `fullyParallel` они гонялись бы за
 * один и тот же список.
 */
test.use({ storageState: storageStatePath('barber') })

test.describe.configure({ mode: 'serial' })

test.describe('кабинет барбера: пустая страница после действия', () => {
  /**
   * Ровно одно действие на прогон: сцена опустошает страницу «Ближайших», поэтому
   * в конце запись создаётся заново — следующий прогон видит тот же набор.
   */
  test('отмена последней записи страницы уводит на предыдущую, без пустого состояния', async ({
    page,
    playwright,
  }) => {
    const cabinet = new CabinetPage(page)

    await cabinet.goto()
    await cabinet.waitForUpcoming()

    try {
      // Самовосстановление: если прошлый прогон не успел вернуть запись,
      // возвращаем форму «20 + одна» перед сценарием.
      if ((await cabinet.pager.root.count()) === 0) {
        await createUpcomingBooking(playwright, {
          barberProfileId: fixtures.barberProfileId,
          barberServiceId: fixtures.barberServiceId,
          salonId: fixtures.salonId,
        })
        await page.reload()
        await cabinet.waitForUpcoming()
      }

      await cabinet.pager.clickNext()
      await cabinet.pager.expectRange('21–21')
      await expect(cabinet.rows).toHaveCount(1)

      const row = cabinet.rows.first()
      await row.getByRole('button', { name: 'Отменить' }).click()

      await expect(cabinet.actionDialog).toBeVisible()
      await cabinet.actionDialog
        .getByRole('button', { name: 'Отменить запись' })
        .click()
      await expect(
        cabinet.actionDialog.getByText('Укажите причину отмены.')
      ).toBeVisible()

      await cabinet.actionDialog
        .getByLabel('Причина отмены')
        .fill('Барбер заболел')
      await cabinet.actionDialog
        .getByRole('button', { name: 'Отменить запись' })
        .click()
      await expect(cabinet.actionDialog).toBeHidden()

      // Страница опустела: показываем предыдущую, а не «Ближайших записей нет.».
      await expect(cabinet.rows).toHaveCount(20)
      // Курсоры сшиваются: Ближайшие стали одностраничными, пагинатор исчез.
      await expect(cabinet.pager.root).toHaveCount(0)
      await expect(cabinet.listHeading).toHaveText('Ближайшие записи')
      await expect(page.getByText('Ближайших записей нет.')).toHaveCount(0)
    } finally {
      await createUpcomingBooking(playwright, {
        barberProfileId: fixtures.barberProfileId,
        barberServiceId: fixtures.barberServiceId,
        salonId: fixtures.salonId,
      })
    }
  })
})

/**
 * Лента дня: сегодняшние записи, окно, завершение визита и запись в окно.
 *
 * Сегодняшних записей в `seed.sql` нет, поэтому фикстура создаётся на текущий
 * момент. Записи гостевые: они принадлежат витринному барберу и не связаны с
 * аккаунтами, поэтому кабинеты клиентов и админский поиск по email их не видят.
 * Удаления брони в API нет — `finally` отменяет созданное; отменённая строка
 * остаётся в истории барбера, поэтому сценарий не требует ровно двух строк дня,
 * а ищет свои.
 *
 * Сценарий зависит от календаря: начавшийся визит опирается на пятиминутный
 * допуск создания, а второй визит (через час) должен уместиться в те же сутки.
 * Последний час перед полуночью тест честно пропускается, а не падает на чужом
 * часовом поясе.
 */
/**
 * Хвост гостевых имён: уникален для прогона.
 *
 * Отменённая запись остаётся в истории барбера (удаления брони в API нет), поэтому
 * повторный прогон в тот же день нашёл бы две строки с одним именем. Свободный
 * интервал отмена освобождает, так что время записи менять не нужно.
 */
const RUN_TOKEN = String(Date.now() % 10_000)

/** Гость, чей визит уже начался: на нём проверяется «Завершить». */
const STARTED_LAST_NAME = `Начавшийся ${RUN_TOKEN}`
/** Гость через час: между визитами остаётся окно больше двадцати минут. */
const LATER_LAST_NAME = `Позже ${RUN_TOKEN}`
/** Гость на завтра: его нет в ленте дня, но он есть в «Ближайших». */
const TOMORROW_LAST_NAME = `Завтра ${RUN_TOKEN}`

/** `YYYY-MM-DD` в поясе браузера — так же считает «сегодня» лента дня (D8). */
function localDateKey(date: Date): string {
  const month = String(date.getMonth() + 1).padStart(2, '0')
  const day = String(date.getDate()).padStart(2, '0')

  return `${date.getFullYear()}-${month}-${day}`
}

/** Пояс салонов из `seed.sql`: окно записи и его время живут в нём. */
const SALON_TIME_ZONE = 'Europe/Moscow'

/** `YYYY-MM-DD` в поясе салона — день записи-якоря окна (как в «Ближайших»). */
function salonDate(iso: string, timeZone: string): string {
  return new Intl.DateTimeFormat('en-CA', {
    year: 'numeric',
    month: '2-digit',
    day: '2-digit',
    timeZone,
  }).format(new Date(iso))
}

/** `HH:mm` в поясе салона — так время окна попадает в имя его кнопки. */
function salonTime(iso: string, timeZone: string): string {
  return new Intl.DateTimeFormat('ru-RU', {
    hour: '2-digit',
    minute: '2-digit',
    timeZone,
  }).format(new Date(iso))
}

const now = new Date()
// Допуск создания записи — пять минут: визит уже идёт, но `end_at` ещё впереди.
// Второй визит — через час: окно (34 минуты) видно, а до полуночи остаётся запас.
const startedAt = new Date(now.getTime() - 4 * 60_000)
const laterAt = new Date(now.getTime() + 60 * 60_000)
// Завтрашняя запись — полдень по салону: расписание 09:00–18:00 Europe/Moscow,
// поэтому сдвиг «+10 часов от местной полуночи» не годится вне пояса салона.
const tomorrowAt = salonNoon(1)

// «Сегодня» в ленте живёт по календарю браузера (D8), но создать запись можно
// только внутри окна салона: поздно вечером сегодняшних слотов уже нет, и сцена
// честно пропускается, а не падает на законном `409 outsideSchedule`.
const fitsToday =
  localDateKey(startedAt) === localDateKey(now) &&
  localDateKey(laterAt) === localDateKey(now) &&
  fitsSalonSchedule(startedAt) &&
  fitsSalonSchedule(laterAt)

test.describe('кабинет барбера: лента дня', () => {
  test('две записи сегодня, окно, завершение и запись в окно', async ({
    page,
    playwright,
  }) => {
    test.skip(
      !fitsToday,
      'сегодня уже нет места в окне салона на два визита'
    )

    // Фикстуры через API плюс axe на широкой странице — штатных тридцати секунд мало.
    test.slow()

    const cabinet = new CabinetPage(page)
    let created: GuestBooking[] = []

    try {
      created = await createGuestBookings(playwright, [
        { startAt: startedAt, lastName: STARTED_LAST_NAME },
        { startAt: laterAt, lastName: LATER_LAST_NAME },
        { startAt: tomorrowAt, lastName: TOMORROW_LAST_NAME },
      ])

      // Окно между завершённым визитом и следующим клиентом. Его имя считаем по
      // фактическим временам записей в поясе салона: ведущее и хвостовое окна дня
      // тоже могут быть на экране, поэтому `.first()` неоднозначен.
      const intendedGap = cabinet.dayList.getByRole('button', {
        name: `Занять время с ${salonTime(
          new Date(Date.parse(created[0].startAt) + 30 * 60_000).toISOString(),
          SALON_TIME_ZONE
        )} до ${salonTime(created[1].startAt, SALON_TIME_ZONE)}`,
      })

      const requests: string[] = []
      page.on('request', (request) => {
        if (new URL(request.url()).pathname === '/api/v1/barber/bookings') {
          requests.push(request.url())
        }
      })

      await cabinet.goto()

      // 1. Вид по умолчанию — «Сегодня» (D1).
      await expect(cabinet.tab('Сегодня')).toHaveAttribute(
        'aria-selected',
        'true'
      )
      await expect(cabinet.dayHeading).toBeVisible()

      // 2. Сегодняшние строки в ленте, завтрашней нет, между визитами окно.
      await expect(
        cabinet.dayList.getByText(`E2E ${STARTED_LAST_NAME}`)
      ).toBeVisible()
      await expect(
        cabinet.dayList.getByText(`E2E ${LATER_LAST_NAME}`)
      ).toBeVisible()
      await expect(
        cabinet.dayList.getByText(`E2E ${TOMORROW_LAST_NAME}`),
        'завтрашняя запись в день не попадает'
      ).toHaveCount(0)
      await expect(
        cabinet.dayList.getByText(/свободно \d+ мин/).first()
      ).toBeVisible()
      await expect(intendedGap).toBeVisible()

      // 3. «Завершить»: визит уходит из ленты дня в «Историю», объявление прежнее.
      // «Сегодня» показывает только Pending/Confirmed, поэтому закрытой строки
      // в ней больше нет.
      const startedRow = () =>
        cabinet.dayRows.filter({ hasText: `E2E ${STARTED_LAST_NAME}` })

      await startedRow().getByRole('button', { name: 'Завершить' }).click()

      await expect(
        page.getByRole('status').filter({ hasText: 'Визит завершён.' })
      ).toBeVisible()
      await expect(startedRow()).toHaveCount(0)

      // 4. Окно между завершённым визитом и следующим клиентом осталось: окна
      // считаются по всему дню. Завершённая строка переезжает в «Историю», а её
      // время остаётся занятым; ждём именно это окно, а не первое в ленте.
      await expect(
        cabinet.dayList.getByText(/свободно \d+ мин/).first()
      ).toBeVisible()

      await expect(intendedGap).toBeVisible()
      await intendedGap.click()

      const dialog = cabinet.bookingDialog

      await expect(dialog).toBeVisible()
      await expect(dialog.locator('#barber-booking-date')).toHaveValue(
        salonDate(created[1].startAt, SALON_TIME_ZONE)
      )

      // Салон и услугу барбер выбирает сам: после выбора появляется сетка, а
      // ближайший к окну слот подсвечен. Дата окна — календарный день салона
      // записи-якоря (как в «Ближайших»), а не день браузера: на стыке суток
      // выбранный день может не совпадать с локальным днём мастера.
      await dialog
        .getByRole('combobox', { name: 'Услуга' })
        .selectOption({ index: 1 })

      const checkedSlot = dialog.locator(
        'input[name="barber-booking-slot"]:checked'
      )
      const noSlots = dialog.getByText(
        /Свободного времени на этот день нет\.|В этот день мастер не работает\.|Выберите дату\./
      )

      await expect
        .poll(async () => (await checkedSlot.count()) + (await noSlots.count()), {
          message: 'слоты загрузились',
        })
        .toBeGreaterThan(0)

      if ((await checkedSlot.count()) > 0) {
        await expect(checkedSlot, 'предвыбран ровно один слот').toHaveCount(1)
      }

      await page.keyboard.press('Escape')
      await expect(dialog).toBeHidden()

      // 5. «Ближайшие» показывает завтра; возврат в «Сегодня» не делает запросов.
      await cabinet.openTab('Ближайшие')
      await expect(cabinet.listHeading).toHaveText('Ближайшие записи')
      await expect(
        cabinet.panel.getByText(`E2E ${TOMORROW_LAST_NAME}`)
      ).toBeVisible()

      const beforeReturn = requests.length

      await cabinet.openTab('Сегодня')
      await expect(cabinet.dayHeading).toBeVisible()
      await expect(
        cabinet.dayList.getByText(`E2E ${LATER_LAST_NAME}`)
      ).toBeVisible()

      expect(
        requests.length,
        'переключение вкладок не перезапрашивает записи'
      ).toBe(beforeReturn)

      // 6. Ширина и axe: панель меняется внутри одного `tabpanel`.
      const overflow = await page.evaluate(
        () =>
          document.documentElement.scrollWidth -
          document.documentElement.clientWidth
      )

      expect(overflow).toBeLessThanOrEqual(0)
      await expectNoBlockingViolations(
        page,
        '/barber (сегодня, с записями)',
        test.info()
      )
    } finally {
      await cancelGuestBookings(
        playwright,
        created.map((booking) => booking.id)
      )
    }
  })
})

/** Гость, чью цену правит барбер: имя уникально для прогона. */
const PRICE_LAST_NAME = `Цена ${RUN_TOKEN}`

/** Полдень следующего дня по салону: расписание 09:00–18:00 Europe/Moscow. */
const pricedAt = salonNoon(1)

/**
 * Отдельный админский контекст.
 *
 * Журнал закрыт `AdminOnly`, а барбер не должен делить cookie с администратором:
 * иначе сцена проверяла бы чтение журнала от лица владельца профиля. Хелпер
 * дублируется по спекам намеренно — в общие фикстуры его не выносят.
 */
function openAdminContext(browser: Browser): Promise<BrowserContext> {
  return browser.newContext({
    baseURL,
    storageState: storageStatePath('admin'),
    viewport: { width: 1280, height: 900 },
    reducedMotion: 'reduce',
  })
}

/**
 * Правка цены визита из кабинета барбера (#97).
 *
 * Своя гостевая запись вместо общей фикстуры: `untouchedId` в админских сценах
 * утверждает «ничего не изменилось», а отменённые строки цену уже не примут.
 * Уборка — отмена в `finally`, чтобы повторный прогон стартовал с той же базы.
 */
test.describe('кабинет барбера: цена визита', () => {
  test('меняет цену визита, показывает сумму в строке и пишет журнал', async ({
    page,
    playwright,
    browser,
  }) => {
    test.slow()

    const cabinet = new CabinetPage(page)
    let created: GuestBooking[] = []
    let adminContext: BrowserContext | null = null

    try {
      created = await createGuestBookings(playwright, [
        { startAt: pricedAt, lastName: PRICE_LAST_NAME },
      ])

      const booking = created[0]

      await cabinet.goto()
      await cabinet.openTab('Ближайшие')

      const row = cabinet.rows.filter({
        hasText: `E2E ${PRICE_LAST_NAME}`,
      })

      await expect(row).toBeVisible()

      // Кнопка живёт рядом с суммой: доступное имя уточняет время визита.
      await cabinet.priceButtonOf(row).click()
      await expect(cabinet.priceDialog).toBeVisible()

      // axe — с открытым диалогом на 1280: проверяется сам диалог, а не затемнённый
      // под оверлеем фон (контраст под модальным затемнением — намеренное состояние).
      await expectNoBlockingViolations(
        page,
        '/barber (диалог цены визита)',
        test.info(),
        '[role="dialog"]'
      )

      await cabinet.priceInput.fill('2000')
      await cabinet.savePriceButton.click()

      await expect(cabinet.priceDialog).toBeHidden()
      await expect(
        page.getByRole('status').filter({ hasText: 'Цена визита обновлена.' })
      ).toBeVisible()
      await expect(row).toContainText(/2\s*000/)

      // Сервер отдаёт ту же сумму: строка не «покрасивела» локально.
      const list = await page.request.get(
        '/api/v1/barber/bookings?scope=upcoming&pageSize=100'
      )

      expect(list.status(), 'GET /api/v1/barber/bookings').toBe(200)

      const body = (await list.json()) as {
        items: { id: string; price: number }[]
      }

      expect(
        body.items.find((item) => item.id === booking.id)?.price,
        'цена визита в кабинете барбера'
      ).toBe(2000)

      // Журнал: ровно одна строка booking.updated с changes.price числами.
      adminContext = await openAdminContext(browser)

      const rows = await fetchAdminAuditRows(
        adminContext.request,
        'booking',
        booking.id
      )

      expect(rows).toHaveLength(1)
      expect(rows[0].action).toBe('booking.updated')

      const price = auditChange(rows[0], 'price')

      expect(price?.from).toBe(30)
      expect(price?.to).toBe(2000)
    } finally {
      await adminContext?.close()
      await cancelGuestBookings(
        playwright,
        created.map((booking) => booking.id)
      )
    }
  })
})
