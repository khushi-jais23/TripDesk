import { CurrencyPipe, DatePipe } from '@angular/common';
import { Component, computed, inject, signal } from '@angular/core';
import { FormArray, FormBuilder, ReactiveFormsModule, Validators } from '@angular/forms';
import { Router, RouterLink } from '@angular/router';
import { Api, BookingDraft, messageOf, problemOf } from '../core/api';
import { AuthService } from '../core/auth';
import { DurationPipe, IST } from '../shared/ui';

@Component({
  selector: 'td-book',
  imports: [ReactiveFormsModule, DatePipe, CurrencyPipe, DurationPipe, RouterLink],
  template: `
    @if (draft; as d) {
      <section class="card">
        <h1>Passenger details</h1>
        <p class="flight-line">
          <strong>{{ d.offer.airline }} {{ d.offer.flightNumber }}</strong> ·
          {{ d.offer.origin }} {{ d.offer.departureUtc | date: 'EEE d MMM, HH:mm' : ist }} →
          {{ d.offer.destination }} {{ d.offer.arrivalUtc | date: 'HH:mm' : ist }}
          · {{ d.offer.durationMinutes | duration }}
        </p>
      </section>

      <form class="card" [formGroup]="form" (ngSubmit)="submit()" novalidate>
        <h2>Contact</h2>
        <div class="grid2">
          <label>Email <input type="email" formControlName="contactEmail" /></label>
          <label>Phone <input formControlName="contactPhone" placeholder="+91 …" /></label>
        </div>

        <h2>Passengers</h2>
        <div formArrayName="passengers">
          @for (p of passengers.controls; track $index; let i = $index) {
            <fieldset [formGroupName]="i" class="grid3">
              <legend>Passenger {{ i + 1 }}</legend>
              <label>First name <input formControlName="firstName" /></label>
              <label>Last name <input formControlName="lastName" /></label>
              <label>Date of birth <input type="date" formControlName="dateOfBirth" [max]="today" /></label>
            </fieldset>
          }
        </div>
        <p class="muted small">Testing tip: last name <code>FAIL</code> makes the supplier reject the booking; <code>SLOW</code> makes it time out.</p>

        @if (priceChange(); as pc) {
          <div class="alert warn">
            The fare changed from {{ pc.oldFare | currency: currency : 'symbol' : '1.0-0' }}
            to <strong>{{ pc.newFare | currency: currency : 'symbol' : '1.0-0' }}</strong> per passenger.
            <button type="button" class="btn small" (click)="acceptNewFare(pc.newFare)">Continue at new fare</button>
            <a routerLink="/" class="btn small ghost">Choose another flight</a>
          </div>
        }
        @if (error()) { <p class="alert danger">{{ error() }}</p> }

        <div class="total">
          <span>{{ passengers.length }} × {{ fare() | currency: currency : 'symbol' : '1.0-0' }}</span>
          <strong>{{ total() | currency: currency : 'symbol' : '1.0-0' }}</strong>
          <button class="btn" type="submit" [disabled]="busy()">{{ busy() ? 'Checking price…' : 'Continue to payment' }}</button>
        </div>
      </form>
    } @else {
      <p class="card">No flight selected. <a routerLink="/">Search flights</a></p>
    }
  `,
})
export class BookPage {
  private readonly api = inject(Api);
  private readonly router = inject(Router);
  private readonly fb = inject(FormBuilder).nonNullable;
  protected readonly draft = inject(BookingDraft).get();
  protected readonly ist = IST;
  protected readonly today = new Date().toISOString().slice(0, 10);
  protected readonly currency = this.draft?.offer.currency ?? 'INR';

  protected readonly busy = signal(false);
  protected readonly error = signal('');
  protected readonly priceChange = signal<{ oldFare: number; newFare: number } | null>(null);
  protected readonly fare = signal(this.draft?.offer.fare ?? 0);
  protected readonly total = computed(() => this.fare() * (this.draft?.passengers ?? 1));

  /** One key per booking attempt: double clicks and retries can't create two bookings. */
  private readonly idempotencyKey = crypto.randomUUID();

  protected readonly form = this.fb.group({
    contactEmail: [inject(AuthService).user()?.email ?? '', [Validators.required, Validators.email]],
    contactPhone: [inject(AuthService).user()?.phone ?? '', [Validators.required, Validators.maxLength(30)]],
    passengers: this.fb.array(
      Array.from({ length: this.draft?.passengers ?? 1 }, () => this.fb.group({
        firstName: ['', [Validators.required, Validators.maxLength(60)]],
        lastName: ['', [Validators.required, Validators.maxLength(60)]],
        dateOfBirth: ['', Validators.required],
      })),
    ),
  });

  get passengers() { return this.form.controls.passengers as FormArray; }

  acceptNewFare(newFare: number) {
    this.fare.set(newFare);
    this.priceChange.set(null);
    this.submit();
  }

  submit() {
    if (!this.draft) return;
    if (this.form.invalid) { this.form.markAllAsTouched(); this.error.set('Please fill in all required fields.'); return; }
    this.busy.set(true);
    this.error.set('');

    const v = this.form.getRawValue();
    this.api.createBooking({
      offerId: this.draft.offer.offerId,
      expectedFarePerPassenger: this.fare(),
      contactEmail: v.contactEmail,
      contactPhone: v.contactPhone,
      passengers: v.passengers,
    }, this.idempotencyKey).subscribe({
      next: b => this.router.navigate(['/bookings', b.summary.id]),
      error: e => {
        this.busy.set(false);
        const p = problemOf(e);
        if (p.code === 'PRICE_CHANGED' && p.newFare !== undefined) {
          this.priceChange.set({ oldFare: p.oldFare ?? this.fare(), newFare: p.newFare });
        } else {
          this.error.set(messageOf(e));
        }
      },
    });
  }
}
