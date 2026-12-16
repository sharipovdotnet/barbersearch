import {
  Check,
  ChevronDown,
  LayoutGrid,
  Loader2,
  Palette,
  Scissors,
  Search,
  Sparkles,
  Wind,
  type LucideIcon,
} from 'lucide-react'
import { useState, type FormEvent, type ReactNode } from 'react'

import { SuggestionCombobox } from '@/components/suggestion-combobox'
import { Button } from '@/components/ui/button'
import { Input } from '@/components/ui/input'
import { Label } from '@/components/ui/label'
import { useSearchCatalogs } from '@/hooks/use-search-catalogs'
import { useI18n } from '@/i18n'
import {
  CITY_SUGGESTIONS_MIN_LENGTH,
  fetchCitySuggestions,
  type CitySuggestion,
} from '@/lib/address-suggestions'
import type { BarberSearchFilters } from '@/lib/barber-search'
import { SERVICE_CATEGORY_LABELS } from '@/lib/barber-profile-labels'
import { scrollToSection } from '@/lib/router'
import {
  SALON_TYPE_HINTS,
  SALON_TYPE_LABELS,
  SALON_TYPE_ORDER,
  type SalonType,
} from '@/lib/salon-type'
import { groupHairServices } from '@/lib/service-groups'
import { groupSpecializations } from '@/lib/specialization-groups'
import { cn } from '@/lib/utils'

type SearchFormProps = {
  isSearching: boolean
  onSearch: (filters: BarberSearchFilters) => void
}

/**
 * Высота всех контролов панели: 44 px на тач-экране, 40 px на десктопе.
 * Одно значение на поле и кнопку — иначе строка фильтров «пляшет» по вертикали.
 */
const CONTROL_HEIGHT = 'h-11 sm:h-10'

/**
 * Фокус полей и селектов панели: сплошной брендовый токен вместо полупрозрачного
 * кольца. `brand/30` на белой карточке не дотягивает до 3:1 (WCAG 1.4.11).
 */
const CONTROL_FOCUS_CLASSES =
  'focus-visible:border-brand focus-visible:ring-3 focus-visible:ring-brand-ink'

/** Иконки форматов: один взгляд на чип объясняет вариант без чтения подписи. */
const SALON_TYPE_ICONS: Record<SalonType, LucideIcon> = {
  Barbershop: Scissors,
  HairdressingSalon: Wind,
  ColorStudio: Palette,
  BeautySalon: Sparkles,
}

/**
 * Чип-радиокнопка группы «Тип заведения».
 *
 * Нативный `input` остаётся в разметке и фокусируется с клавиатуры, но визуально
 * скрыт: чип целиком — `label`, поэтому вся его площадь работает как одна кнопка.
 * Состояния читаются из самого `input` через `has-[:checked]` и
 * `has-[:focus-visible]`, отдельного React-состояния для наведения не нужно.
 */
const SALON_TYPE_CHIP_CLASSES = cn(
  'flex shrink-0 cursor-pointer items-center gap-1.5 rounded-full border border-input px-3 text-sm whitespace-nowrap transition-colors select-none',
  'hover:bg-brand-soft',
  'has-[:checked]:border-brand has-[:checked]:bg-brand has-[:checked]:text-brand-foreground',
  'has-[:focus-visible]:ring-3 has-[:focus-visible]:ring-brand-ink',
  // На `lg` чип — сегмент общей строки (см. `TYPE_ROW_CLASSES`): содержимое
  // по центру, а небольшой `px` оставляет длинной подписи место внутри
  // равной доли. На узком экране чип остаётся пилюлей по ширине текста.
  'lg:justify-center lg:px-2',
  CONTROL_HEIGHT
)

/**
 * Ряд типов: на `lg` — пять равных сегментов во всю ширину панели.
 *
 * Первые два яруса панели занимают ширину целиком, и ряд чипов по ширине
 * текста обрывался примерно на трёх четвертях — третья строка читалась как
 * незаконченная. Равные доли выравнивают ряд по обоим краям панели и дают
 * фильтру вид одного сегментированного контрола: варианты по-прежнему
 * равноправны и видны сразу, но строка больше не «пляшет» по правому краю.
 * До `lg` места на пять сегментов нет (длинная подпись «Студия колористики»
 * шире пятой части), поэтому там чипы переносятся как раньше.
 */
