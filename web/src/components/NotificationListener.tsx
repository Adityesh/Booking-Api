import { useQueryClient } from '@tanstack/react-query'
import { useEffect } from 'react'
import { connectNotificationHub } from '@/api/notificationHub'
import { allBookingsKey, notificationsKey, waitlistKey } from '@/api/queries'
import { useAuth } from '@/auth/authContext'

// Keeps the SignalR connection open while someone is signed in, and refetches what a notification can change. Renders
// nothing. Invalidating only refetches queries that are on screen; the others are marked stale for their next visit.
export function NotificationListener() {
  const queryClient = useQueryClient()
  // The username, not the user object: every token refresh creates a new object, and that must not reconnect.
  const username = useAuth().user?.username

  useEffect(() => {
    if (!username) return
    return connectNotificationHub(() => {
      void queryClient.invalidateQueries({ queryKey: notificationsKey })
      void queryClient.invalidateQueries({ queryKey: allBookingsKey })
      void queryClient.invalidateQueries({ queryKey: waitlistKey })
    })
  }, [username, queryClient])

  return null
}
