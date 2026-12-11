import { CurrencyPipe, DatePipe } from '@angular/common';
import { Component, OnInit, computed, inject, input, signal } from '@angular/core';
import { FormBuilder, ReactiveFormsModule, Validators } from '@angular/forms';
import { RouterLink } from '@angular/router';
import { switchMap, take, takeWhile, timer } from 'rxjs';
import { Api, messageOf } from '../core/api';
import { BookingDetail, BookingSummary } from '../core/models';
import { IST, StatusBadge } from '../shared/ui';

@Component({
  selector: 'td-my-bookings',
  imports: [RouterLink, DatePipe, CurrencyPipe, StatusBadge],
  template: `
    <h1>My bookings</h1>
    @if (error()) { <p class="alert danger">{{ error() }}</p> }
    @if (bookings(); as list) {
      @if (list.length) {
        <table class="table card">
          <thead><tr><th>Reference</th><th>Route</th><th>Departure</th><th>Passengers</th><th>Total</th><th>Status</th></tr></thead>
          <tbody>
            @for (b of list; track b.id) {
              <tr>
                <td><a [routerLink]="['/bookings', b.id]">{{ b.reference }}</a></td>
                <td>{{ b.origin }} → {{ b.destination }}</td>
                <td>{{ b.departureUtc | date: 'd MMM y, HH:mm' : ist }}</td>
                <td>{{ b.passengerCount }}</td>
                <td>{{ b.totalAmount | currency: b.currency : 'symbol' : '1.0-0' }}</td>
                <td><td-status [status]="b.status" /></td>
              </tr>
            }
          </tbody>
        </table>
      } @else {
        <p class="card muted">No bookings yet. <a routerLink="/">Search flights</a></p>
      }
    } @else { <p class="muted">Loading…</p> }
  `,
})
export class MyBookingsPage implements OnInit {
  private readonly api = inject(Api);
  protected readonly ist = IST;
  protected readonly bookings = signal<BookingSummary[] | null>(null);
  protected readonly error = signal('');

  ngOnInit() {
    this.api.myBookings().subscribe({ next: b => this.bookings.set(b), error: e => this.error.set(messageOf(e)) });
  }
}

@Component({
  selector: 'td-booking',
  imports: [ReactiveFormsModule, DatePipe, CurrencyPipe, StatusBadge, RouterLink],
  template: `
    @if (booking(); as b) {
      <section class="card">
        <div class="row between">
          <h1>Booking {{ b.summary.reference }}</h1>
          <td-status [status]="b.summary.status" />
        </div>
        @if (b.summary.pnr) { <p class="pnr">Airline PNR: <strong>{{ b.summary.pnr }}</strong></p> }
        <p class="flight-line">
          <strong>{{ b.summary.airline }} {{ b.summary.flightNumber }}</strong> ·
          {{ b.summary.origin }} {{ b.summary.departureUtc | date: 'EEE d MMM y, HH:mm' : ist }} →
          {{ b.summary.destination }} {{ b.summary.arrivalUtc | date: 'HH:mm' : ist }}
        </p>
        <p>
          @for (p of b.passengers; track $index) { <span class="chip">{{ p.firstName }} {{ p.lastName }}</span> }
        </p>
        <p class="total-line">Total <strong>{{ b.summary.totalAmount | currency: b.summary.currency : 'symbol' : '1.0-2' }}</strong></p>
        @if (statusNote(); as note) { <p class="alert" [class]="'alert ' + note.tone">{{ note.text }}</p> }
      </section>

      @if (b.canPay) {
        <form class="card pay" [formGroup]="card" (ngSubmit)="pay()" novalidate>
          <h2>Payment</h2>
          @if (lastFailure()) { <p class="alert warn">Last attempt failed: {{ lastFailure() }}. Try another card.</p> }
          <div class="grid3">
            <label class="wide">Card number <input formControlName="cardNumber" inputmode="numeric" autocomplete="cc-number" placeholder="4242 4242 4242 4242" /></label>
            <label>Expiry (MM/YY) <input formControlName="expiry" autocomplete="cc-exp" placeholder="12/30" /></label>
            <label>CVC <input formControlName="cvc" inputmode="numeric" autocomplete="cc-csc" placeholder="123" /></label>
          </div>
          <p class="muted small">
            PayGate test mode. Cards:
            <button type="button" class="link" (click)="useCard('4242 4242 4242 4242')">4242… (success)</button> ·
            <button type="button" class="link" (click)="useCard('4000 0000 0000 0002')">…0002 (declined)</button> ·
            <button type="button" class="link" (click)="useCard('4000 0000 0000 9995')">…9995 (insufficient funds)</button>
          </p>
          @if (payError()) { <p class="alert danger">{{ payError() }}</p> }
          <button class="btn" type="submit" [disabled]="paying()">
            {{ paying() ? 'Processing…' : 'Pay ' + (b.summary.totalAmount | currency: b.summary.currency : 'symbol' : '1.0-2') }}
          </button>
        </form>
      }

      @if (b.canCancel) {
        <section class="card">
          <h2>Cancel booking</h2>
          <p class="muted small">{{ b.summary.status === 'Confirmed' ? 'Your payment will be refunded in full.' : 'Nothing has been charged yet.' }}</p>
          <div class="row">
            <input #reason placeholder="Reason (optional)" maxlength="500" />
            <button class="btn danger" type="button" [disabled]="cancelling()" (click)="cancel(reason.value)">Cancel booking</button>
          </div>
        </section>
      }

      <section class="card">
        <h2>History</h2>
        <ol class="timeline">
          @for (a of b.activity; track $index) {
            <li><time>{{ a.createdAt | date: 'd MMM, HH:mm:ss' }}</time> {{ a.message }}</li>
          }
        </ol>
      </section>
      <p><a routerLink="/bookings">← All my bookings</a></p>
    } @else if (error()) {
      <p class="alert danger">{{ error() }}</p>
    } @else {
      <p class="muted">Loading…</p>
    }
  `,
})
export class BookingDetailPage implements OnInit {
  private readonly api = inject(Api);
  readonly id = input.required<string>();

