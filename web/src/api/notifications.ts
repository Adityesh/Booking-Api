import { useMutation, useQueryClient } from '@tanstack/react-query'
import { toast } from 'sonner'
import { client } from './client'
import { notificationsKey } from './queries'
import type { components } from './schema'

export type NotificationItem = components['schemas']['NotificationResponseDto']
export type NotificationType = components['schemas']['NotificationType']

// Short headings for the list; the full sentence is `message`, rendered by the worker when the event arrived.
export const notificationTypeLabels: Record<NotificationType, string> = {
  BookingCancelledByAdmin: 'Booking cancelled',
  WaitlistEntryExpired: 'Waitlist expired',
  WaitlistEntryPromoted: 'Booked from waitlist',
}

// Both mutations change the count AND every list (bell dropdown, page, unread filter), so they invalidate the whole
// ['notifications'] prefix. Both endpoints are idempotent (204 for an already-read row), so a double click is harmless.
export function useMarkNotificationRead() {
  const queryClient = useQueryClient()
  return useMutation({
    mutationFn: (id: number) => client.POST('/api/Notification/{id}/read', { params: { path: { id } } }),
    // 404: not ours or gone. The refetch below drops it from the list.
    onError: (error) => toast.error(error.message),
    onSettled: () => queryClient.invalidateQueries({ queryKey: notificationsKey }),
  })
}

export function useMarkAllNotificationsRead() {
  const queryClient = useQueryClient()
  return useMutation({
    mutationFn: () => client.POST('/api/Notification/read-all'),
    onError: (error) => toast.error(error.message),
    onSettled: () => queryClient.invalidateQueries({ queryKey: notificationsKey }),
  })
}
