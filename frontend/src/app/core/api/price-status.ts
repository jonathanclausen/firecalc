import { HttpClient, HttpInterceptorFn } from '@angular/common/http';
import { Injectable, inject, signal } from '@angular/core';
import { Observable, defer, finalize } from 'rxjs';

/** Requests that wait for the latest prices when the stored ones are a few hours old. */
const WAITS_FOR_PRICES = /^\/api\/(dashboard|portfolio|tax)(\/|\?|$)/;

/**
 * Knows when pages are waiting for the latest prices from the price source, so the app can say so
 * in a banner. While such requests run, it asks the API once whether they will fetch prices.
 */
@Injectable({ providedIn: 'root' })
export class PriceStatus {
  private readonly http = inject(HttpClient);
  private readonly fetchingSignal = signal(false);
  private waiting = 0;

  /** True while a page waits for prices being fetched from the source. */
  readonly fetching = this.fetchingSignal.asReadonly();

  track<T>(request: Observable<T>): Observable<T> {
    return defer(() => {
      this.waiting++;
      if (this.waiting === 1) this.check();
      return request.pipe(
        finalize(() => {
          this.waiting--;
          if (this.waiting === 0) this.fetchingSignal.set(false);
        }),
      );
    });
  }

  private check() {
    this.http.get<{ fetching: boolean }>('/api/prices/status').subscribe({
      next: (status) => {
        if (status.fetching && this.waiting > 0) this.fetchingSignal.set(true);
      },
      error: () => undefined,
    });
  }
}

/** Tracks the requests that may wait for prices; see {@link PriceStatus}. */
export const priceStatusInterceptor: HttpInterceptorFn = (req, next) =>
  req.method === 'GET' && WAITS_FOR_PRICES.test(req.url)
    ? inject(PriceStatus).track(next(req))
    : next(req);
