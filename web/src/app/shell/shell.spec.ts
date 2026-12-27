import { provideHttpClient } from '@angular/common/http';
import { provideHttpClientTesting } from '@angular/common/http/testing';
import { Component } from '@angular/core';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { Router, provideRouter } from '@angular/router';
import { provideTranslateService } from '@ngx-translate/core';
import { afterEach, beforeAll, beforeEach, describe, expect, it } from 'vitest';
import { ShellComponent } from './shell';

@Component({ template: '' })
class BlankPage {}

describe('ShellComponent sidebar', () => {
  let fixture: ComponentFixture<ShellComponent>;

  beforeAll(() => {
    globalThis.ResizeObserver ??= class {
      observe() {}
      unobserve() {}
      disconnect() {}
    };
  });

  beforeEach(() => {
    TestBed.configureTestingModule({
      providers: [
        provideHttpClient(),
        provideHttpClientTesting(),
        provideTranslateService(),
        provideRouter([{ path: '**', component: BlankPage }]),
      ],
    });
    fixture = TestBed.createComponent(ShellComponent);
    fixture.detectChanges();
  });

  afterEach(() => fixture.destroy());

  const sidebar = (): HTMLElement => fixture.nativeElement.querySelector('aside nav');
  const group = (title: string): string[] => {
    const heading = [...sidebar().querySelectorAll('p')].find(
      (p) => p.textContent?.trim() === title,
    );
    return [...(heading?.parentElement?.querySelectorAll('a') ?? [])].map(
      (a) => a.getAttribute('href') ?? '',
    );
  };

  it('lists Connections right after Accounts in the Wealth group', () => {
    expect(group('nav.wealth')).toEqual([
      '/accounts',
      '/connections',
      '/portfolio',
      '/loans',
      '/net-worth',
    ]);
  });

  it('keeps only Categories and Settings in the Setup group', () => {
    expect(group('nav.setup')).toEqual(['/categories', '/settings']);
  });

  it.each(['/connections', '/connections/bank-callback'])(
    'highlights Connections on %s',
    async (url) => {
      await TestBed.inject(Router).navigateByUrl(url);
      fixture.detectChanges();

      const active = [...sidebar().querySelectorAll('[aria-current="page"]')];
      expect(active.map((a) => a.getAttribute('href'))).toEqual(['/connections']);
    },
  );
});
