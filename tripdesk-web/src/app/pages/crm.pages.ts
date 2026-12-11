import { CurrencyPipe, DatePipe } from '@angular/common';
import { Component, DestroyRef, OnInit, inject, input, signal } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { FormControl, ReactiveFormsModule, Validators } from '@angular/forms';
import { RouterLink, RouterLinkActive, RouterOutlet } from '@angular/router';
import { Subject, debounceTime, distinctUntilChanged, merge, startWith, switchMap } from 'rxjs';
import { Api, messageOf } from '../core/api';
import { AuthService } from '../core/auth';
import { BookingDetail, BookingSummary, Customer, Dashboard, Paged, User } from '../core/models';
import { IST, STATUSES, StatusBadge } from '../shared/ui';

@Component({
  selector: 'td-crm-shell',
  imports: [RouterOutlet, RouterLink, RouterLinkActive],
  template: `
    <nav class="subnav">
      <a routerLink="/crm" routerLinkActive="active" [routerLinkActiveOptions]="{ exact: true }">Dashboard</a>
      <a routerLink="/crm/bookings" routerLinkActive="active">Bookings</a>
      <a routerLink="/crm/customers" routerLinkActive="active">Customers</a>
      @if (auth.isAdmin()) { <a routerLink="/crm/users" routerLinkActive="active">Users &amp; roles</a> }
    </nav>
    <router-outlet />
  `,
})
export class CrmShell {
  protected readonly auth = inject(AuthService);
}

@Component({
  selector: 'td-crm-dashboard',
  imports: [RouterLink, CurrencyPipe, DatePipe, StatusBadge],
  template: `
    <h1>Operations dashboard</h1>
    @if (error()) { <p class="alert danger">{{ error() }}</p> }
    @if (data(); as d) {
      <div class="stats">
        <div class="card stat"><span>Total bookings</span><strong>{{ d.totalBookings }}</strong></div>
        <div class="card stat"><span>Revenue (paid)</span><strong>{{ d.revenue | currency: 'INR' : 'symbol' : '1.0-0' }}</strong></div>
        <a class="card stat" [class.alarm]="d.needsAttention > 0" [routerLink]="['/crm/bookings']" [queryParams]="{ status: 'NeedsAttention' }">
          <span>Needs attention</span><strong>{{ d.needsAttention }}</strong>
        </a>
        @for (s of statuses; track s) {
          @if (d.byStatus[s]) {
            <a class="card stat small" [routerLink]="['/crm/bookings']" [queryParams]="{ status: s }">
              <td-status [status]="s" /><strong>{{ d.byStatus[s] }}</strong>
            </a>
          }
        }
      </div>
      <h2>Recent bookings</h2>
      <table class="table card">
        <thead><tr><th>Ref</th><th>Customer</th><th>Route</th><th>Created</th><th>Total</th><th>Status</th></tr></thead>
        <tbody>
          @for (b of d.recent; track b.id) {
            <tr>
              <td><a [routerLink]="['/crm/bookings', b.id]">{{ b.reference }}</a></td>
              <td>{{ b.customerName }}</td>
              <td>{{ b.origin }} → {{ b.destination }}</td>
              <td>{{ b.createdAt | date: 'd MMM, HH:mm' }}</td>
              <td>{{ b.totalAmount | currency: b.currency : 'symbol' : '1.0-0' }}</td>
              <td><td-status [status]="b.status" /></td>
            </tr>
          } @empty { <tr><td colspan="6" class="muted">No bookings yet.</td></tr> }
        </tbody>
      </table>
    }
  `,
})
export class CrmDashboardPage implements OnInit {
  private readonly api = inject(Api);
  protected readonly statuses = STATUSES;
  protected readonly data = signal<Dashboard | null>(null);
  protected readonly error = signal('');
  ngOnInit() { this.api.dashboard().subscribe({ next: d => this.data.set(d), error: e => this.error.set(messageOf(e)) }); }
}

