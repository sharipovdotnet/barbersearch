/**
 * Поведенческая проба попапов Base UI на живом приложении.
 *
 * Ветка `audit/popups-base-ui-vs-platform`, режим аудита: исходники не читаются
 * на запись и не меняются. Скрипт только открывает страницу, дёргает попапы и
 * снимает DOM-факты (роль, aria, top layer, скролл-лок, фокус, Escape, лайт-дизмисс,
 * prefers-reduced-motion, тач). Один и тот же товар проверяется в четырёх режимах.
 *
 * Запуск (dev-сервер уже поднят на 5173):
 *   node verification/popups-audit-probe.mjs
 *
 * Результат: JSON в C:\Users\Hrust\AppData\Local\Temp\mwg-audit\probe\results.json
 * и компактный JSON в stdout. Код выхода 0 при частичном успехе: упавший сценарий
 * помечается status:'error'/'skipped' с причиной, остальные всё равно собираются.
 */
import { mkdirSync, writeFileSync } from 'node:fs'
import { dirname } from 'node:path'

import { chromium } from 'playwright'

const BASE = process.env.BASE_URL ?? 'http://localhost:5173'
const OUT =
  process.env.PROBE_OUT ??
  'C:/Users/Hrust/AppData/Local/Temp/mwg-audit/probe/results.json'
const VIEWPORT = { width: 1280, height: 900 }

const SESSION_USER = {
  id: '11111111-1111-1111-1111-111111111111',
  email: 'rustamshar@inbox.ru',
  role: 'Admin',
  barberProfileId: null,
  isEmailVerified: true,
}

/** Ответ `/api/v1/addresses/cities` в форме guard'а `isCitySuggestionList`. */
const CITIES = [
  {
    providerId: 'city-1',
    display: 'г. Екатеринбург',
    city: 'Екатеринбург',
    region: 'Свердловская область',
    country: 'Россия',
    latitude: 56.8389,
    longitude: 60.6057,
  },
  {
    providerId: 'city-2',
    display: 'г. Екатеринбург, посёлок Шабровский',
    city: 'Екатеринбург',
    region: 'Свердловская область',
    country: 'Россия',
    latitude: 56.6612,
    longitude: 60.5229,
  },
]

const report = {
  base: BASE,
  startedAt: new Date().toISOString(),
  viewport: VIEWPORT,
  scenarios: {},
}

const round = (n) => Math.round(n * 10) / 10
const startedAt = Date.now()

/** Утилиты живут в странице: calc-факты снимаем только из DOM. */
function probeHelpers() {
  const describe = (el) => {
    if (!el) return null
    return {
      tag: el.tagName,
      id: el.id || null,
      slot: el.getAttribute('data-slot'),
      role: el.getAttribute('role'),
      ariaModal: el.getAttribute('aria-modal'),
      label: el.getAttribute('aria-label'),
      text: (el.textContent ?? '').trim().slice(0, 60),
      tabIndex: el.getAttribute('tabindex'),
      isBody: el === document.body,
      inHeader: !!el.closest('header'),
      inDialog: !!el.closest('[data-slot="dialog-content"]'),
      inMenu: !!el.closest('[role="menu"]'),
      html: (el.outerHTML ?? '').slice(0, 120),
    }
  }
  const box = (el) => {
    if (!el) return null
    const r = el.getBoundingClientRect()
    return {
      x: Math.round(r.x),
      y: Math.round(r.y),
      w: Math.round(r.width),
      h: Math.round(r.height),
      bottom: Math.round(r.bottom),
    }
  }
  const topLayer = (el) => {
    if (!el) return null
    let popoverOpen = null
    let modalPseudo = null
    try {
      popoverOpen = el.matches(':popover-open')
    } catch {
      popoverOpen = 'unsupported'
    }
    try {
      modalPseudo = el.matches(':modal')
    } catch {
      modalPseudo = 'unsupported'
    }
    return {
      popoverOpen,
      modalPseudo,
      isNativeDialog: el.tagName === 'DIALOG',
      hasPopoverAttr: el.hasAttribute('popover'),
      nativeOpenAttr: el.tagName === 'DIALOG' ? el.hasAttribute('open') : null,
    }
  }
  const motion = (el) => {
    if (!el) return null
    const cs = getComputedStyle(el)
    return {
      transitionProperty: cs.transitionProperty,
      transitionDuration: cs.transitionDuration,
      animationName: cs.animationName,
      animationDuration: cs.animationDuration,
      animationFillMode: cs.animationFillMode,
      willChange: cs.willChange,
    }
  }
  const chain = (el, limit = 6) => {
    const out = []
    for (let node = el; node && out.length < limit; node = node.parentElement) {
      out.push(
        node.tagName.toLowerCase() +
          (node.getAttribute('data-slot')
            ? `[${node.getAttribute('data-slot')}]`
            : '') +
          (node.id ? `#${node.id}` : '')
      )
    }
    return out
  }
  const dataAttrs = (el) =>
    el
      ? [...el.attributes]
          .filter((a) => a.name.startsWith('data-'))
          .map((a) => `${a.name}=${a.value}`)
      : null
  window.__probe = { describe, box, topLayer, motion, chain, dataAttrs }
}

