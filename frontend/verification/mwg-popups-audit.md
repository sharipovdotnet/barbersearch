# Попапы: base-ui против нативной платформы

Ветка `audit/popups-base-ui-vs-platform`, режим — только чтение. `src/**`, `package.json`,
`components.json`, `AGENT.md`, `.agents/**`, `node_modules/**` не менялись; записаны только этот
отчёт и probe-скрипт с логом (`verification/popups-audit-probe.mjs`, `...probe.txt`).

Стек на момент среза (2026-12-12): `@base-ui/react` `^1.9.0` (`package.json:20`), shadcn-стиль
`base-nova` (`components.json:3`). Ссылки на пакет даны от корня `frontend/`:
`node_modules/@base-ui/react/...` — это pnpm-симлинк на
`node_modules/.pnpm/@base-ui+react@1.9.0_@types_6c0bc86edf5896c19f7df9b7b88a9737/node_modules/@base-ui/react`.
Правило ссылок: факт о нашем коде — `путь:строка`, факт о платформе — id гайда
`modern-web-guidance` (`tooltip`, `dialog`, `menu`, `light-dismiss-a-dialog` и т.д.),
факт о пакете — путь в `node_modules`.

## Итог

- В таблице 7 позиций: **keep — 4, simplify — 2, replace — 0, needs-decision — 1**.
- Единственное место, где платформа сильнее, — модальный диалог: `<dialog>` + `showModal()` дают
  `aria-modal`, inert-фон и top layer «бесплатно» и доступны давно, а у Base UI всего этого нет
  (проба: `ariaModal=null`, `#root` без `inert`, фокус уходит в фон).
- Tooltip, меню и комбобокс нативно заменить нечем: `popover`, anchor positioning и `interestfor`
  новее нашего Baseline (`AGENT.md:1785-1788`), а нативного меню и фильтруемого списка в HTML нет.
- Главный вывод: вопрос не «base-ui или платформа», а «когда владелец поднимет Baseline»; до этого
  замена диалога — единственная осмысленная, но самая дорогая из возможных (42 контента в 35 файлах).
- Самописных попапов и ручного лайт-дизмисса нет (0 `createPortal`, 0 click-outside), поэтому
  `replace — 0`, и «переписывать самописное на нативное» — задача без предмета.

## Сводная таблица

Отдельной строки «самописный popover» нет: в `src` ноль `createPortal`, ноль click-outside-хуков и
ноль ручных `role="dialog"`/`"listbox"` (15 `role="alertdialog"` — это проп `DialogContent`, не свой
оверлей); единственный ручной дизмисс — `onBlur` у комбобокса (`src/components/suggestion-combobox.tsx:188`).
Оценка — строки кода и риск для выбранного вердикта, а не для гипотетической миграции.

