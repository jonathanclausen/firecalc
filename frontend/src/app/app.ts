import { DOCUMENT, Component, computed, effect, inject } from '@angular/core';
import { toSignal } from '@angular/core/rxjs-interop';
import { NavigationEnd, Router, RouterLink, RouterLinkActive, RouterOutlet } from '@angular/router';
import { filter, map } from 'rxjs';
import { Auth } from './core/auth/auth';
import { I18n } from './core/i18n/i18n';
import { AppInstall } from './core/pwa/install';
import { CURRENCIES, CurrencySettings } from './core/settings/currency';
import { BrandMark } from './shared/brand-mark';
import { BrandName } from './shared/brand-name';
import { LangSwitch } from './shared/lang-switch';
import { LegalLinks } from './shared/legal-links';

@Component({
  selector: 'app-root',
  imports: [
    RouterOutlet,
    RouterLink,
    RouterLinkActive,
    BrandMark,
    BrandName,
    LangSwitch,
    LegalLinks,
  ],
  templateUrl: './app.html',
  styleUrl: './app.scss',
})
export class App {
  protected readonly currency = inject(CurrencySettings);
  protected readonly currencies = CURRENCIES;
  protected readonly i18n = inject(I18n);
  private readonly auth = inject(Auth);
  private readonly router = inject(Router);
  /** Created at start-up so it catches the browser's install prompt, which fires only once. */
  private readonly install = inject(AppInstall);

  private readonly url = toSignal(
    this.router.events.pipe(
      filter((e) => e instanceof NavigationEnd),
      map((e) => e.urlAfterRedirects),
    ),
    { initialValue: this.router.url },
  );

  /**
   * Signed in and inside "My finances": the planner draws its own app frame,
   * so the public header and footer step aside.
   */
  protected readonly appShell = computed(
    () => this.auth.signedIn() && /^\/planner(\/|\?|$)/.test(this.url()),
  );

  constructor() {
    // Only the app is installable: the manifest and the home-screen tags appear once a /planner page has
    // been shown (also when rendered on the server), so the front page and calculator stay a plain website
    // and never offer an install. They stay after that, so pages opened from the installed app (such as
    // the calculator under Værktøjer) remain inside it.
    const doc = inject(DOCUMENT);
    effect(() => {
      if (/^\/planner(\/|\?|$)/.test(this.url())) installableApp(doc);
    });
  }
}

/** Adds the web app manifest and the iOS home-screen tags to <head>, once. */
function installableApp(doc: Document) {
  if (doc.head.querySelector('link[rel="manifest"]')) return;
  const add = (tag: string, attrs: Record<string, string>) => {
    const el = doc.createElement(tag);
    for (const [k, v] of Object.entries(attrs)) el.setAttribute(k, v);
    doc.head.appendChild(el);
  };
  add('link', { rel: 'manifest', href: 'manifest.webmanifest' });
  add('meta', { name: 'apple-mobile-web-app-capable', content: 'yes' });
  add('meta', { name: 'mobile-web-app-capable', content: 'yes' });
}