@Component({
  selector: 'td-crm-bookings',
  imports: [ReactiveFormsModule, RouterLink, CurrencyPipe, DatePipe, StatusBadge],
  template: `
    <h1>Bookings</h1>
    <div class="row toolbar">
      <input [formControl]="search" placeholder="Search reference, PNR, email or name" />
      <select [formControl]="status">
        <option value="">All statuses</option>
        @for (s of statuses; track s) { <option [value]="s">{{ s }}</option> }
      </select>
    </div>
    @if (error()) { <p class="alert danger">{{ error() }}</p> }
    @if (page(); as p) {
      <table class="table card">
        <thead><tr><th>Ref</th><th>PNR</th><th>Customer</th><th>Route</th><th>Departure</th><th>Pax</th><th>Total</th><th>Status</th></tr></thead>
        <tbody>
          @for (b of p.items; track b.id) {
            <tr>
              <td><a [routerLink]="['/crm/bookings', b.id]">{{ b.reference }}</a></td>
              <td>{{ b.pnr ?? '—' }}</td>
              <td>{{ b.customerName }}<br /><small class="muted">{{ b.contactEmail }}</small></td>
              <td>{{ b.origin }} → {{ b.destination }}<br /><small class="muted">{{ b.airline }} {{ b.flightNumber }}</small></td>
              <td>{{ b.departureUtc | date: 'd MMM y, HH:mm' : ist }}</td>
              <td>{{ b.passengerCount }}</td>
              <td>{{ b.totalAmount | currency: b.currency : 'symbol' : '1.0-0' }}</td>
              <td><td-status [status]="b.status" /></td>
            </tr>
          } @empty { <tr><td colspan="8" class="muted">No bookings found.</td></tr> }
        </tbody>
      </table>
      <div class="row pager">
        <button class="btn small ghost" [disabled]="p.page <= 1" (click)="go(p.page - 1)">‹ Prev</button>
        <span class="muted">Page {{ p.page }} of {{ pages(p) }} · {{ p.total }} bookings</span>
        <button class="btn small ghost" [disabled]="p.page >= pages(p)" (click)="go(p.page + 1)">Next ›</button>
      </div>
    }
  `,
})
export class CrmBookingsPage implements OnInit {
  private readonly api = inject(Api);
  private readonly destroyRef = inject(DestroyRef);
  readonly statusParam = input<string>('', { alias: 'status' });
  readonly searchParam = input<string>('', { alias: 'search' });

  protected readonly ist = IST;
  protected readonly statuses = STATUSES;
  protected readonly search = new FormControl('', { nonNullable: true });
  protected readonly status = new FormControl('', { nonNullable: true });
  protected readonly page = signal<Paged<BookingSummary> | null>(null);
  protected readonly error = signal('');
  private readonly pageNo = new Subject<number>();
  private current = 1;

  ngOnInit() {
    this.status.setValue(this.statusParam() ?? '', { emitEvent: false });
    this.search.setValue(this.searchParam() ?? '', { emitEvent: false });
    const filters = merge(
      this.search.valueChanges.pipe(debounceTime(300), distinctUntilChanged()),
      this.status.valueChanges,
    );
    merge(filters.pipe(switchMap(async () => 1)), this.pageNo).pipe(
      startWith(1),
      switchMap(n => {
        this.current = n;
        return this.api.crmBookings({ status: this.status.value, search: this.search.value, page: n, pageSize: 15 });
      }),
      takeUntilDestroyed(this.destroyRef),
    ).subscribe({ next: p => { this.page.set(p); this.error.set(''); }, error: e => this.error.set(messageOf(e)) });
  }

  pages(p: Paged<unknown>) { return Math.max(1, Math.ceil(p.total / p.pageSize)); }
  go(n: number) { this.pageNo.next(n); }
}