| Примитив | base-ui даёт | Платформа даёт | Вердикт | Оценка |
|---|---|---|---|---|
| tooltip | Портал в `body`, позиционер Floating UI (flip/shift, `collisionPadding 5`), задержки 600/0 мс, delay-group 400 мс, Esc и клик вне, `data-starting/ending-style` | В Baseline — ничего: `popover="hint"` (Chrome 151 / Firefox 153, Safari нет) и `interestfor` (Chrome 149) новее среза; anchor positioning — Chrome 157 / Safari 27, Firefox нет | keep | 65 строк, из них ~20 несут смысл; риск низкий: поведение не наше, ломать нечего |
| dialog | `div` + портал, `role="dialog"` из стора, focus trap и возврат фокуса на JS, скролл-лок на `body`, Esc/клик по бэкдропу, удержание DOM до конца exit-анимации | `<dialog>` + `showModal()` (widely available с 2022-03-14, гайд `css-layout`) даёт `aria-modal`, inert-фон, top layer, `::backdrop`, Esc и возврат фокуса; `closedby` в Safari нет | needs-decision | 162 строки обвязки, 42 контента в 35 файлах, 13 форм, 12 тест-файлов; риск высокий: фокус, анимации, тесты |
| dropdown-menu (menu) | `role="menu"`/`menuitem`, стрелки, `loopFocus`, typeahead 500 мс, Esc, возврат фокуса, flip/shift, `data-side`/`data-align` | Нативного меню нет; `popover` — Baseline 2025-01-27, `position-area` — Chrome 129 / Firefox 147 / Safari 26, `focusgroup` — только Chrome/Edge 150 | keep | 265 строк, используются 7 экспортов из 15 (8 не используются); риск низкий |
| suggestion-combobox | `role="combobox"`/`listbox`, `aria-activedescendant` (virtual focus), `filter={null}`, `--anchor-width`, live-region `Combobox.Empty`/`Status`, `lazyFlip` | `<datalist>` не стилизуется и не фильтруется сервером; popover/anchor вне Baseline; нативного фильтруемого списка в HTML нет | simplify | 231 + 119 + 315 строк; правка ~10–20 строк; риск низкий: 403 строки тестов уже держат клавиатуру |
| ручной возврат фокуса после Dialog | Возврат фокуса делает `FloatingFocusManager`, есть `onOpenChangeComplete` | Нативный `<dialog>` возвращает фокус инициатору сам, `finalFocus` не нужен | simplify | ~10 строк в одном файле + 2 эталонных места; риск низкий |
| самописные попапы / ручной лайт-дизмисс | Не используются: 0 `createPortal`, 0 click-outside-хуков | Не применимо: закрытие и так даёт Base UI | keep | 0 строк, менять нечего |
| нативные `<select>` ×21, `<datalist>` ×2, `<details>` ×6 | Не используются | Это и есть платформа: попап списка рисует ОС/браузер | keep | 0 строк; риск низкий, замена была бы регрессом |

## По примитивам

### tooltip

**Что даёт base-ui.** Портальный `div` в `body`, top layer нет:
`node_modules/@base-ui/react/tooltip/portal/TooltipPortal.js:34` и
`node_modules/@base-ui/react/floating-ui-react/components/FloatingPortal.js:64`. Задержки: открытие
600 мс (`node_modules/@base-ui/react/tooltip/utils/constants.js:7`), закрытие 0 мс
(`node_modules/@base-ui/react/tooltip/store/TooltipStore.js:86`), окно delay-group 400 мс
(`node_modules/@base-ui/react/tooltip/provider/TooltipProvider.js:22`). Позиционирование — Floating UI:
дефолты `side='top'`, `align='center'`, `collisionPadding=5`
(`node_modules/@base-ui/react/tooltip/positioner/TooltipPositioner.js:27-37`). Escape и клик вне —
свои обработчики на `document` (`node_modules/@base-ui/react/floating-ui-react/hooks/useDismiss.js:43`,
`:97-120`). Тач: hover только мышью (`node_modules/@base-ui/react/tooltip/trigger/TooltipTrigger.js:125`),
long-press не реализован.

**ARIA — слабое место пакета.** Попап рисуется как `div` без роли:
`node_modules/@base-ui/react/tooltip/popup/TooltipPopup.js:64-69`; `aria-describedby` между
триггером и попапом пакет не выставляет. Наша обёртка добавляет только `role="tooltip"`
(`src/components/ui/tooltip.tsx:51`), то есть программной связи «триггер ↔ содержимое» в коде нет
ни с одной стороны — это проверяется в DOM (чеклист, п.2), а не предполагается.

**Что даёт платформа.** Гайд `tooltip`: подсказка — `popover="hint"` с `interestfor`, light dismiss
и Escape встроены, позиционирование — `position-area` + `position-try-fallbacks` без JS; ARIA
нормализуется по четырём случаям (`role="tooltip"` + `aria-describedby`, если триггер — ссылка);
WCAG 1.4.13 требует dismissible/hoverable/persistent. Поддержка: `interestfor` — Chrome 149 / Edge 149,
Firefox и Safari нет; `popover="hint"` — Chrome 151 / Firefox 153, Safari нет; popover в целом —
Baseline 2025-01-27 (Chrome 116 / Firefox 125 / Safari 17 / iOS 18.3); anchor positioning —
Chrome 157 / Safari 27, Firefox нет. Плюс гайд `position-aware-tooltips` (стрелка при flip через
anchored container queries, Chrome 143, Firefox/Safari нет) и `viewport-aware-dropdowns`.

