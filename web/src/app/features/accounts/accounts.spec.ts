import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { provideTranslateService } from '@ngx-translate/core';
import { beforeAll, describe, expect, it } from 'vitest';
import { AccountsComponent } from './accounts';

describe('AccountsComponent', () => {
  beforeAll(() => {
    globalThis.ResizeObserver ??= class {
      observe() {}
      unobserve() {}
      disconnect() {}
    };
  });

  it('leaves the interest months to confirm to the inbox', async () => {
    TestBed.configureTestingModule({
      providers: [
        provideHttpClient(),
        provideHttpClientTesting(),
        provideTranslateService(),
        provideRouter([]),
      ],
    });
    const fixture: ComponentFixture<AccountsComponent> = TestBed.createComponent(AccountsComponent);
    fixture.detectChanges();
    await new Promise((r) => setTimeout(r));

    const http = TestBed.inject(HttpTestingController);
    expect(http.match('/api/interest/pending')).toHaveLength(0);
    expect(http.match((r) => r.url === '/api/accounts')).not.toHaveLength(0);
  });
});