const TYPE_ROW_CLASSES =
  'flex flex-wrap items-center gap-1.5 lg:grid lg:grid-cols-5'

/**
 * Классы нативных селектов: та же высота и рамка, что у `Input`, плюс место
 * справа под свою иконку — системная стрелка выглядит по-разному в браузерах
 * и выбивается из общего ряда контролов панели.
 */
const SELECT_CLASSES = cn(
  'w-full min-w-0 appearance-none rounded-lg border border-input bg-transparent py-1 pr-8 pl-2.5 text-base transition-colors outline-none md:text-sm',
  CONTROL_FOCUS_CLASSES,
  'disabled:cursor-not-allowed disabled:bg-input/50 disabled:opacity-50',
  CONTROL_HEIGHT
)

/** Подпись поля: мелкая и приглушённая, чтобы главным в поле осталось значение. */
const FIELD_LABEL_CLASSES =
  'text-xs leading-none font-medium text-muted-foreground'

const ADDITIONAL_SERVICE_LIST_ID = 'search-additional-services'

function pad(value: number): string {
  return String(value).padStart(2, '0')
}

/** Сегодняшняя дата в локальном поясе: `toISOString` дал бы UTC и мог сдвинуть день. */
function todayLocal(): string {
  const now = new Date()

  return `${now.getFullYear()}-${pad(now.getMonth() + 1)}-${pad(now.getDate())}`
}

/**
 * Обёртка поля панели: подпись сверху, контрол снизу.
 *
 * `className` несёт позицию в общей сетке, поэтому `col-span`/`row-start`
 * заданы только здесь — раскладка остаётся в одном месте, а сами поля
 * (включая поле с подсказками) не знают, в каком столбце они стоят.
 */
function FieldShell({
  className,
  children,
}: {
  className?: string
  children: ReactNode
}) {
  return (
    <div className={cn('flex min-w-0 flex-col gap-1.5', className)}>
      {children}
    </div>
  )
}

function FieldLabel({
  htmlFor,
  children,
}: {
  htmlFor: string
  children: ReactNode
}) {
  return (
    <Label htmlFor={htmlFor} className={FIELD_LABEL_CLASSES}>
      {children}
    </Label>
  )
}

function SalonTypeOption({
  type,
  checked,
  label,
  hint,
  icon: Icon,
  onSelect,
}: {
  type: SalonType | ''
  checked: boolean
  label: string
  /** Подсказка в `title`: у «Любого типа» её нет, текст уже стоит под чипами. */
  hint?: string
  icon: LucideIcon
  onSelect: (value: SalonType | '') => void
}) {
  return (
    <label title={hint} className={SALON_TYPE_CHIP_CLASSES}>
      <input
        type="radio"
        name="salonType"
        value={type}
        checked={checked}
        className="sr-only"
        onChange={() => onSelect(type)}
      />
      {/* Выбранный чип меняет иконку на галочку: состояние читается не только цветом,
          а ширина чипа не прыгает при выборе. */}
      {checked ? (
        <Check aria-hidden className="size-4" />
      ) : (
        <Icon aria-hidden className="size-4" />
      )}
      <span>{label}</span>
    </label>
  )
}

type SelectOption = { id: string; name: string }

type SelectGroup = {
  /** Ключ `optgroup`: подпись группы не уникальна, специализацию могут назвать как угодно. */
  id: string
  label: string
  options: readonly SelectOption[]
}

type SelectFieldBaseProps = {
  id: string
  name: string
  label: string
  value: string
  /** Пункт «без фильтра»: «Любая услуга», «Загрузка…» и т. п. */
  emptyLabel: string
  disabled?: boolean
  className?: string
  onChange: (value: string) => void
}

/**
 * Плоский список и группы — взаимоисключающие варианты одного селекта:
 * `options` рендерится без `optgroup`, `groups` — с ними. Объединение не даёт
 * передать оба сразу или не передать ни одного.
 */
type SelectFieldProps = SelectFieldBaseProps &
  (
    | { options: readonly SelectOption[]; groups?: never }
    | { groups: readonly SelectGroup[]; options?: never }
  )

