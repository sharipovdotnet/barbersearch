import { useEffect, useRef, useState } from 'react'
import { Inbox, Search, TriangleAlert, Users, X } from 'lucide-react'

import { AdminDetailDialog } from '@/components/admin/admin-detail-dialog'
import { AdminSignInGate } from '@/components/admin/admin-gate'
import { AdminPageHeader } from '@/components/admin/admin-page-header'
import { CreateUserDialog } from '@/components/admin/create-user-dialog'
import { UserDetail, UserDetailState } from '@/components/admin/user-detail'
import { UserList } from '@/components/admin/user-list'
import { Button } from '@/components/ui/button'
import { Input } from '@/components/ui/input'
import { Skeleton } from '@/components/ui/skeleton'
import { useAdminUser } from '@/hooks/use-admin-user'
import { useAdminUserList } from '@/hooks/use-admin-user-list'
import { useAutoRefresh } from '@/hooks/use-auto-refresh'
import { useSession } from '@/hooks/use-session'
import { t, useI18n } from '@/i18n'
import {
  ADMIN_USER_ROLE_FILTER_LABELS,
  ADMIN_USER_ROLE_LABELS,
  ADMIN_USER_SEARCH_MAX_LENGTH,
  ADMIN_USER_STATUS_LABELS,
  blockUser,
  blockUserAvatar,
  changeUserRole,
  describeAdminUserActionError,
  getUserDisplayName,
  isUserUnauthorized,
  unblockUser,
  unblockUserAvatar,
  verifyUserEmail,
  verifyUserPhone,
  type AdminUserAction,
  type AdminUserRole,
  type AdminUserRoleFilter,
  type AdminUserRow,
  type AdminUserStatusFilter,
} from '@/lib/admin-users'
import { usersPath } from '@/lib/admin-path'
import { notifyAdminQueuesChanged } from '@/lib/admin-queues'
import { navigate } from '@/lib/router'
import { cn } from '@/lib/utils'

const STATUS_FILTERS: readonly {
  value: AdminUserStatusFilter
  label: string
}[] = [
  { value: 'all', label: ADMIN_USER_STATUS_LABELS.all },
  { value: 'active', label: ADMIN_USER_STATUS_LABELS.active },
  { value: 'blocked', label: ADMIN_USER_STATUS_LABELS.blocked },
  { value: 'unverified', label: ADMIN_USER_STATUS_LABELS.unverified },
]

const ROLE_FILTERS: readonly {
  value: AdminUserRoleFilter
  label: string
}[] = [
  { value: 'all', label: ADMIN_USER_ROLE_FILTER_LABELS.all },
  { value: 'Customer', label: ADMIN_USER_ROLE_FILTER_LABELS.Customer },
  { value: 'Barber', label: ADMIN_USER_ROLE_FILTER_LABELS.Barber },
  { value: 'Admin', label: ADMIN_USER_ROLE_FILTER_LABELS.Admin },
]

type PendingAction = {
  kind: AdminUserAction
  userId: string
} | null

type Announcement = {
  text: string
  undo?: {
    label: string
    action: AdminUserAction
    userId: string
    userName: string
    role?: AdminUserRole
  }
}

/**
 * Экран «Пользователи»: роли, доступ и подтверждения.
 *
 * Список занимает всю ширину на любой ширине экрана, а карточка выбранного
 * аккаунта открывается поверх него модальным диалогом. Выбранный аккаунт живёт в
 * адресе, поэтому перезагрузка и прямая ссылка не теряют контекст. Поиск
 * отправляется с задержкой: запрос на каждую букву только грел бы лимит.
 * Счётчиков на фильтрах нет — API не отдаёт общее число.
 */
