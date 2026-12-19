import { Component, inject } from '@angular/core';
import { I18n } from '../core/i18n/i18n';

/** The app's visible name. Infrastructure keeps the "firecalc" name. */
@Component({
  selector: 'app-brand-name',
  template: `
    @let b = i18n.t().brand;
    <span class="name">{{ b.name }}</span>
  `,
  styles: `
    :host {
      display: inline-flex;
      align-items: center;
      gap: var(--space-2);
      min-width: 0;
    }

    .name {
      white-space: nowrap;
    }
  `,
})
export class BrandName {
  protected readonly i18n = inject(I18n);
}
