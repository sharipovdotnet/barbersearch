import { useRef, useState, type FormEvent, type RefObject } from 'react'
import { Loader2 } from 'lucide-react'

import { PhoneInput } from '@/components/phone-input'
import { SuggestionCombobox } from '@/components/suggestion-combobox'
import { Button } from '@/components/ui/button'
import { Checkbox } from '@/components/ui/checkbox'
import {
  Field,
  FieldContent,
  FieldDescription,
  FieldError,
  FieldGroup,
  FieldLabel,
} from '@/components/ui/field'
import { Input } from '@/components/ui/input'
import { Textarea } from '@/components/ui/textarea'
import {
  CITY_SUGGESTIONS_MIN_LENGTH,
  fetchCitySuggestions,
  type CitySuggestion,
} from '@/lib/address-suggestions'
import {
  BARBER_REQUEST_LIMITS,
  createBarberRequest,
  describeBarberRequestCreateFailure,
  type BarberRequest,
  type BarberRequestCreateFailure,
} from '@/lib/barber-requests'
import {
  BARBER_REQUEST_FIELD_ORDER,
  validateBarberRequestForm,
  type BarberRequestField,
  type BarberRequestFormErrors,
} from '@/lib/barber-request-form'
import {
  canonicalizeRussianMobilePhone,
  hasNationalPhoneDigits,
} from '@/lib/phone'
import { useI18n } from '@/i18n'

/**
 * Форма заявки «Стать барбером».
 *
 * Роль в теле не передаётся: `POST /api/v1/barber-requests` создаёт только заявку,
 * а `Barber` выдаёт администратор. `201` возвращает саму заявку, поэтому она
 * сразу отдаётся наверх: `CustomerSection` заменяет всю секцию формой одного
 * статуса, без второго чтения и без надежды на то, что `GET /mine` уже успел
 * обновиться.
 */
