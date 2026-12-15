import { HttpClient, provideHttpClient, withInterceptors } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { PriceStatus, priceStatusInterceptor } from './price-status';

describe('PriceStatus', () => {
  let http: HttpClient;
  let backend: HttpTestingController;
  let status: PriceStatus;

  beforeEach(() => {
    TestBed.configureTestingModule({
      providers: [
        provideHttpClient(withInterceptors([priceStatusInterceptor])),
        provideHttpClientTesting(),
      ],
    });
    http = TestBed.inject(HttpClient);
    backend = TestBed.inject(HttpTestingController);
    status = TestBed.inject(PriceStatus);
  });

  afterEach(() => backend.verify());

  it('shows the banner while a page waits for prices being fetched', () => {
    http.get('/api/dashboard').subscribe();
    http.get('/api/portfolio/history?from=2026-01-01').subscribe();
    // One check for the whole burst of requests.
    backend.expectOne('/api/prices/status').flush({ fetching: true });
    expect(status.fetching()).toBe(true);

    backend.expectOne('/api/dashboard').flush({});
    expect(status.fetching()).toBe(true);
    backend.expectOne('/api/portfolio/history?from=2026-01-01').flush({});
    expect(status.fetching()).toBe(false);
  });

  it('stays hidden when the stored prices are fresh', () => {
    http.get('/api/portfolio').subscribe();
    backend.expectOne('/api/prices/status').flush({ fetching: false });
    expect(status.fetching()).toBe(false);
    backend.expectOne('/api/portfolio').flush({});
  });

  it('leaves other requests alone', () => {
    http.get('/api/accounts').subscribe();
    http.post('/api/portfolio', {}).subscribe();
    backend.expectOne('/api/accounts').flush([]);
    backend.expectOne((r) => r.method === 'POST').flush({});
    backend.expectNone('/api/prices/status');
  });
});
