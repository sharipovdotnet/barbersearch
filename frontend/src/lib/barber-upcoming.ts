import type { BarberBooking } from '@/lib/barber-bookings'
import {
  MIN_VISIBLE_GAP_MINUTES,
  compareBookings,
  findBookingGaps,
  type BookingGap,
  type DayGap,
} from '@/lib/barber-day'
import type { BarberSchedule } from '@/lib/barber-schedule'
import {
  effectiveWorkingBlocks,
  subtractInterval,
  type MsInterval,
  type ScheduleDateRange,
  type UtcInterval,
} from '@/lib/barber-upcoming-hours'
import { salonDateFromInstant } from '@/lib/salon-time'

/**
 * Группировка «Ближайших» по календарным дням салона.
 *
 * День считается в поясе салона (`salon.timeZoneId`), а не браузера: барбер может
 * открыть кабинет из другого пояса, а запись всё равно относится к дню салона.
 * Порядок переданных строк сохраняется: новая группа начинается там, где меняется
 * день или пояс салона. Кабинет передаёт строки уже в защищённом порядке.
 */

export type UpcomingDayGroup = {
  /**
   * Ключ группы: пояс и дата — один день в разных поясах не склеивается.
   * Повторная группа того же дня после другого пояса получает суффикс `#N`,
   * чтобы ключ оставался уникальным для React.
   */
  key: string
  /** Календарная дата `YYYY-MM-DD` в поясе салона. */
  date: string
  /** Пояс салона, в котором посчитан день. */
  timeZoneId: string
  /** Записи дня в переданном порядке. */
  items: BarberBooking[]
}

/** Окно «Ближайших»: между соседними записями текущей страницы. */
export type UpcomingGap = BookingGap & {
  /** Календарная дата следующей записи в поясе её салона. */
  date: string
}

/** Куда рисуется окно относительно записи-якоря. */
export type UpcomingWindowPlacement = 'before' | 'after'

/**
 * Окно «Ближайших» с якорем: перед записью или после неё.
 *
 * `bookingId` — запись, в группе которой рисуется окно; `before` ставится перед
 * строкой, `after` — после неё. Дата и салон берутся у этой же записи.
 */
export type UpcomingWindow = DayGap & {
  /** id записи-якоря. */
  bookingId: string
  /** Сторона записи-якоря. */
  placement: UpcomingWindowPlacement
  /** Календарная дата записи-якоря в поясе её салона. */
  date: string
}

export type FindUpcomingWindowsOptions = {
  /** Расписание барбера; без него остаются только окна между записями. */
  schedule?: BarberSchedule | null
  /** Диапазон дат, за который загружены исключения расписания. */
  scheduleRange?: ScheduleDateRange | null
  /**
   * Номер страницы: у первой строки на странице после первой не показываем
   * ведущее окно — записи предыдущей страницы могли занять это время.
   */
  pageIndex?: number
  /**
   * Есть ли следующая страница: после последней строки окна не угадываются.
   * В дневной ленте это флаг `upcoming`: продолжение списка скрывает хвост после
   * последней видимой записи.
   */
  hasNext?: boolean
  /**
   * Есть ли предыдущая страница «Истории»: более ранние строки того же дня могли
   * остаться на следующей странице `past`, поэтому в дневной ленте ведущее окно
   * первой загруженной строки не угадывается. «Ближайшие» опцию не используют:
   * там ведущее окно закрывает `pageIndex`.
   */
  hasPrevious?: boolean
  /**
   * Дневная лента: якорями окон могут быть только эти записи, остальные лишь
   * занимают время. Прошедшие окна (конец не позже `now`) скрыты так же, как в
   * «Ближайших». Хвост один — после глобально последней видимой записи, из него
   * вырезаны все остальные записи дня, включая скрытые терминальные. Без опции —
   * поведение «Ближайших».
   */
  dayAnchorIds?: ReadonlySet<string>
}

