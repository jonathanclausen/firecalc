import { isPlatformBrowser } from '@angular/common';
import { DOCUMENT, Injectable, PLATFORM_ID, inject, signal } from '@angular/core';

/** Chrome's install prompt event; not in the DOM typings yet. */
interface InstallPromptEvent extends Event {
  prompt(): Promise<void>;
  userChoice: Promise<{ outcome: 'accepted' | 'dismissed' }>;
}

/**
 * Installing Stonks on the home screen. Chrome and Edge offer a real prompt; Safari on iPhone and iPad
 * only installs through Share → Add to Home Screen, so the page explains that instead.
 */
@Injectable({ providedIn: 'root' })
export class AppInstall {
  /** Opened from the home screen, without the browser's bars. */
  readonly standalone = signal(false);
  /** The browser has an install prompt ready. */
  readonly canPrompt = signal(false);
  /** Safari on iOS or iPadOS, which needs the manual steps. */
  readonly ios = signal(false);
  private deferred: InstallPromptEvent | null = null;

  constructor() {
    if (!isPlatformBrowser(inject(PLATFORM_ID))) return;
    const win = inject(DOCUMENT).defaultView!;
    const nav = win.navigator as Navigator & { standalone?: boolean };
    this.standalone.set(
      win.matchMedia('(display-mode: standalone)').matches || nav.standalone === true,
    );
    this.ios.set(
      /iPhone|iPad|iPod/.test(nav.userAgent) ||
        (nav.platform === 'MacIntel' && nav.maxTouchPoints > 1),
    );
    win.addEventListener('beforeinstallprompt', (e) => {
      e.preventDefault();
      this.deferred = e as InstallPromptEvent;
      this.canPrompt.set(true);
    });
    win.addEventListener('appinstalled', () => {
      this.deferred = null;
      this.canPrompt.set(false);
    });
  }

  /** Shows the browser's own install dialog. */
  async prompt() {
    const event = this.deferred;
    if (!event) return;
    this.deferred = null;
    this.canPrompt.set(false);
    await event.prompt();
  }
}
