import { Check } from 'lucide-react'
import { useId } from 'react'

import { useI18n } from '@/i18n'
import type { BarberSlot, BarberSlots } from '@/lib/barber-slots'
import { formatTime } from '@/lib/format'
import { cn } from '@/lib/utils'

/**
 * Время слота: начало отдельным `<time>`, с выбранной услугой — ещё и конец.
 *
 * Конец берётся из `endAt`, а не из `startAt + durationMinutes`: в день перевода
 * часов сервер считает `endAt` по своим правилам, и прибавление длительности на
 * клиенте разошлось бы с бронью. Тире — часть текста подписи, а не `aria-hidden`:
 * доступное имя радиокнопки должно читаться как «10:45–11:30», а не «10:45».
 */
function SlotTime({
  slot,
  timeZoneId,
  showEnd,
  endClassName,
}: {
  slot: BarberSlot
  timeZoneId: string
  showEnd: boolean
  endClassName: string
}) {
  return (
    <>
      <time dateTime={slot.startAt}>
        {formatTime(slot.startAt, timeZoneId)}
      </time>
      {showEnd && (
        <span className={cn('tabular-nums', endClassName)}>
          –<time dateTime={slot.endAt}>
            {formatTime(slot.endAt, timeZoneId)}
          </time>
        </span>
      )}
    </>
  )
}

/**
 * Свободное время: чипы без выбора либо нативные радиокнопки.
 *
 * Компонент общий для публичной карточки, формы «Записать клиента» и диалога
 * переноса. Пока услуга не выбрана, слоты только показывают время; с выбранной
 * услугой каждый слот — радиокнопка, и снимок ответа `/slots` остаётся неизменным
 * до отправки. Интервал визита показывается только при выбранной услуге: без неё
 * сервер строит сетку по дефолтным 30 минутам, и `10:00–10:30` было бы враньём.
 * `name` разводит группы, если на странице когда-нибудь окажутся две формы.
 */
export function BarberSlotOptions({
  slots,
  selectable,
  selectedStartAt,
  onSelect,
  name = 'barber-slot',
  legend,
}: {
  slots: BarberSlots
  selectable: boolean
  selectedStartAt: string | null
  onSelect: (slot: BarberSlot) => void
  name?: string
  /** Готовая подпись группы; диалог переноса передаёт «Новое время». */
  legend?: string
}) {
  const { t } = useI18n()
  const groupId = useId().replace(/:/g, '')
  const legendText = legend ?? t('Время приёма')
  const showEnd = slots.barberServiceId !== null

  if (!slots.isWorkingDay) {
    return (
      <p className="text-sm text-muted-foreground">
        {t('В этот день барбер не работает.')}
      </p>
    )
  }

  if (slots.slots.length === 0) {
    return (
      <p className="text-sm text-muted-foreground">
        {t('Свободного времени на этот день нет.')}
      </p>
    )
  }

  if (!selectable) {
    return (
      <ul className="flex flex-wrap gap-2">
        {slots.slots.map((slot) => (
          <li key={slot.startAt}>
            <span className="inline-flex h-9 items-center rounded-lg bg-muted px-3 text-sm whitespace-nowrap text-foreground tabular-nums">
              <SlotTime
                slot={slot}
                timeZoneId={slots.timeZoneId}
                showEnd={showEnd}
                endClassName="text-muted-foreground"
              />
            </span>
          </li>
        ))}
      </ul>
    )
  }

  return (
    <fieldset>
      <legend className="sr-only">{legendText}</legend>
      <div className="flex flex-wrap gap-2">
        {slots.slots.map((slot, index) => {
          const inputId = `${groupId}-slot-${index}`
          const isSelected = selectedStartAt === slot.startAt

          return (
            <div key={slot.startAt} className="relative">
              <input
                id={inputId}
                type="radio"
                name={name}
                value={slot.startAt}
                checked={isSelected}
                className="peer sr-only"
                onChange={() => onSelect(slot)}
              />
              <label
                htmlFor={inputId}
                className="inline-flex h-11 cursor-pointer items-center rounded-lg border border-transparent bg-muted px-3 text-sm whitespace-nowrap text-foreground tabular-nums transition-colors select-none hover:bg-muted/70 peer-checked:border-primary peer-checked:bg-primary peer-checked:font-medium peer-checked:text-primary-foreground peer-checked:hover:bg-primary peer-focus-visible:ring-3 peer-focus-visible:ring-ring/50 sm:h-9"
              >
                <SlotTime
                  slot={slot}
                  timeZoneId={slots.timeZoneId}
                  showEnd={showEnd}
                  endClassName={
                    isSelected
                      ? 'text-primary-foreground/80'
                      : 'text-muted-foreground'
                  }
                />
                {isSelected && (
                  <Check className="ml-1.5 size-3.5" aria-hidden />
                )}
              </label>
            </div>
          )
        })}
      </div>
    </fieldset>
  )
}
