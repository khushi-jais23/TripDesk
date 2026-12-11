import { Component, inject, signal } from '@angular/core';
import { FormBuilder, ReactiveFormsModule, Validators } from '@angular/forms';
import { ActivatedRoute, Router, RouterLink } from '@angular/router';
import { AuthService } from '../core/auth';
import { messageOf } from '../core/api';

@Component({
  selector: 'td-login',
  imports: [ReactiveFormsModule, RouterLink],
  template: `
    <section class="card narrow">
      <h1>Log in</h1>
      <form [formGroup]="form" (ngSubmit)="submit()" novalidate>
        <label>Email <input type="email" formControlName="email" autocomplete="username" /></label>
        @if (form.controls.email.touched && form.controls.email.invalid) { <small class="err">Enter a valid email.</small> }
        <label>Password <input type="password" formControlName="password" autocomplete="current-password" /></label>
        @if (error()) { <p class="alert danger">{{ error() }}</p> }
        <button class="btn" type="submit" [disabled]="busy()">{{ busy() ? 'Logging in…' : 'Log in' }}</button>
      </form>
      <p class="muted">No account? <a routerLink="/register">Sign up</a></p>
      <details class="hint">
        <summary>Demo accounts</summary>
        <ul>
          <li><button class="link" type="button" (click)="fill('customer@tripdesk.test', 'Customer@123')">Customer</button></li>
          <li><button class="link" type="button" (click)="fill('agent@tripdesk.test', 'Agent@123')">Agent (CRM)</button></li>
          <li><button class="link" type="button" (click)="fill('admin@tripdesk.test', 'Admin@123')">Admin</button></li>
        </ul>
      </details>
    </section>
  `,
})
export class LoginPage {
  private readonly auth = inject(AuthService);
  private readonly router = inject(Router);
  private readonly route = inject(ActivatedRoute);
  protected readonly busy = signal(false);
  protected readonly error = signal('');
  protected readonly form = inject(FormBuilder).nonNullable.group({
    email: ['', [Validators.required, Validators.email]],
    password: ['', Validators.required],
  });

  fill(email: string, password: string) { this.form.setValue({ email, password }); }

  submit() {
    if (this.form.invalid) { this.form.markAllAsTouched(); return; }
    this.busy.set(true);
    this.error.set('');
    const { email, password } = this.form.getRawValue();
    this.auth.login(email, password).subscribe({
      next: r => {
        const returnUrl = this.route.snapshot.queryParamMap.get('returnUrl');
        this.router.navigateByUrl(returnUrl ?? (r.user.role === 'Customer' ? '/' : '/crm'));
      },
      error: e => { this.error.set(messageOf(e)); this.busy.set(false); },
    });
  }
}

@Component({
  selector: 'td-register',
  imports: [ReactiveFormsModule, RouterLink],
  template: `
    <section class="card narrow">
      <h1>Create an account</h1>
      <form [formGroup]="form" (ngSubmit)="submit()" novalidate>
        <label>Full name <input formControlName="fullName" autocomplete="name" /></label>
        <label>Email <input type="email" formControlName="email" autocomplete="email" /></label>
        <label>Phone <input formControlName="phone" autocomplete="tel" /></label>
        <label>Password <input type="password" formControlName="password" autocomplete="new-password" /></label>
        @if (form.controls.password.touched && form.controls.password.invalid) { <small class="err">At least 8 characters.</small> }
        @if (error()) { <p class="alert danger">{{ error() }}</p> }
        <button class="btn" type="submit" [disabled]="busy()">{{ busy() ? 'Creating…' : 'Sign up' }}</button>
      </form>
      <p class="muted">Already registered? <a routerLink="/login">Log in</a></p>
    </section>
  `,
})
export class RegisterPage {
  private readonly auth = inject(AuthService);
  private readonly router = inject(Router);
  protected readonly busy = signal(false);
  protected readonly error = signal('');
  protected readonly form = inject(FormBuilder).nonNullable.group({
    fullName: ['', [Validators.required, Validators.maxLength(120)]],
    email: ['', [Validators.required, Validators.email]],
    phone: [''],
    password: ['', [Validators.required, Validators.minLength(8)]],
  });

  submit() {
    if (this.form.invalid) { this.form.markAllAsTouched(); return; }
    this.busy.set(true);
    this.error.set('');
    this.auth.register(this.form.getRawValue()).subscribe({
      next: () => this.router.navigateByUrl('/'),
      error: e => { this.error.set(messageOf(e)); this.busy.set(false); },
    });
  }
}