/**
 * Защитный порядок строк: по началу, затем по `id`.
 *
 * Сервер уже сортирует список, но локально перенесённая или изменённая строка не
 * должна оставаться на старом месте — от порядка зависят и группы, и окна.
 */
export function sortUpcomingBookings(
  bookings: readonly BarberBooking[]
): BarberBooking[] {
  return bookings.toSorted(compareBookings)
}

/**
 * Свободные окна «Ближайших» по текущей странице.
 *
 * Считаются глобально по всем строкам страницы в абсолютном времени: соседние
 * записи из разных салонов тоже образуют окно. Привязка — к следующей записи
 * (`nextId`), поэтому окно рисуется в её группе. Окно не пересекает календарный
 * день салона следующей записи, не показывается после её конца и до первой строки
 * страницы; окна между страницами не угадываются.
 */
export function findUpcomingGaps(
  bookings: readonly BarberBooking[],
  now: number
): UpcomingGap[] {
  const byId = new Map(bookings.map((booking) => [booking.id, booking]))
  const gaps: UpcomingGap[] = []

  for (const gap of findBookingGaps(bookings)) {
    const next = byId.get(gap.nextId)

    if (next === undefined) {
      continue
    }

    const timeZoneId = next.salon.timeZoneId
    const date = salonDayKey(next.startAt, timeZoneId)

    if (
      salonDayKey(gap.startAt, timeZoneId) !== date ||
      salonDayKey(gap.endAt, timeZoneId) !== date
    ) {
      continue
    }

    if (Date.parse(gap.endAt) <= now) {
      continue
    }

    gaps.push({ ...gap, date })
  }

  return gaps
}

/**
 * Окна «Ближайших» с учётом расписания: перед каждой записью и после последней
 * записи локального дня салона.
 *
 * Внутри дня салона блоки барбера берутся из эффективного расписания: часы салона,
 * исключения на дату и отпуска. Свободное время до записи — это пересечение
 * рабочих блоков с промежутком от конца самой поздней предыдущей записи до начала
 * текущей. Поэтому пересекающиеся записи не дают ложного окна, а отпуск может
 * разбить одно окно на несколько. Окно после последней записи дня — остаток
 * рабочих блоков после её конца; если дальше на странице есть другая запись,
 * закрывающая рабочий день, или следующая страница не загружена, хвост не
 * показывается.
 *
 * Если расписание для записи не разрешилось (ещё грузится, ошибка, салон не
 * сопоставлен, дата вне диапазона), для неё остаётся прежнее окно между соседними
 * записями. Так экран не теряет текущую функцию и не показывает одновременно два
 * окна для одной и той же пары.
 */