@Component({
  selector: 'td-crm-booking',
  imports: [ReactiveFormsModule, RouterLink, CurrencyPipe, DatePipe, StatusBadge],
  template: `
    @if (booking(); as b) {
      <p><a routerLink="/crm/bookings">← Bookings</a></p>
      <section class="card">
        <div class="row between">
          <h1>{{ b.summary.reference }} <small class="muted">{{ b.summary.pnr ? 'PNR ' + b.summary.pnr : '' }}</small></h1>
          <td-status [status]="b.summary.status" />
        </div>
        <div class="grid3 facts">
          <div><span class="muted">Customer</span>{{ b.summary.customerName }}<br />{{ b.summary.contactEmail }}<br />{{ b.contactPhone }}</div>
          <div><span class="muted">Flight</span>{{ b.summary.airline }} {{ b.summary.flightNumber }}<br />
            {{ b.summary.origin }} → {{ b.summary.destination }}<br />{{ b.summary.departureUtc | date: 'EEE d MMM y, HH:mm' : ist }}</div>
          <div><span class="muted">Amount</span>{{ b.summary.passengerCount }} × {{ b.farePerPassenger | currency: b.summary.currency : 'symbol' : '1.0-2' }}<br />
            <strong>{{ b.summary.totalAmount | currency: b.summary.currency : 'symbol' : '1.0-2' }}</strong></div>
        </div>
        <p>@for (p of b.passengers; track $index) { <span class="chip">{{ p.firstName }} {{ p.lastName }} · {{ p.dateOfBirth }}</span> }</p>

        @if (actionError()) { <p class="alert danger">{{ actionError() }}</p> }
        <div class="row actions">
          @if (b.summary.status === 'NeedsAttention' && !b.summary.pnr) {
            <button class="btn" [disabled]="busy()" (click)="retry()">Retry supplier confirmation</button>
          }
          @if (['PendingPayment','PaymentFailed','Confirmed'].includes(b.summary.status)) {
            <input #reason placeholder="Cancellation reason" maxlength="500" />
            <button class="btn danger" [disabled]="busy()" (click)="cancel(reason.value)">Cancel{{ b.summary.status === 'Confirmed' ? ' & refund' : '' }}</button>
          }
        </div>
      </section>

      <div class="grid2">
        <section class="card">
          <h2>Payments</h2>
          <table class="table">
            <thead><tr><th>Gateway id</th><th>Amount</th><th>Status</th><th>Updated</th></tr></thead>
            <tbody>
              @for (p of b.payments; track p.id) {
                <tr>
                  <td><code>{{ p.providerPaymentId }}</code>@if (p.refundId) {<br /><small>refund {{ p.refundId }}</small>}</td>
                  <td>{{ p.amount | currency: p.currency : 'symbol' : '1.0-2' }}</td>
                  <td>{{ p.status }}@if (p.failureReason) {<br /><small class="err">{{ p.failureReason }}</small>}</td>
                  <td>{{ p.updatedAt | date: 'd MMM, HH:mm:ss' }}</td>
                </tr>
              } @empty { <tr><td colspan="4" class="muted">No payment attempts.</td></tr> }
            </tbody>
          </table>

          <h2>Activity</h2>
          <ol class="timeline">
            @for (a of b.activity; track $index) {
              <li><time>{{ a.createdAt | date: 'd MMM, HH:mm:ss' }}</time> <b>{{ a.type }}</b> {{ a.message }} <small class="muted">— {{ a.actor }}</small></li>
            }
          </ol>
        </section>

        <section class="card">
          <h2>Internal notes</h2>
          <form class="row" (ngSubmit)="addNote()">
            <input [formControl]="note" placeholder="Add a note for the team" maxlength="2000" />
            <button class="btn small" type="submit" [disabled]="note.invalid || busy()">Add</button>
          </form>
          <ul class="notes">
            @for (n of b.notes ?? []; track n.id) {
              <li><p>{{ n.text }}</p><small class="muted">{{ n.authorName }} · {{ n.createdAt | date: 'd MMM, HH:mm' }}</small></li>
            } @empty { <li class="muted">No notes yet.</li> }
          </ul>
        </section>
      </div>

      <section class="card">
        <h2>Supplier requests &amp; responses</h2>
        @for (l of b.supplierLogs ?? []; track $index) {
          <details class="log" [class.bad]="!l.success">
            <summary>
              <b>{{ l.operation }}</b> · attempt {{ l.attempt }} · {{ l.statusCode ?? 'no response' }} · {{ l.durationMs }} ms
              · {{ l.createdAt | date: 'HH:mm:ss' }} @if (l.error) { · <span class="err">{{ l.error }}</span> }
            </summary>
            <p class="muted small">{{ l.url }}</p>
            @if (l.requestBody) { <h4>Request</h4><pre>{{ l.requestBody }}</pre> }
            @if (l.responseBody) { <h4>Response</h4><pre>{{ l.responseBody }}</pre> }
          </details>
        } @empty { <p class="muted">No supplier calls logged for this booking.</p> }
      </section>
    } @else if (error()) {
      <p class="alert danger">{{ error() }}</p>
    } @else { <p class="muted">Loading…</p> }
  `,
})
export class CrmBookingDetailPage implements OnInit {
  private readonly api = inject(Api);
  readonly id = input.required<string>();
  protected readonly ist = IST;
  protected readonly booking = signal<BookingDetail | null>(null);
  protected readonly error = signal('');
  protected readonly actionError = signal('');
  protected readonly busy = signal(false);
  protected readonly note = new FormControl('', { nonNullable: true, validators: [Validators.required, Validators.maxLength(2000)] });

  ngOnInit() { this.load(); }

  retry() { this.act(this.api.retrySupplier(Number(this.id()))); }