async function setupPage(browser, { auth = 'user', contextOptions = {} } = {}) {
  const context = await browser.newContext({
    viewport: VIEWPORT,
    ...contextOptions,
  })
  await context.addInitScript(probeHelpers)
  // Catch-all первым: последующие маршруты регистрируются позже и выигрывают.
  await context.route('**/api/**', (route) =>
    route.fulfill({
      status: 200,
      contentType: 'application/json',
      body: '{}',
    })
  )
  await context.route('**/api/v1/addresses/cities*', (route) =>
    route.fulfill({
      status: 200,
      contentType: 'application/json',
      body: JSON.stringify(CITIES),
    })
  )
  if (auth === 'user') {
    await context.route('**/api/v1/auth/me', (route) =>
      route.fulfill({
        status: 200,
        contentType: 'application/json',
        body: JSON.stringify(SESSION_USER),
      })
    )
  } else {
    await context.route('**/api/v1/auth/me', (route) =>
      route.fulfill({
        status: 401,
        contentType: 'application/json',
        body: JSON.stringify({
          type: 'about:blank',
          title: 'Unauthorized',
          status: 401,
          errorCodes: ['auth.required'],
        }),
      })
    )
  }
  await context.addCookies([
    { name: 'barbersearch.cookie-notice', value: '1', url: BASE },
  ])

  const page = await context.newPage()
  await page.goto(`${BASE}/`, { waitUntil: 'domcontentloaded' })
  // Сессия поднимается после /auth/me; ждём именно нужный триггер шапки.
  const trigger =
    auth === 'user'
      ? 'header button[aria-haspopup="menu"]'
      : 'header button[data-slot="dialog-trigger"]'
  await page
    .locator(trigger)
    .first()
    .waitFor({ state: 'visible', timeout: 10000 })
    .catch(() => {})
  await page.waitForTimeout(400)

  return { context, page }
}

/* ------------------------------------------------------------------ A) меню */

