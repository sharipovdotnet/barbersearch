import {
  useLayoutEffect,
  useRef,
  useState,
  type ChangeEvent,
  type FormEvent,
  type SyntheticEvent,
} from 'react'
import { CheckCircle2, Loader2 } from 'lucide-react'

import { Button } from '@/components/ui/button'
import {
  Card,
  CardContent,
  CardDescription,
  CardHeader,
  CardTitle,
} from '@/components/ui/card'
import {
  Field,
  FieldDescription,
  FieldError,
  FieldGroup,
  FieldLabel,
} from '@/components/ui/field'
import { Input } from '@/components/ui/input'
import { useAccountProfile } from '@/components/account/account-profile-context'
import { t, useI18n } from '@/i18n'
import { ApiError } from '@/lib/api'
import { describeApiFailure } from '@/lib/errors'
import type { MyProfile } from '@/lib/my-profile'
import {
  hasNationalPhoneDigits,
  isValidRussianMobilePhone,
  normalizePhoneInput,
  PHONE_MOBILE_PREFIX,
  PHONE_MOBILE_PREFIX_LENGTH,
} from '@/lib/phone'

/**
 * Личные данные профиля.
 *
 * Редактируются только имя, фамилия и телефон: email — это логин, и он меняется
 * в отдельной карточке «Email» с подтверждением по ссылке. Кнопка сохранения
 * включается только при изменении, чтобы «Сохранить» не выглядело обязательным.
 */

type ProfileField = 'firstName' | 'lastName' | 'phoneNumber'

type ProfileValues = Record<ProfileField, string>

type ProfileErrors = Partial<Record<ProfileField, string>>

/**
 * Телефон необязателен, но непустой обязан быть российским мобильным. Текст тот же,
 * что в мобильном клиенте (`PhoneInputText.Invalid`).
 */
const PHONE_INVALID_MESSAGE =
  'Похоже, в номере опечатка. Нужен российский мобильный номер, например +7 900 000-00-00.'

/** Один только префикс — ещё не правка: иначе кнопка «Сохранить» просыпалась бы от фокуса. */
function comparablePhone(value: string): string {
  return value === PHONE_MOBILE_PREFIX ? '' : value
}

function toValues(profile: MyProfile): ProfileValues {
  return {
    firstName: profile.firstName,
    lastName: profile.lastName,
    phoneNumber: profile.phoneNumber ?? '',
  }
}

function validate(values: ProfileValues): ProfileErrors {
  const errors: ProfileErrors = {}

  if (!values.firstName.trim()) {
    errors.firstName = t('Введите имя.')
  }

  if (!values.lastName.trim()) {
    errors.lastName = t('Введите фамилию.')
  }

  if (
    hasNationalPhoneDigits(values.phoneNumber) &&
    !isValidRussianMobilePhone(values.phoneNumber)
  ) {
    errors.phoneNumber = t(PHONE_INVALID_MESSAGE)
  }

  return errors
}

function describeProfileError(error: unknown): {
  field?: ProfileField
  message: string
} {
  if (error instanceof ApiError) {
    if (error.hasCode('user.updateProfile.firstName')) {
      return { field: 'firstName', message: t('Введите имя.') }
    }

    if (error.hasCode('user.updateProfile.lastName')) {
      return { field: 'lastName', message: t('Введите фамилию.') }
    }

    if (error.hasCode('user.updateProfile.phoneNumber')) {
      return { field: 'phoneNumber', message: t(PHONE_INVALID_MESSAGE) }
    }
  }

  return { message: describeApiFailure(error, 'Не удалось сохранить профиль.') }
}

