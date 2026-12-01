import { Routes } from '@angular/router';
import { permittedGuard, signedInGuard } from './core/sign-in.interceptor';

export const routes: Routes = [
  {
    path: '',
    canActivate: [signedInGuard],
    loadComponent: () => import('./features/events/events-list.component').then(m => m.EventsListComponent)
  },
  {
    path: 'events/:id',
    canActivate: [signedInGuard],
    loadComponent: () => import('./features/event-detail/event-detail.component').then(m => m.EventDetailComponent)
  },
  {
    path: 'events/:id/subscribers',
    canActivate: [signedInGuard],
    loadComponent: () => import('./features/subscribers/subscribers.component').then(m => m.SubscribersComponent)
  },
  // Local mode's sign-in form, and a Local user's own password.
  {
    path: 'login',
    loadComponent: () => import('./features/account/login.component').then(m => m.LoginComponent)
  },
  {
    path: 'password',
    canActivate: [signedInGuard],
    loadComponent: () => import('./features/account/password.component').then(m => m.PasswordComponent)
  },
  {
    path: 'users',
    canActivate: [signedInGuard, permittedGuard('ManageUsers')],
    loadComponent: () => import('./features/users/users.component').then(m => m.UsersComponent)
  },
  { path: '**', redirectTo: '' }
];
