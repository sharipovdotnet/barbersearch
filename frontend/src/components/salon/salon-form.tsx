import { Loader2 } from 'lucide-react'
import {
  memo,
  useCallback,
  useMemo,
  useState,
  type FormEvent,
} from 'react'

import { SuggestionCombobox } from '@/components/suggestion-combobox'
import { PhoneInput } from '@/components/phone-input'
import { Button } from '@/components/ui/button'
import { Checkbox } from '@/components/ui/checkbox'
import {
  Dialog,
  DialogContent,
  DialogDescription,
  DialogFooter,
  DialogHeader,
  DialogTitle,
} from '@/components/ui/dialog'
import {
  Field,
  FieldContent,
  FieldDescription,
  FieldError,
  FieldGroup,
  FieldLabel,
} from '@/components/ui/field'
import { Input } from '@/components/ui/input'
import { useI18n } from '@/i18n'
import {
  createSalon,
  updateSalonContactInfo,
  updateSalonLocation,
} from '@/lib/admin-catalogue'
import {
  ADDRESS_SUGGESTIONS_MIN_LENGTH,
  applyAddressSuggestion,
  applyCitySuggestion,
  addressSuggestionSnapshot,
  CITY_SUGGESTIONS_MIN_LENGTH,
  clearSuggestedFields,
  detachSuggestedField,
  fetchAddressSuggestions,
  fetchCitySuggestions,
  type AddressSuggestion,
  type AddressSuggestionSnapshot,
  type CitySuggestion,
  type SuggestedAddressField,
} from '@/lib/address-suggestions'
import { createOwnSalon } from '@/lib/barber-salons'
import { FIELD_LIMITS } from '@/lib/field-limits'
import {
  defaultIsListed,
  isListedAllowed,
  PLACE_KIND_HINTS,
  PLACE_KIND_LABELS,
  PLACE_KIND_ORDER,
  type PlaceKind,
} from '@/lib/place-kind'
import {
  describeSalonSaveError,
  salonContactInput,
  salonCreateInput,
  salonFieldErrors,
  salonFormValues,
  salonLocationInput,
  salonTimeZones,
  validateSalonForm,
  type SalonFormErrors,
  type SalonFormMode,
  type SalonFormSalon,
  type SalonFormValues,
  type SalonScope,
} from '@/lib/salon-form'
import {
  SALON_TYPE_HINTS,
  SALON_TYPE_LABELS,
  SALON_TYPE_ORDER,
  isSalonType,
  type SalonType,
} from '@/lib/salon-type'

/**
 * Общая форма салона для админского каталога и кабинета барбера.
 *
 * Поля, валидация и тела запросов одни и те же, отличаются только путь создания
 * (`POST /api/v1/salons` у админа, `POST /api/v1/salons/own` у барбера), заголовки и
 * подсказки. Правка отправляет два независимых запроса — адрес и контакты: если
 * второй упадёт, первый уже применён, поэтому диалог не пишет «Сохранено», а просит
 * список перечитаться. Название задаётся только при создании: в домене нет
 * переименования, и редактируемое поле молча не сохранялось бы.
 *
 * Список «Мои салоны» отдаёт полный набор полей салона, поэтому правка владельца
 * предзаполняет адрес, координаты и контакты, а не просит ввести их заново.
 */