**Что мы реально используем.** Задержки 300/100 мс (`src/components/ui/tooltip.tsx:5-6`), `z-50` на
позиционере (`:47`), классы попапа (`:53`), `Portal` + `Positioner` (`:42-48`); стрелки нет,
`max-w-64`. Использования: `src/components/admin/admin-rail.tsx:83`, `:129`, `:132`, `:134` и
`src/components/barber/barber-specializations.tsx:37`, `:49`, `:58`. Других импортов нет.

**Вердикт: keep.** Обоснование: единственный нативный путь — `popover` + `interestfor`, а это
Chrome 116/149, Firefox 125/нет, Safari 17/нет, то есть мимо всех трёх границ Baseline
(`AGENT.md:1785-1788`). Позиционирование, задержки и delay-group пришлось бы писать заново, а
`interestfor` в двух движках не существует. Оценка: 65 строк, из них ценность несут дефолты
(`:5-6`) и классы (`:53`), остальное — pass-through; риск keep низкий, риск миграции высокий
(потеря позиционера и задержек). Дефект ARIA (`aria-describedby`) от вердикта не зависит и
чинится одной строкой в обёртке.

### dialog

**Что даёт base-ui.** Нативного `<dialog>`, `showModal()`, Popover API и `::backdrop` в пакете нет:
попап — `div` (`node_modules/@base-ui/react/dialog/popup/DialogPopup.js:68`), роль приходит из стора
(`:74`), портал вставляет `div` в `body`. `aria-modal` не выставляется нигде. Фон скрывается
`aria-hidden` и маркером `data-base-ui-inert`, но **не** атрибутом `inert`
(`node_modules/@base-ui/react/floating-ui-react/utils/markOthers.js:71-98`,
`node_modules/@base-ui/react/floating-ui-react/components/FloatingFocusManager.js:350-355`).
Focus trap — свои guard'ы (`FloatingFocusManager.js:597-636`), возврат фокуса — `:433-551`,
начальный фокус — первый tabbable (`DialogPopup.js:59`). Escape слушает только верхний диалог
(`node_modules/@base-ui/react/dialog/root/useDialogRoot.js:78-79`), обработчик —
`useDismiss.js:97-120`. Клик вне закрывает только по своему бэкдропу (`useDialogRoot.js:30-40`,
`:65-73`); `disablePointerDismissal` по умолчанию `false`
(`node_modules/@base-ui/react/dialog/root/DialogRoot.d.ts:45-50`), причины закрытия перечислены в
`:86`. Скролл-лок — JS на `body`
(`node_modules/@base-ui/utils/useScrollLock.js:129-167`), в пробе это `body { overflow: hidden }`
при нетронутом `html`.

**Что даёт платформа.** Гайд `dialog`: `<dialog>` даёт семантику, focus containment, top layer,
`::backdrop`, закрытие по Esc и возврат фокуса; `role="dialog"`, `aria-modal`, focus trap и ручной
`inert` дублировать запрещено. Гайд `light-dismiss-a-dialog`: `closedby="any"` добавляет закрытие
кликом по фону, но `closedby` — Chrome 134 / Firefox 141, Unsupported in Safari, поэтому фолбэк
обязателен скриптом. Гайд `html` (§6) рекомендует `inert` для фона. Гайд `css-layout` фиксирует,
что `<dialog>` widely available с 2022-03-14. Ограничения: гайд `animate-to-from-top-layer` —
`overlay` только Chrome/Edge 117 (Firefox и Safari нет), `@starting-style` — Chrome 117 / Firefox 129 /
Safari 17.5, а Firefox 129+ парсит `allow-discrete`, но не анимирует `display`; гайд
`prevent-page-scroll-under-modal-dialog` — скролл под модалкой требует `overscroll-behavior` на
`:modal` и `::backdrop` (Chrome 144 / Firefox 150, Safari нет); гайд `platform-controls-dismiss-dialog` —
Esc и back-жест работают и без `closedby`.