export function ProfileForm({ profile }: { profile: MyProfile }) {
  const { t } = useI18n()
  const { save } = useAccountProfile()
  const [baseline, setBaseline] = useState(() => toValues(profile))
  const [values, setValues] = useState(baseline)
  const [errors, setErrors] = useState<ProfileErrors>({})
  const [formError, setFormError] = useState<string | null>(null)
  const [announcement, setAnnouncement] = useState<string | null>(null)
  const [isPending, setIsPending] = useState(false)
  const phoneInput = useRef<HTMLInputElement>(null)
  const [caretRequest, setCaretRequest] = useState<{ position: number } | null>(
    null
  )

  const isDirty =
    values.firstName !== baseline.firstName ||
    values.lastName !== baseline.lastName ||
    comparablePhone(values.phoneNumber) !== comparablePhone(baseline.phoneNumber)

  /**
   * Курсор ставится после того, как React применил нормализованное значение. Без
   * этого он прыгал бы в начало строки: длина текста меняется при отбрасывании
   * разделителей и подстановке префикса.
   */
  useLayoutEffect(() => {
    const input = phoneInput.current

    if (caretRequest === null || input === null) {
      return
    }

    const position = Math.min(
      Math.max(caretRequest.position, PHONE_MOBILE_PREFIX_LENGTH),
      input.value.length
    )

    input.setSelectionRange(position, position)
  }, [caretRequest])

  function update(field: ProfileField, value: string) {
    setValues((current) => ({ ...current, [field]: value }))
    setErrors((current) => ({ ...current, [field]: undefined }))
    setFormError(null)
    setAnnouncement(null)
  }

  /**
   * Пустое поле в фокусе показывает начало `+79`: набранные цифры дописываются после
   * него, а стереть начало нельзя — нормализация возвращает его на каждом изменении.
   */
  function handlePhoneFocus() {
    if (values.phoneNumber !== '') {
      return
    }

    setValues((current) =>
      current.phoneNumber === ''
        ? { ...current, phoneNumber: PHONE_MOBILE_PREFIX }
        : current
    )
    setCaretRequest({ position: PHONE_MOBILE_PREFIX_LENGTH })
  }

  /**
   * Без единой цифры после `+79` номер не начат: поле снова пустое и показывает
   * подсказку с примером, как до появления начала.
   */
  function handlePhoneBlur() {
    if (hasNationalPhoneDigits(values.phoneNumber)) {
      return
    }

    setValues((current) =>
      current.phoneNumber === '' ? current : { ...current, phoneNumber: '' }
    )
  }

  function handlePhoneChange(event: ChangeEvent<HTMLInputElement>) {
    const input = event.currentTarget
    const edit = normalizePhoneInput(
      input.value,
      input.selectionStart ?? input.value.length
    )

    update('phoneNumber', edit.text)
    setCaretRequest({ position: edit.caret })
  }

  /** Позиции внутри `+79` запрещены: цифра иначе попала бы между «+» и «7». */
  function handlePhoneSelect(event: SyntheticEvent<HTMLInputElement>) {
    const input = event.currentTarget

    if (
      input.selectionStart !== null &&
      input.selectionStart === input.selectionEnd &&
      input.selectionStart < PHONE_MOBILE_PREFIX_LENGTH
    ) {
      input.setSelectionRange(
        PHONE_MOBILE_PREFIX_LENGTH,
        PHONE_MOBILE_PREFIX_LENGTH
      )
    }
  }

  function handleReset() {
    setValues(baseline)
    setErrors({})
    setFormError(null)
    setAnnouncement(null)
  }

  async function handleSubmit(event: FormEvent<HTMLFormElement>) {
    event.preventDefault()

    const trimmed: ProfileValues = {
      firstName: values.firstName.trim(),
      lastName: values.lastName.trim(),
      phoneNumber: values.phoneNumber.trim(),
    }
    const nextErrors = validate(trimmed)

    setErrors(nextErrors)
    setFormError(null)
    setAnnouncement(null)

    if (Object.keys(nextErrors).length > 0) {
      return
    }

    // Один префикс `+79` — это пустое поле, а не номер: телефон необязателен.
    const phoneNumber = hasNationalPhoneDigits(trimmed.phoneNumber)
      ? trimmed.phoneNumber
      : null

    setIsPending(true)

    try {
      const saved = await save({
        firstName: trimmed.firstName,
        lastName: trimmed.lastName,
        phoneNumber,
        avatarUrl: profile.avatarUrl,
      })
      const nextValues = toValues(saved)

      setValues(nextValues)
      setBaseline(nextValues)
      setAnnouncement(t('Изменения сохранены.'))
    } catch (error) {
      const described = describeProfileError(error)
      const field = described.field

      if (field) {
        setErrors((current) => ({ ...current, [field]: described.message }))
      } else {
        setFormError(described.message)
      }
    } finally {
      setIsPending(false)
    }
  }

  return (
    <Card>
      <CardHeader>
        <CardTitle>{t('Личные данные')}</CardTitle>
        <CardDescription>
          {t(
            'Имя и телефон видны вам и администратору. Барбер увидит имя в записи.'
          )}
        </CardDescription>
      </CardHeader>

      <CardContent>
        <form className="flex flex-col gap-5" onSubmit={handleSubmit} noValidate>
          <FieldGroup>
            <div className="grid gap-4 sm:grid-cols-2">
              <Field data-invalid={Boolean(errors.firstName)}>
                <FieldLabel htmlFor="profile-first-name">{t('Имя')}</FieldLabel>
                <Input
                  id="profile-first-name"
                  name="firstName"
                  autoComplete="given-name"
                  maxLength={100}
                  value={values.firstName}
                  disabled={isPending}
                  aria-invalid={Boolean(errors.firstName)}
                  aria-describedby={
                    errors.firstName ? 'profile-first-name-error' : undefined
                  }
                  onChange={(event) => update('firstName', event.target.value)}
                />
                <FieldError id="profile-first-name-error">
                  {errors.firstName}
                </FieldError>
              </Field>

              <Field data-invalid={Boolean(errors.lastName)}>
                <FieldLabel htmlFor="profile-last-name">
                  {t('Фамилия')}
                </FieldLabel>
                <Input
                  id="profile-last-name"
                  name="lastName"
                  autoComplete="family-name"
                  maxLength={100}
                  value={values.lastName}
                  disabled={isPending}
                  aria-invalid={Boolean(errors.lastName)}
                  aria-describedby={
                    errors.lastName ? 'profile-last-name-error' : undefined
                  }
                  onChange={(event) => update('lastName', event.target.value)}
                />
                <FieldError id="profile-last-name-error">
                  {errors.lastName}
                </FieldError>
              </Field>
            </div>

            <Field data-invalid={Boolean(errors.phoneNumber)}>
              <FieldLabel htmlFor="profile-phone">{t('Телефон')}</FieldLabel>
              <Input
                ref={phoneInput}
                id="profile-phone"
                name="phoneNumber"
                type="tel"
                autoComplete="tel"
                inputMode="tel"
                maxLength={40}
                placeholder="+7 900 000-00-00"
                value={values.phoneNumber}
                disabled={isPending}
                aria-invalid={Boolean(errors.phoneNumber)}
                aria-describedby={
                  errors.phoneNumber
                    ? 'profile-phone-error profile-phone-description'
                    : 'profile-phone-description'
                }
                onFocus={handlePhoneFocus}
                onBlur={handlePhoneBlur}
                onChange={handlePhoneChange}
                onSelect={handlePhoneSelect}
              />
              <FieldError id="profile-phone-error">
                {errors.phoneNumber}
              </FieldError>
              <FieldDescription id="profile-phone-description">
                {t(
                  'Необязательно. По этому номеру с вами может связаться салон.'
                )}
              </FieldDescription>
            </Field>
          </FieldGroup>

          {formError && (
            <p role="alert" className="text-sm text-destructive">
              {formError}
            </p>
          )}

          <div className="flex flex-wrap items-center gap-2">
            <Button
              type="submit"
              className="h-11 sm:h-8"
              disabled={!isDirty || isPending}
            >
              {isPending && (
                <Loader2
                  data-icon="inline-start"
                  aria-hidden
                  className="animate-spin"
                />
              )}
              {isPending ? t('Сохраняем…') : t('Сохранить')}
            </Button>
            <Button
              type="button"
              variant="outline"
              className="h-11 sm:h-8"
              disabled={!isDirty || isPending}
              onClick={handleReset}
            >
              {t('Отменить')}
            </Button>
          </div>

          {announcement && (
            <p
              role="status"
              className="flex items-center gap-1.5 text-sm text-success"
            >
              <CheckCircle2 className="size-4" aria-hidden />
              {announcement}
            </p>
          )}
        </form>
      </CardContent>
    </Card>
  )
}
