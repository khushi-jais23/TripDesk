export type Role = 'Customer' | 'Agent' | 'Admin';

export interface User {
  id: number;
  email: string;
  fullName: string;
  phone?: string | null;
  role: Role;
}

export interface AuthResponse {
  token: string;
  expiresAt: string;
  user: User;
}

export interface FlightOffer {
  offerId: string;
  supplier: string;
  airline: string;
  flightNumber: string;
  origin: string;
  destination: string;
  departureUtc: string;
  arrivalUtc: string;
  durationMinutes: number;
  stops: number;
  fare: number;
  currency: string;
  seatsLeft: number;
}

export interface FlightSearchResult {
  offers: FlightOffer[];
  airlines: string[];
  fromCache: boolean;
}

export interface SearchParams {
  from: string;
  to: string;
  date: string;
  passengers: number;
  sort?: string;
  maxStops?: number | null;
  airline?: string | null;
}

export type BookingStatus =
  | 'PendingPayment' | 'PaymentFailed' | 'NeedsAttention' | 'Confirmed'
  | 'SupplierFailed' | 'Cancelled' | 'Refunded';

export interface BookingSummary {
  id: number;
  reference: string;
  status: BookingStatus;
  origin: string;
  destination: string;
  departureUtc: string;
  arrivalUtc: string;
  airline: string;
  flightNumber: string;
  passengerCount: number;
  totalAmount: number;
  currency: string;
  pnr: string | null;
  customerName: string;
  contactEmail: string;
  createdAt: string;
}

export interface Passenger { firstName: string; lastName: string; dateOfBirth: string; }

export interface Payment {
  id: number;
  provider: string;
  providerPaymentId: string;
  amount: number;
  currency: string;
  status: 'Pending' | 'Succeeded' | 'Failed' | 'Refunded';
  failureReason: string | null;
  refundId: string | null;
  createdAt: string;
  updatedAt: string;
}

export interface Activity { type: string; message: string; actor: string; createdAt: string; }
export interface Note { id: number; authorName: string; text: string; createdAt: string; }

export interface SupplierLog {
  operation: string;
  url: string;
  statusCode: number | null;
  success: boolean;
  error: string | null;
  durationMs: number;
  attempt: number;
  requestBody: string | null;
  responseBody: string | null;
  createdAt: string;
}

export interface BookingDetail {
  summary: BookingSummary;
  farePerPassenger: number;
  contactPhone: string;
  canPay: boolean;
  canCancel: boolean;
  passengers: Passenger[];
  payments: Payment[];
  activity: Activity[];
  notes?: Note[] | null;
  supplierLogs?: SupplierLog[] | null;
}

export interface CreateBookingRequest {
  offerId: string;
  expectedFarePerPassenger: number;
  contactEmail: string;
  contactPhone: string;
  passengers: Passenger[];
}

export interface StartPayment { paymentId: number; clientSecret: string; amount: number; currency: string; chargeUrl: string; }
export interface ChargeResult { status: 'succeeded' | 'failed'; failureReason: string | null; }

export interface Paged<T> { items: T[]; page: number; pageSize: number; total: number; }

export interface Dashboard {
  totalBookings: number;
  byStatus: Record<string, number>;
  revenue: number;
  needsAttention: number;
  recent: BookingSummary[];
}

export interface Customer {
  id: number;
  fullName: string;
  email: string;
  phone: string | null;
  bookings: number;
  totalPaid: number;
  createdAt: string;
}

/** RFC 7807 problem returned by the API. */
export interface ApiProblem {
  code?: string;
  title?: string;
  detail?: string;
  status?: number;
  traceId?: string;
  errors?: Record<string, string[]>;
  oldFare?: number;
  newFare?: number;
}