export function UsersScreen({ userId }: { userId: string | null }) {
  const { t } = useI18n()
  const [statusFilter, setStatusFilter] = useState<AdminUserStatusFilter>('all')
  const [roleFilter, setRoleFilter] = useState<AdminUserRoleFilter>('all')
  const [searchInput, setSearchInput] = useState('')
  const [search, setSearch] = useState('')

  // Задержка перед запросом: 300 мс хватает, чтобы не искать на каждую букву.
  useEffect(() => {
    const trimmed = searchInput.trim()

    if (trimmed === search) {
      return
    }

    const timer = window.setTimeout(() => setSearch(trimmed), 300)

    return () => window.clearTimeout(timer)
  }, [searchInput, search])

  const list = useAdminUserList({
    status: statusFilter,
    role: roleFilter,
    search,
  })
  const detail = useAdminUser(userId)
  const { user: sessionUser } = useSession()
  const headingRef = useRef<HTMLHeadingElement | null>(null)
  // Строка, открывшая диалог: на неё вернётся фокус после закрытия.
  const triggerRef = useRef<HTMLElement | null>(null)

  const [pendingAction, setPendingAction] = useState<PendingAction>(null)
  const [actionFailure, setActionFailure] = useState<{
    userId: string
    message: string
  } | null>(null)
  const [announcement, setAnnouncement] = useState<Announcement | null>(null)
  const [requiresSignIn, setRequiresSignIn] = useState(false)

  const user = detail.user
  const isSelf = user !== null && sessionUser?.id === user.id
  const actionError =
    user && actionFailure?.userId === user.id
      ? actionFailure.message
      : null
  const currentPendingAction =
    user && pendingAction?.userId === user.id ? pendingAction.kind : null

  // «Пользователи» — единственный раздел, который до сих пор не опрашивался сам:
  // новый аккаунт появлялся только после ручного «Обновить». Таймер молчит, пока
  // открыт диалог действия: ответ, пришедший посреди клика, сбросил бы выбор.
  useAutoRefresh({
    enabled:
      list.status === 'ready' &&
      !list.requiresSignIn &&
      !requiresSignIn &&
      pendingAction === null,
    onRefresh: list.refresh,
  })

  function resetSearch() {
    setSearchInput('')
    setSearch('')
  }

  function handleStatusFilterChange(next: AdminUserStatusFilter) {
    if (next === statusFilter) {
      return
    }

    setStatusFilter(next)
    // Поиск сбрасывается вместе с фильтром: иначе «Заблокированные» с прошлым
    // запросом выглядит как пустой список, хотя дело в поиске.
    resetSearch()
  }

  function handleRoleFilterChange(next: AdminUserRoleFilter) {
    if (next === roleFilter) {
      return
    }

    setRoleFilter(next)
    resetSearch()
  }

  function handleSelect(id: string) {
    setActionFailure(null)
    // Запоминаем строку-триггер до перехода: после закрытия диалога фокус
    // вернётся на неё, а при прямом заходе — на заголовок страницы.
    const active = document.activeElement
    triggerRef.current =
      active instanceof HTMLElement && active !== document.body ? active : null
    navigate(usersPath(id))
  }

  async function runAction(
    kind: AdminUserAction,
    // `userId` — владелец аватара; здесь он совпадает с `id`, но тип общий
    // с карточкой барбера, где аватар принадлежит владельцу профиля.
    target: { id: string; displayName: string; userId?: string },
    payload?: { role?: AdminUserRole }
  ) {
    if (pendingAction) {
      return
    }

    if (kind === 'role' && !payload?.role) {
      return
    }

    // Прежняя роль нужна для отмены: карточка после ответа уже покажет новую.
    const previousRole = user?.id === target.id ? user.role : undefined
    const nextRole = payload?.role

    setPendingAction({ kind, userId: target.id })
    setActionFailure(null)

    try {
      switch (kind) {
        case 'role':
          if (nextRole) {
            await changeUserRole(target.id, nextRole)
          }
          break
        case 'block':
          await blockUser(target.id)
          break
        case 'unblock':
          await unblockUser(target.id)
          break
        case 'verifyEmail':
          await verifyUserEmail(target.id)
          break
        case 'verifyPhone':
          await verifyUserPhone(target.id)
          break
        case 'blockAvatar':
          await blockUserAvatar(target.userId ?? target.id)
          break
        case 'unblockAvatar':
          await unblockUserAvatar(target.userId ?? target.id)
          break
      }

      setAnnouncement(
        announcementFor(kind, target, previousRole, nextRole)
      )

      // Подтверждение email уменьшает очередь «без подтверждения»; роль, блокировка
      // и аватар это число не меняют, поэтому сигнал только у этого действия.
      if (kind === 'verifyEmail') {
        notifyAdminQueuesChanged()
      }

      // Сервер — источник правды для карточки. Строку списка правим локально
      // сразу, поэтому результат действия виден, даже если тихое обновление
      // списка не дойдёт.
      detail.reload()

      const row = list.items.find((item) => item.id === target.id)

      if (row) {
        const next = updatedUserRow(row, kind, nextRole)

        if (matchesUserFilters(next, statusFilter, roleFilter)) {
          list.replaceItem(next.id, next)
        } else {
          list.removeItem(next.id)
        }
      }

      // Прежнее тихое обновление списка сохранено: «Обновлено в HH:MM» и
      // остальные строки остаются серверной правдой, а карточка не сбрасывается.
      list.refresh()
    } catch (cause) {
      if (isUserUnauthorized(cause)) {
        setRequiresSignIn(true)
        return
      }

      setActionFailure({
        userId: target.id,
        message: describeAdminUserActionError(cause, kind),
      })
    } finally {
      setPendingAction(null)
    }
  }

  async function handleUndo(entry: Announcement) {
    if (!entry.undo || pendingAction) {
      return
    }

    setAnnouncement(null)

    await runAction(
      entry.undo.action,
      {
        id: entry.undo.userId,
        displayName: entry.undo.userName,
      },
      entry.undo.role ? { role: entry.undo.role } : undefined
    )
  }

  function handleClose() {
    navigate(usersPath())
  }

  const trimmedSearch = searchInput.trim()
  const isEmpty =
    list.status === 'ready' && list.items.length === 0 && userId === null
  // Ошибка тихого обновления списка видна и с открытой карточкой: фон под
  // модалкой инертен, поэтому тот же alert рендерится внутри диалога.
  const refreshAlert =
    list.refreshError === null ? null : (
      <p role="alert" className="text-sm text-destructive">
        {list.refreshError}
      </p>
    )

  if (list.requiresSignIn || requiresSignIn) {
    return (
      <div className="mx-auto w-full max-w-md py-6">
        <AdminSignInGate
          returnTo={usersPath(userId)}
          onSignedIn={() => {
            setRequiresSignIn(false)
            list.reload()
            detail.reload()
          }}
        />
      </div>
    )
  }

  return (
    <div className="space-y-5">
      <AdminPageHeader
        title={t('Пользователи')}
        description={t(
          'Роли, доступ и подтверждения. Смена роли и блокировка завершают все сессии пользователя, записи и отзывы при этом сохраняются.'
        )}
        headingRef={headingRef}
        updatedAt={list.updatedAt}
        isRefreshing={list.isRefreshing}
        refreshDisabled={list.status === 'loading'}
        onRefresh={list.refresh}
        actions={
          <CreateUserDialog
            onCreated={() => {
              // Новый аккаунт почти всегда без подтверждения email — очередь
              // рейла меняется сразу, не дожидаясь тика сводки.
              notifyAdminQueuesChanged()
              list.refresh()
            }}
          />
        }
      />

      {userId === null && refreshAlert}

      {/* Успех прошлого действия живёт в списке, пока карточка закрыта, и внутри
          диалога, пока она открыта: фон под модалкой инертен, и отмена там была
          бы недоступна. Ровно один live-region в дереве в каждый момент. */}
      {announcement && userId === null && (
        <AnnouncementBanner
          announcement={announcement}
          pendingAction={pendingAction}
          onUndo={() => {
            void handleUndo(announcement)
          }}
          onDismiss={() => setAnnouncement(null)}
        />
      )}

      <div className="flex flex-wrap items-center gap-2">
        <SegmentedFilter
          label={t('Статус пользователей')}
          value={statusFilter}
          options={STATUS_FILTERS}
          onChange={handleStatusFilterChange}
        />
        <SegmentedFilter
          label={t('Роль пользователей')}
          value={roleFilter}
          options={ROLE_FILTERS}
          onChange={handleRoleFilterChange}
        />

        <div className="relative w-full sm:ml-auto sm:w-64">
          <label htmlFor="users-search" className="sr-only">
            {t('Поиск по имени или email')}
          </label>
          <Search
            className="pointer-events-none absolute top-1/2 left-2.5 size-4 -translate-y-1/2 text-muted-foreground"
            aria-hidden
          />
          <Input
            id="users-search"
            type="search"
            value={searchInput}
            maxLength={ADMIN_USER_SEARCH_MAX_LENGTH}
            placeholder={t('Имя или email')}
            className="h-11 pr-11 pl-8 sm:h-8 sm:pr-9"
            onChange={(event) => setSearchInput(event.target.value)}
          />
          {searchInput !== '' && (
            <button
              type="button"
              aria-label={t('Очистить поиск')}
              className="absolute top-1/2 right-1 inline-flex size-11 -translate-y-1/2 items-center justify-center rounded-md text-muted-foreground transition-colors hover:text-foreground focus-visible:ring-3 focus-visible:ring-ring/50 focus-visible:outline-none sm:right-1.5 sm:size-auto sm:p-1"
              onClick={resetSearch}
            >
              <X className="size-3.5" aria-hidden />
            </button>
          )}
        </div>
      </div>

      <p role="status" className="sr-only">
        {list.status === 'ready'
          ? t('Показано {count}', { count: list.items.length })
          : ''}
      </p>

      {list.status === 'loading' && <UsersSkeleton />}

      {list.status === 'error' && (
        <UsersError
          message={list.error ?? t('Не удалось загрузить пользователей.')}
          onRetry={list.reload}
        />
      )}

      {isEmpty && (
        <UsersEmpty
          status={statusFilter}
          role={roleFilter}
          search={trimmedSearch}
          onRefresh={list.refresh}
        />
      )}

      {list.status === 'ready' && list.items.length > 0 && (
        <UserList
          items={list.items}
          selectedId={userId}
          offset={list.offset}
          pageIndex={list.pageIndex}
          hasPrev={list.hasPrev}
          hasNext={list.hasNext}
          isLoadingPage={list.isLoadingPage}
          pageError={list.pageError}
          focusTargetRef={headingRef}
          onSelect={handleSelect}
          onPrev={list.goPrev}
          onNext={list.goNext}
        />
      )}

      {list.status === 'ready' &&
        list.items.length === 0 &&
        userId !== null && (
          <p className="text-sm text-muted-foreground">
            {t('В загруженной странице нет пользователей.')}
          </p>
        )}

      {userId !== null && (
        <AdminDetailDialog
          title={t('Пользователь')}
          onClose={handleClose}
          finalFocus={() => {
            const trigger = triggerRef.current

            return trigger !== null && trigger.isConnected
              ? trigger
              : headingRef.current
          }}
        >
          {(refreshAlert !== null || announcement !== null) && (
            // Справа место под крестик диалога: он лежит поверх содержимого.
            <div className="space-y-3 pt-4 pr-12 pl-4 sm:pl-5">
              {refreshAlert}
              {announcement && (
                <AnnouncementBanner
                  announcement={announcement}
                  pendingAction={pendingAction}
                  onUndo={() => {
                    void handleUndo(announcement)
                  }}
                  onDismiss={() => setAnnouncement(null)}
                />
              )}
            </div>
          )}

          {user ? (
            <UserDetail
              user={user}
              isSelf={isSelf}
              pendingAction={currentPendingAction}
              actionError={actionError}
              onChangeRole={(role) => {
                void runAction(
                  'role',
                  { id: user.id, displayName: getUserDisplayName(user) },
                  { role }
                )
              }}
              onBlock={() => {
                void runAction('block', {
                  id: user.id,
                  displayName: getUserDisplayName(user),
                })
              }}
              onUnblock={() => {
                void runAction('unblock', {
                  id: user.id,
                  displayName: getUserDisplayName(user),
                })
              }}
              onVerifyEmail={() => {
                void runAction('verifyEmail', {
                  id: user.id,
                  displayName: getUserDisplayName(user),
                })
              }}
              onVerifyPhone={() => {
                void runAction('verifyPhone', {
                  id: user.id,
                  displayName: getUserDisplayName(user),
                })
              }}
              onBlockAvatar={() => {
                void runAction('blockAvatar', {
                  id: user.id,
                  displayName: getUserDisplayName(user),
                })
              }}
              onUnblockAvatar={() => {
                void runAction('unblockAvatar', {
                  id: user.id,
                  displayName: getUserDisplayName(user),
                })
              }}
            />
          ) : (
            <div className="p-4 sm:p-5">
              <UserDetailState
                status={detail.status}
                error={detail.error}
                onRetry={detail.reload}
                onClose={handleClose}
              />
            </div>
          )}
        </AdminDetailDialog>
      )}
    </div>
  )
}

