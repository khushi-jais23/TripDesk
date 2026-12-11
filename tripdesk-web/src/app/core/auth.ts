import { HttpClient, HttpErrorResponse, HttpInterceptorFn } from '@angular/common/http';
import { Injectable, computed, inject, signal } from '@angular/core';
import { CanActivateFn, Router } from '@angular/router';
import { catchError, tap, throwError } from 'rxjs';
import { AuthResponse } from './models';

const STORAGE_KEY = 'tripdesk.auth';

@Injectable({ providedIn: 'root' })
export class AuthService {
  private readonly http = inject(HttpClient);
  private readonly router = inject(Router);
  private readonly state = signal<AuthResponse | null>(this.load());

  readonly user = computed(() => this.state()?.user ?? null);
  readonly token = computed(() => this.state()?.token ?? null);
  readonly isLoggedIn = computed(() => this.state() !== null);
  readonly isStaff = computed(() => ['Agent', 'Admin'].includes(this.user()?.role ?? ''));
  readonly isAdmin = computed(() => this.user()?.role === 'Admin');

  login(email: string, password: string) {
    return this.http.post<AuthResponse>('/api/auth/login', { email, password }).pipe(tap(r => this.save(r)));
  }

  register(body: { email: string; password: string; fullName: string; phone?: string }) {
    return this.http.post<AuthResponse>('/api/auth/register', body).pipe(tap(r => this.save(r)));
  }

  logout(redirect = true) {
    this.save(null);
    if (redirect) this.router.navigate(['/login']);
  }

  private save(r: AuthResponse | null) {
    this.state.set(r);
    if (r) localStorage.setItem(STORAGE_KEY, JSON.stringify(r));
    else localStorage.removeItem(STORAGE_KEY);
  }

  private load(): AuthResponse | null {
    try {
      const r = JSON.parse(localStorage.getItem(STORAGE_KEY) ?? 'null') as AuthResponse | null;
      return r && new Date(r.expiresAt) > new Date() ? r : null;
    } catch {
      return null;
    }
  }
}

/** Adds the JWT to our own API calls only (never to the payment gateway), and logs out on 401. */
export const authInterceptor: HttpInterceptorFn = (req, next) => {
  const auth = inject(AuthService);
  const isApi = req.url.startsWith('/api/');
  const token = auth.token();
  if (isApi && token) req = req.clone({ setHeaders: { Authorization: `Bearer ${token}` } });

  return next(req).pipe(
    catchError((e: HttpErrorResponse) => {
      if (e.status === 401 && isApi && !req.url.startsWith('/api/auth/')) auth.logout();
      return throwError(() => e);
    }),
  );
};

export const authGuard: CanActivateFn = (_route, state) =>
  inject(AuthService).isLoggedIn() || inject(Router).createUrlTree(['/login'], { queryParams: { returnUrl: state.url } });

export const staffGuard: CanActivateFn = () => inject(AuthService).isStaff() || inject(Router).createUrlTree(['/']);

export const adminGuard: CanActivateFn = () => inject(AuthService).isAdmin() || inject(Router).createUrlTree(['/crm']);
