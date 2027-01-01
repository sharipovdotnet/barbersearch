import { useState, type FormEvent } from 'react'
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
import { PhoneInput } from '@/components/phone-input'
import { useAccountProfile } from '@/components/account/account-profile-context'
import { t, useI18n } from '@/i18n'
import { ApiError } from '@/lib/api'
import { describeApiFailure } from '@/lib/errors'
import { FIELD_LIMITS } from '@/lib/field-limits'
import {
  MAX_USERNAME_HINT,
  MAX_USERNAME_INVALID_MESSAGE,
  maxUsernameError,
  maxUsernameUpdateValue,
} from '@/lib/max-username'
import {
  MESSENGER_USERNAMES_REQUIRED_MESSAGE,
  messengerUsernamesError,
} from '@/lib/messenger-usernames'
import type { MyProfile } from '@/lib/my-profile'
import {
  hasNationalPhoneDigits,
  isValidRussianMobilePhone,
  PHONE_MOBILE_PREFIX,
} from '@/lib/phone'
import {
  TELEGRAM_USERNAME_HINT,
  TELEGRAM_USERNAME_INVALID_MESSAGE,
  telegramUsernameError,
  telegramUsernameUpdateValue,
} from '@/lib/telegram-username'

/**
 * Личные данные профиля.
 *
 * Редактируются имя, фамилия, телефон и имена Telegram и Max: ровно одно из двух
 * имён мессенджеров обязательно, оба пустых или оба заполненных — ошибка. Уже
 * сохранённое и нетронутое имя считается заполненным.
 * email — это логин, и он меняется в отдельной карточке «Email» с подтверждением
 * по ссылке. Кнопка сохранения включается только при изменении, чтобы
 * «Сохранить» не выглядело обязательным.
 */

type ProfileField =
  | 'firstName'
  | 'lastName'
  | 'phoneNumber'
  | 'telegramUsername'
  | 'maxUsername'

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
    telegramUsername: profile.telegramUsername ?? '',
    maxUsername: profile.maxUsername ?? '',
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

  const telegramError = telegramUsernameError(values.telegramUsername)

  if (telegramError) {
    errors.telegramUsername = telegramError
  }

  const maxError = maxUsernameError(values.maxUsername)

  if (maxError) {
    errors.maxUsername = maxError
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

    if (error.hasCode('user.updateProfile.telegramUsername')) {
      return {
        field: 'telegramUsername',
        message: t(TELEGRAM_USERNAME_INVALID_MESSAGE),
      }
    }

    if (error.hasCode('user.updateProfile.maxUsername')) {
      return {
        field: 'maxUsername',
        message: t(MAX_USERNAME_INVALID_MESSAGE),
      }
    }

    if (error.hasCode('user.updateProfile.usernameRequired')) {
      return { message: t(MESSENGER_USERNAMES_REQUIRED_MESSAGE) }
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

  const isDirty =
    values.firstName !== baseline.firstName ||
    values.lastName !== baseline.lastName ||
    comparablePhone(values.phoneNumber) !==
      comparablePhone(baseline.phoneNumber) ||
    values.telegramUsername !== baseline.telegramUsername ||
    values.maxUsername !== baseline.maxUsername

  function update(field: ProfileField, value: string) {
    setValues((current) => ({ ...current, [field]: value }))
    setErrors((current) => ({ ...current, [field]: undefined }))
    setFormError(null)
    setAnnouncement(null)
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
      telegramUsername: values.telegramUsername.trim(),
      maxUsername: values.maxUsername.trim(),
    }
    const nextErrors = validate(trimmed)
    const usernameError = messengerUsernamesError(
      trimmed.telegramUsername,
      trimmed.maxUsername
    )

    setErrors(nextErrors)
    setFormError(usernameError)
    setAnnouncement(null)

    if (Object.keys(nextErrors).length > 0 || usernameError) {
      return
    }

    // Один префикс `+7` — это пустое поле, а не номер: телефон необязателен.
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
        telegramUsername: telegramUsernameUpdateValue(
          trimmed.telegramUsername,
          baseline.telegramUsername
        ),
        maxUsername: maxUsernameUpdateValue(
          trimmed.maxUsername,
          baseline.maxUsername
        ),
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
            'Имя и телефон видны вам и администратору. Мастер увидит имя в записи.'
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
                  maxLength={FIELD_LIMITS.userFirstName}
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
                  maxLength={FIELD_LIMITS.userLastName}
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
              <PhoneInput
                id="profile-phone"
                name="phoneNumber"
                maxLength={FIELD_LIMITS.userPhone}
                value={values.phoneNumber}
                disabled={isPending}
                aria-invalid={Boolean(errors.phoneNumber)}
                aria-describedby={
                  errors.phoneNumber
                    ? 'profile-phone-error profile-phone-description'
                    : 'profile-phone-description'
                }
                onValueChange={(value) => update('phoneNumber', value)}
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

            <Field data-invalid={Boolean(errors.telegramUsername)}>
              <FieldLabel htmlFor="profile-telegram-username">
                {t('Telegram')}
              </FieldLabel>
              <Input
                id="profile-telegram-username"
                name="telegramUsername"
                type="text"
                autoComplete="off"
                spellCheck={false}
                placeholder={t('@username')}
                value={values.telegramUsername}
                disabled={isPending}
                aria-invalid={Boolean(errors.telegramUsername)}
                aria-describedby={
                  errors.telegramUsername
                    ? 'profile-telegram-username-hint profile-telegram-username-error'
                    : 'profile-telegram-username-hint'
                }
                onChange={(event) =>
                  update('telegramUsername', event.target.value)
                }
              />
              <FieldDescription id="profile-telegram-username-hint">
                {t(TELEGRAM_USERNAME_HINT)}
              </FieldDescription>
              <FieldError id="profile-telegram-username-error">
                {errors.telegramUsername}
              </FieldError>
            </Field>

            <Field data-invalid={Boolean(errors.maxUsername)}>
              <FieldLabel htmlFor="profile-max-username">
                {t('Max')}
              </FieldLabel>
              <Input
                id="profile-max-username"
                name="maxUsername"
                type="text"
                autoComplete="off"
                spellCheck={false}
                placeholder={t('@username')}
                value={values.maxUsername}
                disabled={isPending}
                aria-invalid={Boolean(errors.maxUsername)}
                aria-describedby={
                  errors.maxUsername
                    ? 'profile-max-username-hint profile-max-username-error'
                    : 'profile-max-username-hint'
                }
                onChange={(event) => update('maxUsername', event.target.value)}
              />
              <FieldDescription id="profile-max-username-hint">
                {t(MAX_USERNAME_HINT)}
              </FieldDescription>
              <FieldError id="profile-max-username-error">
                {errors.maxUsername}
              </FieldError>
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