**Что мы реально используем.** 42 `DialogContent` в 35 файлах, 38 `Root`, 13 форм на `onSubmit`,
15 статических `alertdialog` + 1 динамический (`src/components/admin/catalogue-action-dialog.tsx:63`),
10 файлов с ручным управлением фокусом — 9 через пропы: `finalFocus` —
`src/components/barber/schedule-conflicts-dialog.tsx:34`, `:71`,
`src/components/barber/barber-schedule-exceptions.tsx:308`,
`src/components/barber/barber-time-offs.tsx:272`, `src/components/barber/barber-week-schedule.tsx:359`;
`onOpenChangeComplete` — `src/components/account/avatar-card.tsx:334`,
`src/components/account/email-card.tsx:258`; `initialFocus` —
`src/components/salon/salon-form.tsx:112`, `:509`, `src/components/barber/barber-salon-dialog.tsx:31`,
`src/pages/barber-salons-page.tsx:344`; и 1 через rAF —
`src/components/admin/photos-screen.tsx:404-414`; 5 контентов со скроллом
(`src/components/salon/salon-form.tsx:312`, `:326`). Обвязка —
162 строки, тянет i18n (`src/components/ui/dialog.tsx:49`, `:75`, `:115`); close-кнопка 28×28
(`:66-72`, `src/components/ui/button.tsx:30-31`).
Проба подтвердила: `DIV[data-slot=dialog-content]`, `role="dialog"`, `aria-modal` нет, top layer нет,
`#root` без `inert` и без `aria-hidden`, фокус уводится в фон ссылкой «К содержимому» и остаётся там;
при этом Tab-ловушка, Esc, клик по overlay и возврат фокуса работают. На 390 px начальный фокус —
сам попап, а не поле.

**Вердикт: needs-decision.** Обоснование: платформа здесь не «альтернатива», а закрытие реального
дефекта — `aria-modal` отсутствует, фон не inert, top layer нет, а `<dialog>` widely available
с 2022-03-14 (гайд `css-layout`) и `inert` — штатное средство гайда `html` (§6). Но цена: 42 контента,
13 форм, 10 файлов ручного фокуса, 5 сценариев скролла и 12 тест-файлов, завязанных на
`role="dialog"`;
exit-анимация на целевом Baseline недостижима в Firefox в принципе (гайд `animate-to-from-top-layer`).
Решение владельца: либо оставить Base UI и зафиксировать долг по `aria-modal`/inert, либо
поднимать Baseline и мигрировать пакетно. Оценка: 162 строки обвязки + 42 контента; риск высокий
(фокус, анимации, тесты). Отдельно и независимо: rAF-возврат фокуса в
`src/components/admin/photos-screen.tsx:404-414` дублирует примитив и является simplify-кандидатом.

### dropdown-menu

**Что даёт base-ui.** Меню, а не «дропдаун»: `role="menu"` и `aria-labelledby` на попапе
(`node_modules/@base-ui/react/menu/popup/MenuPopup.mjs:124-135`), возврат фокуса через
`FloatingFocusManager` (`:147-166`), `loopFocus` по умолчанию (`node_modules/@base-ui/react/menu/root/MenuRoot.mjs:42`),
typeahead с окном 500 мс (`node_modules/@base-ui/react/internals/constants.mjs:1`), flip/shift и
CSS-переменные `--anchor-width`/`--available-height`. Ширину библиотека не задаёт — её пишет
потребитель.

**Что даёт платформа.** Нативного меню нет. Гайд `menu` предписывает `focusgroup="menu"` +
`commandfor`/`command="toggle-popover"` + `position-area`, а `role="menu"`/`menuitem` в разметке
запрещает (их выводит focusgroup) и требует JS-фолбэк со стрелками там, где focusgroup нет.
Поддержка: `focusgroup` — только Chrome 150 / Edge 150; `position-area` — Chrome 129 / Firefox 147 /
Safari 26; popover — Baseline 2025-01-27. То есть предписание гайда целиком за пределами
Baseline, а без focusgroup роли и клавиатуру всё равно писать руками.