/**
 * Успех действия и отмена. Один и тот же блок рисуется в списке и в диалоге:
 * пока открыт диалог, фон инертен и кнопка отмены в нём недоступна.
 */
function AnnouncementBanner({
  announcement,
  pendingAction,
  onUndo,
  onDismiss,
}: {
  announcement: Announcement
  pendingAction: PendingAction
  onUndo: () => void
  onDismiss: () => void
}) {
  const { t } = useI18n()

  return (
    <div
      role="status"
      className="flex flex-wrap items-start justify-between gap-2 rounded-lg border bg-muted/50 px-3 py-2 text-sm"
    >
      <p className="min-w-0 flex-1">{announcement.text}</p>
      <div className="flex items-center gap-1">
        {announcement.undo && (
          <Button
            variant="outline"
            size="sm"
            className="h-11 sm:h-7"
            disabled={pendingAction !== null}
            onClick={onUndo}
          >
            {announcement.undo.label}
          </Button>
        )}
        <button
          type="button"
          aria-label={t('Скрыть сообщение')}
          className="inline-flex size-11 shrink-0 items-center justify-center rounded-md text-muted-foreground transition-colors hover:text-foreground focus-visible:ring-3 focus-visible:ring-ring/50 focus-visible:outline-none sm:size-auto sm:p-1"
          onClick={onDismiss}
        >
          <X className="size-3.5" aria-hidden />
        </button>
      </div>
    </div>
  )
}

