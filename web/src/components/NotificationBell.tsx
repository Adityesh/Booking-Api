import { useEffect, useRef, useState } from 'react'
import { useQuery, useQueryClient } from '@tanstack/react-query'
import { BellIcon } from 'lucide-react'
import { Link } from 'react-router'
import {
  notificationTypeLabels,
  useMarkAllNotificationsRead,
  useMarkNotificationRead,
  type NotificationItem,
} from '@/api/notifications'
import {
  allBookingsKey,
  myNotificationsQuery,
  notificationsKey,
  unreadNotificationCountQuery,
  waitlistKey,
} from '@/api/queries'
import { Button } from '@/components/ui/button'
import {
  DropdownMenu,
  DropdownMenuContent,
  DropdownMenuItem,
  DropdownMenuLabel,
  DropdownMenuSeparator,
  DropdownMenuTrigger,
} from '@/components/ui/dropdown-menu'
import { formatDateTime } from '@/lib/datetime'
import { cn } from '@/lib/utils'

// How many of the newest notifications the dropdown shows; the rest are on /notifications.
const RECENT = 8

function formatUnreadCount(count: number): string {
  return count > 99 ? '99+' : String(count)
}

export function NotificationBell() {
  const [open, setOpen] = useState(false)
  const { data: unread } = useQuery(unreadNotificationCountQuery())
  const count = unread?.count ?? 0
  // Only fetched while the menu is open: the unread count is enough to draw the badge.
  const recent = useQuery({ ...myNotificationsQuery({ Page: 1, PageSize: RECENT }), enabled: open })
  const markRead = useMarkNotificationRead()
  const markAll = useMarkAllNotificationsRead()
  useRefreshOnNewNotification(unread?.count)

  const label = count > 0 ? `Notifications, ${count} unread` : 'Notifications'

  return (
    <DropdownMenu open={open} onOpenChange={setOpen}>
      <DropdownMenuTrigger asChild>
        <Button variant="ghost" size="icon-sm" aria-label={label} className="relative">
          <BellIcon />
          {count > 0 && (
            // The number is in aria-label already; screen readers skip the visual badge.
            <span
              aria-hidden
              className="bg-destructive absolute -top-1 -right-1 flex h-4 min-w-4 items-center justify-center rounded-full px-1 text-[10px] leading-none font-semibold text-white tabular-nums"
            >
              {formatUnreadCount(count)}
            </span>
          )}
        </Button>
      </DropdownMenuTrigger>
      <DropdownMenuContent align="end" className="w-80">
        <div className="flex items-center justify-between gap-2">
          <DropdownMenuLabel>Notifications</DropdownMenuLabel>
          <Button
            variant="link"
            size="xs"
            disabled={count === 0 || markAll.isPending}
            onClick={() => markAll.mutate()}
          >
            Mark all as read
          </Button>
        </div>
        <DropdownMenuSeparator />
        {recent.isPending && <p className="text-muted-foreground px-2 py-3 text-sm">Loading…</p>}
        {recent.error && (
          <p role="alert" className="text-destructive px-2 py-3 text-sm">
            {recent.error.message}
          </p>
        )}
        {recent.data?.data.length === 0 && (
          <p className="text-muted-foreground px-2 py-3 text-sm">You have no notifications yet.</p>
        )}
        {recent.data?.data.map((notification) => (
          <NotificationMenuItem
            key={notification.id}
            notification={notification}
            onRead={() => markRead.mutate(notification.id)}
          />
        ))}
        <DropdownMenuSeparator />
        <DropdownMenuItem asChild>
          <Link to="/notifications" className="justify-center">
            View all notifications
          </Link>
        </DropdownMenuItem>
      </DropdownMenuContent>
    </DropdownMenu>
  )
}

function NotificationMenuItem({ notification, onRead }: { notification: NotificationItem; onRead: () => void }) {
  const isUnread = notification.readAt === null
  return (
    <DropdownMenuItem
      // Selecting an item closes a Radix menu by default; keep it open so the user sees it turn read and can go on.
      onSelect={(event) => {
        event.preventDefault()
        if (isUnread) onRead()
      }}
      aria-label={`${isUnread ? 'Unread: ' : ''}${notification.message}`}
      className="items-start gap-2 py-2"
    >
      <span
        aria-hidden
        className={cn('mt-1.5 size-2 shrink-0 rounded-full', isUnread ? 'bg-primary' : 'bg-transparent')}
      />
      <span className="min-w-0 space-y-0.5">
        <span className={cn('block text-xs', isUnread ? 'font-semibold' : 'text-muted-foreground')}>
          {notificationTypeLabels[notification.type]}
        </span>
        <span className={cn('block text-sm whitespace-normal', !isUnread && 'text-muted-foreground')}>
          {notification.message}
        </span>
        <span className="text-muted-foreground block text-xs">{formatDateTime(notification.createdAt)}</span>
      </span>
    </DropdownMenuItem>
  )
}

// A notification means the worker reacted to a change in the user's data: a promotion created a booking, an admin
// cancelled one, a waitlist entry expired. NotificationListener refetches on a push; this covers a notification that
// only polling found (connection down, push lost). When the count goes UP, refetch what those events touch, so an open
// "My bookings" page doesn't keep showing the old state. Not on the first load (nothing is stale yet), and not when it
// goes down (that is the user reading, which changes nothing else). `undefined` = not loaded yet, so the first real
// count is a baseline, never an increase from 0.
function useRefreshOnNewNotification(count: number | undefined) {
  const queryClient = useQueryClient()
  const previous = useRef<number | null>(null)

  useEffect(() => {
    if (count === undefined) return
    if (previous.current !== null && count > previous.current) {
      void queryClient.invalidateQueries({ queryKey: [...notificationsKey, 'list'] })
      void queryClient.invalidateQueries({ queryKey: allBookingsKey })
      void queryClient.invalidateQueries({ queryKey: waitlistKey })
    }
    previous.current = count
  }, [count, queryClient])
}
