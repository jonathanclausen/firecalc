import { Component, inject, input } from '@angular/core';
import { I18n } from '../core/i18n/i18n';

/**
 * Grey placeholders in the shape of what is loading, so a page keeps its layout while it waits.
 * "page" is figures, a chart and a list; "chart" a chart area; "rows" a list.
 */
@Component({
  selector: 'app-skeleton',
  template: `
    <div class="skeleton" role="status" aria-busy="true">
      <span class="skeleton__label">{{ i18n.t().planner.loading }}</span>
      @if (kind() === 'page') {
        <div class="skeleton__tiles">
          @for (tile of [1, 2, 3]; track tile) {
            <div class="skeleton__tile">
              <span class="bone bone--short"></span>
              <span class="bone bone--figure"></span>
            </div>
          }
        </div>
      }
      @if (kind() !== 'rows') {
        <span class="bone bone--chart"></span>
      }
      @if (kind() !== 'chart') {
        <div class="skeleton__rows">
          @for (row of [1, 2, 3, 4]; track row) {
            <div class="skeleton__row">
              <span class="bone bone--dot"></span>
              <span class="bone bone--line"></span>
              <span class="bone bone--amount"></span>
            </div>
          }
        </div>
      }
    </div>
  `,
  styles: `
    .skeleton {
      display: grid;
      gap: var(--space-4);
    }
    .skeleton__label {
      position: absolute;
      width: 1px;
      height: 1px;
      overflow: hidden;
      clip-path: inset(50%);
      white-space: nowrap;
    }
    .skeleton__tiles {
      display: grid;
      grid-template-columns: repeat(auto-fit, minmax(160px, 1fr));
      gap: var(--space-4);
    }
    .skeleton__tile,
    .skeleton__rows {
      display: grid;
      gap: var(--space-3);
      padding: 18px;
      border: 1px solid var(--border);
      border-radius: var(--radius);
      background: var(--surface-card);
    }
    .skeleton__row {
      display: flex;
      align-items: center;
      gap: var(--space-3);
    }
    .bone {
      display: block;
      border-radius: var(--radius-xs);
      background: linear-gradient(
        90deg,
        var(--surface-hover) 0%,
        var(--track) 50%,
        var(--surface-hover) 100%
      );
      background-size: 200% 100%;
      animation: shimmer 1.4s ease-in-out infinite;
    }
    .bone--short {
      width: 45%;
      height: 12px;
    }
    .bone--figure {
      width: 70%;
      height: 26px;
    }
    .bone--chart {
      height: 220px;
      border-radius: var(--radius);
    }
    .bone--dot {
      flex: none;
      width: 32px;
      height: 32px;
      border-radius: 50%;
    }
    .bone--line {
      flex: 1;
      height: 14px;
    }
    .bone--amount {
      flex: none;
      width: 72px;
      height: 14px;
    }
    @keyframes shimmer {
      from {
        background-position: 100% 0;
      }
      to {
        background-position: -100% 0;
      }
    }
    @media (prefers-reduced-motion: reduce) {
      .bone {
        animation: none;
      }
    }
  `,
})
export class Skeleton {
  protected readonly i18n = inject(I18n);
  readonly kind = input<'page' | 'chart' | 'rows'>('page');
}
