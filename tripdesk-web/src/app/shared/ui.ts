import { Component, Pipe, PipeTransform, computed, input } from '@angular/core';
import { BookingStatus } from '../core/models';

/** Flight times are shown in India Standard Time. */
export const IST = '+0530';

export const AIRPORTS: { code: string; city: string }[] = [
  { code: 'DEL', city: 'Delhi' }, { code: 'BOM', city: 'Mumbai' }, { code: 'BLR', city: 'Bengaluru' },
  { code: 'MAA', city: 'Chennai' }, { code: 'HYD', city: 'Hyderabad' }, { code: 'CCU', city: 'Kolkata' },
  { code: 'GOI', city: 'Goa' }, { code: 'PNQ', city: 'Pune' }, { code: 'AMD', city: 'Ahmedabad' }, { code: 'JAI', city: 'Jaipur' },
];

export const STATUSES: BookingStatus[] = [
  'PendingPayment', 'PaymentFailed', 'NeedsAttention', 'Confirmed', 'SupplierFailed', 'Cancelled', 'Refunded',
];

const STATUS_STYLE: Record<BookingStatus, { label: string; tone: string }> = {
  PendingPayment: { label: 'Awaiting payment', tone: 'info' },
  PaymentFailed: { label: 'Payment failed', tone: 'warn' },
  NeedsAttention: { label: 'Needs attention', tone: 'danger' },
  Confirmed: { label: 'Confirmed', tone: 'ok' },
  SupplierFailed: { label: 'Supplier failed', tone: 'danger' },
  Cancelled: { label: 'Cancelled', tone: 'muted' },
  Refunded: { label: 'Refunded', tone: 'muted' },
};

@Component({
  selector: 'td-status',
  template: `<span class="badge" [class]="'badge ' + style().tone">{{ style().label }}</span>`,
})
export class StatusBadge {
  readonly status = input.required<BookingStatus>();
  protected readonly style = computed(() => STATUS_STYLE[this.status()] ?? { label: this.status(), tone: 'muted' });
}

@Pipe({ name: 'duration' })
export class DurationPipe implements PipeTransform {
  transform(minutes: number): string {
    const h = Math.floor(minutes / 60), m = minutes % 60;
    return h ? `${h}h ${m.toString().padStart(2, '0')}m` : `${m}m`;
  }
}