async function scenarioAccountMenu(browser) {
  const scenario = { status: 'ok', steps: {} }
  let context
  try {
    const setup = await setupPage(browser, { auth: 'user' })
    context = setup.context
    const page = setup.page

    scenario.steps.triggerBefore = await page.evaluate(() => {
      const t = document.querySelector('header button[aria-haspopup="menu"]')
      if (!t) return null
      return {
        tag: t.tagName,
        ariaHaspopup: t.getAttribute('aria-haspopup'),
        ariaExpanded: t.getAttribute('aria-expanded'),
        ariaControls: t.getAttribute('aria-controls'),
        label: t.getAttribute('aria-label'),
        slot: t.getAttribute('data-slot'),
        activeIsTrigger: document.activeElement === t,
      }
    })
    if (!scenario.steps.triggerBefore) {
      scenario.status = 'skipped'
      scenario.reason =
        'в шапке нет button[aria-haspopup="menu"] — сессия не поднялась'
      return scenario
    }

    const trigger = page.locator('header button[aria-haspopup="menu"]').first()
    await trigger.click()
    await page
      .locator('[role="menu"]')
      .first()
      .waitFor({ state: 'visible', timeout: 5000 })
    await page.waitForTimeout(300)

    scenario.steps.open = await page.evaluate(() => {
      const popup = document.querySelector('[role="menu"]')
      const trig = document.querySelector('header button[aria-haspopup="menu"]')
      const id = trig?.getAttribute('aria-controls') ?? null
      return {
        triggerExpanded: trig?.getAttribute('aria-expanded'),
        triggerControls: id,
        ariaControlsResolvesToPopup: id
          ? document.getElementById(id) === popup
          : null,
        popupTag: popup.tagName,
        role: popup.getAttribute('role'),
        ariaLabel: popup.getAttribute('aria-label'),
        ariaLabelledby: popup.getAttribute('aria-labelledby'),
        slot: popup.getAttribute('data-slot'),
        dataAttrs: window.__probe.dataAttrs(popup),
        parentChain: window.__probe.chain(popup),
        portaledToBody:
          !popup.closest('#root') && document.body.contains(popup),
        topLayer: window.__probe.topLayer(popup),
        rect: window.__probe.box(popup),
        menuItems: popup.querySelectorAll('[role="menuitem"]').length,
        /* Base UI ставит фокус внутрь попапа — снимаем, куда именно. */
        activeElement: window.__probe.describe(document.activeElement),
        motion: window.__probe.motion(popup),
        zIndex: getComputedStyle(popup).zIndex,
        /* Невидимая подложка Base UI, которая ловит клик «мимо» попапа. */
        internalBackdrop: (() => {
          const b = document.querySelector('[data-base-ui-inert][role="presentation"]')
          if (!b) return null
          const cs = getComputedStyle(b)
          return {
            role: b.getAttribute('role'),
            rect: window.__probe.box(b),
            pointerEvents: cs.pointerEvents,
            zIndex: cs.zIndex,
            position: cs.position,
            clipPath: b.style.clipPath,
            dataAttrs: window.__probe.dataAttrs(b),
          }
        })(),
        portalContainer: window.__probe.chain(popup)[2] ?? null,
        portalContainerIsBodyChild:
          popup.parentElement?.parentElement?.parentElement === document.body,
      }
    })

    // Клавиатурная навигация: куда уходит фокус с самого попапа.
    await page.keyboard.press('ArrowDown')
    await page.waitForTimeout(200)
    scenario.steps.afterArrowDown = await page.evaluate(() => ({
      activeElement: window.__probe.describe(document.activeElement),
    }))

    await page.keyboard.press('Escape')
    await page.waitForTimeout(400)
    scenario.steps.escape = await page.evaluate(() => ({
      menuCount: document.querySelectorAll('[role="menu"]').length,
      triggerExpanded: document
        .querySelector('header button[aria-haspopup="menu"]')
        ?.getAttribute('aria-expanded'),
      focusReturnedToTrigger:
        document.activeElement ===
        document.querySelector('header button[aria-haspopup="menu"]'),
      activeElement: window.__probe.describe(document.activeElement),
    }))

    // Повторное открытие — уже мышью — и клик вне попапа.
    await trigger.click()
    await page
      .locator('[role="menu"]')
      .first()
      .waitFor({ state: 'visible', timeout: 5000 })
    await page.waitForTimeout(200)

    const point = { x: 8, y: 620 }
    scenario.steps.outsideClick = {
      point,
      hitTarget: await page.evaluate(
        ({ x, y }) => window.__probe.describe(document.elementFromPoint(x, y)),
        point
      ),
    }
    await page.mouse.click(point.x, point.y)
    await page.waitForTimeout(400)
    scenario.steps.outsideClick.result = await page.evaluate(() => ({
      menuCount: document.querySelectorAll('[role="menu"]').length,
      triggerExpanded: document
        .querySelector('header button[aria-haspopup="menu"]')
        ?.getAttribute('aria-expanded'),
      activeElement: window.__probe.describe(document.activeElement),
    }))
  } catch (error) {
    scenario.status = 'error'
    scenario.reason = String(error?.message ?? error)
  } finally {
    await context?.close()
  }
  return scenario
}

/* --------------------------------------------------------------- B) модалка */