export function findUpcomingWindows(
  bookings: readonly BarberBooking[],
  now: number,
  options: FindUpcomingWindowsOptions = {}
): UpcomingWindow[] {
  const ordered = sortUpcomingBookings(bookings)

  if (ordered.length === 0) {
    return []
  }

  const schedule = options.schedule ?? null
  const scheduleRange = options.scheduleRange ?? null
  const pageIndex = options.pageIndex ?? 0
  const hasNext = options.hasNext ?? false
  const hasPrevious = options.hasPrevious ?? false
  const dayAnchorIds = options.dayAnchorIds ?? null
  const legacyByNextId = new Map(
    findUpcomingGaps(ordered, now).map((gap) => [gap.nextId, gap])
  )

  const blocksCache = new Map<string, UtcInterval[] | null>()
  const blocksFor = (
    booking: BarberBooking,
    date: string
  ): UtcInterval[] | null => {
    const key = [
      booking.salon.timeZoneId,
      booking.salon.name,
      booking.salon.city,
      date,
    ].join('\u0000')
    const cached = blocksCache.get(key)

    if (cached !== undefined) {
      return cached
    }

    const blocks = effectiveWorkingBlocks(
      schedule,
      booking.salon,
      date,
      scheduleRange
    )

    blocksCache.set(key, blocks)
    return blocks
  }

  const entries = ordered.map((booking, index) => {
    const start = Date.parse(booking.startAt)
    const end = Date.parse(booking.endAt)
    const timeZoneId = booking.salon.timeZoneId
    const date = salonDayKey(booking.startAt, timeZoneId)

    return {
      booking,
      index,
      start,
      end,
      timeZoneId,
      date,
      blocks: blocksFor(booking, date),
    }
  })

  const windows: UpcomingWindow[] = []

  for (const entry of entries) {
    const { booking, index, start, date, blocks } = entry

    if (dayAnchorIds !== null && !dayAnchorIds.has(booking.id)) {
      continue
    }

    if (blocks === null) {
      const legacy = legacyByNextId.get(booking.id)

      if (legacy !== undefined) {
        windows.push({
          startAt: legacy.startAt,
          endAt: legacy.endAt,
          minutes: legacy.minutes,
          bookingId: booking.id,
          placement: 'before',
          date: legacy.date,
        })
      }

      continue
    }

    // Первая строка страницы: начало дня уже могло быть занято записями
    // предыдущей страницы, поэтому ведущее окно не угадываем. В «Ближайших» это
    // `pageIndex`, в дневной ленте — `past.hasNext`: более ранние строки того же
    // дня могли остаться на следующей странице «Истории».
    if (
      index === 0
      && (pageIndex > 0 || (dayAnchorIds !== null && hasPrevious))
    ) {
      continue
    }

    if (!Number.isFinite(start) || blocks.length === 0) {
      continue
    }

    // Самая поздняя по концу предыдущая запись, а не только соседняя строка:
    // вложенные и пересекающиеся записи не должны открывать ложное окно.
    let busyUntil: number | null = null

    for (const other of entries) {
      if (other.start < start && Number.isFinite(other.end)) {
        busyUntil =
          busyUntil === null ? other.end : Math.max(busyUntil, other.end)
      }
    }

    const lowerBound = busyUntil ?? -Infinity

    for (const block of blocks) {
      const blockStart = Date.parse(block.startAt)
      const blockEnd = Date.parse(block.endAt)

      if (!Number.isFinite(blockStart) || !Number.isFinite(blockEnd)) {
        continue
      }

      const windowStart = Math.max(blockStart, lowerBound)
      const windowEnd = Math.min(blockEnd, start)

      // Окно, которое уже закончилось, не показываем ни в «Ближайших», ни в
      // дневной ленте.
      if (windowEnd <= windowStart || windowEnd <= now) {
        continue
      }

      const minutes = Math.round((windowEnd - windowStart) / 60_000)

      if (minutes < MIN_VISIBLE_GAP_MINUTES) {
        continue
      }

      windows.push({
        startAt: new Date(windowStart).toISOString(),
        endAt: new Date(windowEnd).toISOString(),
        minutes,
        bookingId: booking.id,
        placement: 'before',
        date,
      })
    }
  }

  const afterCandidates = (entry: (typeof entries)[number]): MsInterval[] => {
    const rawAfter: MsInterval[] = []

    if (entry.blocks === null) {
      return rawAfter
    }

    for (const block of entry.blocks) {
      const blockStart = Date.parse(block.startAt)
      const blockEnd = Date.parse(block.endAt)

      if (!Number.isFinite(blockStart) || !Number.isFinite(blockEnd)) {
        continue
      }

      const windowStart = Math.max(blockStart, entry.end)

      if (blockEnd > windowStart) {
        rawAfter.push({ start: windowStart, end: blockEnd })
      }
    }

    return rawAfter
  }

  const pushAfter = (
    entry: (typeof entries)[number],
    candidates: readonly MsInterval[]
  ) => {
    for (const candidate of candidates) {
      if (candidate.end <= now) {
        continue
      }

      const minutes = Math.round((candidate.end - candidate.start) / 60_000)

      if (minutes < MIN_VISIBLE_GAP_MINUTES) {
        continue
      }

      windows.push({
        startAt: new Date(candidate.start).toISOString(),
        endAt: new Date(candidate.end).toISOString(),
        minutes,
        bookingId: entry.booking.id,
        placement: 'after',
        date: entry.date,
      })
    }
  }

  if (dayAnchorIds !== null) {
    // Дневная лента: хвост один. Якорь — глобально последняя видимая запись
    // (строки уже отсортированы), а все остальные записи дня, включая скрытые
    // терминальные, вырезают из него занятое время. Поэтому хвост не может
    // оказаться раньше чужого окна или пересечься с ним.
    const last = entries.findLast((entry) => dayAnchorIds.has(entry.booking.id))

    if (
      last !== undefined
      && !hasNext
      && last.blocks !== null
      && last.blocks.length > 0
      && Number.isFinite(last.end)
    ) {
      let candidates = afterCandidates(last)

      for (const other of entries) {
        if (other.index === last.index) {
          continue
        }

        if (!Number.isFinite(other.start) || !Number.isFinite(other.end)) {
          continue
        }

        candidates = subtractInterval(candidates, {
          start: other.start,
          end: other.end,
        })

        if (candidates.length === 0) {
          break
        }
      }

      pushAfter(last, candidates)
    }
  } else {
    // Хвост «Ближайших» считаем по всем группам одного пояса и даты: день может
    // повториться после группы другого пояса. Якорь — последняя загруженная
    // запись этого дня.
    const entriesByDay = new Map<string, typeof entries>()

    for (const entry of entries) {
      const key = `${entry.timeZoneId}\u0000${entry.date}`
      const dayEntries = entriesByDay.get(key)

      if (dayEntries === undefined) {
        entriesByDay.set(key, [entry])
      } else {
        dayEntries.push(entry)
      }
    }

    for (const dayEntries of entriesByDay.values()) {
      const last = dayEntries[dayEntries.length - 1]

      if (
        last === undefined
        || last.blocks === null
        || last.blocks.length === 0
        || !Number.isFinite(last.end)
      ) {
        continue
      }

      const blockEnds = last.blocks
        .map((block) => Date.parse(block.endAt))
        .filter((value) => Number.isFinite(value))
      const lastBlockEnd = Math.max(...blockEnds)

      if (blockEnds.length === 0 || !Number.isFinite(lastBlockEnd)) {
        continue
      }

      const rawAfter = afterCandidates(last)

      if (rawAfter.length === 0) {
        continue
      }

      // Последняя загруженная запись страницы: следующая страница может содержать
      // ещё визиты этого дня, поэтому хвост не показываем.
      if (hasNext && last.index === entries.length - 1) {
        continue
      }

      let suppressed = false

      for (const other of entries) {
        if (other.index === last.index) {
          continue
        }

        if (Number.isFinite(other.start)) {
          // Более поздняя загруженная запись до конца рабочего дня: она уже получит
          // окно перед собой, поэтому второй хвост того же дня был бы дублем.
          if (
            other.index > last.index
            && other.start < lastBlockEnd
          ) {
            suppressed = true
            break
          }

          if (Number.isFinite(other.end)) {
            const overlaps = rawAfter.some(
              (candidate) =>
                other.start < candidate.end && other.end > candidate.start
            )

            if (overlaps) {
              suppressed = true
              break
            }
          }
        }
      }

      if (suppressed) {
        continue
      }

      pushAfter(last, rawAfter)
    }
  }

  return windows.toSorted((left, right) => {
    const byStart = Date.parse(left.startAt) - Date.parse(right.startAt)

    if (byStart !== 0) {
      return byStart
    }

    const byEnd = Date.parse(left.endAt) - Date.parse(right.endAt)

    if (byEnd !== 0) {
      return byEnd
    }

    if (left.bookingId !== right.bookingId) {
      return left.bookingId < right.bookingId ? -1 : 1
    }

    if (left.placement === right.placement) {
      return 0
    }

    return left.placement < right.placement ? -1 : 1
  })
}

