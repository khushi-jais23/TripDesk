import { Routes } from '@angular/router';
import { adminGuard, authGuard, staffGuard } from './core/auth';

export const routes: Routes = [
  { path: '', title: 'Search flights · TripDesk', loadComponent: () => import('./pages/search.page').then(m => m.SearchPage) },
  { path: 'login', title: 'Log in · TripDesk', loadComponent: () => import('./pages/auth.pages').then(m => m.LoginPage) },
  { path: 'register', title: 'Sign up · TripDesk', loadComponent: () => import('./pages/auth.pages').then(m => m.RegisterPage) },
  { path: 'book', title: 'Passenger details · TripDesk', canActivate: [authGuard], loadComponent: () => import('./pages/book.page').then(m => m.BookPage) },
  { path: 'bookings', title: 'My bookings · TripDesk', canActivate: [authGuard], loadComponent: () => import('./pages/bookings.pages').then(m => m.MyBookingsPage) },
  { path: 'bookings/:id', title: 'Booking · TripDesk', canActivate: [authGuard], loadComponent: () => import('./pages/bookings.pages').then(m => m.BookingDetailPage) },
  {
    path: 'crm',
    canActivate: [authGuard, staffGuard],
    loadComponent: () => import('./pages/crm.pages').then(m => m.CrmShell),
    children: [
      { path: '', title: 'CRM · TripDesk', loadComponent: () => import('./pages/crm.pages').then(m => m.CrmDashboardPage) },
      { path: 'bookings', title: 'Bookings · CRM', loadComponent: () => import('./pages/crm.pages').then(m => m.CrmBookingsPage) },
      { path: 'bookings/:id', title: 'Booking · CRM', loadComponent: () => import('./pages/crm.pages').then(m => m.CrmBookingDetailPage) },
      { path: 'customers', title: 'Customers · CRM', loadComponent: () => import('./pages/crm.pages').then(m => m.CrmCustomersPage) },
      { path: 'users', title: 'Users · CRM', canActivate: [adminGuard], loadComponent: () => import('./pages/crm.pages').then(m => m.CrmUsersPage) },
    ],
  },
  { path: '**', redirectTo: '' },
];