**Что мы реально используем.** Обёртка 265 строк, 15 экспортов, из них используются 7
(`src/components/header-auth.tsx:19`): триггер `:104`, контент `:131`, пункты-ссылки
`nativeButton={false}` + `render` `:139`, выход с `closeOnClick={false}` `:170`. Двойной `z-50` на
позиционере и попапе (`src/components/ui/dropdown-menu.tsx:33`, `:41`). Не используются
`DropdownMenuPortal`, `Label`, `CheckboxItem`, `Radio*`, `Shortcut`, `Sub*` — 8 имён из 15
(`src/components/ui/dropdown-menu.tsx:249-265`).

**Вердикт: keep.** Обоснование: замена потребовала бы `popover` + anchor positioning + focusgroup,
то есть три фичи вне Baseline, и всё равно — ручную клавиатуру и роли; выигрыша нет.
Проба добавила два поведенческих факта: после открытия фокус на самом попапе, а не на первом
пункте (стрелка вниз ведёт в «Мой кабинет»), и первый клик вне меню съедается внутренней
подложкой Base UI с `clip-path`-вырезом под триггер — это поведение примитива, не нашего кода.
Оценка: 265 строк, 8 из 15 экспортов vendored-файла не используются, править их руками
нельзя (`AGENT.md:1237-1243`), только через CLI; риск низкий.

### suggestion-combobox

**Что даёт base-ui.** `role="combobox"`/`listbox`, навигация без перемещения фокуса через
`aria-activedescendant`, отключаемый фильтр (`filter={null}`), `lazyFlip` против «прыжков»
стороны при фильтрации, ширина через `--anchor-width`
(`node_modules/@base-ui/react/combobox/positioner/ComboboxPositionerCssVars.mjs:15`), живой регион
пустого состояния (`node_modules/@base-ui/react/combobox/empty/ComboboxEmpty.js:43-44`) и статуса
(`node_modules/@base-ui/react/combobox/status/ComboboxStatus.mjs:31-33`). Fetch и дебаунс
библиотека не делает — данные приходят снаружи.

**Что даёт платформа.** Ничего эквивалентного: `<datalist>` не стилизуется, не фильтруется
сервером и не даёт `aria-activedescendant`; `<select>` не принимает текст. `popover` и anchor
positioning вне Baseline (см. раздел про владельца). Гайд `menu` прямо оговаривает, что popover —
это механизм показа, а не виджет с фильтрацией.

**Что мы реально используем.** 231 строка компонента + 119 строк хука + 315 строк
`src/lib/address-suggestions.ts`; 4 места вызова: `src/components/barber/barber-request-form.tsx:274`,
`src/components/salon/salon-form.tsx:484` и `:514`, `src/components/home/search-form.tsx:448`.
Ручное: полууправляемое открытие (`src/components/suggestion-combobox.tsx:112`, `:173`) и
закрытие по `onBlur` (`:188`), которое дублирует `outsidePress`/`escapeKey` примитива; своя
разметка пустого состояния и загрузки — `<p role="status">` (`:210-217`) и
`<span role="status" class="sr-only">` (`:223-227`) вместо `Combobox.Empty`/`Status`; фиксированная
высота `max-h-64` (`:192`) при доступной `--available-height`.

**Вердикт: simplify.** Обоснование: примитив выбран правильно и нативно не заменяется; упрощать
надо обвязку — убрать `onBlur` (1 строка, второй канал закрытия конкурирует с примитивом) и
задействовать `--available-height` (1 строка); переход на `Combobox.Empty`/`Status` вместо своей
разметки — опционально: live-region у неё уже есть (`:212`, `:224`), так что это вопрос
единообразия, а не доступности. Оценка: правка ~10–20 строк из 665
(компонент + хук + lib), риск низкий: 403 строки тестов покрывают дебаунс, клавиатуру, Esc, Tab и
тихий отказ (`src/components/suggestion-combobox.test.tsx:176-269`, `:346-402`). Архитектурный
вопрос «завести `ui/combobox.tsx`» — отдельное решение, в вердикт не входит.

## Оставить как есть, потому что...

- **tooltip.** Нативной замены нет в Baseline: `popover` — 2025-01-27, `interestfor` — только
  Chromium 149, anchor positioning — 2026. Поведение (позиционер, задержки, delay-group) целиком
  чужое, своего кода почти нет.