/**
 * Объявление после действия. Роль и блокировка обратимы, поэтому у них есть
 * подсказка, как вернуть прежнее состояние. У подтверждений отмены нет —
 * обратного эндпоинта в контракте не существует.
 */
function announcementFor(
  kind: AdminUserAction,
  target: { id: string; displayName: string },
  previousRole: AdminUserRole | undefined,
  role: AdminUserRole | undefined
): Announcement {
  const name = target.displayName

  switch (kind) {
    case 'role': {
      const label = role ? t(ADMIN_USER_ROLE_LABELS[role]) : ''
      const undoRole =
        previousRole && previousRole !== role ? previousRole : null

      return {
        text: role
          ? t('Роль изменена: «{role}». Все сессии пользователя завершены.', {
              role: label,
            })
          : t('Роль изменена.'),
        undo: undoRole
          ? {
              label: t('Вернуть роль «{role}»', {
                role: t(ADMIN_USER_ROLE_LABELS[undoRole]),
              }),
              action: 'role',
              userId: target.id,
              userName: name,
              role: undoRole,
            }
          : undefined,
      }
    }
    case 'block':
      return {
        text: t('Доступ заблокирован: «{name}». Все сессии завершены.', {
          name,
        }),
        undo: {
          label: t('Разблокировать'),
          action: 'unblock',
          userId: target.id,
          userName: name,
        },
      }
    case 'unblock':
      return {
        text: t('Доступ восстановлен: «{name}».', { name }),
        undo: {
          label: t('Заблокировать'),
          action: 'block',
          userId: target.id,
          userName: name,
        },
      }
    case 'verifyEmail':
      return { text: t('Email подтверждён: «{name}».', { name }) }
    case 'verifyPhone':
      return { text: t('Телефон подтверждён: «{name}».', { name }) }
    case 'blockAvatar':
      return {
        text: t('Фото скрыто: его больше нет в публичных местах.'),
        undo: {
          label: t('Вернуть фото'),
          action: 'unblockAvatar',
          userId: target.id,
          userName: name,
        },
      }
    case 'unblockAvatar':
      return {
        text: t('Фото снова видно всем.'),
        undo: {
          label: t('Скрыть фото'),
          action: 'blockAvatar',
          userId: target.id,
          userName: name,
        },
      }
  }
}

