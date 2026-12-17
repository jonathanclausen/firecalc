import { Component, inject } from '@angular/core';
import { I18n } from '../core/i18n/i18n';

/**
 * The app's visible name with a small "working title" badge, because the name
 * isn't final yet. Infrastructure keeps the "firecalc" name.
 */
@Component({
  selector: 'app-brand-name',
  template: `
    @let b = i18n.t().brand;
    <span class="name">{{ b.name }}</span>
    <span class="wip" [title]="b.workingTitleHint">{{ b.workingTitle }}</span>
  `,
  styles: `
    :host {
      display: inline-flex;
      align-items: center;
      gap: 8px;
      min-width: 0;
    }

    .name {
      white-space: nowrap;
    }

    .wip {
      padding: 2px 7px;
      border: 1px dashed var(--border);
      border-radius: 999px;
      font-size: 0.6875rem;
      font-weight: 600;
      letter-spacing: 0.02em;
      line-height: 1.4;
      color: var(--text-secondary);
      white-space: nowrap;
      cursor: help;
    }
  `,
})
export class BrandName {
  protected readonly i18n = inject(I18n);
}