- **dropdown-menu.** Нативного меню нет, а гайд `menu` требует `focusgroup` (Chrome/Edge 150),
  `position-area` (Chrome 129 / Firefox 147 / Safari 26) и `commandfor` (Baseline 2025-12-12).
  Текущие 265 строк — это классы и `data-slot`, а не логика.
- **Нативные `<select>` ×21, `<datalist>` ×2, `<details>` ×6.** Это уже платформа: закрытие, Esc,
  клавиатуру и скролл даёт браузер/ОС. Примеры: `src/components/home/search-form.tsx:245`,
  `:554`; `src/components/admin/statistics-screen.tsx:736-737`.
- **Disclosure-панели и табы с ручными `aria-expanded`/`aria-controls` (12 мест).** Не оверлеи:
  панели раскрываются в потоке, портала и клика вне нет (`src/components/admin/audit-entry.tsx:93-109`).
  Попап сломал бы поток документа и высоту строк.
- **Мобильная `fixed`-панель действий** (`src/components/admin/review-detail.tsx:167`). Это sticky
  action bar, а не оверлей; попап сделал бы постоянно доступные действия скрываемыми.
- **Переключатель языка** (`src/components/language-switcher.tsx:24-53`). Две кнопки с
  `aria-pressed`, раскрытия нет — попап только добавил бы слой.
- **Диалоги и лайтбоксы не переводить в Popover.** Popover не модален, у него нет inert-фона и
  ловушки фокуса (`node_modules/@base-ui/react/dialog/root/DialogRoot.d.ts:26-36`); гайд `dialog`
  (правило 2) прямо разделяет эти режимы.
- **Vendored `ui/**` не правим руками** (`AGENT.md:1237-1243`): «лишние» 8 экспортов меню и
  двойной `z-50` — не задача этого PR и не повод форкать файл.

## Требует решения владельца (Baseline новее нашего)

Политика: `AGENT.md:1785-1788` — Chrome/Edge 110+, Firefox 115+, Safari 16.4+, без полифиллов и
legacy-fallback'ов; всё новее — решение владельца по §17 (`AGENT.md:3990`). Факты о версиях — из
гайдов, не по памяти.

1. **Popover API.** Baseline 2025-01-27, Chrome 116 / Firefox 125 / Safari 17 / iOS 18.3
   (гайд `dialog`). Мимо всех трёх границ политики. Пока не решено — нативные попапы
   (tooltip, menu, dropdown) запрещены формально, а не «серой зоной».
2. **Anchor positioning и коллизии.** `anchor-name`/`position-area` — Chrome 157 / Safari 27,
   Firefox нет (гайд `tooltip`); `position-area` — Chrome 129 / Firefox 147 / Safari 26, Baseline
   2026-01-13 (гайд `menu`). Любой нативный flip/shift вне политики; JS-позиционирование
   (Floating UI в Base UI) остаётся единственным законным.
3. **`interestfor` / interest invokers.** Chrome 149 / Edge 149, Firefox и Safari — реализации нет
   (гайд `tooltip`). Это блокирует нативные hover-подсказки и hovercard, даже если popover разрешат.
4. **`closedby`.** Chrome 134 / Edge 134 / Firefox 141, Unsupported in Safari; фолбэк-скрипт помечен
   как MANDATORY (гайд `light-dismiss-a-dialog`). Без него нативный диалог теряет только клик по
   фону — но фолбэк противоречит запрету полифиллов.
5. **Анимации входа/выхода из top layer.** `@starting-style` — Chrome 117 / Firefox 129 / Safari 17.5,
   `transition-behavior` — Safari 17.4, `overlay` — только Chromium; Firefox не анимирует `display`
   (гайд `animate-to-from-top-layer`). На целевом Baseline красивого закрытия нативного диалога не
   будет в принципе — это не вопрос версий, а поведение движка.
6. **Invoker Commands (`command`/`commandfor`).** Baseline 2025-12-12, Chrome 135 / Firefox 144 /
   Safari 26.2 (гайд `declarative-dialog-popover-control`). Декларативное открытие без JS — тоже вне
   политики.