/**
 * Окна дневной ленты «Сегодня»: якоря — видимые строки дня, занятое время —
 * весь день, включая скрытые терминальные записи.
 *
 * Это тот же расчёт расписания, что у «Ближайших» (`findUpcomingWindows`), включая
 * правило прошедших окон: окно с концом не позже `now` скрыто. Хвост один — после
 * глобально последней видимой записи, из него вырезаны все остальные записи дня.
 * `hasNext`/`hasPrevious` — флаги контроллеров `upcoming`/`past`: продолжение
 * `upcoming` скрывает хвост, продолжение `past` — ведущее окно первой загруженной
 * строки.
 */
export function findDayWindows(
  bookings: readonly BarberBooking[],
  visibleIds: ReadonlySet<string>,
  now: number,
  options: Omit<FindUpcomingWindowsOptions, 'dayAnchorIds'> = {}
): UpcomingWindow[] {
  return findUpcomingWindows(bookings, now, {
    ...options,
    dayAnchorIds: visibleIds,
  })
}

/**
 * Окна, разложенные по записям-якорям: `before` рисуется перед строкой,
 * `after` — после неё.
 */
export type UpcomingWindowPlacements = {
  before: Map<string, UpcomingWindow[]>
  after: Map<string, UpcomingWindow[]>
}

