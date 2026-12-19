import { Component, inject } from '@angular/core';
import { RouterLink } from '@angular/router';
import { I18n } from '../core/i18n/i18n';

/** Links to the privacy policy and the terms, for the page footers. */
@Component({
  selector: 'app-legal-links',
  imports: [RouterLink],
  template: `
    @let t = i18n.t().legal;
    <nav [attr.aria-label]="t.links">
      <a routerLink="/privacy">{{ t.privacy }}</a>
      <a routerLink="/terms">{{ t.terms }}</a>
    </nav>
  `,
  styles: `
    nav {
      display: flex;
      justify-content: var(--legal-links-justify, flex-start);
      gap: 16px;
      margin-top: 6px;
    }

    a {
      color: inherit;
    }
  `,
})
export class LegalLinks {
  protected readonly i18n = inject(I18n);
}