7. **`inert` и `<dialog>`.** `<dialog>` — widely available с 2022-03-14 (гайд `css-layout`),
   `inert` гайд `html` (§6) называет штатным средством скрытия фона. Это единственная часть нативной
   модальности, доступная уже сейчас, — и именно её Base UI и не даёт.
8. **Что решить.** (а) поднять Baseline минимум до popover (Chrome 116 / Firefox 125 / Safari 17) и
   отдельно до анимаций (117 / 129 / 17.4), тогда нативные попапы легальны; (б) оставить политику и
   зафиксировать исключение только для `<dialog>` + `inert` (модальный слой), а попапы — на Base UI;
   (в) ничего не менять и записать долг `aria-modal`/inert в §14. Рекомендация аудита — (б):
   максимум пользы при минимуме движения границ.

## Конфликты гайда с AGENT.md

- **Полифиллы — прямой конфликт.** `AGENT.md:1785-1788` запрещает полифиллы и legacy-fallback'и.
  Гайд `declarative-dialog-popover-control` требует «MUST use polyfills» для Invoker Commands и
  popover; гайд `light-dismiss-a-dialog` помечает фолбэк лайт-дизмисса как MANDATORY; гайд `tooltip`
  даёт полифиллы `interestfor` и popover. По букве AGENT.md нативные сценарии из гайдов
  нереализуемы; это не противоречие внутри проекта, а конфликт политики и рекомендаций.
- **Дефолт «нативный диалог» против дефолта «Base UI».** Гайд `dialog` требует не дублировать
  `role="dialog"`, `aria-modal`, focus trap и ручной `inert`, то есть считает кастомный оверлей
  ошибкой. `AGENT.md:1997-1998` и таблица §8 (`AGENT.md:1208`) фиксируют Base UI как штатный
  диалоговый примитив, а `src/components/ui/dialog.tsx:2` импортирует `@base-ui/react/dialog`.
  Конфликт дефолтов, не буквы: гайд описывает мир, в котором нативный путь доступен, AGENT — мир,
  где он запрещён политикой.
- **Предписание меню неприменимо.** Гайд `menu` требует `focusgroup` + `commandfor`, запрещает
  `popovertarget` и `role="menu"` в разметке; `AGENT.md:1209` требует Base UI Menu, который как раз
  ставит `role="menu"`/`menuitem` (`node_modules/@base-ui/react/menu/popup/MenuPopup.mjs:124-135`).
  Противоречия нет только потому, что focusgroup — Chrome/Edge 150, то есть вне Baseline.
- **Чего в гайдах нет.** Ни один гайд не упоминает React, Base UI, shadcn и порталы; сопоставление
  сделано вручную по исходникам пакета и `src/**`. `aria-controls` для поповеров гайды не требуют —
  и AGENT.md тоже, так что это не конфликт и не нарушение.
- **Нарушение не гайда, а AGENT.md — кодом.** `AGENT.md:1190-1195` и §11 п.7 требуют
  `prefers-reduced-motion`; проба D показала, что при `reduce` анимация 0.1 s остаётся, а
  `motion-reduce:`/`motion-safe:` в компонентах нет (`src/components/ui/dialog.tsx:33`, `:57`,
  `src/components/ui/dropdown-menu.tsx:41`). Это факт о коде, а не о конфликте документов.

## Что проверить перед правками

1. `npm run lint` и `npm run build` на чистой ветке — точка отсчёта (`AGENT.md:1908-1910`).
2. ARIA тултипа: есть ли у триггера `aria-describedby` в реальном DOM. Наша обёртка ставит только
   `role="tooltip"` (`src/components/ui/tooltip.tsx:51`), пакет связку не делает
   (`node_modules/@base-ui/react/tooltip/popup/TooltipPopup.js:64-69`) — расхождение закрывается
   замером, а не правкой.
3. Reduced motion: воспроизвести пробу D (контекст `reducedMotion: 'reduce'`) и решить, чинится ли
   это классами `motion-reduce:` на `duration-100`/`animate-in`.
4. Вложенный Esc: комбобокс внутри диалога (`src/components/salon/salon-form.tsx:312`, `:484`) не
   должен закрывать диалог — требование гайдов `light-dismiss-a-dialog` и
   `platform-controls-dismiss-dialog`.