function SelectField(props: SelectFieldProps) {
  const {
    id,
    name,
    label,
    value,
    emptyLabel,
    disabled,
    className,
    onChange,
  } = props
  const allOptions =
    props.options ?? props.groups?.flatMap((group) => group.options) ?? []

  // Нативное поле не умеет многоточие: длинное название обрежется краем. `title`
  // даёт полное значение при наведении — дешёвая страховка, а не замена списку;
  // у пустого фильтра подсказка не нужна, там и так «Любая специализация».
  // Подпись ищем и среди групп: иначе у сгруппированного селекта подсказка
  // осталась бы пустой.
  const selectedLabel =
    allOptions.find((option) => option.id === value)?.name ?? emptyLabel

  return (
    <FieldShell className={className}>
      <FieldLabel htmlFor={id}>{label}</FieldLabel>
      <div className="relative">
        <select
          id={id}
          name={name}
          value={value}
          disabled={disabled}
          title={value === '' ? undefined : selectedLabel}
          className={SELECT_CLASSES}
          onChange={(event) => onChange(event.target.value)}
        >
          <option value="">{emptyLabel}</option>
          {props.options
            ? props.options.map((option) => (
                <option key={option.id} value={option.id}>
                  {option.name}
                </option>
              ))
            : props.groups?.map((group) => (
                <optgroup key={group.id} label={group.label}>
                  {group.options.map((option) => (
                    <option key={option.id} value={option.id}>
                      {option.name}
                    </option>
                  ))}
                </optgroup>
              ))}
        </select>
        <ChevronDown
          aria-hidden
          className="pointer-events-none absolute top-1/2 right-2.5 size-4 -translate-y-1/2 text-muted-foreground"
        />
      </div>
    </FieldShell>
  )
}

/**
 * Форма поиска: город, дата, время, специализация, услуга, дополнительная услуга
 * и тип заведения.
 *
 * Все запросы уходят только по submit — изменение поля ничего не перезапрашивает.
 * Справочники грузятся отдельно: их ошибка не блокирует город, дату и время.
 * Пустой справочник скрывает свой селект, чтобы не висел мёртвый список.
 *
 * Специализация сужает список услуг: у каждой услуги справочника ровно одна
 * специализация, и клиент, выбрав «Барбер-бородист», видит в «Услуге» только
 * услуги этого мастера, а не весь каталог. Противоречивый старый выбор при этом
 * сбрасывается на «Любую услугу» — см. `handleSpecializationChange`.
 *
 * Раскладка — одна панель на всю ширину витрины (`max-w-5xl`, как у сетки
 * результатов). На `lg` это сетка из 12 колонок и трёх ярусов:
 * - первый — где и когда: город (4), дата (3), время (2) и
 *   кнопка (3), прижатая к правому краю и стоящая на одной линии с полями;
 * - второй — что именно: специализация, услуга и доп. услуга, по 4 колонки.
 *   Услуга и доп. услуга делят строку поровну, поэтому длинное название
 *   каталога и свободный ввод не упираются в край поля;
 * - третий — тип заведения: пять равных сегментов на всю ширину, под ними
 *   одна строка подсказки. Равные доли (а не чипы по ширине текста) держат
 *   правый край ряда на одной линии с ярусами выше — иначе ряд обрывался
 *   заметно раньше края панели и третья строка выглядела незаконченной.
 *   До `lg` сегменты не влезают, поэтому там чипы переносятся по ширине
 *   и не дают панели горизонтальный скролл.
 * Кнопка — последняя в разметке: на телефоне и планшете она уходит под все
 * фильтры (включая тип заведения), а в первую строку встаёт только на `lg` (там
 * у неё явные `col-start`/`row-start`), поэтому на узком экране её не приходится
 * искать посреди панели.
 * Подписи видимые: пустая дата без подписи читалась бы как незаполненное
 * обязательное поле, а пустое время — как выбранные «00:00».
 *
 * Время — нативный `input[type=time]`: пустое значение значит «без фильтра».
 * Сервер понимает время только вместе с датой, поэтому выбор времени при пустой
 * дате сразу подставляет сегодняшнюю локальную дату — поле остаётся видимым
 * и редактируемым, а запрос не зависит от того, как сервер угадает день.
 *
 * Город — поле с серверными подсказками DaData (`GET /api/v1/addresses/cities`).
 * Выбор пункта подставляет голое имя города, а не подпись из списка: сервер
 * сравнивает `salon.City` точно, поэтому «Екатеринбург» из подсказки находит
 * салоны, а набранное «Екат» — нет. Подсказки — прогрессивное улучшение:
 * эндпоинт требует входа, и у гостя список просто не открывается, а поле
 * остаётся обычным свободным вводом (401 там тихий, как и 409).
 *
 * Дополнительная услуга — свободный текст с подсказками `<datalist>`: значения
 * приходят из карточек барберов, но выбрать можно и частичное совпадение
 * («бород» найдёт «Оформление бороды»). Подсказки — не зависимость поиска:
 * без них поле остаётся рабочим.
 */