/**
 * Строка после действия: команда меняет только своё поле, остальное берётся
 * из уже загруженной страницы. Локальная правка видна сразу, не дожидаясь
 * тихого обновления списка.
 */
function updatedUserRow(
  user: AdminUserRow,
  kind: AdminUserAction,
  role?: AdminUserRole
): AdminUserRow {
  switch (kind) {
    case 'role':
      return role ? { ...user, role } : user
    case 'block':
      return { ...user, isActive: false }
    case 'unblock':
      return { ...user, isActive: true }
    case 'verifyEmail':
      return { ...user, isEmailVerified: true }
    case 'verifyPhone':
      return { ...user, isPhoneVerified: true }
    case 'blockAvatar':
      return { ...user, isAvatarBlocked: true }
    case 'unblockAvatar':
      return { ...user, isAvatarBlocked: false }
  }
}

/**
 * Подходит ли строка под фильтры статуса и роли — по тем же правилам, что
 * в запросе сервера (`BuildAdminUsersQuery`): «Активные» — `isActive`,
 * «Заблокированные» — `!isActive`, «Без подтверждения email» — `!isEmailVerified`.
 */
function matchesUserFilters(
  user: AdminUserRow,
  status: AdminUserStatusFilter,
  role: AdminUserRoleFilter
): boolean {
  if (role !== 'all' && user.role !== role) {
    return false
  }

  switch (status) {
    case 'active':
      return user.isActive
    case 'blocked':
      return !user.isActive
    case 'unverified':
      return !user.isEmailVerified
    case 'all':
      return true
  }
}