5. Комбобокс на 320/390 px с открытой экранной клавиатурой: `max-h-64`
   (`src/components/suggestion-combobox.tsx:192`) против `--available-height`.
6. Первый клик вне меню: проба показывает, что его съедает подложка Base UI — проверить на
   реальных сценариях, не воспринимается ли это как «клик не сработал».
7. Фокус после открытия меню: сейчас на попапе, не на первом пункте (проба A); сверить с APG и
   решить, нужно ли это менять (это поведение примитива, не наше).
8. Close-кнопка диалога 28×28 (`src/components/ui/dialog.tsx:66-72`,
   `src/components/ui/button.tsx:30-31`) против правила 44 px (`AGENT.md:2035-2036`).
9. Тестовая связанность: 12 файлов и e2e page object ищут `role="dialog"` — любая смена примитива
   ломает локаторы раньше, чем вёрстку.
10. `src/components/ui/**` не редактировать руками: изменения только через shadcn CLI
    (`AGENT.md:1237-1243`), иначе дрейф vendored-кода.
11. Повторить пробу: dev-сервер на `http://localhost:5173`, затем
    `node verification/popups-audit-probe.mjs` из `frontend/` (файл игнорируется `.gitignore`,
    добавлен через `git add -f`, см. приложение).
12. При смене Baseline — перепроверить версии по тем же источникам (webstatus.dev/MDN), а не по
    этому отчёту: цифры здесь — срез 2026-12-12.

## Приложение: probe-скрипт

**Где лежит.** `verification/popups-audit-probe.mjs` (37 034 байта) и лог
`verification/popups-audit-probe.txt` (27 105 байт, pretty-printed JSON прогона). Корневой
`.gitignore:28-29` игнорирует `verification/`, поэтому оба файла добавлены в git принудительно
(`git add -f`).

**Что запускали.** `node verification/popups-audit-probe.mjs` из корня `frontend/`.
Dev-сервер `http://localhost:5173` уже работал (`Invoke-WebRequest` → 200), новый не поднимался.
Exit code 0, `startedAt 2026-12-12T18:09:40.244Z`, `durationMs 23264`. Playwright 1.64.1, Chromium
headless. Сеть замокана (`context.route`): `/api/**` → `{}`, `/auth/me` → 200 `SessionUser` или 401,
`/addresses/cities` → два города формы `isCitySuggestionList`.

**Ключевые результаты.** `summary = {accountMenu:"ok", loginDialog:"ok", cityCombobox:"ok",
reducedMotion:"ok", touch:"ok"}` — «ok» здесь значит «замер снят», а не «всё правильно».
A. Меню: `role="menu"`, 3 `menuitem`, `aria-controls` только открытым, портал — прямой ребёнок
`body`, top layer нет, фокус после открытия на попапе, Escape и клик вне закрывают и возвращают
фокус, первый клик вне съедается подложкой. B. Диалог: `DIV[role=dialog]`, `aria-modal` нет,
`#root` не inert, фокус уходит в фон, Tab-ловушка работает, Esc/overlay закрывают с возвратом
фокуса, `body overflow: hidden` без `html`. C. Комбобокс: `role="combobox"` + `listbox` на 2
опции, `aria-controls` резолвится, ширина попапа = ширине поля, сам список уже на 10 px
(`widthRatio 0.97`), анимации нет вовсе. D. Reduced motion: **не подтвердилось** — при `reduce`
меню и диалог сохраняют `0.1s`/`enter`; в CSS ровно один `@media (prefers-reduced-motion: reduce)`
для `.shimmer`. E. Тач 390×844: меню открывается тапом, второй тап закрывает, hover-заливка не
залипает, диалог 358 px, но начальный фокус — сам попап, а не поле.

**Честные ограничения.** Один прогон, один движок (Chromium), сеть замокана, id Base UI
динамические (`base-ui-_r_8_`), скриншотов нет. Сценария для tooltip в пробе **нет**, вложенный
комбобокс внутри диалога тоже не проверялся — эти два места в отчёте опираются только на код и
гайды, не на живой замер. Firefox и Safari не проверялись: проба Chromium-only, отдельных прогонов
в этих движках в рамках аудита не было.