async function scenarioLoginDialog(browser) {
  const scenario = { status: 'ok', steps: {} }
  let context
  try {
    const setup = await setupPage(browser, { auth: 'anonymous' })
    context = setup.context
    const page = setup.page

    const trigger = page.locator('header button[data-slot="dialog-trigger"]').first()
    if ((await trigger.count()) === 0) {
      scenario.status = 'skipped'
      scenario.reason =
        'в шапке нет кнопки входа (data-slot="dialog-trigger") для анонима'
      return scenario
    }

    scenario.steps.beforeOpen = await page.evaluate(() => {
      const t = document.querySelector('header button[data-slot="dialog-trigger"]')
      return {
        triggerText: (t?.textContent ?? '').trim().slice(0, 40),
        triggerAriaHaspopup: t?.getAttribute('aria-haspopup') ?? null,
        triggerAriaExpanded: t?.getAttribute('aria-expanded') ?? null,
        bodyOverflow: getComputedStyle(document.body).overflow,
        htmlOverflow: getComputedStyle(document.documentElement).overflow,
        bodyInlineStyle: document.body.getAttribute('style'),
        activeElement: window.__probe.describe(document.activeElement),
      }
    })

    await trigger.click()
    await page
      .locator('[data-slot="dialog-content"]')
      .first()
      .waitFor({ state: 'visible', timeout: 5000 })
    await page.waitForTimeout(350)

    scenario.steps.open = await page.evaluate(() => {
      const el = document.querySelector('[data-slot="dialog-content"]')
      const overlay = document.querySelector('[data-slot="dialog-overlay"]')
      const labelledBy = el.getAttribute('aria-labelledby')
      const titleEl = labelledBy ? document.getElementById(labelledBy) : null
      const describedBy = el.getAttribute('aria-describedby')
      const descEl = describedBy ? document.getElementById(describedBy) : null
      const root = document.getElementById('root')
      const cy = window.innerHeight / 2
      const cx = window.innerWidth / 2
      return {
        tag: el.tagName,
        role: el.getAttribute('role'),
        ariaModal: el.getAttribute('aria-modal'),
        ariaLabelledby: labelledBy,
        labelledByText: titleEl ? (titleEl.textContent ?? '').trim() : null,
        ariaDescribedby: describedBy,
        describedByText: descEl
          ? (descEl.textContent ?? '').trim().slice(0, 80)
          : null,
        hasOpenAttr: el.hasAttribute('open'),
        slot: el.getAttribute('data-slot'),
        dataAttrs: window.__probe.dataAttrs(el),
        parentChain: window.__probe.chain(el),
        portaledToBody: !el.closest('#root') && document.body.contains(el),
        rect: window.__probe.box(el),
        topLayer: window.__probe.topLayer(el),
        zIndex: getComputedStyle(el).zIndex,
        pointerEvents: getComputedStyle(el).pointerEvents,
        motion: window.__probe.motion(el),
        scrollLock: {
          bodyOverflow: getComputedStyle(document.body).overflow,
          bodyOverflowY: getComputedStyle(document.body).overflowY,
          bodyInlineStyle: document.body.getAttribute('style'),
          bodyDataAttrs: window.__probe.dataAttrs(document.body),
          htmlOverflow: getComputedStyle(document.documentElement).overflow,
          htmlInlineStyle: document.documentElement.getAttribute('style'),
          rootDataAttrs: window.__probe.dataAttrs(root),
        },
        background: {
          rootAriaHidden: root.getAttribute('aria-hidden'),
          rootInertAttr: root.hasAttribute('inert'),
          rootInertProp: root.inert === true,
          bodyChildren: [...document.body.children].map((n) => ({
            tag: n.tagName,
            slot: n.getAttribute('data-slot'),
            ariaHidden: n.getAttribute('aria-hidden'),
            inertAttr: n.hasAttribute('inert'),
            inertProp: n.inert === true,
          })),
          overlay: overlay
            ? {
                slot: overlay.getAttribute('data-slot'),
                rect: window.__probe.box(overlay),
                backgroundColor: getComputedStyle(overlay).backgroundColor,
                backdropFilter: getComputedStyle(overlay).backdropFilter,
                ariaHidden: overlay.getAttribute('aria-hidden'),
              }
            : null,
          elementAtCentre: window.__probe.describe(
            document.elementFromPoint(cx, cy)
          ),
        },
        initialFocus: window.__probe.describe(document.activeElement),
        tabIndexOnPopup: el.getAttribute('tabindex'),
        inertMarkup: {
          rootAttrInert: root.getAttribute('inert'),
          rootOuterStart: (root.outerHTML ?? '').slice(0, 90),
          elementsWithInertAttr: document.querySelectorAll('[inert]').length,
          elementsWithAriaHiddenTrue: document.querySelectorAll(
            '[aria-hidden="true"]'
          ).length,
          dialogPortalAttrs: window.__probe.dataAttrs(
            document.querySelector('[data-slot="dialog-portal"]')
          ),
        },
      }
    })

    // Начальный фокус может доезжать до первого поля не мгновенно — смотрим ещё раз.
    await page.waitForTimeout(700)
    scenario.steps.initialFocusSettled = await page.evaluate(() =>
      window.__probe.describe(document.activeElement)
    )

    // Фокус-трап: два Tab не должны выпускать из попапа.
    await page.keyboard.press('Tab')
    await page.keyboard.press('Tab')
    scenario.steps.focusTrap = await page.evaluate(
      () => window.__probe.describe(document.activeElement)
    )

    await page.keyboard.press('Escape')
    await page.waitForTimeout(500)
    scenario.steps.escape = await page.evaluate(() => ({
      dialogCount: document.querySelectorAll('[data-slot="dialog-content"]')
        .length,
      overlayCount: document.querySelectorAll('[data-slot="dialog-overlay"]')
        .length,
      bodyOverflow: getComputedStyle(document.body).overflow,
      bodyInlineStyle: document.body.getAttribute('style'),
      rootAriaHidden: document.getElementById('root').getAttribute('aria-hidden'),
      focusReturnedToTrigger:
        document.activeElement ===
        document.querySelector('header button[data-slot="dialog-trigger"]'),
      activeElement: window.__probe.describe(document.activeElement),
    }))

    // Лайт-дизмисс: клик по подложке мимо попапа.
    await trigger.click()
    await page
      .locator('[data-slot="dialog-content"]')
      .first()
      .waitFor({ state: 'visible', timeout: 5000 })
    await page.waitForTimeout(300)
    const point = await page.evaluate(() => {
      const el = document.querySelector('[data-slot="dialog-content"]')
      const r = el.getBoundingClientRect()
      return {
        x: Math.max(Math.round(r.x) - 60, 6),
        y: Math.round(r.y) + 20,
      }
    })
    scenario.steps.outsideClick = {
      point,
      hitTarget: await page.evaluate(
        ({ x, y }) => window.__probe.describe(document.elementFromPoint(x, y)),
        point
      ),
    }
    await page.mouse.click(point.x, point.y)
    await page.waitForTimeout(600)
    scenario.steps.outsideClick.result = await page.evaluate(() => ({
      dialogCount: document.querySelectorAll('[data-slot="dialog-content"]')
        .length,
      overlayCount: document.querySelectorAll('[data-slot="dialog-overlay"]')
        .length,
      focusReturnedToTrigger:
        document.activeElement ===
        document.querySelector('header button[data-slot="dialog-trigger"]'),
      activeElement: window.__probe.describe(document.activeElement),
    }))

    /* Отдельное открытие: проверяем, действительно ли фон inert. Проба нарочно
       уводит фокус за пределы модалки, поэтому идёт последней — иначе она портит
       замеры Escape и фокус-трапа. */
    await trigger.click()
    await page
      .locator('[data-slot="dialog-content"]')
      .first()
      .waitFor({ state: 'visible', timeout: 5000 })
    await page.waitForTimeout(400)
    scenario.steps.backgroundFocusProbe = await page.evaluate(() => {
      const root = document.getElementById('root')
      const target = root.querySelector('a[href], button, input, select, textarea')
      target?.focus()
      return {
        target: window.__probe.describe(target),
        focusMovedIntoBackground: document.activeElement === target,
        rootInertAttr: root.hasAttribute('inert'),
        rootInertProp: root.inert === true,
        rootAriaHidden: root.getAttribute('aria-hidden'),
        rootDataAttrs: window.__probe.dataAttrs(root),
        elementsWithInertAttr: document.querySelectorAll('[inert]').length,
        activeImmediately: window.__probe.describe(document.activeElement),
      }
    })
    await page.waitForTimeout(300)
    scenario.steps.backgroundFocusProbe.activeAfterTick =
      await page.evaluate(() => window.__probe.describe(document.activeElement))
  } catch (error) {
    scenario.status = 'error'
    scenario.reason = String(error?.message ?? error)
  } finally {
    await context?.close()
  }
  return scenario
}

