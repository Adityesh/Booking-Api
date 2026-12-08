import { keepPreviousData, useQuery } from '@tanstack/react-query'
import { Link, useSearchParams } from 'react-router'
import {
  notificationTypeLabels,
  useMarkAllNotificationsRead,
  useMarkNotificationRead,
  type NotificationItem,
} from '@/api/notifications'
import { myNotificationsQuery, unreadNotificationCountQuery } from '@/api/queries'
import { ErrorAlert } from '@/components/ErrorAlert'
import { Pagination } from '@/components/Pagination'
import { Button } from '@/components/ui/button'
import { formatDateTime } from '@/lib/datetime'
import { readPaging, writePaging, type Paging } from '@/lib/paging'
import { cn } from '@/lib/utils'

// State lives in the URL (?unread=1&page=2), like My bookings, so back/refresh keep the view.
type NotificationFilters = Paging & { unreadOnly: boolean }

function readFilters(params: URLSearchParams): NotificationFilters {
  return { unreadOnly: params.get('unread') === '1', ...readPaging(params) }
}

function writeFilters(filters: NotificationFilters): URLSearchParams {
  const params = new URLSearchParams()
  if (filters.unreadOnly) params.set('unread', '1')
  return writePaging(params, filters)
}

export function NotificationsPage() {
  const [searchParams, setSearchParams] = useSearchParams()
  const filters = readFilters(searchParams)
  const link = (next: Partial<NotificationFilters>) => writeFilters({ ...filters, ...next }).toString()

  const { data, error, isPending, isPlaceholderData } = useQuery({
    ...myNotificationsQuery({ UnreadOnly: filters.unreadOnly, Page: filters.page, PageSize: filters.pageSize }),
    placeholderData: keepPreviousData,
  })
  const { data: unread } = useQuery(unreadNotificationCountQuery())
  const markAll = useMarkAllNotificationsRead()

  return (
    <section className="space-y-6">
      <div className="flex flex-wrap items-end justify-between gap-4">
        <div className="space-y-1">
          <h1 className="font-heading text-2xl font-semibold">Notifications</h1>
          <p className="text-muted-foreground">
            Changes to your bookings and waitlist requests that you didn't make yourself.
          </p>
        </div>
        <Button
          variant="outline"
          size="sm"
          disabled={!unread?.count || markAll.isPending}
          onClick={() => markAll.mutate()}
        >
          Mark all as read
        </Button>
      </div>

      <nav aria-label="Filter" className="bg-muted inline-flex rounded-lg p-1">
        {[false, true].map((unreadOnly) => {
          const active = filters.unreadOnly === unreadOnly
          return (
            <Button key={String(unreadOnly)} asChild size="sm" variant={active ? 'outline' : 'ghost'}>
              <Link
                to={{ search: link({ unreadOnly, page: 1 }) }}
                aria-current={active ? 'page' : undefined}
                className={active ? 'bg-background' : 'text-muted-foreground'}
              >
                {unreadOnly ? 'Unread' : 'All'}
              </Link>
            </Button>
          )
        })}
      </nav>

      {isPending && <p className="text-muted-foreground">Loading…</p>}
      {error && <ErrorAlert>{error.message}</ErrorAlert>}
      {data?.count === 0 && (
        <p className="text-muted-foreground">
          {filters.unreadOnly ? "You're all caught up." : 'You have no notifications yet.'}
        </p>
      )}
      {data && data.count > 0 && data.data.length === 0 && (
        // A hand-edited ?page=9, or the last page emptied by "mark all as read" under the Unread filter.
        <p className="text-muted-foreground">
          Nothing on this page.{' '}
          <Link to={{ search: link({ page: 1 }) }} className="underline underline-offset-4">
            Go to the first page
          </Link>
        </p>
      )}
      {data && data.data.length > 0 && (
        <div>
          <ul className={cn('divide-y rounded-lg border', isPlaceholderData && 'opacity-60')}>
            {data.data.map((notification) => (
              <NotificationRow key={notification.id} notification={notification} />
            ))}
          </ul>
          <Pagination
            page={filters.page}
            pageSize={filters.pageSize}
            count={data.count}
            shown={data.data.length}
            busy={isPlaceholderData}
            onPage={(page) => setSearchParams(link({ page }))}
            onPageSize={(pageSize) => setSearchParams(link({ pageSize, page: 1 }))}
          />
        </div>
      )}
    </section>
  )
}

function NotificationRow({ notification }: { notification: NotificationItem }) {
  const markRead = useMarkNotificationRead()
  const isUnread = notification.readAt === null

  return (
    <li className="flex flex-wrap items-start gap-x-4 gap-y-2 px-4 py-3">
      <span
        aria-hidden
        className={cn('mt-2 size-2 shrink-0 rounded-full', isUnread ? 'bg-primary' : 'bg-transparent')}
      />
      <div className="min-w-0 flex-1 space-y-1">
        <p className={cn('text-sm', isUnread ? 'font-semibold' : 'text-muted-foreground')}>
          {notificationTypeLabels[notification.type]}
          {isUnread && <span className="sr-only"> (unread)</span>}
        </p>
        <p className={cn(!isUnread && 'text-muted-foreground')}>{notification.message}</p>
        <p className="text-muted-foreground text-xs">
          {formatDateTime(notification.createdAt)}
          {notification.readAt && ` · read ${formatDateTime(notification.readAt)}`}
        </p>
      </div>
      {isUnread && (
        <Button variant="ghost" size="sm" disabled={markRead.isPending} onClick={() => markRead.mutate(notification.id)}>
          Mark as read
        </Button>
      )}
    </li>
  )
}
