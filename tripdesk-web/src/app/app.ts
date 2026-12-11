import { Component, inject } from '@angular/core';
import { RouterLink, RouterLinkActive, RouterOutlet } from '@angular/router';
import { AuthService } from './core/auth';

@Component({
  selector: 'app-root',
  imports: [RouterOutlet, RouterLink, RouterLinkActive],
  template: `
    <header class="topbar">
      <a routerLink="/" class="brand">Trip<span>Desk</span></a>
      <nav>
        <a routerLink="/" routerLinkActive="active" [routerLinkActiveOptions]="{ exact: true }">Search</a>
        @if (auth.isLoggedIn()) { <a routerLink="/bookings" routerLinkActive="active">My bookings</a> }
        @if (auth.isStaff()) { <a routerLink="/crm" routerLinkActive="active">CRM</a> }
      </nav>
      <div class="spacer"></div>
      @if (auth.user(); as u) {
        <span class="who">{{ u.fullName }} <small>{{ u.role }}</small></span>
        <button class="link" (click)="auth.logout()">Log out</button>
      } @else {
        <a routerLink="/login">Log in</a>
        <a routerLink="/register" class="btn small">Sign up</a>
      }
    </header>
    <main class="container"><router-outlet /></main>
  `,
})
export class App {
  protected readonly auth = inject(AuthService);
}
