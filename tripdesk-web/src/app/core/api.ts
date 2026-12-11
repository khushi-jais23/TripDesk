import { HttpClient, HttpErrorResponse, HttpParams } from '@angular/common/http';
import { Injectable, inject } from '@angular/core';
import {
  ApiProblem, BookingDetail, BookingSummary, ChargeResult, CreateBookingRequest, Customer, Dashboard,
  FlightOffer, FlightSearchResult, Note, Paged, SearchParams, StartPayment, User,
} from './models';

@Injectable({ providedIn: 'root' })
export class Api {
  private readonly http = inject(HttpClient);

  searchFlights(p: SearchParams) {
    let params = new HttpParams().set('from', p.from).set('to', p.to).set('date', p.date).set('passengers', p.passengers);
    if (p.sort) params = params.set('sort', p.sort);
    if (p.maxStops !== null && p.maxStops !== undefined) params = params.set('maxStops', p.maxStops);
    if (p.airline) params = params.set('airline', p.airline);
    return this.http.get<FlightSearchResult>('/api/flights/search', { params });
  }

  // ----- customer bookings -----
  createBooking(body: CreateBookingRequest, idempotencyKey: string) {
    return this.http.post<BookingDetail>('/api/bookings', body, { headers: { 'Idempotency-Key': idempotencyKey } });
  }
  myBookings() { return this.http.get<BookingSummary[]>('/api/bookings'); }
  booking(id: number) { return this.http.get<BookingDetail>(`/api/bookings/${id}`); }
  startPayment(id: number) { return this.http.post<StartPayment>(`/api/bookings/${id}/payments`, {}); }
  cancelBooking(id: number, reason: string) { return this.http.post<BookingDetail>(`/api/bookings/${id}/cancel`, { reason }); }

  /** Card details go straight to the payment gateway, never to our API. */
  charge(chargeUrl: string, body: { clientSecret: string; cardNumber: string; expMonth: number; expYear: number; cvc: string }) {
    return this.http.post<ChargeResult>(chargeUrl, body);
  }

  // ----- CRM -----
  dashboard() { return this.http.get<Dashboard>('/api/crm/dashboard'); }
  crmBookings(q: { status?: string; search?: string; page: number; pageSize: number }) {
    let params = new HttpParams().set('page', q.page).set('pageSize', q.pageSize);
    if (q.status) params = params.set('status', q.status);
    if (q.search) params = params.set('search', q.search);
    return this.http.get<Paged<BookingSummary>>('/api/crm/bookings', { params });
  }
  crmBooking(id: number) { return this.http.get<BookingDetail>(`/api/crm/bookings/${id}`); }
  addNote(id: number, text: string) { return this.http.post<Note>(`/api/crm/bookings/${id}/notes`, { text }); }
  crmCancel(id: number, reason: string) { return this.http.post<BookingDetail>(`/api/crm/bookings/${id}/cancel`, { reason }); }
  retrySupplier(id: number) { return this.http.post<BookingDetail>(`/api/crm/bookings/${id}/retry-supplier`, {}); }
  customers(search?: string) {
    return this.http.get<Customer[]>('/api/crm/customers', { params: search ? { search } : {} });
  }

  // ----- admin -----
  users() { return this.http.get<User[]>('/api/admin/users'); }
  changeRole(id: number, role: string) { return this.http.put<User>(`/api/admin/users/${id}/role`, { role }); }
}

/** Remembers the flight the customer picked between the search and booking pages. */
@Injectable({ providedIn: 'root' })
export class BookingDraft {
  private readonly key = 'tripdesk.draft';
  set(offer: FlightOffer, passengers: number) { sessionStorage.setItem(this.key, JSON.stringify({ offer, passengers })); }
  get(): { offer: FlightOffer; passengers: number } | null {
    try { return JSON.parse(sessionStorage.getItem(this.key) ?? 'null'); } catch { return null; }
  }
  clear() { sessionStorage.removeItem(this.key); }
}

export function problemOf(err: unknown): ApiProblem {
  if (err instanceof HttpErrorResponse) {
    if (err.status === 0) return { code: 'NETWORK', detail: 'Cannot reach the server. Is the API running?' };
    if (err.error && typeof err.error === 'object') return { status: err.status, ...(err.error as ApiProblem) };
    return { status: err.status, detail: err.message };
  }
  return { detail: String(err) };
}

export function messageOf(err: unknown): string {
  const p = problemOf(err);
  if (p.errors) return Object.values(p.errors).flat().join(' ');
  return p.detail ?? p.title ?? 'Something went wrong.';
}