export function SalonDialogForm({
  scope,
  mode,
  salon,
  salonId,
  initialFocus,
  onClose,
  onSaved,
  onContactsFailed,
}: {
  scope: SalonScope
  mode: SalonFormMode
  salon: SalonFormSalon | null
  salonId: string | null
  initialFocus?: 'location' | 'contacts'
  onClose: () => void
  onSaved: (message: string) => void
  onContactsFailed?: () => void
}) {
  const { t } = useI18n()
  const [form, setForm] = useState<SalonFormValues>(() => salonFormValues(salon))
  const [errors, setErrors] = useState<SalonFormErrors>({})
  const [formError, setFormError] = useState<string | null>(null)
  const [isPending, setIsPending] = useState(false)
  /**
   * `providerId` выбранного города и снимок подсказанного адреса.
   *
   * Оба живут только в состоянии диалога: в `SalonFormValues` их нет, и в тело
   * запроса они не попадают. `providerId` уточняет город для подсказок адреса,
   * снимок помнит, что именно пришло из подсказки, чтобы смена города не стирала
   * значения, введённые руками.
   */
  const [cityProviderId, setCityProviderId] = useState<string | null>(null)
  const [addressSnapshot, setAddressSnapshot] =
    useState<AddressSuggestionSnapshot | null>(null)

  const isOwner = scope === 'owner'
  const isEdit = mode === 'edit'
  // Правка владельца приходит из `BarberSalonSummary`, где поля `type` нет.
  // Отсутствие типа честнее подмены значением по умолчанию.
  const sourceType = salon?.type
  // У барбера почтовый индекс скрыт только при создании: правка сохраняет
  // существующее значение и даёт его изменить.
  const showPostalCode = !isOwner || isEdit

  const selectTimeZone = useCallback((value: string) => {
    setForm((current) => ({ ...current, timeZoneId: value }))
    setErrors((current) => ({ ...current, timeZoneId: undefined }))
    setFormError(null)
  }, [])

  /**
   * Смена типа места.
   *
   * Остальные поля не трогаем: барбер уже мог заполнить адрес и контакты.
   * Флаг каталога возвращается к значению по умолчанию для нового типа, потому что
   * для `Home`/`Mobile` он всегда `false`, а для барбершопа — всегда `true`.
   */
  function selectKind(kind: PlaceKind) {
    setForm((current) => ({
      ...current,
      kind,
      isListed: defaultIsListed(kind),
    }))
    setErrors((current) => ({ ...current, isListed: undefined }))
    setFormError(null)
  }

  /**
   * Смена торгового формата.
   *
   * Формат ортогонален типу места: видимость в каталоге и остальные поля не трогаем.
   */
  function selectType(type: SalonType) {
    setForm((current) => ({ ...current, type }))
    setFormError(null)
  }

  function update<K extends keyof SalonFormValues>(
    key: K,
    value: SalonFormValues[K]
  ) {
    setForm((current) => ({ ...current, [key]: value }))
    setErrors((current) => ({ ...current, [key]: undefined }))
    setFormError(null)
  }

  /** Ручной ввод города: выбранный провайдер и подсказанный адрес больше не валидны. */
  function changeCity(value: string) {
    setForm((current) =>
      clearSuggestedFields({ ...current, city: value }, addressSnapshot)
    )
    setCityProviderId(null)
    setAddressSnapshot(null)
    setErrors((current) => ({ ...current, city: undefined }))
    setFormError(null)
  }

  function selectCity(suggestion: CitySuggestion) {
    setForm((current) =>
      applyCitySuggestion(clearSuggestedFields(current, addressSnapshot), suggestion)
    )
    setCityProviderId(suggestion.providerId)
    setAddressSnapshot(null)
    setErrors((current) => ({ ...current, city: undefined }))
    setFormError(null)
  }

  /** Ручной ввод адреса: индекс и координаты выбранного дома больше к нему не относятся. */
  function changeAddress(value: string) {
    setForm((current) =>
      detachSuggestedField({ ...current, address: value }, addressSnapshot, 'address')
    )
    setErrors((current) => ({ ...current, address: undefined }))
    setFormError(null)
  }

  function selectAddress(suggestion: AddressSuggestion) {
    setForm((current) =>
      applyAddressSuggestion(current, suggestion, { showPostalCode })
    )
    setAddressSnapshot(addressSuggestionSnapshot(suggestion, { showPostalCode }))
    setErrors((current) => ({ ...current, address: undefined }))
    setFormError(null)
  }

  /** Ручная правка подсказанного поля: остальные поля снимка не трогаем. */
  function updateSuggested(field: SuggestedAddressField, value: string) {
    setForm((current) => {
      const next: SalonFormValues = { ...current }

      next[field] = value

      return detachSuggestedField(next, addressSnapshot, field)
    })
    setErrors((current) => ({ ...current, [field]: undefined }))
    setFormError(null)
  }

  async function handleSubmit(event: FormEvent<HTMLFormElement>) {
    event.preventDefault()

    const nextErrors = validateSalonForm(form)
    setErrors(nextErrors)
    setFormError(null)

    if (Object.keys(nextErrors).length > 0) {
      return
    }

    const location = salonLocationInput(form)
    const contacts = salonContactInput(form)

    setIsPending(true)

    try {
      if (mode === 'create') {
        const input = salonCreateInput(form)

        if (scope === 'owner') {
          await createOwnSalon(input)
          onSaved(
            input.isListed
              ? t('Салон отправлен на проверку.')
              : t('Место приёма создано.')
          )
          return
        }

        await createSalon(input)
        onSaved(
          input.isListed ? t('Салон создан') : t('Место приёма создано')
        )
        return
      }

      if (salonId === null) {
        return
      }

      await updateSalonLocation(salonId, location)

      try {
        await updateSalonContactInfo(salonId, contacts)
      } catch (cause) {
        // Первый запрос уже применён: «Сохранено» было бы враньём.
        setErrors(salonFieldErrors(cause))
        setFormError(
          t(
            'Адрес сохранён, контакты — нет. Обновите список и попробуйте ещё раз.'
          )
        )
        onContactsFailed?.()
        return
      }

      onSaved(t('Изменения сохранены'))
    } catch (cause) {
      setErrors(salonFieldErrors(cause))
      setFormError(describeSalonSaveError(cause, scope, mode))
    } finally {
      setIsPending(false)
    }
  }

  return (
    <Dialog
      open
      onOpenChange={(open) => {
        if (!open && !isPending) {
          onClose()
        }
      }}
    >
      <DialogContent className="flex max-h-[calc(100dvh-2rem)] flex-col overflow-hidden sm:w-[48rem] sm:max-w-[calc(100%_-_2rem)]">
        <form
          className="flex min-h-0 flex-col gap-4"
          noValidate
          aria-busy={isPending}
          onSubmit={handleSubmit}
        >
          <DialogHeader className="shrink-0">
            <DialogTitle>{t(titleFor(scope, mode))}</DialogTitle>
            <DialogDescription>
              {t(descriptionFor(scope, mode))}
            </DialogDescription>
          </DialogHeader>

          <FieldGroup className="grid min-h-0 gap-4 overflow-y-auto sm:grid-cols-6">
            {isEdit ? (
              <>
                {isSalonType(sourceType) && (
                  <Field className="sm:col-span-6">
                    <FieldLabel>{t('Тип заведения')}</FieldLabel>
                    <FieldDescription>
                      {t(SALON_TYPE_LABELS[sourceType])}.{' '}
                      {t('Формат задаётся при создании.')}
                    </FieldDescription>
                  </Field>
                )}

                <Field className="sm:col-span-6">
                  <FieldLabel>{t('Тип места')}</FieldLabel>
                  <FieldDescription id="salon-kind-readonly">
                    {t(PLACE_KIND_LABELS[form.kind])} ·{' '}
                    {t(form.isListed ? 'в каталоге' : 'не в каталоге')}.{' '}
                    {t('Тип места задаётся при создании.')}
                  </FieldDescription>
                </Field>
              </>
            ) : (
              <>
                <fieldset className="min-w-0 sm:col-span-6">
                  <legend className="text-sm font-medium">
                    {t('Тип заведения')}
                  </legend>
                  <p className="mt-0.5 text-sm text-muted-foreground">
                    {t('Это то, как вас будут находить клиенты.')}
                  </p>
                  <div className="mt-2 grid gap-2 sm:grid-cols-2">
                    {SALON_TYPE_ORDER.map((type) => (
                      <label
                        key={type}
                        className="flex cursor-pointer items-start gap-3 rounded-lg border p-3 transition-colors focus-within:ring-3 focus-within:ring-ring/50 has-[:checked]:border-primary has-[:checked]:bg-primary/5"
                      >
                        <input
                          type="radio"
                          name="salon-type"
                          value={type}
                          checked={form.type === type}
                          disabled={isPending}
                          className="mt-1 size-4 shrink-0 accent-primary"
                          onChange={() => selectType(type)}
                        />
                        <span className="min-w-0">
                          <span className="block font-medium">
                            {t(SALON_TYPE_LABELS[type])}
                          </span>
                          <span className="mt-0.5 block text-sm break-words text-muted-foreground">
                            {t(SALON_TYPE_HINTS[type])}
                          </span>
                        </span>
                      </label>
                    ))}
                  </div>
                </fieldset>

                <fieldset className="min-w-0 sm:col-span-6">
                  <legend className="text-sm font-medium">
                    {t('Как устроен приём?')}
                  </legend>
                  <div className="mt-2 grid gap-2 sm:grid-cols-2">
                    {PLACE_KIND_ORDER.map((kind) => (
                      <label
                        key={kind}
                        className="flex cursor-pointer items-start gap-3 rounded-lg border p-3 transition-colors focus-within:ring-3 focus-within:ring-ring/50 has-[:checked]:border-primary has-[:checked]:bg-primary/5"
                      >
                        <input
                          type="radio"
                          name="place-kind"
                          value={kind}
                          checked={form.kind === kind}
                          disabled={isPending}
                          className="mt-1 size-4 shrink-0 accent-primary"
                          onChange={() => selectKind(kind)}
                        />
                        <span className="min-w-0">
                          <span className="block font-medium">
                            {t(PLACE_KIND_LABELS[kind])}
                          </span>
                          <span className="mt-0.5 block text-sm break-words text-muted-foreground">
                            {t(PLACE_KIND_HINTS[kind])}
                          </span>
                        </span>
                      </label>
                    ))}
                  </div>
                </fieldset>

                <Field
                  orientation="horizontal"
                  className="sm:col-span-6"
                  data-invalid={Boolean(errors.isListed)}
                >
                  <Checkbox
                    id="salon-listed"
                    checked={form.isListed}
                    disabled={isPending || !isListedAllowed(form.kind)}
                    aria-invalid={Boolean(errors.isListed)}
                    aria-describedby={
                      errors.isListed
                        ? 'salon-listed-hint salon-listed-error'
                        : 'salon-listed-hint'
                    }
                    onCheckedChange={(checked) => update('isListed', checked)}
                  />
                  <FieldContent>
                    <FieldLabel htmlFor="salon-listed" className="font-normal">
                      {t('Показывать в каталоге')}
                    </FieldLabel>
                    <FieldDescription id="salon-listed-hint">
                      {t(
                        'Скрытое место не попадает в каталог и не требует проверки, но остаётся доступным для записи с вашей карточки.'
                      )}
                    </FieldDescription>
                    <FieldError id="salon-listed-error">
                      {errors.isListed}
                    </FieldError>
                  </FieldContent>
                </Field>
              </>
            )}

            <Field className="sm:col-span-6">
              <FieldLabel htmlFor="salon-name">{t('Название')}</FieldLabel>
              <Input
                id="salon-name"
                name="name"
                maxLength={FIELD_LIMITS.salonName}
                value={form.name}
                readOnly={isEdit}
                disabled={isPending || isEdit}
                aria-invalid={Boolean(errors.name)}
                aria-describedby={
                  errors.name
                    ? 'salon-name-error'
                    : isEdit
                      ? 'salon-name-hint'
                      : isOwner
                        ? 'salon-name-warning'
                        : undefined
                }
                onChange={(event) => update('name', event.target.value)}
              />
              {isEdit ? (
                <FieldDescription id="salon-name-hint">
                  {t('Название задаётся при создании.')}
                </FieldDescription>
              ) : isOwner ? (
                <FieldDescription id="salon-name-warning">
                  {t('Название нельзя изменить после создания салона.')}
                </FieldDescription>
              ) : null}
              <FieldError id="salon-name-error">{errors.name}</FieldError>
            </Field>

            <SuggestionCombobox<AddressSuggestion>
              id="salon-address"
              className="sm:col-span-4"
              label={t('Адрес')}
              value={form.address}
              onValueChange={changeAddress}
              onSelect={selectAddress}
              getKey={(suggestion) => suggestion.providerId ?? suggestion.display}
              getLabel={(suggestion) => suggestion.display}
              fetchSuggestions={(query, signal) =>
                fetchAddressSuggestions({
                  query,
                  cityProviderId,
                  city: form.city,
                  signal,
                })
              }
              minLength={ADDRESS_SUGGESTIONS_MIN_LENGTH}
              maxLength={FIELD_LIMITS.salonAddress}
              listLabel={t('Подсказки адреса')}
              placeholder={t('Начните вводить улицу или дом')}
              hint={
                form.city.trim() === '' ? t('Сначала выберите город.') : undefined
              }
              enabled={!isPending && form.city.trim() !== ''}
              autoFocus={initialFocus === 'location'}
              disabled={isPending}
              error={errors.address}
            />

            <SuggestionCombobox<CitySuggestion>
              id="salon-city"
              className="sm:col-span-2"
              label={t('Город')}
              value={form.city}
              onValueChange={changeCity}
              onSelect={selectCity}
              getKey={(suggestion) => suggestion.providerId ?? suggestion.display}
              getLabel={(suggestion) => suggestion.display}
              fetchSuggestions={fetchCitySuggestions}
              minLength={CITY_SUGGESTIONS_MIN_LENGTH}
              maxLength={FIELD_LIMITS.salonCity}
              listLabel={t('Подсказки города')}
              placeholder={t('Начните вводить город')}
              enabled={!isPending}
              disabled={isPending}
              error={errors.city}
            />

            <Field
              className="sm:col-span-2"
              data-invalid={Boolean(errors.country)}
            >
              <FieldLabel htmlFor="salon-country">{t('Страна')}</FieldLabel>
              <Input
                id="salon-country"
                name="country"
                maxLength={FIELD_LIMITS.salonCountry}
                value={form.country}
                disabled={isPending}
                aria-invalid={Boolean(errors.country)}
                aria-describedby={
                  errors.country ? 'salon-country-error' : undefined
                }
                onChange={(event) => update('country', event.target.value)}
              />
              <FieldError id="salon-country-error">{errors.country}</FieldError>
            </Field>

            {showPostalCode && (
              <Field
                className="sm:col-span-2"
                data-invalid={Boolean(errors.postalCode)}
              >
                <FieldLabel htmlFor="salon-postal-code">
                  {t('Почтовый индекс')}
                </FieldLabel>
                <Input
                  id="salon-postal-code"
                  name="postalCode"
                  maxLength={FIELD_LIMITS.salonPostalCode}
                  value={form.postalCode}
                  disabled={isPending}
                  aria-invalid={Boolean(errors.postalCode)}
                  aria-describedby={
                    errors.postalCode ? 'salon-postal-code-error' : undefined
                  }
                  onChange={(event) =>
                    updateSuggested('postalCode', event.target.value)
                  }
                />
                <FieldError id="salon-postal-code-error">
                  {errors.postalCode}
                </FieldError>
              </Field>
            )}

            <Field
              className="sm:col-span-2"
              data-invalid={Boolean(errors.timeZoneId)}
            >
              <FieldLabel htmlFor="salon-time-zone">
                {t('Часовой пояс')}
              </FieldLabel>
              <TimeZoneSelect
                value={form.timeZoneId}
                disabled={isPending}
                invalid={Boolean(errors.timeZoneId)}
                describedBy={
                  errors.timeZoneId ? 'salon-time-zone-error' : undefined
                }
                onChange={selectTimeZone}
              />
              <FieldError id="salon-time-zone-error">
                {errors.timeZoneId}
              </FieldError>
            </Field>

            <Field
              className="sm:col-span-3"
              data-invalid={Boolean(errors.latitude)}
            >
              <FieldLabel htmlFor="salon-latitude">{t('Широта')}</FieldLabel>
              <Input
                id="salon-latitude"
                name="latitude"
                inputMode="decimal"
                value={form.latitude}
                disabled={isPending}
                aria-invalid={Boolean(errors.latitude)}
                aria-describedby={
                  errors.latitude
                    ? 'salon-latitude-error salon-coordinates-hint'
                    : 'salon-coordinates-hint'
                }
                onChange={(event) =>
                  updateSuggested('latitude', event.target.value)
                }
              />
              <FieldError id="salon-latitude-error">
                {errors.latitude}
              </FieldError>
            </Field>

            <Field
              className="sm:col-span-3"
              data-invalid={Boolean(errors.longitude)}
            >
              <FieldLabel htmlFor="salon-longitude">{t('Долгота')}</FieldLabel>
              <Input
                id="salon-longitude"
                name="longitude"
                inputMode="decimal"
                value={form.longitude}
                disabled={isPending}
                aria-invalid={Boolean(errors.longitude)}
                aria-describedby={
                  errors.longitude
                    ? 'salon-longitude-error salon-coordinates-hint'
                    : 'salon-coordinates-hint'
                }
                onChange={(event) =>
                  updateSuggested('longitude', event.target.value)
                }
              />
              <FieldError id="salon-longitude-error">
                {errors.longitude}
              </FieldError>
            </Field>

            {isOwner && (
              <FieldDescription
                id="salon-coordinates-hint"
                className="sm:col-span-6"
              >
                {t(
                  'Скопируйте координаты из карт или выберите подсказку адреса — встроенной карты нет.'
                )}
              </FieldDescription>
            )}

            <Field
              className="sm:col-span-3"
              data-invalid={Boolean(errors.phoneNumber)}
            >
              <FieldLabel htmlFor="salon-phone">{t('Телефон')}</FieldLabel>
              <PhoneInput
                id="salon-phone"
                name="phoneNumber"
                value={form.phoneNumber}
                autoFocus={initialFocus === 'contacts'}
                disabled={isPending}
                aria-invalid={Boolean(errors.phoneNumber)}
                aria-describedby={
                  errors.phoneNumber ? 'salon-phone-error' : undefined
                }
                onValueChange={(value) => update('phoneNumber', value)}
              />
              <FieldError id="salon-phone-error">
                {errors.phoneNumber}
              </FieldError>
            </Field>

            <Field
              className="sm:col-span-3"
              data-invalid={Boolean(errors.websiteUrl)}
            >
              <FieldLabel htmlFor="salon-website">{t('Сайт')}</FieldLabel>
              <Input
                id="salon-website"
                name="websiteUrl"
                inputMode="url"
                maxLength={FIELD_LIMITS.salonWebsiteUrl}
                placeholder="example.ru"
                spellCheck={false}
                value={form.websiteUrl}
                disabled={isPending}
                aria-invalid={Boolean(errors.websiteUrl)}
                aria-describedby={
                  errors.websiteUrl ? 'salon-website-error' : undefined
                }
                onChange={(event) => update('websiteUrl', event.target.value)}
              />
              <FieldError id="salon-website-error">
                {errors.websiteUrl}
              </FieldError>
            </Field>
          </FieldGroup>

          {formError && (
            <p role="alert" className="shrink-0 text-sm text-destructive">
              {formError}
            </p>
          )}

          <DialogFooter className="shrink-0">
            <Button
              type="button"
              variant="outline"
              className="h-11 sm:h-8"
              disabled={isPending}
              onClick={onClose}
            >
              {t('Отмена')}
            </Button>
            <Button
              type="submit"
              className="h-11 sm:h-8"
              disabled={isPending}
              aria-busy={isPending}
            >
              {isPending && (
                <Loader2
                  data-icon="inline-start"
                  aria-hidden
                  className="animate-spin"
                />
              )}
              {t(submitLabelFor(scope, mode, form.isListed))}
            </Button>
          </DialogFooter>
        </form>
      </DialogContent>
    </Dialog>
  )
}