/** Сегментированный фильтр: одна группа кнопок с `aria-pressed`. */
function SegmentedFilter<T extends string>({
  label,
  value,
  options,
  onChange,
}: {
  label: string
  value: T
  options: readonly { value: T; label: string }[]
  onChange: (value: T) => void
}) {
  const { t } = useI18n()

  return (
    <div
      role="group"
      aria-label={label}
      className="flex max-w-full flex-wrap items-center gap-0.5 rounded-lg bg-muted p-0.5"
    >
      {options.map((item) => {
        const isSelected = item.value === value

        return (
          <button
            key={item.value}
            type="button"
            aria-pressed={isSelected}
            onClick={() => onChange(item.value)}
            className={cn(
              'inline-flex h-11 items-center rounded-md px-3 text-sm whitespace-nowrap transition-colors outline-none focus-visible:ring-3 focus-visible:ring-ring/50 sm:h-7',
              isSelected
                ? 'bg-background font-medium text-foreground shadow-sm ring-1 ring-foreground/10'
                : 'text-muted-foreground hover:text-foreground'
            )}
          >
            {t(item.label)}
          </button>
        )
      })}
    </div>
  )
}

function UsersSkeleton() {
  const { t } = useI18n()

  return (
    <div className="space-y-3" aria-busy="true">
      <p role="status" className="sr-only">
        {t('Загружаем пользователей…')}
      </p>
      <Skeleton className="h-4 w-32" aria-hidden />
      <Skeleton className="h-96 rounded-xl" aria-hidden />
    </div>
  )
}

function UsersError({
  message,
  onRetry,
}: {
  message: string
  onRetry: () => void
}) {
  const { t } = useI18n()

  return (
    <div className="flex flex-col items-center gap-3 rounded-xl border border-dashed px-6 py-10 text-center">
      <div className="flex size-10 items-center justify-center rounded-full bg-destructive/10">
        <TriangleAlert className="size-4 text-destructive" aria-hidden />
      </div>
      <div className="space-y-1">
        <p className="font-medium">
          {t('Не удалось загрузить пользователей')}
        </p>
        <p role="alert" className="mx-auto max-w-sm text-sm text-muted-foreground">
          {message}
        </p>
      </div>
      <Button
        size="sm"
        variant="outline"
        className="h-11 sm:h-7"
        onClick={onRetry}
      >
        {t('Повторить')}
      </Button>
    </div>
  )
}