  cancel(reason: string) {
    if (!reason.trim()) { this.actionError.set('Enter a cancellation reason for the audit trail.'); return; }
    if (!confirm('Cancel this booking? Confirmed bookings are refunded.')) return;
    this.act(this.api.crmCancel(Number(this.id()), reason));
  }

  addNote() {
    if (this.note.invalid) return;
    this.busy.set(true);
    this.api.addNote(Number(this.id()), this.note.value).subscribe({
      next: () => { this.note.reset(); this.busy.set(false); this.load(); },
      error: e => { this.actionError.set(messageOf(e)); this.busy.set(false); },
    });
  }

  private act(call: ReturnType<Api['crmCancel']>) {
    this.busy.set(true);
    this.actionError.set('');
    call.subscribe({
      next: () => { this.busy.set(false); this.load(); },
      error: e => { this.actionError.set(messageOf(e)); this.busy.set(false); },
    });
  }

  private load() {
    this.api.crmBooking(Number(this.id())).subscribe({ next: b => this.booking.set(b), error: e => this.error.set(messageOf(e)) });
  }
}

@Component({
  selector: 'td-crm-customers',
  imports: [ReactiveFormsModule, CurrencyPipe, DatePipe, RouterLink],
  template: `
    <h1>Customers</h1>
    <div class="row toolbar"><input [formControl]="search" placeholder="Search name or email" /></div>
    @if (error()) { <p class="alert danger">{{ error() }}</p> }
    <table class="table card">
      <thead><tr><th>Name</th><th>Email</th><th>Phone</th><th>Bookings</th><th>Total paid</th><th>Since</th></tr></thead>
      <tbody>
        @for (c of customers(); track c.id) {
          <tr>
            <td>{{ c.fullName }}</td>
            <td><a [routerLink]="['/crm/bookings']" [queryParams]="{ search: c.email }">{{ c.email }}</a></td>
            <td>{{ c.phone ?? '—' }}</td>
            <td>{{ c.bookings }}</td>
            <td>{{ c.totalPaid | currency: 'INR' : 'symbol' : '1.0-0' }}</td>
            <td>{{ c.createdAt | date: 'd MMM y' }}</td>
          </tr>
        } @empty { <tr><td colspan="6" class="muted">No customers found.</td></tr> }
      </tbody>
    </table>
  `,
})
export class CrmCustomersPage implements OnInit {
  private readonly api = inject(Api);
  private readonly destroyRef = inject(DestroyRef);
  protected readonly search = new FormControl('', { nonNullable: true });
  protected readonly customers = signal<Customer[]>([]);
  protected readonly error = signal('');

  ngOnInit() {
    this.search.valueChanges.pipe(
      startWith(''), debounceTime(300), distinctUntilChanged(),
      switchMap(s => this.api.customers(s)), takeUntilDestroyed(this.destroyRef),
    ).subscribe({ next: c => this.customers.set(c), error: e => this.error.set(messageOf(e)) });
  }
}

@Component({
  selector: 'td-crm-users',
  template: `
    <h1>Users &amp; roles</h1>
    <p class="muted">Customers can book. Agents use the CRM. Admins also manage roles.</p>
    @if (error()) { <p class="alert danger">{{ error() }}</p> }
    <table class="table card">
      <thead><tr><th>Name</th><th>Email</th><th>Role</th></tr></thead>
      <tbody>
        @for (u of users(); track u.id) {
          <tr>
            <td>{{ u.fullName }}</td>
            <td>{{ u.email }}</td>
            <td>
              <select [disabled]="u.id === me()?.id" (change)="change(u, $any($event.target).value)">
                @for (r of roles; track r) { <option [value]="r" [selected]="u.role === r">{{ r }}</option> }
              </select>
            </td>
          </tr>
        }
      </tbody>
    </table>
  `,
})
export class CrmUsersPage implements OnInit {
  private readonly api = inject(Api);
  protected readonly me = inject(AuthService).user;
  protected readonly roles = ['Customer', 'Agent', 'Admin'];
  protected readonly users = signal<User[]>([]);
  protected readonly error = signal('');

  ngOnInit() { this.api.users().subscribe({ next: u => this.users.set(u), error: e => this.error.set(messageOf(e)) }); }

  change(u: User, role: string) {
    this.api.changeRole(u.id, role).subscribe({
      next: updated => this.users.update(list => list.map(x => (x.id === updated.id ? updated : x))),
      error: e => this.error.set(messageOf(e)),
    });
  }
}