export function BarberRequestForm({
  onCreated,
}: {
  /** Созданная заявка: родитель показывает её вместо формы. */
  onCreated: (request: BarberRequest) => void
}) {
  const { t } = useI18n()
  const [displayName, setDisplayName] = useState('')
  const [phoneNumber, setPhoneNumber] = useState('')
  const [yearsOfExperience, setYearsOfExperience] = useState('')
  const [city, setCity] = useState('')
  const [about, setAbout] = useState('')
  const [hasSalon, setHasSalon] = useState(false)
  const [errors, setErrors] = useState<BarberRequestFormErrors>({})
  const [failure, setFailure] = useState<BarberRequestCreateFailure | null>(null)
  const [isPending, setIsPending] = useState(false)

  const displayNameRef = useRef<HTMLInputElement>(null)
  const phoneRef = useRef<HTMLInputElement>(null)
  const yearsRef = useRef<HTMLInputElement>(null)
  const cityRef = useRef<HTMLInputElement>(null)
  const aboutRef = useRef<HTMLTextAreaElement>(null)

  const fieldRefs: Record<
    BarberRequestField,
    RefObject<HTMLInputElement | HTMLTextAreaElement | null>
  > = {
    displayName: displayNameRef,
    phoneNumber: phoneRef,
    yearsOfExperience: yearsRef,
    city: cityRef,
    about: aboutRef,
  }

  function focusFirstError(nextErrors: BarberRequestFormErrors) {
    for (const field of BARBER_REQUEST_FIELD_ORDER) {
      if (!nextErrors[field]) {
        continue
      }

      fieldRefs[field].current?.focus()
      return
    }
  }

  async function submit() {
    // Повторный клик и Enter, пока идёт запрос, не должны создать вторую заявку.
    if (isPending) {
      return
    }

    const trimmedAbout = about.trim()
    const nextErrors = validateBarberRequestForm({
      displayName,
      phoneNumber,
      yearsOfExperience,
      city,
      about,
    })

    setErrors(nextErrors)
    setFailure(null)

    if (Object.keys(nextErrors).length > 0) {
      focusFirstError(nextErrors)
      return
    }

    setIsPending(true)

    try {
      const request = await createBarberRequest({
        displayName: displayName.trim(),
        phoneNumber: canonicalizeRussianMobilePhone(phoneNumber),
        yearsOfExperience: Number(yearsOfExperience.trim()),
        city: city.trim(),
        about: trimmedAbout === '' ? null : trimmedAbout,
        hasSalon,
      })

      onCreated(request)
    } catch (cause) {
      setFailure(describeBarberRequestCreateFailure(cause))
    } finally {
      setIsPending(false)
    }
  }

  function handleSubmit(event: FormEvent<HTMLFormElement>) {
    event.preventDefault()
    void submit()
  }

  /**
   * Ошибку снимаем только с первой национальной цифры: одинокий `+7` (и пустое
   * поле) — не правка номера, поэтому сообщение «Укажите рабочий телефон.» не
   * исчезает в том же такте, когда `focusFirstError` ставит фокус в пустое поле.
   */
  function handlePhoneChange(value: string) {
    if (!hasNationalPhoneDigits(value)) {
      setPhoneNumber(value)
      return
    }

    setPhoneNumber(value)
    setErrors((current) => ({ ...current, phoneNumber: undefined }))
    setFailure(null)
  }

  /** Ручная правка города снимает ошибку поля и общий отказ отправки. */
  function handleCityChange(value: string) {
    setCity(value)
    setErrors((current) => ({ ...current, city: undefined }))
    setFailure(null)
  }

  return (
    <form
      className="flex flex-col gap-4"
      noValidate
      aria-busy={isPending}
      onSubmit={handleSubmit}
    >
      <FieldGroup>
        <Field data-invalid={Boolean(errors.displayName)}>
          <FieldLabel htmlFor="barber-request-display-name">
            {t('Как вас представить')}
          </FieldLabel>
          <Input
            ref={displayNameRef}
            id="barber-request-display-name"
            name="displayName"
            type="text"
            autoComplete="name"
            maxLength={BARBER_REQUEST_LIMITS.displayName}
            value={displayName}
            disabled={isPending}
            aria-invalid={Boolean(errors.displayName)}
            aria-describedby={
              errors.displayName
                ? 'barber-request-display-name-error'
                : undefined
            }
            onChange={(event) => {
              setDisplayName(event.target.value)
              setErrors((current) => ({ ...current, displayName: undefined }))
              setFailure(null)
            }}
          />
          <FieldDescription>
            {t('Имя увидят клиенты в поиске и на карточке мастера.')}
          </FieldDescription>
          <FieldError id="barber-request-display-name-error">
            {errors.displayName}
          </FieldError>
        </Field>

        <Field data-invalid={Boolean(errors.phoneNumber)}>
          <FieldLabel htmlFor="barber-request-phone">
            {t('Рабочий телефон')}
          </FieldLabel>
          <PhoneInput
            ref={phoneRef}
            id="barber-request-phone"
            name="phoneNumber"
            maxLength={BARBER_REQUEST_LIMITS.phoneNumber}
            placeholder="+7 999 123-45-67"
            value={phoneNumber}
            disabled={isPending}
            aria-invalid={Boolean(errors.phoneNumber)}
            aria-describedby={
              errors.phoneNumber
                ? 'barber-request-phone-hint barber-request-phone-error'
                : 'barber-request-phone-hint'
            }
            onValueChange={handlePhoneChange}
          />
          <FieldDescription id="barber-request-phone-hint">
            {t(
              'Клиенты увидят номер на карточке мастера. Это отдельный номер — он не связан с телефоном личного кабинета.'
            )}
          </FieldDescription>
          <FieldError id="barber-request-phone-error">
            {errors.phoneNumber}
          </FieldError>
        </Field>

        <div className="grid gap-4 sm:grid-cols-2">
          <Field data-invalid={Boolean(errors.yearsOfExperience)}>
            <FieldLabel htmlFor="barber-request-years">
              {t('Опыт, лет')}
            </FieldLabel>
            <Input
              ref={yearsRef}
              id="barber-request-years"
              name="yearsOfExperience"
              type="number"
              inputMode="numeric"
              min={1}
              max={BARBER_REQUEST_LIMITS.yearsOfExperience}
              step={1}
              value={yearsOfExperience}
              disabled={isPending}
              aria-invalid={Boolean(errors.yearsOfExperience)}
              aria-describedby={
                errors.yearsOfExperience
                  ? 'barber-request-years-error'
                  : undefined
              }
              onChange={(event) => {
                setYearsOfExperience(event.target.value)
                setErrors((current) => ({
                  ...current,
                  yearsOfExperience: undefined,
                }))
                setFailure(null)
              }}
            />
            <FieldError id="barber-request-years-error">
              {errors.yearsOfExperience}
            </FieldError>
          </Field>

          <SuggestionCombobox<CitySuggestion>
            id="barber-request-city"
            label={t('Город')}
            value={city}
            onValueChange={handleCityChange}
            onSelect={(suggestion) => {
              // Город пишем по `city`, а не по подписи: подпись — «г. Екатеринбург».
              setCity(suggestion.city)
              setErrors((current) => ({ ...current, city: undefined }))
              setFailure(null)
            }}
            getKey={(suggestion) => suggestion.providerId ?? suggestion.display}
            getLabel={(suggestion) => suggestion.display}
            fetchSuggestions={fetchCitySuggestions}
            minLength={CITY_SUGGESTIONS_MIN_LENGTH}
            maxLength={BARBER_REQUEST_LIMITS.city}
            listLabel={t('Подсказки города')}
            placeholder={t('Начните вводить город')}
            inputRef={cityRef}
            enabled={!isPending}
            disabled={isPending}
            error={errors.city}
          />
        </div>

        <Field data-invalid={Boolean(errors.about)}>
          <FieldLabel htmlFor="barber-request-about">
            {t('О себе — необязательно')}
          </FieldLabel>
          <Textarea
            ref={aboutRef}
            id="barber-request-about"
            name="about"
            rows={4}
            maxLength={BARBER_REQUEST_LIMITS.about}
            value={about}
            disabled={isPending}
            aria-invalid={Boolean(errors.about)}
            aria-describedby={
              errors.about
                ? 'barber-request-about-hint barber-request-about-error'
                : 'barber-request-about-hint'
            }
            onChange={(event) => {
              setAbout(event.target.value)
              setErrors((current) => ({ ...current, about: undefined }))
              setFailure(null)
            }}
          />
          <FieldDescription id="barber-request-about-hint">
            {t(
              'Опыт, специализации, любимые услуги. До {count} символов.',
              { count: BARBER_REQUEST_LIMITS.about }
            )}
          </FieldDescription>
          <FieldError id="barber-request-about-error">{errors.about}</FieldError>
        </Field>

        <Field orientation="horizontal">
          <Checkbox
            id="barber-request-has-salon"
            name="hasSalon"
            checked={hasSalon}
            disabled={isPending}
            onCheckedChange={(checked) => {
              setHasSalon(checked)
              setFailure(null)
            }}
          />
          <FieldContent>
            <FieldLabel
              htmlFor="barber-request-has-salon"
              className="font-normal"
            >
              {t('Уже работаю в салоне')}
            </FieldLabel>
            <FieldDescription>
              {t(
                'Отметьте, если у вас есть место, где вы принимаете клиентов.'
              )}
            </FieldDescription>
          </FieldContent>
        </Field>
      </FieldGroup>

      {failure && (
        <div role="alert" className="space-y-2 text-sm text-destructive">
          <p>{failure.message}</p>
          {failure.canRetry && (
            <Button
              type="button"
              variant="outline"
              size="sm"
              className="h-11 sm:h-8"
              disabled={isPending}
              onClick={() => {
                void submit()
              }}
            >
              {t('Повторить')}
            </Button>
          )}
        </div>
      )}

      <Button
        type="submit"
        className="h-11 w-full sm:h-9"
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
        {isPending ? t('Отправляем…') : t('Отправить заявку')}
      </Button>
    </form>
  )
}