/**
 * Раскладывает окна по записям-якорям: что рисовать до строки, что после неё.
 *
 * Общий шаг рендера «Ближайших» и дневной ленты: порядок и якорь задаёт
 * `findUpcomingWindows` / `findDayWindows`.
 */
export function placeUpcomingWindows(
  windows: readonly UpcomingWindow[]
): UpcomingWindowPlacements {
  const before = new Map<string, UpcomingWindow[]>()
  const after = new Map<string, UpcomingWindow[]>()

  for (const window of windows) {
    const target = window.placement === 'before' ? before : after
    const anchored = target.get(window.bookingId)

    if (anchored === undefined) {
      target.set(window.bookingId, [window])
    } else {
      anchored.push(window)
    }
  }

  return { before, after }
}

/**
 * Календарный день момента в поясе салона.
 *
 * `salonDateFromInstant` уже считает `YYYY-MM-DD` через `Intl` с `timeZone`, а для
 * неизвестного пояса не роняет экран. Обёртка оставляет группировке один словарь
 * дат — тот же, что у импорта и слотов.
 */
export function salonDayKey(iso: string, timeZoneId: string): string {
  return salonDateFromInstant(iso, timeZoneId)
}

/**
 * Длительность визита в минутах.
 *
 * `formatDuration` ждёт положительное число; кривые даты дают `0`, и время в
 * строке просто не показывается.
 */
export function bookingDurationMinutes(booking: BarberBooking): number {
  const minutes = Math.round(
    (Date.parse(booking.endAt) - Date.parse(booking.startAt)) / 60_000
  )

  return Number.isFinite(minutes) && minutes > 0 ? minutes : 0
}

/**
 * Раскладывает записи по дням, не меняя порядок строк.
 *
 * Группы идут в порядке первого появления дня во входном списке. Если один и тот же
 * день встретился повторно после другого пояса, он станет отдельной группой: строки
 * остаются ровно в переданном порядке, а не переставляются ради склейки заголовков.
 */
export function groupUpcomingByDay(
  bookings: readonly BarberBooking[]
): UpcomingDayGroup[] {
  const groups: UpcomingDayGroup[] = []
  const occurrences = new Map<string, number>()
  let current: UpcomingDayGroup | null = null

  for (const booking of bookings) {
    const timeZoneId = booking.salon.timeZoneId
    const date = salonDayKey(booking.startAt, timeZoneId)
    const base = `${timeZoneId}|${date}`

    if (
      current === null ||
      current.timeZoneId !== timeZoneId ||
      current.date !== date
    ) {
      const occurrence = occurrences.get(base) ?? 0

      occurrences.set(base, occurrence + 1)
      current = {
        key: occurrence === 0 ? base : `${base}#${occurrence}`,
        date,
        timeZoneId,
        items: [],
      }
      groups.push(current)
    }

    current.items.push(booking)
  }

  return groups
}