/* -------------------------------------------------------------- C) комбобокс */

async function scenarioCityCombobox(browser) {
  const scenario = { status: 'ok', steps: {} }
  let context
  try {
    const setup = await setupPage(browser, { auth: 'anonymous' })
    context = setup.context
    const page = setup.page

    const input = page.locator('#search-city')
    await input.waitFor({ state: 'visible', timeout: 8000 })

    scenario.steps.inputBefore = await page.evaluate(() => {
      const i = document.getElementById('search-city')
      return {
        tag: i.tagName,
        type: i.getAttribute('type'),
        role: i.getAttribute('role'),
        ariaExpanded: i.getAttribute('aria-expanded'),
        ariaControls: i.getAttribute('aria-controls'),
        ariaAutocomplete: i.getAttribute('aria-autocomplete'),
        ariaHaspopup: i.getAttribute('aria-haspopup'),
        autocompleteAttr: i.getAttribute('autocomplete'),
        rect: window.__probe.box(i),
      }
    })

    await input.click()
    await input.pressSequentially('Ека', { delay: 60 })
    // Дебаунс подсказок 250 мс + ответ заглушки.
    await page.waitForTimeout(900)

    const listbox = page.locator('[role="listbox"]').first()
    try {
      await listbox.waitFor({ state: 'visible', timeout: 5000 })
      scenario.steps.popupOpened = true
    } catch {
      scenario.steps.popupOpened = false
    }

    scenario.steps.open = await page.evaluate(() => {
      const i = document.getElementById('search-city')
      const list = document.querySelector('[role="listbox"]')
      if (!list) return { listboxPresent: false, inputValue: i.value }
      const popup = list.parentElement
      const controls = i.getAttribute('aria-controls')
      const iRect = i.getBoundingClientRect()
      const listRect = list.getBoundingClientRect()
      const popupRect = popup.getBoundingClientRect()
      return {
        listboxPresent: true,
        inputValue: i.value,
        ariaExpanded: i.getAttribute('aria-expanded'),
        ariaControls: controls,
        ariaControlsResolvesToPopup: controls
          ? document.getElementById(controls) === list ||
            document.getElementById(controls) === popup
          : null,
        ariaAutocomplete: i.getAttribute('aria-autocomplete'),
        ariaHaspopup: i.getAttribute('aria-haspopup'),
        ariaActivedescendant: i.getAttribute('aria-activedescendant'),
        listRole: list.getAttribute('role'),
        listLabel: list.getAttribute('aria-label'),
        optionCount: list.querySelectorAll('[role="option"]').length,
        optionTexts: [...list.querySelectorAll('[role="option"]')].map((o) =>
          (o.textContent ?? '').trim()
        ),
        comboboxRole: i.getAttribute('role'),
        popupSlot: popup.getAttribute('data-slot'),
        popupParentChain: window.__probe.chain(popup),
        portaledToBody:
          !popup.closest('#root') && document.body.contains(popup),
        topLayer: window.__probe.topLayer(popup),
        popupDataAttrs: window.__probe.dataAttrs(popup),
        inputRect: window.__probe.box(i),
        listRect: window.__probe.box(list),
        popupRect: window.__probe.box(popup),
        widthRatioListToInput:
          Math.round((listRect.width / iRect.width) * 100) / 100,
        sameWidthListVsInput:
          Math.abs(listRect.width - iRect.width) <= 1,
        motion: window.__probe.motion(list),
        zIndex: getComputedStyle(popup).zIndex,
      }
    })

    if (!scenario.steps.popupOpened) {
      scenario.status = 'partial'
      scenario.reason = 'список подсказок не открылся (роль/заглушка ответа)'
      return scenario
    }

    await page.keyboard.press('Escape')
    await page.waitForTimeout(400)
    scenario.steps.escape = await page.evaluate(() => {
      const i = document.getElementById('search-city')
      return {
        listboxCount: document.querySelectorAll('[role="listbox"]').length,
        ariaExpanded: i.getAttribute('aria-expanded'),
        ariaControls: i.getAttribute('aria-controls'),
        inputValue: i.value,
        documentHasFocus: document.hasFocus(),
        activeElement: window.__probe.describe(document.activeElement),
      }
    })
  } catch (error) {
    scenario.status = 'error'
    scenario.reason = String(error?.message ?? error)
  } finally {
    await context?.close()
  }
  return scenario
}