  protected readonly ist = IST;
  protected readonly booking = signal<BookingDetail | null>(null);
  protected readonly error = signal('');
  protected readonly paying = signal(false);
  protected readonly payError = signal('');
  protected readonly cancelling = signal(false);

  protected readonly card = inject(FormBuilder).nonNullable.group({
    cardNumber: ['', [Validators.required, Validators.pattern(/^[0-9 ]{13,23}$/)]],
    expiry: ['', [Validators.required, Validators.pattern(/^(0[1-9]|1[0-2])\/\d{2}$/)]],
    cvc: ['', [Validators.required, Validators.pattern(/^\d{3,4}$/)]],
  });

  protected readonly lastFailure = computed(() =>
    this.booking()?.payments.filter(p => p.status === 'Failed').at(-1)?.failureReason?.replaceAll('_', ' ') ?? null);

  protected readonly statusNote = computed(() => {
    switch (this.booking()?.summary.status) {
      case 'Confirmed': return { tone: 'ok', text: 'Your booking is confirmed. Have a good trip!' };
      case 'NeedsAttention': return { tone: 'warn', text: 'Payment received. We are confirming your seat with the airline; our team will update you shortly.' };
      case 'SupplierFailed': return { tone: 'danger', text: 'The airline could not confirm this booking. Your payment has been refunded.' };
      case 'Refunded': return { tone: 'muted', text: 'This booking was cancelled and refunded.' };
      case 'Cancelled': return { tone: 'muted', text: 'This booking was cancelled.' };
      default: return null;
    }
  });

  ngOnInit() { this.load(); }

  useCard(n: string) { this.card.setValue({ cardNumber: n, expiry: '12/30', cvc: '123' }); }

  pay() {
    if (this.card.invalid) { this.card.markAllAsTouched(); this.payError.set('Check the card details.'); return; }
    const id = Number(this.id());
    const { cardNumber, expiry, cvc } = this.card.getRawValue();
    const [mm, yy] = expiry.split('/');
    this.paying.set(true);
    this.payError.set('');

    this.api.startPayment(id).pipe(
      switchMap(intent => this.api.charge(intent.chargeUrl, {
        clientSecret: intent.clientSecret, cardNumber, expMonth: Number(mm), expYear: 2000 + Number(yy), cvc,
      })),
    ).subscribe({
      next: () => this.waitForResult(id),
      error: e => { this.payError.set(messageOf(e)); this.paying.set(false); },
    });
  }

  cancel(reason: string) {
    if (!confirm('Cancel this booking?')) return;
    this.cancelling.set(true);
    this.api.cancelBooking(Number(this.id()), reason).subscribe({
      next: b => { this.booking.set(b); this.cancelling.set(false); },
      error: e => { alert(messageOf(e)); this.cancelling.set(false); },
    });
  }

  /** The gateway tells our API the result by webhook, so poll until the booking leaves "awaiting payment". */
  private waitForResult(id: number) {
    timer(0, 1500).pipe(
      switchMap(() => this.api.booking(id)),
      takeWhile(b => b.summary.status === 'PendingPayment', true),
      take(20),
    ).subscribe({
      next: b => this.booking.set(b),
      error: e => { this.payError.set(messageOf(e)); this.paying.set(false); },
      complete: () => { this.paying.set(false); this.card.reset(); },
    });
  }

  private load() {
    this.api.booking(Number(this.id())).subscribe({
      next: b => this.booking.set(b),
      error: e => this.error.set(messageOf(e)),
    });
  }
}