/**
 * Список часовых поясов — сотни `<option>`.
 *
 * Мемоизирован отдельно: ввод в любое другое поле перерисовывает форму, и без этого
 * каждый символ пересобирал бы весь список, что заметно в браузере и в тестах.
 */
const TimeZoneSelect = memo(function TimeZoneSelect({
  value,
  disabled,
  invalid,
  describedBy,
  onChange,
}: {
  value: string
  disabled: boolean
  invalid: boolean
  describedBy: string | undefined
  onChange: (value: string) => void
}) {
  const timeZones = useMemo(() => salonTimeZones(value), [value])

  return (
    <select
      id="salon-time-zone"
      name="timeZoneId"
      value={value}
      disabled={disabled}
      aria-invalid={invalid}
      aria-describedby={describedBy}
      onChange={(event) => onChange(event.target.value)}
      className="h-11 w-full min-w-0 rounded-lg border border-input bg-transparent px-2.5 text-sm transition-colors outline-none focus-visible:border-ring focus-visible:ring-3 focus-visible:ring-ring/50 disabled:cursor-not-allowed disabled:opacity-50 sm:h-8"
    >
      {timeZones.map((zone) => (
        <option key={zone} value={zone}>
          {zone}
        </option>
      ))}
    </select>
  )
})

function titleFor(scope: SalonScope, mode: SalonFormMode): string {
  if (mode === 'edit') {
    return 'Правка салона'
  }

  return scope === 'owner' ? 'Создать салон' : 'Новый салон'
}

function descriptionFor(scope: SalonScope, mode: SalonFormMode): string {
  if (scope === 'owner') {
    return mode === 'create'
      ? 'Публичное место проверит администратор, и оно появится в поиске после одобрения. Скрытое место не проходит проверку и доступно для записи сразу.'
      : 'Измените адрес и контакты. Название, тип места и владельца изменить нельзя.'
  }

  return 'Выключенный салон исчезает из поиска и с карточек, но связи мастеров сохраняются.'
}

function submitLabelFor(
  scope: SalonScope,
  mode: SalonFormMode,
  isListed: boolean
): string {
  if (mode === 'edit') {
    return 'Сохранить'
  }

  if (scope === 'admin') {
    return 'Создать'
  }

  return isListed ? 'Отправить на проверку' : 'Создать место'
}