/* ------------------------------------------------- D) prefers-reduced-motion */

async function scenarioReducedMotion(browser) {
  const scenario = { status: 'ok', steps: {} }
  let context
  try {
    // 1. Меню аккаунта в reduced-motion контексте.
    const setup = await setupPage(browser, {
      auth: 'user',
      contextOptions: { reducedMotion: 'reduce' },
    })
    context = setup.context
    const page = setup.page

    scenario.steps.media = await page.evaluate(() => ({
      reduce: window.matchMedia('(prefers-reduced-motion: reduce)').matches,
      noPreference: window.matchMedia('(prefers-reduced-motion: no-preference)')
        .matches,
    }))

    const trigger = page.locator('header button[aria-haspopup="menu"]').first()
    if ((await trigger.count()) === 0) {
      scenario.status = 'skipped'
      scenario.reason = 'меню аккаунта не появилось в reduced-motion контексте'
      return scenario
    }
    await trigger.click()
    await page
      .locator('[role="menu"]')
      .first()
      .waitFor({ state: 'visible', timeout: 5000 })
    await page.waitForTimeout(200)

    scenario.steps.accountMenu = await page.evaluate(() => {
      const popup = document.querySelector('[role="menu"]')
      const cs = getComputedStyle(popup)
      return {
        motion: window.__probe.motion(popup),
        hasAnimation: cs.animationName !== 'none' || cs.animationDuration !== '0s',
        hasTransition:
          cs.transitionDuration !== '0s' && cs.transitionProperty !== 'none',
        openDataAttrs: window.__probe.dataAttrs(popup),
      }
    })
    await page.keyboard.press('Escape')
    await page.waitForTimeout(250)

    // 2. Модалка входа в reduced-motion контексте (аноним).
    const anon = await setupPage(browser, {
      auth: 'anonymous',
      contextOptions: { reducedMotion: 'reduce' },
    })
    const anonPage = anon.page
    const loginTrigger = anonPage
      .locator('header button[data-slot="dialog-trigger"]')
      .first()
    if ((await loginTrigger.count()) === 0) {
      scenario.status = 'partial'
      scenario.reason =
        'reduced-motion: меню снято, кнопки входа для анонима нет'
      await anon.context.close()
      return scenario
    }
    await loginTrigger.click()
    await anonPage
      .locator('[data-slot="dialog-content"]')
      .first()
      .waitFor({ state: 'visible', timeout: 5000 })
    await anonPage.waitForTimeout(200)

    scenario.steps.loginDialog = await anonPage.evaluate(() => {
      const el = document.querySelector('[data-slot="dialog-content"]')
      const overlay = document.querySelector('[data-slot="dialog-overlay"]')
      const cs = getComputedStyle(el)
      return {
        popupMotion: window.__probe.motion(el),
        overlayMotion: window.__probe.motion(overlay),
        hasAnimation: cs.animationName !== 'none',
        hasTransition:
          cs.transitionDuration !== '0s' && cs.transitionProperty !== 'none',
        openDataAttrs: window.__probe.dataAttrs(el),
      }
    })

    // Есть ли вообще в таблицах стилей блок prefers-reduced-motion и какие правила он несёт.
    scenario.steps.cssMediaRules = await anonPage.evaluate(() => {
      const found = []
      for (const sheet of document.styleSheets) {
        let rules
        try {
          rules = sheet.cssRules
        } catch {
          continue
        }
        for (const rule of rules) {
          if (
            rule instanceof CSSMediaRule &&
            rule.conditionText.includes('prefers-reduced-motion')
          ) {
            found.push({
              condition: rule.conditionText,
              selectors: [...rule.cssRules].slice(0, 12).map((r) => r.selectorText),
              count: rule.cssRules.length,
            })
          }
        }
      }
      return { count: found.length, blocks: found.slice(0, 5) }
    })
    await anon.context.close()
  } catch (error) {
    scenario.status = 'error'
    scenario.reason = String(error?.message ?? error)
  } finally {
    await context?.close()
  }
  return scenario
}