export function SearchForm({ isSearching, onSearch }: SearchFormProps) {
  const { t } = useI18n()
  const [city, setCity] = useState('')
  const [date, setDate] = useState('')
  const [time, setTime] = useState('')
  const [specializationId, setSpecializationId] = useState('')
  const [hairServiceId, setHairServiceId] = useState('')
  const [additionalService, setAdditionalService] = useState('')
  const [salonType, setSalonType] = useState<SalonType | ''>('')

  const catalogs = useSearchCatalogs()
  const isLoading = catalogs.status === 'loading'
  const isReady = catalogs.status === 'ready'

  // Пока справочник не загружен, селект остаётся на месте: лейаут не прыгает.
  const showSpecializations =
    !isReady || catalogs.specializations.length > 0
  const showHairServices = !isReady || catalogs.hairServices.length > 0

  // Услуг в справочнике много, и плоский список не подсказывает, к какой
  // специализации относится строка: группы по специализациям легче просмотреть.
  // Выбранная специализация сужает селект до её услуг — чужую услугу выбрать
  // нельзя. «Любая услуга» остаётся вне групп: это отсутствие выбора.
  const hairServiceGroups = groupHairServices(
    catalogs.hairServices,
    catalogs.specializations,
    { specializationId }
  ).map((group) => ({
    // У хвостовой группы нет id специализации: даём ей постоянный служебный
    // ключ, чтобы ключи `optgroup` оставались уникальными при любых названиях.
    // При выбранной специализации такой группы не бывает.
    id: group.specialization?.id ?? 'hair-services-without-specialization',
    label: group.specialization?.name ?? t('Прочие услуги'),
    options: group.services,
  }))

  // Специализации группируются по категориям в каталожном порядке: так список
  // совпадает с каталогом, а не с алфавитом ответа API. «Любая специализация»
  // остаётся вне групп — это отсутствие выбора, а не категория.
  const specializationGroups = groupSpecializations(
    catalogs.specializations
  ).map((group) => ({
    id: group.category,
    label: t(SERVICE_CATEGORY_LABELS[group.category]),
    options: group.specializations,
  }))

  /**
   * Время без даты неоднозначно, поэтому выбор времени в пустой дате сразу
   * подставляет сегодняшний локальный день. Поле даты остаётся видимым
   * и редактируемым: клиент может выбрать другой день перед отправкой.
   */
  function handleTimeChange(value: string) {
    setTime(value)

    if (value !== '' && date === '') {
      setDate(todayLocal())
    }
  }

  function handleSubmit(event: FormEvent<HTMLFormElement>) {
    event.preventDefault()

    // Дату могли стереть уже после выбора времени: восстанавливаем её перед
    // отправкой, иначе время ушло бы без дня и сервер не смог бы его понять.
    const effectiveDate = time !== '' && date === '' ? todayLocal() : date

    if (effectiveDate !== date) {
      setDate(effectiveDate)
    }

    scrollToSection('barbers')
    onSearch({
      city,
      date: effectiveDate,
      specializationId,
      hairServiceId,
      time,
      additionalService,
      salonType,
    })
  }

  /**
   * Смена специализации сужает список услуг, и выбранная услуга может из него
   * выпасть: у услуги ровно одна специализация. Сбрасываем такой выбор на
   * «Любую услугу», иначе нативный селект показывал бы чужую строку, а на сервер
   * ушла бы противоречивая пара фильтров. Возврат к «Любой специализации»
   * ничего не сбрасывает — выбор остаётся допустимым.
   */
  function handleSpecializationChange(value: string) {
    setSpecializationId(value)

    if (value === '' || hairServiceId === '') {
      return
    }

    const stillOffered = catalogs.hairServices.some(
      (service) =>
        service.id === hairServiceId && service.specializationId === value
    )

    if (!stillOffered) {
      setHairServiceId('')
    }
  }

  return (
    <form
      role="search"
      aria-label={t('Поиск мастера')}
      className="mt-8 w-full rounded-2xl bg-card p-4 text-card-foreground shadow-xl ring-1 ring-stage-border sm:p-5"
      onSubmit={handleSubmit}
    >
      {/* `gap-y-3`: подпись второго яруса сама отделяет его от полей первого,
          поэтому 20 px между ярусами читались как пустой ряд. */}
      <div className="grid grid-cols-1 gap-x-3 gap-y-3 sm:grid-cols-2 lg:grid-cols-12">
        {/* Первый ярус: город, дата и время — то, что клиент выбирает первым. */}
        <SuggestionCombobox<CitySuggestion>
          id="search-city"
          label={t('Город')}
          labelClassName={FIELD_LABEL_CLASSES}
          className="gap-1.5 sm:col-span-2 lg:col-span-4 lg:col-start-1 lg:row-start-1"
          value={city}
          // Ручной ввод оставляем как есть: свободный город без подсказки — норма.
          onValueChange={setCity}
          // Город пишем по `city`, а не по подписи: подпись — «г. Екатеринбург».
          onSelect={(suggestion) => setCity(suggestion.city)}
          getKey={(suggestion) => suggestion.providerId ?? suggestion.display}
          getLabel={(suggestion) => suggestion.display}
          fetchSuggestions={fetchCitySuggestions}
          minLength={CITY_SUGGESTIONS_MIN_LENGTH}
          listLabel={t('Подсказки города')}
          placeholder={t('Москва')}
          inputClassName={cn(CONTROL_HEIGHT, CONTROL_FOCUS_CLASSES)}
        />

        <FieldShell className="lg:col-span-3 lg:col-start-5 lg:row-start-1">
          <FieldLabel htmlFor="search-date">{t('Дата')}</FieldLabel>
          <Input
            id="search-date"
            name="date"
            type="date"
            min={todayLocal()}
            value={date}
            // Системная иконка календаря — единственный чёрный глиф в панели;
            // приглушаем её до веса стрелок у селектов.
            className={cn(
              CONTROL_HEIGHT,
              CONTROL_FOCUS_CLASSES,
              '[&::-webkit-calendar-picker-indicator]:opacity-60'
            )}
            onChange={(event) => setDate(event.target.value)}
          />
        </FieldShell>

        {/* Время — нативный контрол: пустое значение значит «без фильтра»,
            а выбор времени подставляет дату, если она ещё не выбрана. */}
        <FieldShell className="lg:col-span-2 lg:col-start-8 lg:row-start-1">
          <FieldLabel htmlFor="search-time">{t('Время')}</FieldLabel>
          <Input
            id="search-time"
            name="time"
            type="time"
            value={time}
            // Иконка часов приглушается так же, как календарь у даты: иначе
            // единственный чёрный глиф панели перетягивал бы внимание.
            className={cn(
              CONTROL_HEIGHT,
              CONTROL_FOCUS_CLASSES,
              '[&::-webkit-calendar-picker-indicator]:opacity-60'
            )}
            onChange={(event) => handleTimeChange(event.target.value)}
          />
        </FieldShell>

        {/* Второй ярус: что именно ищет клиент. Три равных поля: у услуги и
            доп. услуги длинные названия и свободный ввод, им нужна ширина.
            Точных столбцов нет — поля занимают строку слева направо, поэтому
            скрытый пустой справочник не оставляет дыру в середине. */}
        {showSpecializations && (
          <SelectField
            id="search-specialization"
            name="specializationId"
            label={t('Специализация')}
            value={specializationId}
            disabled={!isReady}
            emptyLabel={
              isLoading ? t('Загрузка…') : t('Любая специализация')
            }
            groups={specializationGroups}
            className="lg:col-span-4 lg:row-start-2"
            onChange={handleSpecializationChange}
          />
        )}

        {showHairServices && (
          <SelectField
            id="search-hair-service"
            name="hairServiceId"
            label={t('Услуга')}
            value={hairServiceId}
            disabled={!isReady}
            emptyLabel={isLoading ? t('Загрузка…') : t('Любая услуга')}
            groups={hairServiceGroups}
            className="lg:col-span-4 lg:row-start-2"
            onChange={setHairServiceId}
          />
        )}

        <FieldShell className="sm:col-span-2 lg:col-span-4 lg:row-start-2">
          <FieldLabel htmlFor="search-additional-service">
            {t('Дополнительная услуга')}
          </FieldLabel>
          <Input
            id="search-additional-service"
            name="additionalService"
            type="search"
            list={ADDITIONAL_SERVICE_LIST_ID}
            value={additionalService}
            placeholder={t('Например, борода')}
            autoComplete="off"
            className={cn(CONTROL_HEIGHT, CONTROL_FOCUS_CLASSES)}
            onChange={(event) => setAdditionalService(event.target.value)}
          />
          {catalogs.additionalServices.length > 0 && (
            <datalist id={ADDITIONAL_SERVICE_LIST_ID}>
              {catalogs.additionalServices.map((service) => (
                <option key={service} value={service} />
              ))}
            </datalist>
          )}
        </FieldShell>

        {/* Тип заведения — третий ярус на `lg` и последний фильтр перед кнопкой
            на узком экране. Чипы, а не нативный селект: все варианты видны сразу
            и выбираются одним тапом. Подсказка под чипами занимает строку всегда,
            поэтому смена типа не меняет высоту панели. */}
        <fieldset className="min-w-0 sm:col-span-2 lg:col-span-12 lg:row-start-3">
          <legend className={cn(FIELD_LABEL_CLASSES, 'mb-1.5')}>
            {t('Тип заведения')}
          </legend>
          <div className={TYPE_ROW_CLASSES}>
            <SalonTypeOption
              type=""
              checked={salonType === ''}
              label={t('Любой тип')}
              icon={LayoutGrid}
              onSelect={setSalonType}
            />
            {SALON_TYPE_ORDER.map((type) => (
              <SalonTypeOption
                key={type}
                type={type}
                checked={salonType === type}
                label={t(SALON_TYPE_LABELS[type])}
                hint={t(SALON_TYPE_HINTS[type])}
                icon={SALON_TYPE_ICONS[type]}
                onSelect={setSalonType}
              />
            ))}
          </div>
          <p className="mt-1.5 min-h-4 text-xs text-muted-foreground">
            {salonType === ''
              ? t('Формат заведения, где принимает мастер.')
              : t(SALON_TYPE_HINTS[salonType])}
          </p>
        </fieldset>

        {/* Кнопка — последняя в разметке: на телефоне и планшете она стоит под
            всеми фильтрами, а на `lg` явные `col-start`/`row-start` ставят её в
            первую строку, на одну линию с полями. */}
        <div className="flex min-w-0 flex-col justify-end sm:col-span-2 lg:col-span-3 lg:col-start-10 lg:row-start-1">
          <Button
            type="submit"
            size="lg"
            className={cn(
              'w-full bg-brand px-5 text-brand-foreground hover:bg-brand/90 focus-visible:border-brand-ink focus-visible:ring-brand-ink',
              CONTROL_HEIGHT
            )}
            aria-busy={isSearching}
          >
            {isSearching ? (
              <Loader2
                data-icon="inline-start"
                aria-hidden
                className="animate-spin"
              />
            ) : (
              <Search data-icon="inline-start" aria-hidden />
            )}
            {t('Найти')}
          </Button>
        </div>
      </div>

      {catalogs.status === 'error' && (
        <div
          role="alert"
          className="mt-4 flex flex-col gap-2 rounded-lg border border-destructive/30 p-3 sm:flex-row sm:items-center sm:justify-between"
        >
          <p className="text-sm text-muted-foreground">
            {catalogs.error ?? t('Не удалось загрузить фильтры.')}
          </p>
          <Button
            type="button"
            variant="outline"
            className="h-11 w-full sm:h-9 sm:w-auto"
            onClick={catalogs.retry}
          >
            {t('Повторить')}
          </Button>
        </div>
      )}
    </form>
  )
}