function UsersEmpty({
  status,
  role,
  search,
  onRefresh,
}: {
  status: AdminUserStatusFilter
  role: AdminUserRoleFilter
  search: string
  onRefresh: () => void
}) {
  const { t } = useI18n()

  if (search !== '') {
    return (
      <div className="flex flex-col items-center gap-3 rounded-xl border border-dashed px-6 py-10 text-center">
        <div className="flex size-10 items-center justify-center rounded-full bg-muted">
          <Search className="size-4 text-muted-foreground" aria-hidden />
        </div>
        <div className="space-y-1">
          <p className="font-medium">{t('Ничего не найдено')}</p>
          <p className="mx-auto max-w-sm text-sm text-muted-foreground">
            {t(
              'По запросу «{search}» нет ни имени, ни email. Попробуйте другую строку.',
              { search }
            )}
          </p>
        </div>
      </div>
    )
  }

  if (role !== 'all') {
    return (
      <div className="flex flex-col items-center gap-3 rounded-xl border border-dashed px-6 py-10 text-center">
        <div className="flex size-10 items-center justify-center rounded-full bg-muted">
          <Inbox className="size-4 text-muted-foreground" aria-hidden />
        </div>
        <div className="space-y-1">
          <p className="font-medium">{t('С этой ролью пусто')}</p>
          <p className="mx-auto max-w-sm text-sm text-muted-foreground">
            {t(
              'Пользователей с ролью «{role}» по текущему статусу нет. Смените фильтр или обновите список.',
              { role: t(ADMIN_USER_ROLE_LABELS[role]) }
            )}
          </p>
        </div>
      </div>
    )
  }

  if (status === 'blocked') {
    return (
      <div className="flex flex-col items-center gap-3 rounded-xl border border-dashed px-6 py-10 text-center">
        <div className="flex size-10 items-center justify-center rounded-full bg-muted">
          <Users className="size-4 text-success" aria-hidden />
        </div>
        <div className="space-y-1">
          <p className="font-medium">{t('Заблокированных нет')}</p>
          <p className="mx-auto max-w-sm text-sm text-muted-foreground">
            {t(
              'Доступ никому не закрыт: все пользователи могут войти в сервис.'
            )}
          </p>
        </div>
        <Button
          size="sm"
          variant="outline"
          className="h-11 sm:h-7"
          onClick={onRefresh}
        >
          {t('Обновить')}
        </Button>
      </div>
    )
  }

  if (status === 'unverified') {
    return (
      <div className="flex flex-col items-center gap-3 rounded-xl border border-dashed px-6 py-10 text-center">
        <div className="flex size-10 items-center justify-center rounded-full bg-muted">
          <Users className="size-4 text-success" aria-hidden />
        </div>
        <div className="space-y-1">
          <p className="font-medium">{t('Все email подтверждены')}</p>
          <p className="mx-auto max-w-sm text-sm text-muted-foreground">
            {t(
              'Неподтверждённых адресов нет. Новые появятся здесь после регистрации.'
            )}
          </p>
        </div>
      </div>
    )
  }

  if (status === 'active') {
    return (
      <div className="flex flex-col items-center gap-3 rounded-xl border border-dashed px-6 py-10 text-center">
        <div className="flex size-10 items-center justify-center rounded-full bg-muted">
          <Inbox className="size-4 text-muted-foreground" aria-hidden />
        </div>
        <div className="space-y-1">
          <p className="font-medium">{t('Активных пользователей нет')}</p>
          <p className="mx-auto max-w-sm text-sm text-muted-foreground">
            {t(
              'Похоже, все аккаунты заблокированы. Проверьте фильтр «Заблокированные».'
            )}
          </p>
        </div>
      </div>
    )
  }

  return (
    <div className="flex flex-col items-center gap-3 rounded-xl border border-dashed px-6 py-10 text-center">
      <div className="flex size-10 items-center justify-center rounded-full bg-muted">
        <Users className="size-4 text-muted-foreground" aria-hidden />
      </div>
      <div className="space-y-1">
        <p className="font-medium">{t('Пользователей пока нет')}</p>
        <p className="mx-auto max-w-sm text-sm text-muted-foreground">
          {t(
            'Здесь появятся все зарегистрированные аккаунты. Создать первого можно кнопкой «Создать пользователя».'
          )}
        </p>
      </div>
    </div>
  )
}
