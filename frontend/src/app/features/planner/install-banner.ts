import { Component, afterNextRender, computed, inject, signal } from '@angular/core';
import { I18n } from '../../core/i18n/i18n';
import { AppInstall } from '../../core/pwa/install';
import { readStorage, writeStorage } from '../../core/storage';

const DISMISSED_KEY = 'stonks.installBanner.dismissedAt';
/** After "Ikke nu" the banner stays away this long. */
const SNOOZE_MS = 30 * 24 * 60 * 60 * 1000;

/**
 * Suggests installing Stonks on the home screen when it's opened in a phone browser: an install button
 * where the browser has a prompt (Chrome, Edge, Samsung), Share → Add to Home Screen steps on iPhone and iPad.
 */
@Component({
  selector: 'app-install-banner',
  template: `
    @let a = i18n.t().planner.accountPage;
    @if (show()) {
      <aside class="install" role="complementary" [attr.aria-label]="a.installTitle">
        <img class="install__icon" src="icon-192.png" alt="" width="44" height="44" />
        <div class="install__text">
          <strong>{{ a.bannerTitle }}</strong>
          @if (install.canPrompt()) {
            <span>{{ a.bannerText }}</span>
          } @else {
            <span>
              {{ a.bannerIosBefore }}
              <svg class="share" viewBox="0 0 24 24" [attr.aria-label]="a.bannerShare">
                <path d="M12 3.5v11M8 7.5l4-4 4 4" />
                <path
                  d="M8.5 10.5H7A2 2 0 0 0 5 12.5v6A2 2 0 0 0 7 20.5h10a2 2 0 0 0 2-2v-6a2 2 0 0 0-2-2h-1.5"
                />
              </svg>
              {{ a.bannerIosAfter }}
            </span>
          }
        </div>
        @if (install.canPrompt()) {
          <button type="button" class="btn btn--primary install__go" (click)="go()">
            {{ a.bannerButton }}
          </button>
        }
        <button
          type="button"
          class="install__close"
          [title]="a.bannerLater"
          [attr.aria-label]="a.bannerLater"
          (click)="dismiss()"
        >
          <svg viewBox="0 0 24 24" aria-hidden="true"><path d="M6 6l12 12M18 6L6 18" /></svg>
        </button>
      </aside>
    }
  `,
  styles: `
    .install {
      position: fixed;
      z-index: 9;
      left: calc(10px + env(safe-area-inset-left));
      right: calc(10px + env(safe-area-inset-right));
      bottom: calc(78px + env(safe-area-inset-bottom));
      display: flex;
      align-items: center;
      gap: var(--space-3);
      padding: var(--space-3) var(--space-2-5) var(--space-3) var(--space-3);
      border: 1px solid var(--border);
      border-radius: var(--radius-lg);
      background: color-mix(in srgb, var(--surface-raised) 88%, transparent);
      backdrop-filter: saturate(1.6) blur(16px);
      -webkit-backdrop-filter: saturate(1.6) blur(16px);
      box-shadow: var(--shadow-md);
      animation: rise 0.35s cubic-bezier(0.2, 0.8, 0.2, 1) both;
    }

    @keyframes rise {
      from {
        opacity: 0;
        transform: translateY(16px);
      }
    }

    @media (prefers-reduced-motion: reduce) {
      .install {
        animation: none;
      }
    }

    .install__icon {
      flex: none;
      width: 44px;
      height: 44px;
      border-radius: var(--radius-sm);
    }

    .install__text {
      display: flex;
      flex: 1;
      flex-direction: column;
      min-width: 0;
      font-size: var(--font-sm);
      line-height: 1.35;
      color: var(--text-secondary);

      strong {
        font-size: var(--font-base);
        color: var(--text-primary);
      }
    }

    .share {
      display: inline-block;
      width: 17px;
      height: 17px;
      margin: 0 1px -3px;
      fill: none;
      stroke: var(--series-contrib);
      stroke-width: 1.9;
      stroke-linecap: round;
      stroke-linejoin: round;
    }

    .install__go {
      flex: none;
      padding: var(--space-2) 14px;
    }

    .install__close {
      display: grid;
      place-items: center;
      flex: none;
      align-self: flex-start;
      width: 28px;
      height: 28px;
      margin: -4px -2px 0 -6px;
      padding: 0;
      border: 0;
      border-radius: 50%;
      background: none;
      color: var(--text-muted);
      cursor: pointer;

      svg {
        width: 16px;
        height: 16px;
        fill: none;
        stroke: currentColor;
        stroke-width: 2;
        stroke-linecap: round;
      }
    }
  `,
})
export class InstallBanner {
  protected readonly i18n = inject(I18n);
  protected readonly install = inject(AppInstall);
  /** Phone-sized and not dismissed lately; decided in the browser only. */
  private readonly eligible = signal(false);
  private readonly dismissed = signal(false);

  protected readonly show = computed(
    () =>
      this.eligible() &&
      !this.dismissed() &&
      !this.install.standalone() &&
      (this.install.canPrompt() || this.install.ios()),
  );

  constructor() {
    afterNextRender(() => {
      const at = Number(readStorage(DISMISSED_KEY) ?? 0);
      if (Date.now() - at < SNOOZE_MS) return;
      if (!window.matchMedia('(max-width: 900px) and (pointer: coarse)').matches) return;
      // Let the page settle first, so the banner doesn't land on top of the first tap.
      setTimeout(() => this.eligible.set(true), 2500);
    });
  }

  protected async go() {
    await this.install.prompt();
  }

  protected dismiss() {
    this.dismissed.set(true);
    writeStorage(DISMISSED_KEY, String(Date.now()));
  }
}