/* --------------------------------------------------------------- E) тач-режим */

async function scenarioTouch(browser) {
  const scenario = { status: 'ok', steps: {} }
  let context
  try {
    const setup = await setupPage(browser, {
      auth: 'user',
      contextOptions: {
        viewport: { width: 390, height: 844 },
        hasTouch: true,
        isMobile: true,
        deviceScaleFactor: 3,
      },
    })
    context = setup.context
    const page = setup.page

    scenario.steps.env = await page.evaluate(() => ({
      innerWidth: window.innerWidth,
      innerHeight: window.innerHeight,
      hover: window.matchMedia('(hover: hover)').matches,
      anyHover: window.matchMedia('(any-hover: hover)').matches,
      pointerCoarse: window.matchMedia('(pointer: coarse)').matches,
      maxTouchPoints: navigator.maxTouchPoints,
    }))

    const trigger = page.locator('header button[aria-haspopup="menu"]').first()
    if ((await trigger.count()) === 0) {
      scenario.status = 'skipped'
      scenario.reason = 'на 390px меню аккаунта не отрисовалось'
      return scenario
    }

    const beforeTap = await page.evaluate(() => {
      const t = document.querySelector('header button[aria-haspopup="menu"]')
      const cs = getComputedStyle(t)
      return {
        backgroundColor: cs.backgroundColor,
        hovered: t.matches(':hover'),
        rect: window.__probe.box(t),
      }
    })

    await trigger.tap()
    await page.waitForTimeout(500)
    const afterTap = await page.evaluate(() => {
      const popup = document.querySelector('[role="menu"]')
      const t = document.querySelector('header button[aria-haspopup="menu"]')
      return {
        menuPresent: !!popup,
        menuRect: window.__probe.box(popup),
        triggerExpanded: t?.getAttribute('aria-expanded'),
        triggerDataAttrs: window.__probe.dataAttrs(t),
        triggerBackgroundColor: getComputedStyle(t).backgroundColor,
        triggerHovered: t.matches(':hover'),
        popupTopLayer: popup ? window.__probe.topLayer(popup) : null,
        activeElement: window.__probe.describe(document.activeElement),
      }
    })
    scenario.steps.openByTap = { beforeTap, afterTap }

    // Повторный тап по триггеру: должен закрыть меню (toggle).
    await trigger.tap()
    await page.waitForTimeout(500)
    scenario.steps.secondTapTogglesClosed = await page.evaluate(() => ({
      menuCount: document.querySelectorAll('[role="menu"]').length,
      triggerExpanded: document
        .querySelector('header button[aria-haspopup="menu"]')
        ?.getAttribute('aria-expanded'),
    }))

    // Открываем снова и тапаем вне меню.
    await trigger.tap()
    await page.waitForTimeout(500)
    await page.touchscreen.tap(20, 640)
    await page.waitForTimeout(500)
    scenario.steps.tapOutside = await page.evaluate(() => {
      const t = document.querySelector('header button[aria-haspopup="menu"]')
      return {
        menuCount: document.querySelectorAll('[role="menu"]').length,
        triggerExpanded: t?.getAttribute('aria-expanded'),
        triggerBackgroundColor: getComputedStyle(t).backgroundColor,
        triggerHovered: t.matches(':hover'),
        triggerDataAttrs: window.__probe.dataAttrs(t),
        activeElement: window.__probe.describe(document.activeElement),
      }
    })

    // Модалка входа тапом + закрытие тапом по подложке.
    const anon = await setupPage(browser, {
      auth: 'anonymous',
      contextOptions: {
        viewport: { width: 390, height: 844 },
        hasTouch: true,
        isMobile: true,
        deviceScaleFactor: 3,
      },
    })
    const anonPage = anon.page
    const loginTrigger = anonPage
      .locator('header button[data-slot="dialog-trigger"]')
      .first()
    if ((await loginTrigger.count()) === 0) {
      scenario.steps.loginDialog = {
        status: 'skipped',
        reason: 'нет кнопки входа на 390px',
      }
    } else {
      await loginTrigger.tap()
      await anonPage
        .locator('[data-slot="dialog-content"]')
        .first()
        .waitFor({ state: 'visible', timeout: 5000 })
      await anonPage.waitForTimeout(400)
      const opened = await anonPage.evaluate(() => {
        const el = document.querySelector('[data-slot="dialog-content"]')
        return {
          rect: window.__probe.box(el),
          bodyOverflow: getComputedStyle(document.body).overflow,
          scrollLockAttrs: window.__probe.dataAttrs(document.body),
          initialFocus: window.__probe.describe(document.activeElement),
        }
      })
      await anonPage.waitForTimeout(400)
      opened.initialFocusSettled = await anonPage.evaluate(() =>
        window.__probe.describe(document.activeElement)
      )
      const rect = opened.rect
      const tapPoint = {
        x: Math.max(rect.x - 20, 4),
        y: Math.min(rect.y + 30, 840),
      }
      await anonPage.touchscreen.tap(tapPoint.x, tapPoint.y)
      await anonPage.waitForTimeout(600)
      scenario.steps.loginDialog = {
        opened,
        tapPoint,
        tapOutsideClosed:
          (await anonPage.locator('[data-slot="dialog-content"]').count()) === 0,
      }
    }
    await anon.context.close()
  } catch (error) {
    scenario.status = 'error'
    scenario.reason = String(error?.message ?? error)
  } finally {
    await context?.close()
  }
  return scenario
}

/* ---------------------------------------------------------------------- main */

const browser = await chromium.launch()
try {
  report.scenarios.accountMenu = await scenarioAccountMenu(browser)
  report.scenarios.loginDialog = await scenarioLoginDialog(browser)
  report.scenarios.cityCombobox = await scenarioCityCombobox(browser)
  report.scenarios.reducedMotion = await scenarioReducedMotion(browser)
  report.scenarios.touch = await scenarioTouch(browser)
} catch (error) {
  report.fatal = String(error?.message ?? error)
} finally {
  await browser.close()
}

report.finishedAt = new Date().toISOString()
report.durationMs = Date.now() - startedAt
report.summary = Object.fromEntries(
  Object.entries(report.scenarios).map(([key, value]) => [
    key,
    value.status ?? 'unknown',
  ])
)

mkdirSync(dirname(OUT), { recursive: true })
writeFileSync(OUT, JSON.stringify(report, null, 2), 'utf8')

console.log(JSON.stringify(report))
process.exitCode = 0
