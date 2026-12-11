import { CurrencyPipe, DatePipe } from '@angular/common';
import { Component, DestroyRef, inject, signal } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { FormBuilder, ReactiveFormsModule, Validators } from '@angular/forms';
import { ActivatedRoute, Router } from '@angular/router';
import { Api, BookingDraft, messageOf } from '../core/api';
import { FlightOffer, FlightSearchResult, SearchParams } from '../core/models';
import { AIRPORTS, DurationPipe, IST } from '../shared/ui';

function isoDate(d: Date) { return d.toISOString().slice(0, 10); }

@Component({
  selector: 'td-search',
  imports: [ReactiveFormsModule, DatePipe, CurrencyPipe, DurationPipe],
  template: `
    <section class="card">
      <h1>Search flights</h1>
      <form class="search-form" [formGroup]="form" (ngSubmit)="submit()" novalidate>
        <label>From
          <select formControlName="from">
            @for (a of airports; track a.code) { <option [value]="a.code">{{ a.city }} ({{ a.code }})</option> }
          </select>
        </label>
        <button type="button" class="swap" (click)="swap()" title="Swap">⇄</button>
        <label>To
          <select formControlName="to">
            @for (a of airports; track a.code) { <option [value]="a.code">{{ a.city }} ({{ a.code }})</option> }
          </select>
        </label>
        <label>Date <input type="date" formControlName="date" [min]="today" /></label>
        <label>Passengers
          <select formControlName="passengers">
            @for (n of [1,2,3,4,5,6,7,8,9]; track n) { <option [ngValue]="n">{{ n }}</option> }
          </select>
        </label>
        <button class="btn" type="submit" [disabled]="loading()">Search</button>
      </form>
      @if (form.value.from === form.value.to) { <small class="err">Choose two different cities.</small> }
    </section>

    @if (error()) { <p class="alert danger">{{ error() }}</p> }

    @if (result(); as r) {
      <section class="results">
        <aside class="card filters">
          <h3>Filters</h3>
          <label>Sort by
            <select (change)="refine({ sort: $any($event.target).value })">
              <option value="price" [selected]="(params()?.sort ?? 'price') === 'price'">Lowest price</option>
              <option value="departure" [selected]="params()?.sort === 'departure'">Earliest departure</option>
              <option value="duration" [selected]="params()?.sort === 'duration'">Shortest duration</option>
            </select>
          </label>
          <label>Stops
            <select (change)="refine({ maxStops: $any($event.target).value === '' ? null : +$any($event.target).value })">
              <option value="" [selected]="params()?.maxStops == null">Any</option>
              <option value="0" [selected]="params()?.maxStops === 0">Non-stop only</option>
              <option value="1" [selected]="params()?.maxStops === 1">Up to 1 stop</option>
            </select>
          </label>
          <label>Airline
            <select (change)="refine({ airline: $any($event.target).value || null })">
              <option value="" [selected]="!params()?.airline">All airlines</option>
              @for (a of r.airlines; track a) { <option [value]="a" [selected]="params()?.airline === a">{{ a }}</option> }
            </select>
          </label>
          <p class="muted small">{{ r.offers.length }} flights{{ r.fromCache ? ' · cached' : '' }}</p>
        </aside>

        <div class="offers">
          @for (o of r.offers; track o.offerId) {
            <article class="card offer">
              <div class="airline"><strong>{{ o.airline }}</strong><span class="muted">{{ o.flightNumber }}</span></div>
              <div class="times">
                <div><strong>{{ o.departureUtc | date: 'HH:mm' : ist }}</strong><span class="muted">{{ o.origin }}</span></div>
                <div class="line"><span>{{ o.durationMinutes | duration }}</span><hr /><span>{{ o.stops === 0 ? 'Non-stop' : o.stops + ' stop' }}</span></div>
                <div><strong>{{ o.arrivalUtc | date: 'HH:mm' : ist }}</strong><span class="muted">{{ o.destination }}</span></div>
              </div>
              <div class="price">
                <strong>{{ o.fare | currency: o.currency : 'symbol' : '1.0-0' }}</strong>
                <span class="muted small">per person · {{ o.seatsLeft }} left</span>
                <button class="btn" (click)="select(o)">Select</button>
              </div>
            </article>
          } @empty {
            <p class="card muted">No flights match these filters.</p>
          }
        </div>
      </section>
    } @else if (loading()) {
      <p class="muted">Searching…</p>
    }
  `,
})
export class SearchPage {
  private readonly api = inject(Api);
  private readonly draft = inject(BookingDraft);
  private readonly router = inject(Router);
  private readonly route = inject(ActivatedRoute);

  protected readonly airports = AIRPORTS;
  protected readonly ist = IST;
  protected readonly today = isoDate(new Date());
  protected readonly loading = signal(false);
  protected readonly error = signal('');
  protected readonly result = signal<FlightSearchResult | null>(null);
  protected readonly params = signal<SearchParams | null>(null);

  protected readonly form = inject(FormBuilder).nonNullable.group({
    from: ['DEL', Validators.required],
    to: ['BOM', Validators.required],
    date: [isoDate(new Date(Date.now() + 14 * 86400000)), Validators.required],
    passengers: [1, [Validators.min(1), Validators.max(9)]],
  });

  constructor() {
    // The URL holds the search, so refresh / back / sharing a link all work.
    this.route.queryParamMap.pipe(takeUntilDestroyed(inject(DestroyRef))).subscribe(q => {
      if (!q.get('from')) return;
      const p: SearchParams = {
        from: q.get('from')!, to: q.get('to')!, date: q.get('date')!, passengers: Number(q.get('passengers') ?? 1),
        sort: q.get('sort') ?? 'price', maxStops: q.get('maxStops') === null ? null : Number(q.get('maxStops')), airline: q.get('airline'),
      };
      this.form.patchValue({ from: p.from, to: p.to, date: p.date, passengers: p.passengers });
      this.run(p);
    });
  }

  swap() {
    const { from, to } = this.form.getRawValue();
    this.form.patchValue({ from: to, to: from });
  }

  submit() {
    const v = this.form.getRawValue();
    if (this.form.invalid || v.from === v.to) return;
    this.router.navigate([], { queryParams: { ...v, sort: 'price' } });
  }

  refine(change: Partial<SearchParams>) {
    this.router.navigate([], { queryParams: change, queryParamsHandling: 'merge' });
  }

  select(o: FlightOffer) {
    this.draft.set(o, this.params()?.passengers ?? 1);
    this.router.navigate(['/book']);
  }

  private run(p: SearchParams) {
    this.params.set(p);
    this.loading.set(true);
    this.error.set('');
    this.api.searchFlights(p).subscribe({
      next: r => { this.result.set(r); this.loading.set(false); },
      error: e => { this.error.set(messageOf(e)); this.result.set(null); this.loading.set(false); },
    });
  }
}
